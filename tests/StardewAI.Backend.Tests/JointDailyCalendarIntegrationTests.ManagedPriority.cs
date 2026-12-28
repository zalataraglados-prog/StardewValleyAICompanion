using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    private static PolicyEventCandidatePrediction SharedExit(string id, int rank, string option)
    {
        var row = Work(id, rank, 210);
        row.Kind = "route_connector_tile";
        row.OptionId = option;
        row.TileX = 8;
        row.TileY = 7;
        row.Parameters = [
            new() { Name = "connector_kind", Value = "warp" },
            new() { Name = "route.connector_resolved", Value = "true" },
            new() { Name = "expected_target_location", Value = "Town" },
            new() { Name = "expected_arrival_tile_x", Value = "3" },
            new() { Name = "expected_arrival_tile_y", Value = "4" },
            new() { Name = "estimated_minutes", Value = "5" }
        ];
        return row;
    }

    private static LiveTrainingOptions ManagedPriorityOptions(bool global) => new()
    {
        Root = Path.GetTempPath(), RunId = "joint-client", BackendUrl = "http://planner.test",
        Goal = "grandpa.maximum_21", UseManagedCropTeacher = true, UseDailyPlan = true,
        UseJointDailyCalendar = true, ContinueGlobalDailyPlanAfterCropTeacherRun = global
    };

    private static async Task<(SmallModelPlanEnvelope Plan, JsonObject Rank)> ManagedPriorityPlan(
        PrimaryRuntimeHandler handler, bool global = true)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var options = ManagedPriorityOptions(global);
        DailyPlanCompileRequest Compose(DailyPlanCompileRequest input)
        {
            input.RequiredCandidateIds = ["owned"];
            input.RankedEventCandidates = [.. input.RankedEventCandidates, Work("owned", 10, 42)];
            input.CompileActionQueue = false;
            input.UseJointCalendar = true;
            return input;
        }
        var method = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromDailyPlanAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, plan, _, ranking) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)method.Invoke(null,
            [http, options, "source", Array.Empty<JsonObject>(), null, null, "", "", null, null, false, null,
                (Func<DailyPlanCompileRequest, DailyPlanCompileRequest>)Compose])!;
        Assert.False(handler.PreparePrerequisites);
        Assert.False(handler.CompileRequest!.CompileActionQueue);
        return (plan.Deserialize<SmallModelPlanEnvelope>(Json)!, ranking);
    }

    [Theory]
    [InlineData("economy.buy_supplies")]
    [InlineData("minigame.play_prairie_king")]
    [InlineData("quest.advance")]
    public async Task ManagedPriorityPreservesTheBoundObjectiveAtASharedExit(string competitor)
    {
        using var handler = new PrimaryRuntimeHandler
        {
            Pool = [SharedExit("other", 1, competitor), SharedExit("primary", 2, "social.talk_npc")]
        };
        var (plan, ranking) = await ManagedPriorityPlan(handler);
        Assert.Equal(["owned", "primary"], plan.CandidateAudit.Where(row => row.Decision == "accepted")
            .Select(row => row.CandidateId));
        Assert.Equal(["primary"], plan.PrimaryCandidateIds);
        if (competitor == "economy.buy_supplies")
            Assert.Equal("unbound_purchase_has_no_planned_use", (string?)ranking["teacher_trade_exclusions"]![0]!["reason"]);
        if (competitor == "quest.advance")
            Assert.Contains("shared_departure_recheck_after_arrival",
                plan.CandidateAudit.Single(row => row.CandidateId == "other").Reasons);
    }

    [Fact]
    public async Task ManagedPriorityDoesNotReplaceAnInfeasiblePrimaryWithAnUnboundDeparture()
    {
        var primary = Work("primary", 1, 42);
        primary.EnergyCost = 200;
        using var handler = new PrimaryRuntimeHandler
        {
            Pool = [primary, SharedExit("optional", 2, "quest.advance")]
        };
        var (plan, _) = await ManagedPriorityPlan(handler);
        Assert.Equal("owned", Assert.Single(plan.CandidateAudit, row => row.Decision == "accepted").CandidateId);
        Assert.Contains("primary_goal_work_not_scheduled", plan.CandidateAudit.Single(row => row.CandidateId == "optional").Reasons);
    }

    [Theory]
    [InlineData("economy.buy_supplies", "other", "original", true, false)]
    [InlineData("minigame.play_prairie_king", "other", "original", true, false)]
    [InlineData("economy.buy_supplies", "quote", "stale", true, false)]
    [InlineData("economy.buy_supplies", "quote", "original", true, true)]
    [InlineData("economy.buy_supplies", "other", "original", false, true)]
    public async Task ManagedPriorityRefreshUsesTheOriginalBindingNotTheNewQuote(
        string option, string bound, string origin, bool shared, bool allowed)
    {
        var exit = SharedExit("quote", 1, option);
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([exit], "original", 900, [],
            availableMinutes: 60, energyBudget: 100);
        var ranking = JsonSerializer.SerializeToNode(new
        {
            ranked_event_candidates = new[] { exit },
            goal_resolution = new { status = "resolved", source_state_hash = origin, bound_candidate_ids = new[] { bound } }
        }, Json)!.AsObject();
        var selected = SelectedQueueDecisionLease.CreateFromPlan(plan, ranking).CandidateAt(0);
        var current = new EventCandidate
        {
            CandidateId = exit.CandidateId, Available = true, Kind = exit.Kind, LocationId = exit.LocationId,
            TileX = exit.TileX, TileY = exit.TileY, EstimatedTicks = exit.EstimatedTicks, Parameters = exit.Parameters
        };
        using var handler = new PrimaryRuntimeHandler
        {
            Availability = new OptionAvailabilityEnvelope { StateHash = "fresh", Options = [
                new OptionAvailability { OptionId = option, ReadEligible = true, Available = true, EventCandidates = [current] }] }
        };
        using var http = new HttpClient(handler, disposeHandler: false);
        var options = ManagedPriorityOptions(global: true);
        var refresh = typeof(LiveTrainingOptions).Assembly.GetType("Program", true)!
            .GetMethod("BuildQueueFromSelectedCandidateAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var (_, _, _, evidence) = await (Task<(JsonObject, JsonObject, JsonObject, JsonObject)>)refresh.Invoke(null,
            [http, options, "fresh", plan.GoalId, selected, null, shared])!;
        Assert.Equal(1, (int?)evidence["materialized_candidate_count"]);
        Assert.Equal(allowed ? 1 : 0, handler.CompileRequest!.RankedEventCandidates.Length);
        Assert.Equal(allowed, evidence["excluded_reason"] is null);
    }

    [Fact]
    public async Task ManagedPriorityAllowsCompatibleFollowupsAndPurposeBoundSupplies()
    {
        using var handler = new PrimaryRuntimeHandler
        {
            Pool = [SharedExit("quote", 1, "economy.buy_supplies"), Work("primary", 2, 42),
                SharedExit("bait", 3, "fishing.collect_crab_pots")]
        };
        var (plan, _) = await ManagedPriorityPlan(handler);
        Assert.Equal(["owned", "primary", "bait"], plan.CandidateAudit
            .Where(row => row.Decision == "accepted").Select(row => row.CandidateId));

        using var purchase = new PrimaryRuntimeHandler { Pool = handler.Pool, BoundIds = ["quote"] };
        var bound = await ManagedPriorityPlan(purchase);
        Assert.Contains(bound.Plan.CandidateAudit, row => row.CandidateId == "quote" && row.Decision == "accepted");
        using var manual = new PrimaryRuntimeHandler { Pool = handler.Pool };
        var scoped = await ManagedPriorityPlan(manual, global: false);
        Assert.Null(scoped.Plan.PrimaryCandidateIds);
        Assert.Null(scoped.Rank["teacher_trade_exclusions"]);
        Assert.Contains(manual.CompileRequest!.RankedEventCandidates, row => row.CandidateId == "quote");
    }
}
