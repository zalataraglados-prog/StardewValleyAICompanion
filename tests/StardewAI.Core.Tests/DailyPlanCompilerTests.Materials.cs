using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanCompilerTests
{
    [Fact]
    public void MaterialBudgetAndMachineActionUseTheSameQuantity()
    {
        var typed = BatchInput("typed", 64, 5, 5);
        typed.ExpectedEffect = typed.ExpectedEffect.Replace(";machine_input_required_count=5", "");
        var plan = new DailyPlanCompiler().Compile([typed], "state");
        var load = Assert.Single(plan.Steps.Where(step => step.Kind == "load_machine_input"));
        Assert.Equal("5", Assert.Single(load.Parameters.Where(p => p.Name == "machine_input_required_count")).Value);

        typed.ExpectedEffect += ";machine_input_required_count=1";
        plan = new DailyPlanCompiler().Compile([typed], "state");
        Assert.Empty(plan.Steps);
        Assert.Contains("daily_plan_material_consumption_invalid", Assert.Single(plan.CandidateAudit).Reasons);
    }

    [Theory]
    [InlineData(1, 5, 1)]
    [InlineData(2, 5, 2)]
    [InlineData(2, 4, 1)]
    public void MaterialBudgetChecksBothFertilizerStackAndTile(int stack, int secondTile, int expected)
    {
        PolicyEventCandidatePrediction Fertilize(string id, int x) => new()
        {
            CandidateId = id, Kind = "apply_fertilizer_tile", OptionId = "farm.maintain_crops",
            LocationId = "Farm", TimelineStatus = "ready_now", Available = true, TileX = x, TileY = 7,
            ItemId = "368", QualifiedItemId = "(O)368", Quantity = 1, SlotIndex = 2, EstimatedTicks = 60,
            Parameters = [new() { Name = "fertilizer_stack_available", Value = stack.ToString() }]
        };
        var plan = new DailyPlanCompiler().CompileWithJointCalendar(
            [Fertilize("one", 4), Fertilize("two", secondTile)], "state", 930);
        Assert.Equal(expected, plan.Steps.Length);
    }

    [Theory]
    [InlineData(4, 5, 5, 0)]
    [InlineData(5, 5, 5, 1)]
    [InlineData(9, 5, 5, 1)]
    [InlineData(10, 5, 5, 2)]
    [InlineData(6, 5, 1, 2)]
    [InlineData(6, 1, 6, 1)]
    public void MaterialBudgetUsesActualInputCountPerMachine(int stack, int first, int second, int accepted)
    {
        var a = BatchInput("load-a", 64, stack, first);
        var b = BatchInput("load-b", 65, stack, second);
        b.Parameters = []; // Older rankings only carried the effect.
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([a, b], "state", 930);
        Assert.Equal(accepted, plan.CandidateAudit.Count(row => row.Decision == "accepted"));
        Assert.Equal(accepted, plan.Steps.Count(row => row.Kind == "load_machine_input"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaterialBudgetRejectsShippingTheSameMachineStackInEitherOrder(bool shipFirst)
    {
        var machine = BatchInput("load", 64, 5, 5);
        var ship = MaterialShipment(0, "(O)378", 5);
        var other = MaterialShipment(1, "(O)378", 5);
        var first = shipFirst ? ship : machine;
        var second = shipFirst ? machine : ship;
        first.Rank = 1;
        second.Rank = 2;
        other.Rank = 3;
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([first, second, other], "state", 930);
        Assert.Equal([first.CandidateId, other.CandidateId],
            plan.CandidateAudit.Where(row => row.Decision == "accepted").Select(row => row.CandidateId));
        Assert.Contains("daily_plan_inventory_slot_already_reserved", plan.CandidateAudit[1].Reasons);
    }

    [Theory]
    [InlineData(1, true, 1)]
    [InlineData(1, false, 1)]
    [InlineData(2, true, 2)]
    [InlineData(2, false, 2)]
    public void MaterialBudgetSharesSecondaryInputsWithOtherGoals(int available, bool shipFirst, int accepted)
    {
        var machine = BatchInput("load", 64, 5, 5);
        machine.ExpectedEffect += ";machine_additional_consumed_items=(O)382:1;machine_additional_consumed_available=(O)382:" + available;
        var ship = MaterialShipment(2, "(O)382", 1);
        ship.Rank = shipFirst ? 1 : 2;
        machine.Rank = shipFirst ? 2 : 1;
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([machine, ship], "state", 930);
        Assert.Equal(accepted, plan.CandidateAudit.Count(row => row.Decision == "accepted"));
        Assert.Equal(shipFirst ? ship.CandidateId : machine.CandidateId, plan.CandidateAudit[0].CandidateId);
    }

    [Theory]
    [InlineData("craft_storage_item", "", false)]
    [InlineData("craft_machine_item", "player:7", false)]
    [InlineData("craft_quest_item", "chest:A", true)]
    [InlineData("cook_recipe", "player:7", false)]
    [InlineData("cook_recipe", "kitchen-fridge:FarmHouse", true)]
    public void MaterialBudgetBindsActualRecipeSourcesNotOutputOrSlotNumberAlone(string kind, string source, bool allowShipment)
    {
        var recipe = MaterialRecipe(kind, source);
        var plan = new DailyPlanCompiler().CompileWithJointCalendar(
            [recipe, MaterialShipment(3, "(O)388", 50)], "state", 930);
        Assert.Equal("accepted", plan.CandidateAudit[0].Decision);
        Assert.Equal(allowShipment ? "accepted" : "skipped", plan.CandidateAudit[1].Decision);
    }

    [Fact]
    public void MaterialBudgetDoesNotReserveUnselectedMaterialsOrMixContainers()
    {
        var a = MaterialRecipe("craft_storage_item", "chest:A");
        var b = MaterialRecipe("craft_machine_item", "chest:A");
        var c = MaterialRecipe("craft_quest_item", "chest:B");
        b.Rank = 2;
        c.Rank = 3;
        var plan = new DailyPlanCompiler().CompileWithJointCalendar([a, b, c], "state", 930);
        Assert.Equal([a.CandidateId, c.CandidateId],
            plan.CandidateAudit.Where(row => row.Decision == "accepted").Select(row => row.CandidateId));

        var impossible = BatchInput("short", 64, 4, 5);
        var valid = BatchInput("fits", 65, 4, 4);
        plan = new DailyPlanCompiler().CompileWithJointCalendar([impossible, valid], "state", 930);
        Assert.Equal("fits", Assert.Single(plan.CandidateAudit.Where(row => row.Decision == "accepted")).CandidateId);
    }

    private static PolicyEventCandidatePrediction BatchInput(string id, int x, int stack, int required)
    {
        var row = MachineInputCandidate(id, x, 15, 0, stack, 10);
        row.ItemId = "378";
        row.QualifiedItemId = "(O)378";
        row.ExpectedEffect = $"input_slot_index=0;qualified_item_id=(O)378;item_id=378;input_stack_available={stack};machine_input_required_count={required}";
        row.Parameters = [new() { Name = "machine_input_required_count", Value = required.ToString() }];
        return row;
    }

    private static PolicyEventCandidatePrediction MaterialShipment(int slot, string item, int count) => new()
    {
        CandidateId = "ship:" + slot, OptionId = "economy.ship_items", Kind = "ship_inventory_item_to_bin",
        TimelineStatus = "ready_now", LocationId = "Farm", Rank = 2, Available = true,
        QualifiedItemId = item, ItemId = item[3..], Quantity = count, SlotIndex = slot,
        ExpectedEffect = "shipping_bin_tile=65,15", Parameters = [new() { Name = "slot_index", Value = slot.ToString() }]
    };

    private static PolicyEventCandidatePrediction MaterialRecipe(string kind, string source)
    {
        var material = new Dictionary<string, object>
        {
            ["slot_index"] = 3, ["qualified_item_id"] = "(O)388", ["amount"] = 50
        };
        if (source.Length > 0)
            material[kind == "cook_recipe" ? "source_id" : "source_node_id"] = source;
        var row = new Dictionary<string, object>
        {
            ["satisfied"] = true, ["required_count"] = 50,
            [source.Length > 0 ? "native_consumption_plan" : "reverse_slot_consumption_plan"] = new[] { material }
        };
        return new PolicyEventCandidatePrediction
        {
            CandidateId = kind + source, Kind = kind, Rank = 1, TimelineStatus = "ready_now", Available = true,
            LocationId = "Farm", Parameters =
            [
                new() { Name = "ingredient_rows_json", Value = JsonSerializer.Serialize(new[] { row }) },
                new() { Name = "crafting_source", Value = source.Length > 0 ? "native_workbench_crafting_menu" : "native_personal_crafting_menu" }
            ]
        };
    }
}
