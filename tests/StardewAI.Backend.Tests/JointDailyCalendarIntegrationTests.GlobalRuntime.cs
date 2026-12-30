using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncomeReviewSurvivesAnotherFailedDirectionOnlyIfSaleWasSuppressed(bool sold)
    {
        var secondary = Work("optional", 1, 42);
        secondary.EnergyCost = 200;
        var sale = Work("primary", 2, 420);
        JsonObject[] history = [];
        if (sold)
        {
            sale.OptionId = "economy.ship_items";
            sale.Kind = "ship_inventory_item_to_bin";
            var record = new JsonObject
            {
                ["kind"] = "economy_shipping", ["option_id"] = sale.OptionId,
                ["target_location"] = "Farm", ["qualified_item_id"] = "(O)190", ["slot_index"] = "10",
                ["quantity"] = "1", ["expected_unit_price"] = "175", ["bin_location"] = "Farm",
                ["bin_tile_x"] = "71", ["bin_tile_y"] = "14"
            };
            sale.Parameters = record.Where(p => p.Key is not ("kind" or "option_id"))
                .Select(p => new SmallModelActionParameter { Name = p.Key, Value = p.Value!.ToString() }).ToArray();
            history = [record];
        }
        else sale.EnergyCost = 200;

        using var handler = new PrimaryRuntimeHandler { Reselect = true, Pool = [secondary, sale], ExhaustSecond = true };
        var result = await BuildPrimaryRuntime(handler, true, true, false, suppressed: history);
        Assert.Equal(2, result.Ranking["direction_reselection_audit"]!.AsArray().Count);
        Assert.Equal(new[] { false, sold, sold }, handler.IncomeReviewRequests);
    }

    [Theory]
    [InlineData("time")]
    [InlineData("energy")]
    [InlineData("gate")]
    public async Task GlobalRuntimeReselectsBeforeSavingWhenAnotherDirectionFits(string failure)
    {
        using var handler = new PrimaryRuntimeHandler { PrimaryFailure = failure, Reselect = true };
        var result = await BuildPrimaryRuntime(handler, true, true, false, requireNativeSave: true);
        Assert.False(handler.RecoveryRequested);
        Assert.Equal(4, handler.Paths.Count);
        Assert.Equal("optional", Assert.Single(handler.CompileRequest!.PrimaryCandidateIds!));
        Assert.False(handler.CompileRequest.CompareLocalWorkBeforeShipping);
        Assert.Equal("optional", result.Plan["candidate_audit"]![0]!["candidate_id"]!.GetValue<string>());
        Assert.Single(result.Ranking["direction_reselection_audit"]!.AsArray());
        Assert.Equal("earn_money", result.Ranking["direction_reselection_audit"]![0]!["excluded_direction_id"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(true, true, false, 2, true)]
    [InlineData(false, true, false, 1, false)]
    [InlineData(true, false, false, 1, false)]
    [InlineData(true, true, true, 2, false)]
    public async Task OriginalRuntimeKeepsTheFullPoolOnlyForTheExplicitGlobalJointMode(
        bool global, bool joint, bool owned, int pool, bool primary)
    {
        using var handler = new PrimaryRuntimeHandler { Reselect = true };
        var result = await BuildPrimaryRuntime(handler, global, joint, owned);
        Assert.Equal(global && joint && !owned, handler.PreparePrerequisites);
        Assert.Equal(global && joint && !owned, handler.CompileRequest!.PlanDayClose);
        Assert.Equal(primary, handler.CompileRequest!.CompareLocalWorkBeforeShipping);
        Assert.Equal(pool, handler.CompileRequest!.RankedEventCandidates.Length);
        Assert.Equal(primary, handler.CompileRequest.PrimaryCandidateIds is not null);
        Assert.Equal(primary, result.Plan["primary_candidate_ids"] is JsonArray);
        Assert.Equal(["/api/v1/planner/baseline/rank-options", "/api/v1/planner/daily-plan/compile"], handler.Paths);
        if (primary) Assert.Equal("primary", result.Plan["candidate_audit"]![0]!["candidate_id"]!.GetValue<string>());
        if (owned) Assert.Equal(["primary"], handler.CompileRequest.RequiredCandidateIds);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("wrong")]
    [InlineData("duplicate")]
    public async Task OriginalRuntimeRejectsACompilerThatDidNotApplyThePrimaryConstraint(string reply)
    {
        using var handler = new PrimaryRuntimeHandler { Reply = reply };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => BuildPrimaryRuntime(handler, true, true, false));
        Assert.Contains("daily_plan_primary_goal_constraint_not_applied", error.Message);
        Assert.Equal(2, handler.Paths.Count);
        Assert.DoesNotContain(handler.Paths, path => path.Contains("execute", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("planning_handoff_required", false)]
    [InlineData("resolved", true)]
    public async Task HandoffAndMissingPrimaryBindingsDoNotTurnIntoUnrelatedOptionalActions(string status, bool empty)
    {
        using var handler = new PrimaryRuntimeHandler { ResolutionStatus = status, EmptyBinding = empty };
        var result = await BuildPrimaryRuntime(handler, true, true, false);
        Assert.Empty(result.Plan["steps"]!.AsArray());
        if (empty) Assert.Empty(handler.CompileRequest!.PrimaryCandidateIds!);
        else Assert.Null(handler.CompileRequest!.PrimaryCandidateIds);
    }

    [Theory]
    [InlineData("time", true)]
    [InlineData("energy", false)]
    [InlineData("wrong_state", false)]
    [InlineData("absent", false)]
    public async Task OnlyPinnedPrimaryTimeExhaustionInvokesOriginalNativeSaveRoute(string fault, bool expected)
    {
        using var handler = new PrimaryRuntimeHandler { PrimaryFailure = fault };
        var result = await BuildPrimaryRuntime(handler, true, true, false, requireNativeSave: true);
        Assert.Equal(expected, handler.RecoveryRequested);
        Assert.Equal(expected ? 4 : 2, handler.Paths.Count);
        if (!expected)
        {
            Assert.Empty(result.Plan["steps"]!.AsArray());
            Assert.Null(result.Ranking["global_primary_budget_recovery"]);
            return;
        }
        Assert.Equal("pending", result.Queue["status"]!.GetValue<string>());
        Assert.Null(handler.CompileRequest!.PrimaryCandidateIds);
        Assert.Equal("native-recovery", Assert.Single(handler.CompileRequest.RankedEventCandidates).CandidateId);
        Assert.NotNull(result.Ranking["global_primary_budget_recovery"]?["blocked_compile_response"]);
        Assert.Contains("sleep", result.Plan["steps"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("partial", false)]
    [InlineData("absent_binding", false)]
    [InlineData("empty_binding", false)]
    [InlineData("stale_resolution", false)]
    [InlineData("stale_queue", false)]
    [InlineData("no_save_owner", false)]
    public async Task OnlyProvenSameDayPrimarySuppressionInvokesOriginalNativeSaveRoute(string fault, bool expected)
    {
        using var handler = new PrimaryRuntimeHandler
        {
            PrimaryNpc = "Marnie",
            BoundIds = fault switch
            {
                "partial" => ["primary", "optional"],
                "absent_binding" => ["primary", "not-ranked"],
                "empty_binding" => [],
                _ => ["primary"]
            },
            ResolutionState = fault == "stale_resolution" ? "different" : "source",
            PrimaryFailure = fault == "stale_queue" ? "wrong_state" : ""
        };
        var suppression = new JsonObject { ["kind"] = "social", ["option_id"] = "social.talk_npc", ["npc_name"] = "Marnie" };
        var result = await BuildPrimaryRuntime(handler, true, true, false,
            requireNativeSave: fault != "no_save_owner", suppressed: [suppression]);
        Assert.Equal(expected, handler.RecoveryRequested);
        Assert.Equal(expected ? 4 : 2, handler.Paths.Count);
        if (!expected)
        {
            Assert.Null(result.Ranking["global_primary_budget_recovery"]);
            return;
        }
        Assert.Equal("all_bound_primary_work_suppressed_until_game_day_changes",
            result.Ranking["global_primary_budget_recovery"]!["reason"]!.GetValue<string>());
        Assert.Equal("native-recovery", Assert.Single(handler.CompileRequest!.RankedEventCandidates).CandidateId);
        Assert.Contains("sleep", result.Plan["steps"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void GlobalRuntimeKeepsAcceptedReturnHomeSelectionUntilTheDayChanges()
    {
        var main = RuntimeHarnessSources.RepositoryFile("tools", "StardewAI.LiveTrainingLoop", "Program.cs");
        Assert.Contains("currentDayKey != globalNativeSaveRecoveryDayKey", main, StringComparison.Ordinal);
        Assert.Contains("ReadString(dailyPlan.Queue, \"status\") == \"pending\" && !string.IsNullOrWhiteSpace(currentDayKey)", main, StringComparison.Ordinal);
        Assert.Contains("globalNativeSaveRecoveryDayKey = currentDayKey;", main, StringComparison.Ordinal);
        Assert.Contains("var hasDecisionLease = !continuingGlobalNativeSaveRecovery &&", main, StringComparison.Ordinal);
        var branch = main[main.IndexOf("else if (closingNativeSaveBoundary || continuingGlobalNativeSaveRecovery)", StringComparison.Ordinal)..];
        branch = branch[..branch.IndexOf("var mandatoryMenuRecovery", StringComparison.Ordinal)];
        Assert.Contains("BuildNativeSaveBoundaryQueueAsync", branch, StringComparison.Ordinal);
        Assert.DoesNotContain("BuildQueueFromDailyPlanAsync", branch, StringComparison.Ordinal);
    }

    [Fact]
    public void NonGlobalRequestsKeepTheirOriginalBytes()
    {
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("WithGlobalDailyPrimaryCandidates", BindingFlags.NonPublic | BindingFlags.Static)!;
        const string request = "{\"state_hash\":\"source\",\"future_field\":123}";
        Assert.Equal(request, method.Invoke(null, [request, null, false]));
        var enabled = JsonNode.Parse((string)method.Invoke(null, [request, new[] { "primary" }, false])!)!;
        Assert.Null(enabled["compare_local_work_before_shipping"]);
        var soft = JsonNode.Parse((string)method.Invoke(null, [request, new[] { "primary" }, true])!)!;
        Assert.True(soft["compare_local_work_before_shipping"]!.GetValue<bool>());
        Assert.Equal(123, enabled["future_field"]!.GetValue<int>());
        Assert.True(enabled["use_joint_calendar"]!.GetValue<bool>());
        Assert.Equal("primary", enabled["primary_candidate_ids"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("economy_shipping", true, true)]
    [InlineData("economy_sale", true, true)]
    [InlineData("economy_purchase", true, false)]
    [InlineData("economy_shipping", false, false)]
    public async Task OnlyAutonomousTradeContinuationsRequestFreshStockChecks(string kind, bool global, bool prepare)
    {
        using var handler = new PrimaryRuntimeHandler();
        await BuildPrimaryRuntime(handler, global, true, false, continuation: new JsonObject { ["kind"] = kind });
        Assert.Equal(prepare, handler.PreparePrerequisites);
        Assert.Null(handler.CompileRequest!.PrimaryCandidateIds);
    }

    private static async Task<(JsonObject Response, JsonObject Plan, JsonObject Queue, JsonObject Ranking)> BuildPrimaryRuntime(
        PrimaryRuntimeHandler handler, bool global, bool joint, bool owned, bool requireNativeSave = false,
        JsonObject[]? suppressed = null, JsonObject? continuation = null)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var options = new LiveTrainingOptions
        {
            Root = Path.Combine(Path.GetTempPath(), "global-primary-client"), RunId = "client",
            Goal = "grandpa.maximum_21", BackendUrl = "http://planner.test", UseDailyPlan = true,
            ContinueGlobalDailyPlanAfterCropTeacherRun = global, UseJointDailyCalendar = joint,
            RequireNativeSaveBoundary = requireNativeSave
        };
        Func<DailyPlanCompileRequest, DailyPlanCompileRequest>? hook = owned ? request =>
        {
            request.RequiredCandidateIds = ["primary"];
            return request;
        } : null;
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(13, method.GetParameters().Length);
        return await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)method.Invoke(null,
            [http, options, "source", suppressed ?? Array.Empty<JsonObject>(), null, null, null, null, null, null, false, continuation, hook])!;
    }

    private sealed class PrimaryRuntimeHandler : HttpMessageHandler
    {
        internal string Reply { get; init; } = "current";
        internal bool ArcadeOnly { get; init; }
        internal PolicyEventCandidatePrediction[]? Pool { get; init; }
        internal OptionAvailabilityEnvelope? Availability { get; init; }
        internal string ResolutionStatus { get; init; } = "resolved";
        internal bool EmptyBinding { get; init; }
        internal string PrimaryFailure { get; init; } = "";
        internal string PrimaryNpc { get; init; } = "";
        internal string[]? BoundIds { get; init; }
        internal string ResolutionState { get; init; } = "source";
        internal bool Reselect { get; init; }
        internal bool ExhaustSecond { get; init; }
        internal List<bool> IncomeReviewRequests { get; } = [];
        internal bool RecoveryRequested { get; private set; }
        internal bool PreparePrerequisites { get; private set; }
        internal List<string> Paths { get; } = [];
        internal DailyPlanCompileRequest? CompileRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            object body;
            if (path == "/api/v1/planner/options/availability" && Availability is not null)
                body = Availability;
            else if (path == "/api/v1/planner/baseline/rank-options")
            {
                var rankRequest = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                PreparePrerequisites = rankRequest["prepare_grandpa_prerequisites"]?.GetValue<bool>() == true;
                var excluded = rankRequest["excluded_direction_ids"] as JsonArray;
                IncomeReviewRequests.Add(rankRequest["review_suppressed_income"]?.GetValue<bool>() == true);
                var reselected = excluded is { Count: > 0 };
                var exhausted = ExhaustSecond && excluded is { Count: 2 };
                if (reselected)
                {
                    Assert.True(Reselect);
                    Assert.Equal("source", rankRequest["state_hash"]!.GetValue<string>());
                    if (exhausted)
                        Assert.Equal(new[] { "earn_money", "raise_skill_levels" }, excluded!.Select(id => id!.ToString()));
                    else Assert.Equal("earn_money", Assert.Single(excluded!)!.GetValue<string>());
                }
                var candidates = rankRequest["candidates"] as JsonArray;
                RecoveryRequested = candidates is { Count: > 0 } &&
                    candidates[0]?["option_id"]?.GetValue<string>() == "recovery.stabilize_day";
                if (RecoveryRequested)
                {
                    Assert.Contains(candidates![0]!["parameters"]!.AsArray(), parameter =>
                        parameter?["name"]?.GetValue<string>() == "control_plane.native_save_boundary" &&
                        parameter?["value"]?.GetValue<string>() == "true");
                }
                var optional = Work("optional", 1, 42);
                var primary = Work("primary", 2, PrimaryFailure is "time" or "wrong_state" or "absent" ? 4800 : 420);
                if (ArcadeOnly)
                {
                    optional.OptionId = primary.OptionId = "minigame.play_prairie_king";
                    optional.Kind = primary.Kind = "route_connector_tile";
                }
                if (PrimaryNpc.Length > 0)
                {
                    primary.OptionId = "social.talk_npc";
                    primary.Parameters = [new SmallModelActionParameter { Name = "npc_name", Value = PrimaryNpc }];
                }
                if (PrimaryFailure == "energy") primary.EnergyCost = 200;
                if (PrimaryFailure == "gate")
                {
                    primary.Kind = "route_connector_tile";
                    primary.OptionId = "social.talk_npc";
                    primary.Parameters = [
                        new() { Name = "connector_kind", Value = "warp" },
                        new() { Name = "expected_target_location", Value = "Town" },
                        new() { Name = "estimated_minutes", Value = "10" },
                        new() { Name = "route.latest_first_finish_minute", Value = "549" }];
                }
                var recovery = Work("native-recovery", 1, 60);
                recovery.OptionId = "recovery.stabilize_day";
                recovery.Kind = "recovery_sleep_immediately";
                recovery.LocationId = "FarmHouse";
                recovery.Parameters = [new SmallModelActionParameter { Name = "execution_option_id", Value = "executor.sleep" }];
                body = new
                {
                    ranked_event_candidates = RecoveryRequested ? new[] { recovery } : Pool ?? new[] { optional, primary },
                    goal_resolution = new
                    {
                        status = exhausted ? "no_actionable_direction" : ResolutionStatus, source_state_hash = ResolutionState, requested_goal_id = "grandpa.maximum_21",
                        direction_id = exhausted ? "" : Reselect ? reselected ? "raise_skill_levels" : "earn_money" : "",
                        effective_goal_id = reselected ? "goal.skills.raise_skill_levels" : "earn_money",
                        bound_candidate_ids = exhausted ? Array.Empty<string>() : reselected ? new[] { "optional" } : BoundIds ?? (EmptyBinding ? Array.Empty<string>() : new[] { "primary" })
                    }
                };
            }
            else if (path == "/api/v1/planner/daily-plan/compile")
            {
                CompileRequest = JsonSerializer.Deserialize<DailyPlanCompileRequest>(await request.Content!.ReadAsStringAsync(cancellationToken), Json)!;
                var compiler = new DailyPlanCompiler();
                var plan = CompileRequest.PrimaryCandidateIds is not null && Reply != "legacy"
                    ? compiler.CompileWithPrimaryGoal(CompileRequest.RankedEventCandidates, "source", 900,
                        CompileRequest.RequiredCandidateIds ?? [], CompileRequest.PrimaryCandidateIds, availableMinutes: 60, energyBudget: 100)
                    : CompileRequest.UseJointCalendar
                        ? compiler.CompileWithJointCalendar(CompileRequest.RankedEventCandidates, "source", 900,
                            CompileRequest.RequiredCandidateIds ?? [], availableMinutes: 60, energyBudget: 100)
                        : compiler.Compile(CompileRequest.RankedEventCandidates, "source", availableMinutes: 60, energyBudget: 100);
                if (Reply == "wrong") plan.PrimaryCandidateIds = ["other"];
                if (Reply == "duplicate") plan.PrimaryCandidateIds = ["primary", "primary"];
                body = new
                {
                    plan,
                    action_queue = new
                    {
                        state_hash = PrimaryFailure == "wrong_state" ? "different" : "source",
                        status = plan.Steps.Length == 0 ? "blocked" : "pending",
                        compiler_diagnostics = plan.Steps.Length == 0 && PrimaryFailure != "absent"
                            ? new[] { "empty_action_list" } : Array.Empty<string>(),
                        items = Array.Empty<object>()
                    }
                };
            }
            else throw new InvalidOperationException("Unexpected native/runtime request: " + path);
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json") };
        }
    }
}
