using StardewAI.Contracts.Execution;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Tests;

public sealed partial class MiningFloorStepPlannerTests
{
    private const string SurvivalStone = """[{"tile_x":3,"tile_y":2,"is_breakable_stone":true,"best_pickaxe_hits_remaining":2,"health_or_hits_remaining":2}]""";
    private const string SurvivalExit = """[{"tile_x":1,"tile_y":1,"expected_destination":{"location_id":"Mine","tile_x":23,"tile_y":8}}]""";

    [Theory]
    [InlineData(0, false, 1, 2)]
    [InlineData(5, false, 2, 3)]
    [InlineData(7, false, 3, 4)]
    [InlineData(10, false, 1, 1)]
    [InlineData(5, true, 3, 0)]
    public void PickaxeRoundsOnceForWholeStone(int level, bool efficient, int swings, int cost) =>
        Assert.Equal(cost, PickaxeEnergyPolicy.WholeEnergy(level, efficient, swings));

    [Fact]
    public void LowEnergyWithFullHealthSelectsFoodAndNoFreeMining()
    {
        var step = Plan(exits: SurvivalExit, objects: SurvivalStone,
            resources: """{"health":100,"max_health":100,"energy":2,"mining_level":0,"food_slots":[{"slot_index":4,"qualified_item_id":"(O)153","health_recovery":5,"energy_recovery":13}]}""");
        Assert.Equal(MiningFloorStepKinds.ConsumeFood, step.StepKind);
        Assert.Equal(PickaxeEnergyPolicy.RecoveryReason, step.Reason);
        Assert.Equal(4, step.FoodSlotIndex);
        Assert.Contains(MiningFloorStepCompiler.BuildExecutionParameters(step),
            p => p.Name == "mining_step_reason" && p.Value == PickaxeEnergyPolicy.RecoveryReason);
    }

    [Fact]
    public void NoFoodRetreatsBeforeSpendingReserveAndEfficientPickaxeCostsZero()
    {
        var retreat = Plan(exits: SurvivalExit, objects: SurvivalStone,
            resources: """{"health":100,"energy":5,"mining_level":5,"food_slots":[]}""",
            objective: new MiningFloorObjective { MinimumReserveEnergy = 3 });
        Assert.Equal("retreat_insufficient_pickaxe_energy", retreat.Reason);
        Assert.Equal("Mine", retreat.ExpectedTargetLocation);
        var mine = Plan(exits: SurvivalExit, objects: SurvivalStone,
            resources: """{"health":100,"energy":1,"pickaxe_slots":[{"is_efficient":true}]}""");
        Assert.Equal(MiningFloorStepKinds.MineStone, mine.StepKind);
        Assert.Equal(0, mine.EnergyCost);
    }

    [Fact]
    public void BudgetUsesFirstNativePickaxeEvenWhenSecondIsBetter()
    {
        var step = Plan(objects: """[{"tile_x":3,"tile_y":2,"is_breakable_stone":true,"best_pickaxe_hits_remaining":1,"health_or_hits_remaining":3}]""",
            resources: """{"health":100,"energy":10,"mining_level":0,"pickaxe_slots":[{"stone_damage_per_hit":1},{"stone_damage_per_hit":4,"is_efficient":true}]}""");
        Assert.Equal(3, step.EstimatedToolSwings);
        Assert.Equal(6, step.EnergyCost);
    }

    [Fact]
    public void UnarmedSkullKeyRunRetreatsFromOccupiedFloorAndRevivalState()
    {
        var goal = new MiningFloorObjective { Kind = MiningObjectiveKinds.AcquireSkullKey };
        var step = Plan(mineLevel: 3, objective: goal, exits: SurvivalExit, objects: SurvivalStone,
            monsters: """[{"tile_x":4,"tile_y":3,"health":24,"damage_to_farmer":5}]""",
            resources: """{"health":100,"energy":250.8,"weapon_slots":[{"is_scythe":true}]}""");
        Assert.Equal(MiningFloorStepKinds.ExitMine, step.StepKind);
        Assert.Equal("retreat_no_reactive_combat_weapon", step.Reason);
        var after = Plan(mineLevel: 1, objective: goal, exits: SurvivalExit, objects: SurvivalStone,
            resources: """{"health":10,"max_health":100,"energy":2,"food_slots":[]}""");
        Assert.Equal(MiningFloorStepKinds.ExitMine, after.StepKind);
    }
}
