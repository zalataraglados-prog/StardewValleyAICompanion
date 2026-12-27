using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    private static SnapshotEnvelope ApproachFrame(string scenario, int playerX, int npcX, string change = "")
    {
        var frame = ContactFrame(scenario is "walk" or "offer_item" or "report" ? "walk" : "gift");
        var player = frame.State["player"].Deserialize<JsonObject>()!;
        player["tile_x"]!["value"] = playerX;
        var item = player["inventory"]!["value"]![0]!;
        var npcs = frame.State["npcs"].Deserialize<JsonObject>()!;
        var npc = npcs["social_interaction"]!["value"]![0]!;
        npc["tile_x"] = npcX;
        if (change == "unloaded") npc["current_instance_loaded"] = false;
        if (change == "ambiguous") npcs["social_interaction"]!["value"]!.AsArray().Add(npc.DeepClone());
        if (change == "denied") npc["can_socialize"] = false;
        if (change == "late")
        {
            var time = frame.State["time"].Deserialize<JsonObject>()!;
            time["time"]!["value"] = 2550;
            frame.State["time"] = JsonSerializer.SerializeToElement(time);
        }
        var farm = frame.State["farm"].Deserialize<JsonObject>()!;
        var bag = farm["material_inventory_graph"]!["value"]!["inventory_nodes"]![0]!;
        bag["owner_player_id"] = 1;
        var stock = bag["slots"]![0]!;
        // One unit belongs to the unfinished bundle, another to the explicit reservation.
        if (change is "spare" or "stack")
        {
            item["stack"] = 3;
            stock["stack"] = 3;
        }
        if (change is "quality" or "slot")
        {
            var key = change == "quality" ? "quality" : "slot_index";
            var value = change == "quality" ? 1 : 3;
            item[key] = value;
            stock[key] = value;
            npcs["gift_tastes"]!["value"]![0]![key] = value;
        }
        if (scenario == "bouquet")
        {
            player["engaged"] = new JsonObject { ["value"] = false, ["status"] = "available" };
            item["item_id"] = "458";
            item["qualified_item_id"] = "(O)458";
            stock["qualified_item_id"] = "(O)458";
            npc["is_datably_flagged"] = true;
            npc["is_married_or_engaged"] = false;
            var friendship = npcs["friendships"]!["value"]![0]!;
            friendship["points"] = 2000;
            friendship["status"] = "Friendly";
            friendship["is_dating"] = false;
        }
        if (scenario is "order" or "offer_item" or "report")
        {
            item["context_tags"] = new JsonArray("category_vegetable");
            var quests = frame.State["quests"].Deserialize<JsonObject>()!;
            foreach (var field in new[] { "active_quests", "completed_special_orders", "accepted_special_order_types" })
                quests[field] = new JsonObject { ["value"] = new JsonArray(), ["status"] = "available" };
            if (scenario == "order")
            {
                quests["special_orders"] = JsonSerializer.SerializeToNode(new { status = "available", value = new[] { new
                {
                    quest_key = "VegetableGifts", quest_name = "Gifts", quest_state = "InProgress",
                    objectives = new[] { new { description = "Give vegetables", runtime_type = "GiftObjective",
                        current_count = change == "progress" ? 1 : 0, max_count = 2, complete = false, fail_on_completion = false,
                        per_type_fields = new { available = true, acceptable_context_tag_sets = new[] { "category_vegetable" },
                            minimum_like_level = "Liked" } } }
                } } });
            }
            else
            {
                var greet = scenario == "report";
                quests["special_orders"] = new JsonObject { ["value"] = new JsonArray(), ["status"] = "available" };
                quests["active_quests"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
                {
                    id = greet ? "9" : "3", quest_type = greet ? 5 : 3, accepted = true, completed = false,
                    runtime_type = greet ? "SocializeQuest" : "ItemDeliveryQuest",
                    per_type_fields = greet ? (object)new { available = true, total_to_greet = 2, who_to_greet = new[] { "Abigail" } }
                        : new { available = true, target_npc = "Abigail", item_id = "24", target_count = 2, current_count = 0 }
                } });
            }
            frame.State["quests"] = JsonSerializer.SerializeToElement(quests);
        }
        frame.State["farm"] = JsonSerializer.SerializeToElement(farm);
        frame.State["player"] = JsonSerializer.SerializeToElement(player);
        frame.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("walk", "moved", 3)]
    [InlineData("gift", "moved", 3)]
    [InlineData("gift", "continuation", 3)]
    [InlineData("gift", "unchanged", 2)]
    [InlineData("gift", "reserved", 1)]
    [InlineData("gift", "reservedAndBundle", 1)]
    [InlineData("gift", "spare", 3)]
    [InlineData("gift", "quality", 1)]
    [InlineData("gift", "slot", 1)]
    [InlineData("gift", "late", 1)]
    [InlineData("gift", "denied", 1)]
    [InlineData("gift", "unloaded", 1)]
    [InlineData("gift", "ambiguous", 1)]
    [InlineData("gift", "again", 2)]
    [InlineData("gift", "changedDuringCorrection", 2)]
    [InlineData("order", "moved", 3)]
    [InlineData("order", "progress", 1)]
    [InlineData("order", "route", 3)]
    [InlineData("order", "wrongNpc", 1)]
    [InlineData("order", "wrongSlot", 1)]
    [InlineData("offer_item", "moved", 3)]
    [InlineData("offer_item", "unchanged", 2)]
    [InlineData("offer_item", "quality", 1)]
    [InlineData("report", "moved", 3)]
    [InlineData("bouquet", "moved", 3)]
    [InlineData("bouquet", "quality", 1)]
    [InlineData("bouquet", "unconfirmed", 1)]
    public Task MovedNpcApproachRefreshesTheLockedTerminal(string scenario, string change, int expectedRequests) =>
        CheckNpcApproach(scenario, change, expectedRequests, stationary: change == "unchanged");

    [Theory]
    [InlineData("gift", "quality")]
    [InlineData("gift", "reservedAndBundle")]
    [InlineData("gift", "denied")]
    [InlineData("order", "progress")]
    [InlineData("bouquet", "stack")]
    [InlineData("walk", "denied")]
    public Task StationaryNpcApproachRejectsStaleContact(string scenario, string change) =>
        CheckNpcApproach(scenario, change, 1, stationary: true);

    [Theory]
    [InlineData("walk")]
    [InlineData("order")]
    [InlineData("report")]
    [InlineData("bouquet")]
    public Task StationaryNpcApproachKeepsValidContact(string scenario) =>
        CheckNpcApproach(scenario, "unchanged", 2, stationary: true);

    private async Task CheckNpcApproach(string scenario, string change, int expectedRequests, bool stationary)
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStrategyCommitmentRepository>();
            services.AddSingleton<IStrategyCommitmentRepository>(new InMemoryStrategyCommitmentRepository());
        }));
        using var http = app.CreateClient();
        var before = ApproachFrame(scenario, 4, 12, change == "spare" ? "spare" : "");
        var after = ApproachFrame(scenario, 11, stationary ? 12 : 13, change);
        var corrected = ApproachFrame(scenario, 12, change == "again" ? 14 : 13,
            change == "changedDuringCorrection" ? "quality" : change);
        foreach (var frame in new[] { before, after, corrected })
            app.Services.GetRequiredService<StateStore>().Snapshots[frame.StateHash] = frame;
        var repo = app.Services.GetRequiredService<IStrategyCommitmentRepository>();
        var continuation = change == "continuation" ? SocialObjective(true) : null;
        JsonObject plan, queue, ranking;
        var quest = scenario is "order" or "offer_item" or "report";
        if (quest || scenario == "bouquet")
        {
            var ledger = repo.Get(before);
            var option = new OptionAvailabilityCandidate { OptionId = quest ? "quest.advance" : "social.advance_partnership",
                ExplicitConfirmationGranted = !quest };
            var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(before, [option], commitmentLedger: ledger);
            var ranked = new EventCandidateRanker().Rank(new(), candidates);
            Assert.NotEmpty(ranked);
            if (change is "route" or "wrongNpc" or "wrongSlot")
            {
                continuation = new JsonObject
                {
                    ["kind"] = "quest", ["option_id"] = "quest.advance",
                    ["quest_candidate_id"] = ranked[0].Parameters.Single(p => p.Name == "quest_candidate_id").Value,
                    ["npc_name"] = change == "wrongNpc" ? "Alex" : "Abigail", ["target_location"] = "Farm",
                    ["slot_index"] = change == "wrongSlot" ? "3" : "2", ["qualified_item_id"] = "(O)24"
                };
            }
            var model = new DailyPlanCompiler().Compile(ranked, before.StateHash);
            plan = JsonSerializer.SerializeToNode(model)!.AsObject();
            queue = JsonSerializer.SerializeToNode(new ActionQueueCompiler().Compile(model, before, ledger))!.AsObject();
            ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = ranked })!.AsObject();
        }
        else (_, plan, queue, ranking) = await ContactPlan(http, before, continuation);
        var items = queue["items"]!.AsArray().OfType<JsonObject>().ToArray();
        var terminal = quest ? "executor.quest_npc_interact" : "executor.social_interact";
        Assert.Equal(["executor.move_to_tile", terminal], items.Select(i => (string)i["option_id"]!));
        if (change is "reserved" or "reservedAndBundle" or "spare")
        {
            var ledger = repo.Get(after);
            Assert.True(repo.UpsertMaterial(after, new()
            {
                StateHash = after.StateHash, ExpectedLedgerRevision = ledger.Revision, ReservationId = "other",
                SourceDecisionId = "other", GoalId = "other", Purpose = "craft",
                NodeId = "player:" + ledger.PlayerId, SlotIndex = 2, QualifiedItemId = "(O)24",
                Quantity = change == "reserved" ? 2 : 1
            }).Accepted);
        }
        var selected = SelectedQueueDecisionLease.Create(queue, ranking).CandidateAt(0);
        foreach (var item in items) QueueReplanFilter.StampSelectedQueueIdentity(item, selected.CandidateId, 0);
        var initial = JsonSerializer.SerializeToNode(before)!.AsObject();
        Assert.False(QueueReplanFilter.NeedsMovedNpcApproachRebind(items[0], items[1], initial));
        var root = Directory.CreateTempSubdirectory("npc-approach-");
        var options = new LiveTrainingOptions
        {
            BackendUrl = "http://test", BridgeSnapshotUrl = "http://test/fixture/snapshot", ExecutorUrl = "http://test",
            RunId = "approach", SaveIsolationPath = "isolated", UseDailyPlan = true, MaxQueueItemAttempts = 4,
            ContinueGlobalDailyPlanAfterCropTeacherRun = true, UseJointDailyCalendar = true, SkipTraining = true,
            Goal = "grandpa_max_score_year3", UseProductExecutor = true, UseManagedCropTeacher = true,
            DailyPlanExplicitConfirmationGranted = scenario == "bouquet" && change != "unconfirmed",
            ManifestPath = Path.Combine(root.FullName, "manifest.json"),
            SnapshotArtifactMode = ContentAddressedJsonArtifactStore.PlainMode
        };
        try
        {
            Directory.CreateDirectory(options.SnapshotDir);
            string Write(string name, JsonObject value)
            {
                var path = Path.Combine(root.FullName, name + ".json");
                File.WriteAllText(path, value.ToJsonString());
                return path;
            }
            var beforePath = Write("before", initial);
            var queuePath = Write("queue", queue);
            using var transport = new ApproachTransport(app.Server.CreateHandler(), options, before, after, corrected);
            using var client = new HttpClient(transport);
            var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
                .GetMethod("ExecuteRuntimeTestHarnessAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var result = await (Task<JsonObject>)method.Invoke(null, new object?[] {
                client, client, options, 1, beforePath, initial, queue, before.StateHash, (string)queue["queue_id"]!,
                Write("plan", plan), Write("ranking", ranking), queuePath, beforePath, before.StateHash, "", -1,
                queuePath, continuation, new List<JsonObject>(), true, options.BridgeSnapshotUrl, null })!;
            Assert.Equal(expectedRequests, transport.Requests.Count);
            if (change == "reservedAndBundle")
                Assert.Contains("teacher_bundle_material_required", File.ReadAllText(
                    Assert.Single(new DirectoryInfo(options.SnapshotDir).GetFiles("continuation-refresh-evidence-*.json")).FullName));
            if (expectedRequests < 3 && change != "unchanged")
            {
                Assert.All(transport.Requests, request => Assert.Equal("executor.move_to_tile", request.OptionId));
                Assert.True((bool?)result["selected_queue_redecision_required"]);
                Assert.False((bool?)result["selected_queue_decision_complete"]);
                return;
            }
            var contact = transport.Requests.Last();
            Assert.All(transport.Requests.SkipLast(1), request => Assert.Equal("executor.move_to_tile", request.OptionId));
            Assert.Equal(terminal, contact.OptionId);
            Assert.Equal(change == "unchanged" ? after.StateHash : corrected.StateHash, contact.BeforeStateHash);
            Assert.Equal(change == "unchanged" ? 12 : 13, contact.SocialObservedNpcTileX);
            Assert.Equal("Abigail", contact.SocialNpcName);
            var kind = scenario switch { "walk" => "talk", "order" => "gift", _ => scenario };
            Assert.Equal(kind, contact.SocialActionKind);
            if (quest) Assert.Equal(kind, contact.QuestInteractionKind);
            if (scenario == "order") Assert.Equal("VegetableGifts", contact.QuestKey);
            if (kind is not ("talk" or "report"))
            {
                Assert.Equal(2, contact.SocialGiftSlotIndex);
                Assert.Equal(scenario == "bouquet" ? "(O)458" : "(O)24", contact.SocialGiftQualifiedItemId);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class ApproachTransport(HttpMessageHandler backend, LiveTrainingOptions options,
        SnapshotEnvelope before, SnapshotEnvelope after, SnapshotEnvelope corrected)
        : DelegatingHandler(backend)
    {
        public List<TrainingExecutionRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            // The reduced contact frames are already in the real planner's state store.
            if (path == "/api/v1/snapshots")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) };
            if (path == "/fixture/snapshot")
            {
                var frame = Requests.Count switch { 0 => before, 1 => after, _ => corrected };
                var snapshot = JsonSerializer.SerializeToNode(frame)!;
                snapshot["game_tick"] = 1 + Requests.Count;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(snapshot) };
            }
            if (path != options.ExecutorEndpointPath) return await base.SendAsync(request, token);
            var command = (await request.Content!.ReadFromJsonAsync<TrainingExecutionRequest>(token))!;
            Requests.Add(command);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TrainingExecutionResult
            {
                RunId = command.RunId, QueueId = command.QueueId, QueueItemId = command.QueueItemId,
                BeforeStateHash = command.BeforeStateHash, OptionId = command.OptionId,
                Status = "applied", PrimitiveVerificationStatus = "verified"
            }) };
        }
    }
}
