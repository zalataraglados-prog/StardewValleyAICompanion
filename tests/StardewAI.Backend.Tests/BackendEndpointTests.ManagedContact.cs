using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static async Task<(JsonObject Plan, JsonObject Queue, JsonObject Evidence, bool Released)> ManagedContactRefresh(
        HttpClient http, LiveTrainingOptions options, SnapshotEnvelope frame, SelectedQueueDecisionLease lease,
        int index = 0, JsonObject? continuation = null, string goal = "goal.social.raise_friendships",
        JsonObject? prior = null, string? source = null)
    {
        var candidate = lease.CandidateAt(index);
        var program = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!;
        var type = program.GetNestedType("CropTeacherDailySelection", BindingFlags.NonPublic)!;
        var selection = Activator.CreateInstance(type, 1, goal, lease, new HashSet<string>(), "plan", "ranking")!;
        if (prior is not null)
        {
            var arrivals = type.GetProperty("ContactArrivals")!.GetValue(selection)!;
            var arrivalType = arrivals.GetType().GenericTypeArguments[1];
            var arrival = arrivalType.GetMethod("Read")!.Invoke(null, [prior, source]);
            Assert.NotNull(arrival);
            arrivals.GetType().GetMethod("Add")!.Invoke(arrivals, [candidate.CandidateId, arrival]);
        }
        if (continuation != null)
            type.GetProperty("ForeignObjectiveContinuations")!.SetValue(selection,
                new Dictionary<string, JsonObject> { [candidate.CandidateId] = continuation });
        var iteration = Directory.GetFiles(options.SnapshotDir, "*-other-goal-evidence.json").Length + 1;
        var task = (Task)program.GetMethod("PrepareCropTeacherSelectedOtherGoalAsync", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [http, options, iteration, frame, selection, candidate, null])!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        JsonObject Read(string kind) => JsonNode.Parse(File.ReadAllText(Path.Combine(options.SnapshotDir,
            $"crop-joint-daily-{iteration:D4}-other-goal-{kind}.json")))!.AsObject();
        return (Read("plan"), Read("queue"), Read("evidence"),
            (bool)result.GetType().GetProperty("ReplanWithoutDispatch")!.GetValue(result)!);
    }

    [Theory]
    [InlineData("walk", "stationary")]
    [InlineData("walk", "moved")]
    [InlineData("walk", "again")]
    [InlineData("walk", "unloaded")]
    [InlineData("walk", "offStand")]
    [InlineData("walk", "late")]
    [InlineData("walk", "denied")]
    [InlineData("walk", "ambiguous")]
    [InlineData("gift", "stationary")]
    [InlineData("gift", "moved")]
    [InlineData("gift", "reserved")]
    [InlineData("gift", "slot")]
    [InlineData("gift", "quality")]
    [InlineData("report", "stationary")]
    [InlineData("offer_item", "stationary")]
    [InlineData("offer_item", "quality")]
    [InlineData("order", "stationary")]
    [InlineData("order", "progress")]
    [InlineData("bouquet", "stationary")]
    public async Task ManagedContactRequiresFreshArrivalBeforeInteraction(string scenario, string change)
    {
        using var app = SocialRecoveryApp(new InMemoryStrategyCommitmentRepository());
        using var http = app.CreateClient();
        var options = JointStockOptions(http);
        options.DailyPlanExplicitConfirmationGranted = scenario == "bouquet";
        var dir = Directory.CreateTempSubdirectory("managed-arrival-");
        options.Root = dir.FullName;
        Directory.CreateDirectory(options.SnapshotDir);
        try
        {
            var frame = ApproachFrame(scenario, 4, 12);
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
            var ledger = app.Services.GetRequiredService<IStrategyCommitmentRepository>().Get(frame);
            var option = new OptionAvailabilityCandidate
            {
                OptionId = scenario switch
                {
                    "walk" => "social.talk_npc", "gift" => "social.gift_npc",
                    "bouquet" => "social.advance_partnership", _ => "quest.advance"
                },
                ExplicitConfirmationGranted = options.DailyPlanExplicitConfirmationGranted
            };
            var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(frame, [option], commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), availability);
            var model = new DailyPlanCompiler().Compile(ranked, frame.StateHash);
            var lease = SelectedQueueDecisionLease.CreateFromPlan(model,
                JsonSerializer.SerializeToNode(new { ranked_event_candidates = ranked })!.AsObject());
            var first = await ManagedContactRefresh(http, options, frame, lease);
            Assert.False(first.Released);
            Assert.Equal("pending", (string?)first.Queue["status"]);
            var move = Assert.Single(first.Queue["items"]!.AsArray())!.AsObject();
            Assert.Equal("executor.move_to_tile", (string?)move["option_id"]);
            var objective = QueueReplanFilter.ReadObjectiveContinuation(move);
            Assert.NotNull(objective);
            Assert.True(JsonNode.DeepEquals(objective, lease.CandidateAt(0).ObjectiveContinuation));
            Assert.Equal(option.OptionId, (string?)objective["option_id"]);
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(move, objective, "applied"));
            var source = Path.Combine(dir.FullName, "before.json");
            File.WriteAllText(source, JsonSerializer.Serialize(frame));
            var moved = change is "moved" or "again";
            var after = ApproachFrame(scenario, change == "offStand" ? 10 : 11, moved ? 13 : 12, change);
            app.Services.GetRequiredService<StateStore>().Snapshots[after.StateHash] = after;
            if (change is "stationary" or "moved")
            {
                options.BridgeSnapshotUrl = "http://test/fixture/snapshot";
                options.ExecutorUrl = "http://test";
                options.MaxQueueItemAttempts = 12;
                options.EmitQueueExecutionReceipt = true;
                options.ManifestPath = Path.Combine(dir.FullName, "manifest.json");
                using var transport = new ApproachTransport(app.Server.CreateHandler(), options, frame, after, after);
                using var client = new HttpClient(transport);
                var prefix = Path.Combine(options.SnapshotDir, "crop-joint-daily-0001-other-goal-");
                var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                    .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var receipt = await (Task<JsonObject>)method.Invoke(null, [client, client, options, 1, source,
                    JsonSerializer.SerializeToNode(frame)!.AsObject(), first.Queue, frame.StateHash,
                    (string)first.Queue["queue_id"]!, prefix + "plan.json", prefix + "evidence.json",
                    prefix + "queue.json", source, frame.StateHash, lease.CandidateAt(0).CandidateId, 0,
                    prefix + "queue.json", lease.CandidateAt(0).ObjectiveContinuation, new List<JsonObject>(),
                    false, options.BridgeSnapshotUrl, null])!;
                Assert.Equal("executor.move_to_tile", Assert.Single(transport.Requests).OptionId);
                Assert.True((bool)receipt["queue_progress_verified"]!);
                Assert.False((bool)receipt["success"]!);
                Assert.False((bool)receipt["selected_candidate_completed"]!);
                Assert.False((bool)receipt["objective_continuation_completed"]!);
                Assert.True(JsonNode.DeepEquals(objective, receipt["objective_continuation"]));
                var another = lease.CandidateAt(0).RankedCandidate.DeepClone().AsObject();
                another["candidate_id"] = "other-candidate";
                Assert.Empty(CropTeacherSharedCandidateSelection.FilterMaterializedCandidates(
                    new JsonArray(another), lease.CandidateAt(0)));
            }
            if (change == "reserved")
            {
                var repo = app.Services.GetRequiredService<IStrategyCommitmentRepository>();
                Assert.True(repo.UpsertMaterial(after, new()
                {
                    StateHash = after.StateHash, ExpectedLedgerRevision = repo.Get(after).Revision, ReservationId = "held",
                    SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                    NodeId = "player:" + ledger.PlayerId, SlotIndex = 2, QualifiedItemId = "(O)24", Quantity = 2
                }).Accepted);
            }
            var second = await ManagedContactRefresh(http, options, after, lease, continuation: objective,
                prior: first.Evidence, source: source);
            if (change != "stationary" && !moved)
            {
                Assert.True(second.Released);
                return;
            }
            Assert.False(second.Released);
            var contact = Assert.Single(second.Queue["items"]!.AsArray())!.AsObject();
            if (moved)
            {
                Assert.Equal("executor.move_to_tile", (string?)contact["option_id"]);
                var last = ApproachFrame(scenario, 12, change == "again" ? 14 : 13);
                app.Services.GetRequiredService<StateStore>().Snapshots[last.StateHash] = last;
                var arrived = Path.Combine(dir.FullName, "arrival.json");
                File.WriteAllText(arrived, JsonSerializer.Serialize(after));
                var third = await ManagedContactRefresh(http, options, last, lease, continuation: objective,
                    prior: second.Evidence, source: arrived);
                Assert.Equal(change == "again", third.Released);
                if (third.Released) return;
                contact = Assert.Single(third.Queue["items"]!.AsArray())!.AsObject();
            }
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(contact, objective, "applied"));
            VerifyManagedContactJournal(contact, lease.CandidateAt(0), objective);
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(contact, objective, "blocked"));
        }
        finally { dir.Delete(true); }
    }
}
