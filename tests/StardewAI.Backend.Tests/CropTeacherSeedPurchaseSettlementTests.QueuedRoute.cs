using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData("release")]
    [InlineData("quest")]
    [InlineData("changed")]
    [InlineData("unadvanced")]
    [InlineData("wrong_person")]
    [InlineData("no_owner")]
    [InlineData("unrelated_block")]
    [InlineData("scoped")]
    public async Task QueuedRouteCanExpireAfterAnotherAcceptedActionWithoutTakingItsCredit(string scenario)
    {
        var f = new SharedYieldFixture();
        var files = f.Native.Files.F.Files;
        using var host = f.Native.Files.F.Runtime;
        await using var owner = await files.Open();
        // Add a typed trip to the daily decision, not to the first work item's native queue.
        var ranking = LifecycleRead<JsonObject>(f.Selection.DecisionRankingPath);
        var first = Assert.Single(ranking["ranked_event_candidates"]!.Deserialize<PolicyEventCandidatePrediction[]>(JsonOptions)!);
        var option = scenario == "quest" ? "quest.advance" : "social.talk_npc";
        var route = new PolicyEventCandidatePrediction
        {
            CandidateId = "second-trip", OptionId = option, Kind = "route_connector_tile",
            Rank = 2, Available = true, LocationId = "Farm", TileX = 4, TileY = 2, EstimatedTicks = 120,
            Parameters = [
                new() { Name = "execution_option_id", Value = "executor.traverse_connector" },
                new() { Name = "connector_kind", Value = "warp" },
                new() { Name = "continuation.option_id", Value = option },
                new() { Name = "continuation.npc_name", Value = "Abigail" },
                new() { Name = "continuation.target_location", Value = "Town" },
                new() { Name = "expected_target_location", Value = "BusStop" }
            ]
        };
        if (scenario == "quest")
            route.Parameters = [.. route.Parameters,
                new() { Name = "quest_runtime_type", Value = "SocializeQuest" },
                new() { Name = "quest_candidate_id", Value = "quest:9:SocializeQuest" },
                new() { Name = "continuation.quest_candidate_id", Value = "quest:9:SocializeQuest" }];
        var rows = new[] { first, route };
        var plan = new DailyPlanCompiler().Compile(rows, f.Native.Files.F.Source.Before.StateHash,
            maxCandidates: 2, availableMinutes: 600, energyBudget: 270);
        ranking["ranked_event_candidates"] = JsonSerializer.SerializeToNode(rows, JsonOptions);
        Fixture.Save(f.Selection.DecisionPlanPath, plan);
        Fixture.Save(f.Selection.DecisionRankingPath, ranking);
        var reference = await SaveDaily(owner, f.Selection);
        f.Selection = f.Selection with { DecisionReference = reference };
        if (scenario != "unadvanced")
        {
            var operation = await f.Admit(owner);
            await owner.ClaimSharedSourceExecutionAsync(operation, host.Client);
            await f.Native.Build();
            host.Store.Snapshots[f.Native.After.StateHash] = f.Native.After;
            await owner.VerifySharedSourceExecutionAsync(operation);
            await RunObservedSharedReturn(f.Native, owner, operation);
        }

        var current = LifecycleRead<SnapshotEnvelope>(owner.CurrentSnapshotPath);
        var selection = (await RestoreSelectionForComposition(owner, current, null))!;
        var candidate = SelectionProperty<SelectedQueueDecisionLease>(selection, "Lease")!.CandidateAt(1);
        Assert.Equal(route.CandidateId, candidate.CandidateId);
        Assert.Equal("Abigail", (string?)candidate.ObjectiveContinuation!["npc_name"]);
        Assert.Empty(SelectionProperty<IReadOnlyDictionary<string, JsonObject>>(selection, "ForeignObjectiveContinuations")!);
        var options = host.LiveOptions;
        options.UseManagedCropTeacher = options.UseDailyPlan = options.UseJointDailyCalendar = true;
        options.ContinueGlobalDailyPlanAfterCropTeacherRun = scenario != "scoped";
        options.Goal = "grandpa_max_score_year3";
        if (scenario == "wrong_person")
        {
            candidate = candidate with { RankedCandidate = candidate.RankedCandidate.DeepClone().AsObject(),
                ObjectiveContinuation = candidate.ObjectiveContinuation.DeepClone().AsObject() };
            candidate.ObjectiveContinuation["npc_name"] = "Penny";
            candidate.RankedCandidate["parameters"]!.AsArray().Single(p => (string?)p!["name"] == "continuation.npc_name")!["value"] = "Penny";
        }
        var reason = scenario == "unrelated_block" ? "route_origin_recheck_required" : "projected_social_schedule_conflict";
        using var http = new HttpClient(new BlockNextRoute(current.StateHash, candidate, reason)) { BaseAddress = host.Client.BaseAddress };
        var refresh = InvokeLive<Task>("PrepareCropTeacherSelectedOtherGoalAsync", http, options, 8, current,
            selection, candidate, scenario == "no_owner" ? null! : owner);
        await refresh;
        var result = refresh.GetType().GetProperty("Result")!.GetValue(refresh)!;
        Assert.Null(owner.Pending);
        if (scenario is "scoped" or "unadvanced" or "wrong_person" or "no_owner" or "unrelated_block")
        {
            Assert.False(SelectionProperty<bool>(result, "ReplanWithoutDispatch"));
            Assert.Empty(SelectionProperty<IReadOnlySet<string>>((await ReadDaily(owner))!, "ReleasedRouteCandidateIds")!);
            return;
        }
        Assert.Equal("crop_teacher_joint_daily_route_window_released", SelectionProperty<string>(result, "BlockReason"));
        Assert.True(SelectionProperty<bool>(result, "ReplanWithoutDispatch"));
        Assert.Null(SelectionProperty<object>(result, "OtherGoalPreparation"));
        await owner.DisposeAsync();
        await using var reopened = await files.Open();
        await reopened.RestoreHeadAsync(host.Client, files.Recovery, files.Post);
        if (scenario == "changed")
        {
            File.AppendAllText(Path.Combine(options.SnapshotDir, "crop-joint-daily-0008-other-goal-evidence.json"), " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => ReadDaily(reopened));
            return;
        }
        var restored = (await RestoreSelectionForComposition(reopened, current, null))!;
        Assert.Equal(reference, SelectionProperty<CropTeacherDailyDecisionReference>(restored, "DecisionReference"));
        Assert.Equal(first.CandidateId, Assert.Single(SelectionProperty<IReadOnlySet<string>>(restored, "CompletedForeignCandidateIds")!));
        Assert.Equal(route.CandidateId, Assert.Single(SelectionProperty<IReadOnlySet<string>>(restored, "ReleasedRouteCandidateIds")!));
        Assert.Empty(SelectionProperty<IReadOnlyCollection<JsonObject>>(restored, "SuppressedForeignContinuations")!);
        Assert.Empty(SelectionProperty<IReadOnlyDictionary<string, JsonObject>>(restored, "ForeignObjectiveContinuations")!);
        Assert.Equal(1, host.Handler.Commits);
    }
}
