using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData("discard")]
    [InlineData("reopen")]
    [InlineData("later_route")]
    [InlineData("changed")]
    public async Task RouteReleaseSurvivesSelectionLossWithoutCompletingOrBanningTheObjective(string scenario)
    {
        var f = new NativeMailWorkFixture(); using var host = f.Runtime;
        await using var owner = await f.Files.Open();
        f.Compile(owner.CurrentSnapshotPath);
        var decision = await SaveDaily(owner, f.Selection);
        f.BindDecision(decision);
        var before = LifecycleRead<SnapshotEnvelope>(owner.CurrentSnapshotPath);
        var operation = await owner.AdmitNativeSharedSourceYieldAsync(f.Selection, f.ReceiptPath, f.AfterPath, f.RuntimePath);
        await InvokeLive<Task<JsonObject>>("ExecuteCropTeacherSharedOperationAsync", host.Client, host.LiveOptions,
            owner, operation, f.Selection.QueuePath, (Func<Task<JsonObject>>)(() => f.Emit(before)));

        var current = LifecycleRead<SnapshotEnvelope>(owner.CurrentSnapshotPath);
        var selection = (await RestoreSelectionForComposition(owner, current, null))!;
        var candidate = SelectionProperty<SelectedQueueDecisionLease>(selection, "Lease")!.CandidateAt(0);
        var options = host.LiveOptions;
        options.UseManagedCropTeacher = options.UseDailyPlan = options.UseJointDailyCalendar = true;
        options.ContinueGlobalDailyPlanAfterCropTeacherRun = true;
        options.Goal = "grandpa_max_score_year3";
        Assert.True(QueueReplanFilter.IsGlobalBaselineTeacher(options));
        using var http = new HttpClient(new BlockNextRoute(current.StateHash, candidate)) { BaseAddress = host.Client.BaseAddress };
        var refresh = InvokeLive<Task>("PrepareCropTeacherSelectedOtherGoalAsync", http, options, 8, current, selection, candidate, owner);
        await refresh;
        var result = refresh.GetType().GetProperty("Result")!.GetValue(refresh)!;
        Assert.Equal("crop_teacher_joint_daily_route_window_released", SelectionProperty<string>(result, "BlockReason"));
        Assert.True(SelectionProperty<bool>(result, "ReplanWithoutDispatch"));
        AssertReleased(SelectionProperty<object>(result, "Selection")!);
        if (scenario == "discard")
        {
            AssertReleased((await RestoreSelectionForComposition(owner, current, null))!);
            return;
        }
        if (scenario == "later_route")
        {
            var source = owner.CurrentSnapshotPath;
            var route = await f.Source.Prepare(owner, 9);
            await owner.ExecuteOriginalRouteAsync(route, host.Client, () => f.Source.EmitNative(9, source));
            await f.Source.Rebind(owner, route);
            current = LifecycleRead<SnapshotEnvelope>(owner.CurrentSnapshotPath);
            Assert.NotEqual(before.StateHash, current.StateHash);
            AssertReleased((await RestoreSelectionForComposition(owner, current, null))!);
        }

        await owner.DisposeAsync();
        await using var reopened = await f.Files.Open();
        await reopened.RestoreHeadAsync(host.Client, f.Files.Recovery, f.Files.Post);
        if (scenario == "changed")
        {
            File.AppendAllText(Path.Combine(options.SnapshotDir, "crop-joint-daily-0008-other-goal-queue.json"), " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => ReadDaily(reopened));
            return;
        }
        AssertReleased((await RestoreSelectionForComposition(reopened, current, null))!);
        Assert.Equal(scenario == "later_route" ? 2 : 1, host.Handler.Commits);
        Assert.Null(reopened.Pending);
        if (scenario == "later_route") return;
        f.Compile(reopened.CurrentSnapshotPath);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            reopened.AdmitNativeSharedSourceYieldAsync(f.Selection, f.ReceiptPath, f.AfterPath, f.RuntimePath));
        Assert.Contains("released", error.Message);
        Assert.Null(reopened.Pending);

        // A new decision on the current source can still select this objective.
        var next = f.Selection with
        {
            DecisionSnapshotPath = reopened.CurrentSnapshotPath, DecisionPlanPath = f.Selection.ModelPlanPath,
            DecisionRankingPath = f.Selection.ModelPlanPath.Replace("-plan.json", "-ranking.json", StringComparison.Ordinal)
        };
        var reference = await SaveDaily(reopened, next, 9);
        var fresh = (await RestoreSelectionForComposition(reopened, current, null))!;
        Assert.Equal(reference, SelectionProperty<CropTeacherDailyDecisionReference>(fresh, "DecisionReference"));
        Assert.Empty(SelectionProperty<IReadOnlySet<string>>(fresh, "ReleasedRouteCandidateIds")!);

        void AssertReleased(object restored)
        {
            Assert.Equal(decision, SelectionProperty<CropTeacherDailyDecisionReference>(restored, "DecisionReference"));
            Assert.Equal(candidate.CandidateId, Assert.Single(SelectionProperty<IReadOnlySet<string>>(restored, "ReleasedRouteCandidateIds")!));
            Assert.Empty(SelectionProperty<IReadOnlySet<string>>(restored, "CompletedForeignCandidateIds")!);
            Assert.Empty(SelectionProperty<IReadOnlyCollection<JsonObject>>(restored, "SuppressedForeignContinuations")!);
            Assert.True(SelectionProperty<IReadOnlyDictionary<string, JsonObject>>(restored, "ForeignObjectiveContinuations")!.ContainsKey(candidate.CandidateId));
        }
    }

    // Only the calendar response is controlled; the accepted cursor, refresh,
    // release, owner history and reopen all go through the normal paths.
    private sealed class BlockNextRoute(string state, SelectedQueueCandidateLock candidate,
        string reason = "aggregate_route_gate_window_missed") : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string id = "next-connector";
            var kind = "route_connector_tile";
            if (request.RequestUri!.AbsolutePath.EndsWith("/options/availability", StringComparison.Ordinal))
                return Reply(new { state_hash = state, options = new[] { new { option_id = candidate.OptionId, available = true,
                    event_candidates = new[] { new { candidate_id = id, kind, available = true,
                        parameters = candidate.RankedCandidate["parameters"] } } } } });
            Assert.EndsWith("/daily-plan/compile", request.RequestUri.AbsolutePath);
            var input = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Equal(id, (string?)Assert.Single(input["ranked_event_candidates"]!.AsArray())!["candidate_id"]);
            var audit = new[] { new { candidate_id = id, kind, decision = "skipped", reasons = new[] { reason } } };
            return Reply(new
            {
                plan = new { state_hash = state, goal_id = input["goal_id"], steps = Array.Empty<object>(), candidate_audit = audit },
                action_queue = new { state_hash = state, status = "blocked", items = Array.Empty<object>(),
                    compiler_diagnostics = new[] { "empty_action_list" }, candidate_audit = audit }
            });
        }

        private static HttpResponseMessage Reply(object body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json")
        };
    }
}
