using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Backend.Tests;

public sealed partial class JointDailyCalendarIntegrationTests
{
    [Theory]
    [InlineData("sap_only", false)]
    [InlineData("wood_only", false)]
    [InlineData("wood_one_short", false)]
    [InlineData("wrong_quality", false)]
    [InlineData("one_for_two", false)]
    [InlineData("one_with_pile", true)]
    [InlineData("two_empty", true)]
    [InlineData("exact_room", true)]
    [InlineData("split", true)]
    [InlineData("unknown", true)]
    [InlineData("explicit", true)]
    [InlineData("required", true)]
    [InlineData("primary", true)]
    [InlineData("tree_product", false)]
    [InlineData("paired", false)]
    [InlineData("near", true)]
    public void OptionalWorkReservesSpaceForTheMinimumYieldTogether(string scenario, bool accepted)
    {
        var source = Evening(1510);
        var player = source.State["player"].Deserialize<JsonObject>()!;
        var items = player["inventory"]!["value"]!.AsArray();
        void Add(string item, int room, int quality = 0) => items.Add(JsonSerializer.SerializeToNode(new
        {
            slot_index = items.Count, qualified_item_id = item, quality, stack = 999 - room, maximum_stack_size = 999
        }));
        if (scenario is not ("wood_only" or "one_for_two" or "two_empty")) Add("(O)92", 20);
        if (scenario is "exact_room" or "wood_only" or "wood_one_short" or "wrong_quality" or "paired" or "near")
            Add("(O)388", scenario == "wood_one_short" ? 9 : 10, scenario == "wrong_quality" ? 1 : 0);
        if (scenario == "split") { Add("(O)388", 4); Add("(O)388", 6); }
        var empty = scenario switch { "one_for_two" or "one_with_pile" => 1, "two_empty" => 2, _ => 0 };
        if (scenario != "unknown")
            player["inventory_capacity"] = JsonSerializer.SerializeToNode(new
            {
                status = "available", value = new { empty_slots = empty, has_empty_slot = empty > 0,
                    max_items = items.Count + empty, occupied_item_stacks = items.Count }
            });
        source.State["player"] = JsonSerializer.SerializeToElement(player);
        source.StateHash = SnapshotHash.ComputeStateHash(source.State);
        var job = LocalJob(scenario == "paired" ? 43 : 58, 1, scenario != "tree_product");
        if (scenario is not ("tree_product" or "paired"))
            job.Parameters.Single(p => p.Name == "tree_chop_guaranteed_minimum_outputs_json").Value =
                JsonSerializer.Serialize(new[] {
                    new { qualifiedItemId = "(O)388", quantityMin = 10, quality = 0 },
                    new { qualifiedItemId = "(O)92", quantityMin = 6, quality = 0 }
                });
        var plan = new DailyPlanCompiler().CompileJointRequest(new()
        {
            StateHash = source.StateHash, UseJointCalendar = true, PlanDayClose = true,
            GoalId = "grandpa.maximum_21", CompareOptionalLocalWork = scenario != "explicit",
            PrimaryCandidateIds = scenario == "primary" ? [job.CandidateId] : null,
            RequiredCandidateIds = scenario == "required" ? [job.CandidateId] : [],
            RankedEventCandidates = scenario switch
            {
                "paired" => [job, LocalJob(45, 2, true)],
                "near" => [job, LocalJob(57, 2, true)],
                _ => [job]
            }
        }, source, 1510, 450, 80);
        Assert.Equal(accepted, plan.Steps.Length > 0);
        // The distant jobs only paid for the trip as a pair. A nearby tree
        // still pays on its own. The same ten stack spaces cannot serve both.
        if (scenario == "paired")
            Assert.All(plan.CandidateAudit, row => Assert.Contains("optional_local_detour_deferred", row.Reasons));
        else if (!accepted)
            Assert.Contains("optional_local_yield_no_space", Assert.Single(plan.CandidateAudit).Reasons);
        if (scenario is "paired" or "near")
            Assert.DoesNotContain(plan.CandidateAudit, row => row.Reasons.Contains("optional_local_pair_replan_after_first"));
    }
}
