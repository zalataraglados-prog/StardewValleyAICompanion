using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class MachineDemandIdentityTests
{
    private static JsonElement Field(object value) => JsonSerializer.SerializeToElement(new { status = "available", value });

    private static SnapshotEnvelope Quest(string type, string item) => new()
    {
        State = new()
        {
            ["quests"] = JsonSerializer.SerializeToElement(new
            {
                active_quests = Field(new[] { new { id = "test", runtime_type = type, completed = false,
                    accepted = true, per_type_fields = new { item_id = item } } })
            })
        }
    };

    [Theory]
    [InlineData("ItemHarvestQuest", "(O)24", "24", false)]
    [InlineData("ItemDeliveryQuest", "(O)20", "20", false)]
    [InlineData("ItemDeliveryQuest", "(O)114", "114", false)]
    [InlineData("ItemDeliveryQuest", "20", "20", false)]
    [InlineData("Unknown", "24", "24", false)]
    [InlineData("CraftingQuest", "(O)24", "24", false)]
    [InlineData("CraftingQuest", "(BC)24", "24", true)]
    [InlineData("CraftingQuest", "24", "24", true)]
    public void MachineMaterialsRequireMachineIdentity(string type, string target, string machine, bool required)
    {
        var snapshot = Quest(type, target);
        var recipe = new
        {
            output_qualified_item_id = "(BC)" + machine, output_item_id = machine, times_crafted = 1,
            ingredient_rows = new[] { new { requirement_id_or_category = "388", required_count = 15 } }
        };
        snapshot.State["player"] = JsonSerializer.SerializeToElement(new { machine_crafting = Field(new { rows = new[] { recipe } }) });
        var needs = TeacherProductionDemand.Read(snapshot, new(), null).ToArray();
        if (required) Assert.Equal(15, Assert.Single(needs).Quantity);
        else Assert.Empty(needs);
    }

    [Theory]
    [InlineData("(O)20", true)]
    [InlineData("20", true)]
    [InlineData("(BC)20", false)]
    [InlineData("(F)20", false)]
    public void ExactOutputProbeDoesNotEraseTheTaskNamespace(string target, bool required)
    {
        var snapshot = Quest("ItemDeliveryQuest", target);
        var recipe = JsonSerializer.SerializeToElement(new
        {
            output_qualified_item_id = "(BC)99", output_item_id = "99",
            potential_loadable_inputs = new[] { new { qualified_item_id = "(O)1", item_id = "1",
                accepting_contexts = new[] { new { predicted_output = new
                {
                    status = "available", item = new { qualified_item_id = "(O)20", item_id = "20" },
                    effective_minutes_until_ready = 5, additional_consumed_item_count = 0,
                    training_eligibility_status = "exact_current_snapshot_probe_supported"
                } } } } }
        });
        Assert.Equal(required, MachineDemandProjectionEvaluator.Evaluate(snapshot, recipe).PriorityTaskRequired);
    }

    [Theory]
    [InlineData("24", "(BC)24", "24", false)]
    [InlineData("(BC)24", "(O)24", "24", false)]
    [InlineData("(O)24", "", "24", true)]
    [InlineData("24", "(O)24", "24", true)]
    [InlineData("(BC)24", "(BC)24", "24", true)]
    [InlineData("24", "", "(BC)24", false)]
    [InlineData("", "", "", false)]
    public void RuleInputMustMatchTheRegistryEvenWhenTheBareIdAgrees(string rule, string qualified, string raw, bool matches)
    {
        Assert.Equal(matches, MachineItemIdentity.Matches(rule, qualified, raw));
    }

    [Theory]
    [InlineData("(BC)24", false, false)]
    [InlineData("(O)24", false, true)]
    [InlineData("24", false, true)]
    [InlineData("(BC)24", true, false)]
    [InlineData("(O)24", true, true)]
    [InlineData("24", true, true)]
    public void LiveAndCommittedWaveRespectProbeAndTriggerIdentity(string source, bool useTrigger, bool accepted)
    {
        var snapshot = new SnapshotEnvelope
        {
            State = new()
            {
                ["time"] = JsonSerializer.SerializeToElement(new { total_days = Field(1) }),
                ["farm"] = JsonSerializer.SerializeToElement(new { crops = Field(new[] {
                    new { harvest_item_id = "24", harvest_item_qualified_id = "(O)24", days_until_next_harvest_if_watered = 2 }
                }) })
            }
        };
        var ledger = new StrategyCommitmentLedger { CropPlantingCommitments = [new()
        {
            HarvestItemId = "24", HarvestItemQualifiedId = "(O)24", FirstHarvestTotalDay = 3,
            LastInSeasonHarvestTotalDay = 10, MinimumUnitsPerWave = 2, CommitmentId = "wave"
        }] };
        var recipe = JsonSerializer.SerializeToElement(new
        {
            output_qualified_item_id = "(BC)99", output_item_id = "99",
            potential_loadable_inputs = new[] { new { item_id = "24", qualified_item_id = source,
                accepting_contexts = new[] { new { predicted_output = new { status = "available", required_count = 1,
                    effective_minutes_until_ready = 5, item = new { item_id = "123" } } } } } },
            output_machine_data = new { output_rules = new[] { new
            {
                output_item = new { item_id = "123" }, minutes_until_ready = 5,
                triggers = new[] { new { trigger = "ItemPlacedInMachine", required_item_id = source, required_count = 1 } }
            } } }
        });
        var rows = JsonSerializer.SerializeToNode(recipe)!.AsObject();
        rows.Remove(useTrigger ? "potential_loadable_inputs" : "output_machine_data");
        var result = MachineDemandProjectionEvaluator.Evaluate(snapshot, JsonSerializer.SerializeToElement(rows), ledger);
        Assert.Equal(accepted ? 3 : 0, result.NextArrivalUnits);
    }
}
