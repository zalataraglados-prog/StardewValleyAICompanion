using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using static StardewAI.Backend.Tests.BackendEndpointTests;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private const string RankPath = "/api/v1/planner/baseline/rank-options";

    [Fact]
    public async Task ExperimentalStudentRejectsUnregisteredAndConflictingRequests()
    {
        using var client = factory.CreateClient();
        foreach (var request in new object[]
        {
            new { experimental_student_id = "../unknown" },
            new { experimental_student_id = "example", require_structured_policy = true },
            new { experimental_student_id = "example", policy_checkpoint_path = "unused" }
        })
        {
            using var response = await client.PostAsJsonAsync(RankPath, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var release = await client.PostAsync("/api/v1/planner/students/release", null);
        Assert.Equal(HttpStatusCode.NoContent, release.StatusCode);
    }

    [Fact]
    public async Task ExperimentalStudentInvalidConfigStillAllowsDefault()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("ExperimentalStudents:Registry", "missing-registry.json"));
        using var client = host.CreateClient();
        Assert.Contains("invalid", await client.GetStringAsync("/api/v1/planner/students"));
        var snapshot = await ForageSnapshot();
        host.Services.GetRequiredService<StateStore>().StoreSnapshot(snapshot);
        using var response = await RankForage(client, snapshot.StateHash, "default");
        response.EnsureSuccessStatusCode();
        Assert.DoesNotContain("model_score", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ExperimentalStudentOnlySeesAdmittedActionsAndPreservesNativeSave()
    {
        var snapshot = await ForageSnapshot();
        var ranker = new StructuredPolicyRanker();
        var blocked = new PolicyEventCandidatePrediction
        {
            CandidateId = "blocked", OptionId = "fishing.catch_fish", Available = false, ModelScore = 100
        };
        var input = new[]
        {
            blocked,
            new PolicyEventCandidatePrediction { CandidateId = "unknown", OptionId = "not.registered", Available = true },
            new PolicyEventCandidatePrediction
            {
                CandidateId = "save", OptionId = "recovery.stabilize_day", Available = true,
                Parameters = new[] { new SmallModelActionParameter { Name = "control_plane.native_save_boundary", Value = "true" } }
            },
            new PolicyEventCandidatePrediction
            {
                CandidateId = "fish", OptionId = "fishing.catch_fish", Available = true,
                Parameters = new[] { new SmallModelActionParameter { Name = "master_angler_last_cast_time_exclusive", Value = "1600" } }
            }
        };
        var result = await ranker.RankExperimentalAsync("experiment", new FeatureVector(), input, snapshot, actions =>
        {
            var action = Assert.Single(actions);
            Assert.Equal("fishing.catch_fish", action.Option);
            Assert.Equal(1600, action.Features["castBefore"]);
            Assert.Equal(8, action.Features.Count);
            return Task.FromResult(new[] { 2d });
        });
        Assert.Equal("fish", Assert.Single(result.Where(c => c.ModelScore.HasValue)).CandidateId);
        Assert.Equal("control_plane.native_save_boundary", result.Single(c => c.CandidateId == "save").PolicyModelSource);
        Assert.False(result.Single(c => c.CandidateId == "unknown").Available);
        Assert.Equal(100, blocked.ModelScore);
    }

    internal static async Task<SnapshotEnvelope> ForageSnapshot()
    {
        var snapshot = (await SampleSnapshotContent().ReadFromJsonAsync<SnapshotEnvelope>())!;
        var player = snapshot.State["player"].Deserialize<Dictionary<string, JsonElement>>()!;
        var skills = new[] { "farming", "fishing", "foraging", "mining", "combat", "luck" }
            .Select((id, index) => new
            {
                skill_index = index, skill_id = id, unmodified_level = 0, effective_level = 0,
                temporary_buff_delta = 0, experience = 0, at_vanilla_level_cap = false,
                next_level = 1, next_level_experience = 100, experience_to_next_level = 100
            });
        player["level"] = JsonSerializer.Deserialize<JsonElement>(FieldJson(0));
        player["skills_detail"] = JsonSerializer.Deserialize<JsonElement>(
            FieldJson(new { scoring_level = 0, vanilla_level_cap = 10, skills }));
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        var location = snapshot.State["current_location"].Deserialize<Dictionary<string, JsonElement>>()!;
        var objects = new[] { 67, 74 }.Select(x => new
        {
            tile_x = x, tile_y = 15, item_id = "390", qualified_item_id = "(O)390",
            is_spawned_object = true, spawned_object_pickup_status = "ready",
            projected_total_quantity = 1, projected_harvest_quality = 0, projected_gatherer_duplicate = false,
            foraging_experience_on_success_min = 0, foraging_experience_on_success_max = 0,
            farming_experience_on_success_min = 0, farming_experience_on_success_max = 0,
            harvest_experience_status = "exact", harvest_experience_basis = "native_pickup"
        }).ToArray();
        location["objects"] = JsonSerializer.Deserialize<JsonElement>(FieldJson(objects));
        snapshot.State["current_location"] = JsonSerializer.SerializeToElement(location);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    internal static Task<HttpResponseMessage> RankForage(HttpClient client, string hash, string id) =>
        client.PostAsJsonAsync(RankPath, new
        {
            state_hash = hash, experimental_student_id = id,
            goal_id = "goal.skills.raise_skill_levels",
            training_report = new BaselineTrainingReport(),
            candidate_option_ids = new[] { "foraging.collect_spawned_objects" }
        });
}

// Keep the real process and its deadline independent of unrelated test collections.
// The switch, timeout recovery and concurrent requests still run together.
[CollectionDefinition(nameof(ExperimentalStudentWorkerTests), DisableParallelization = true)]
public sealed class ExperimentalStudentWorkerCollection { }

[Collection(nameof(ExperimentalStudentWorkerTests))]
public sealed class ExperimentalStudentWorkerTests(
    WebApplicationFactory<Program> factory,
    Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task ExperimentalStudentSwitchRejectsBadRepliesAndRecoversAfterTimeout()
    {
        var dir = Directory.CreateTempSubdirectory("student-");
        try
        {
            var registry = Path.Combine(dir.FullName, "registry.json");
            var worker = Path.Combine(dir.FullName, "worker.py");
            File.WriteAllText(worker, """
                import json, os, pathlib, sys, time
                for line in sys.stdin:
                    req = json.loads(line)
                    model = req["engine"]
                    assert len(req["actions"]) == 2
                    assert all(set(a) == {"option", "features"} for a in req["actions"])
                    pathlib.Path(__file__).with_name(model).write_text(str(os.getpid()))
                    if model == "hang": time.sleep(60)
                    if model == "delay": time.sleep(.5)
                    result = {k:req[k] for k in ("engine", "version", "request")}
                    scores = [dict(index=i, value=-req["actions"][i]["features"]["ticks"]) for i in (1, 0)]
                    if model == "wrong": result["request"] = "different"
                    if model == "duplicate": scores[0]["index"] = 0
                    if model == "missing": scores.pop()
                    if model == "nan": scores[0]["value"] = float("nan")
                    if model == "unsupported": result["error"] = "unsupported"
                    else: result["scores"] = scores
                    print(json.dumps(result), flush=True)
                """);
            var python = Environment.GetEnvironmentVariable("STUDENT_TEST_PYTHON") ??
                (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "python.exe" : "python3"))
                .First(f => Path.IsPathFullyQualified(f) && File.Exists(f));
            var ids = new[] { "first", "second", "hang", "wrong", "duplicate", "missing", "nan", "unsupported", "delay" };
            File.WriteAllText(registry, JsonSerializer.Serialize(ids.Select(id => new
            {
                id, version = "test", executable = python, arguments = new[] { "-I", "-B", worker },
                timeoutSeconds = id == "hang" ? 2 : 10
            })));
            using var host = factory.WithWebHostBuilder(b => b.UseSetting("ExperimentalStudents:Registry", registry));
            using var client = host.CreateClient();
            var store = host.Services.GetRequiredService<StateStore>();
            var snapshot = await ForageSnapshot();
            store.StoreSnapshot(snapshot);
            var hash = snapshot.StateHash;
            var catalog = await client.GetStringAsync("/api/v1/planner/students");
            Assert.Contains("first", catalog);
            Assert.DoesNotContain("executable", catalog);
            Assert.DoesNotContain("loaded", catalog);
            Assert.Equal(HttpStatusCode.Conflict, (await RankForage(client, "old", "first")).StatusCode);
            Assert.False(File.Exists(Path.Combine(dir.FullName, "first")));

            foreach (var id in new[] { "wrong", "duplicate", "missing", "nan" })
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                using var response = await RankForage(client, hash, id);
                output.WriteLine("{0} returned {1} after {2} ms. Worker received request = {3}",
                    id, (int)response.StatusCode, started.ElapsedMilliseconds, File.Exists(Path.Combine(dir.FullName, id)));
                Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            }
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await RankForage(client, hash, "unsupported")).StatusCode);
            Assert.Equal(HttpStatusCode.GatewayTimeout, (await RankForage(client, hash, "hang")
                .WaitAsync(TimeSpan.FromSeconds(12))).StatusCode);

            int Pid(string id) => int.Parse(File.ReadAllText(Path.Combine(dir.FullName, id)));
            static bool Running(int pid)
            {
                try
                {
                    using var proc = System.Diagnostics.Process.GetProcessById(pid);
                    return !proc.HasExited;
                }
                catch (ArgumentException) { return false; }
            }
            var prior = Pid("hang");
            var previous = "hang";
            foreach (var id in new[] { "first", "first", "second", "default" })
            {
                using var response = await RankForage(client, hash, id);
                response.EnsureSuccessStatusCode();
                var content = await response.Content.ReadAsStringAsync();
                if (id == "default")
                {
                    Assert.DoesNotContain("model_score", content);
                    Assert.DoesNotContain("loaded", await client.GetStringAsync("/api/v1/planner/students"));
                }
                else
                {
                    using var doc = JsonDocument.Parse(content);
                    var prediction = doc.RootElement.GetProperty("prediction");
                    Assert.Equal("experimental/" + id + "/test", prediction.GetProperty("source").GetString());
                    var first = doc.RootElement.GetProperty("ranked_event_candidates")[0];
                    Assert.Equal(150, first.GetProperty("estimated_ticks").GetInt32());
                    Assert.Equal(-150, first.GetProperty("model_score").GetDouble());
                    Assert.Equal(-150, Assert.Single(prediction.GetProperty("ranked_options").EnumerateArray())
                        .GetProperty("score").GetDouble());
                }
                var next = id == "default" ? 0 : Pid(id);
                if (previous == id)
                    Assert.Equal(prior, next);
                else
                    Assert.False(Running(prior));
                previous = id;
                prior = next;
            }
            var parallel = await Task.WhenAll(RankForage(client, hash, "first"), RankForage(client, hash, "second"));
            Assert.Contains("experimental/first/test", await parallel[0].Content.ReadAsStringAsync());
            Assert.Contains("experimental/second/test", await parallel[1].Content.ReadAsStringAsync());
            var pending = RankForage(client, hash, "delay");
            for (var i = 0; i < 200 && !File.Exists(Path.Combine(dir.FullName, "delay")); i++)
                await Task.Delay(10);
            var changed = await ForageSnapshot();
            changed.GameTick++;
            store.StoreSnapshot(changed);
            Assert.Equal(HttpStatusCode.Conflict, (await pending).StatusCode);
        }
        finally { dir.Delete(true); }
    }
}
