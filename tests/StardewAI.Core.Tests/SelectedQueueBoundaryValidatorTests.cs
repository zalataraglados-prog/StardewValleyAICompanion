using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class SelectedQueueBoundaryValidatorTests
{
    [Fact]
    public void AcceptsStrictNextCandidateWithFreshAggregateBudgets()
    {
        var decision = SelectedQueueBoundaryValidator.Validate(
            Snapshot(time: 900, energy: 100),
            new[]
            {
                QueueItem("candidate.second", 1, minutes: 10, energy: 5),
                QueueItem("candidate.third", 2, minutes: 20, energy: 7)
            },
            previousQueueIndex: 0,
            nextQueueIndex: 1,
            "goal.test",
            "training_singleplayer");

        Assert.True(decision.Allowed);
        Assert.Empty(decision.Reasons);
        Assert.Equal(12, decision.RemainingEnergyCost);
    }

    [Fact]
    public void RejectsSkippedOrRegressedCandidateOrder()
    {
        var skipped = SelectedQueueBoundaryValidator.Validate(
            Snapshot(900, 100),
            new[] { QueueItem("candidate.third", 2, 10, 5) },
            previousQueueIndex: 0,
            nextQueueIndex: 2,
            "goal.test",
            "training_singleplayer");
        var regressed = SelectedQueueBoundaryValidator.Validate(
            Snapshot(900, 100),
            new[]
            {
                QueueItem("candidate.second", 1, 10, 5),
                QueueItem("candidate.first", 0, 10, 5)
            },
            previousQueueIndex: 0,
            nextQueueIndex: 1,
            "goal.test",
            "training_singleplayer");

        Assert.False(skipped.Allowed);
        Assert.Contains("selected_queue_precedence_discontinuity", skipped.Reasons);
        Assert.False(regressed.Allowed);
        Assert.Contains("selected_queue_remaining_order_regressed", regressed.Reasons);
    }

    [Fact]
    public void RejectsFreshRemainingEnergyOverflow()
    {
        var decision = SelectedQueueBoundaryValidator.Validate(
            Snapshot(900, 10),
            new[] { QueueItem("candidate.second", 1, 10, 11) },
            previousQueueIndex: 0,
            nextQueueIndex: 1,
            "goal.test",
            "training_singleplayer");

        Assert.False(decision.Allowed);
        Assert.Contains("selected_queue_remaining_energy_budget_exceeded", decision.Reasons);
    }

    [Theory]
    [InlineData(1420, 60, 6, true)]
    [InlineData(1850, 60, 6, true)]
    [InlineData(1850, 168, 12, false)]
    [InlineData(1900, 60, 6, false)]
    public void ShippingSuffixCountsOnlyRemainingNativeDeposits(int time, int ticks, int minutes, bool fits)
    {
        var remaining = Enumerable.Range(1, 3).Select(i => Deposit(i, ticks)).ToArray();
        var decision = SelectedQueueBoundaryValidator.Validate(
            Snapshot(time, 270), remaining, 0, 1, "grandpa.maximum_21", "training_singleplayer");

        Assert.Equal(minutes, decision.RemainingRequiredMinutes);
        Assert.Equal(fits, decision.Allowed);
        Assert.Equal(!fits, decision.Reasons.Contains("selected_queue_remaining_time_budget_exceeded"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong_kind")]
    [InlineData("below_minimum")]
    public void ShippingSuffixNeedsACompiledDeposit(string condition)
    {
        var item = Deposit(1, condition == "below_minimum" ? 59 : 60);
        var steps = item["normalized_command"]!["steps"]!.AsArray();
        if (condition == "missing") steps.Clear();
        if (condition == "wrong_kind") steps[0]!["step_type"] = "move_to_tile";

        var decision = SelectedQueueBoundaryValidator.Validate(
            Snapshot(1420, 270), [item], 0, 1, "grandpa.maximum_21", "training_singleplayer");

        Assert.False(decision.Allowed);
        Assert.Contains("time_budget_contains_unknown_duration", decision.Reasons);
    }

    private static JsonObject Deposit(int index, int ticks)
    {
        var item = QueueItem("ship." + index, index, minutes: 1, energy: 0);
        item["option_id"] = "executor.ship_inventory_item_to_bin";
        item["normalized_command"]!["steps"] = new JsonArray(new JsonObject
        {
            ["step_type"] = "ship_inventory_item_to_bin",
            ["estimated_ticks"] = ticks
        });
        return item;
    }

    private static JsonObject Snapshot(int time, int energy) => new()
    {
        ["state_hash"] = "hash.boundary",
        ["game_tick"] = 100L,
        ["state"] = new JsonObject
        {
            ["time"] = new JsonObject
            {
                ["time"] = Field(time)
            },
            ["player"] = new JsonObject
            {
                ["energy"] = Field(energy)
            }
        }
    };

    private static JsonObject QueueItem(
        string candidateId,
        int selectedQueueIndex,
        int minutes,
        int energy) => new()
    {
        ["queue_item_id"] = "queue." + candidateId,
        ["source_action_id"] = "action." + candidateId,
        ["option_id"] = "executor.wait",
        ["status"] = "pending",
        ["selected_queue_index"] = selectedQueueIndex,
        ["normalized_command"] = new JsonObject
        {
            ["parameters"] = new JsonArray
            {
                Parameter("precondition", "candidate_id:" + candidateId),
                Parameter("estimated_minutes", minutes.ToString()),
                Parameter("budget.candidate_energy_cost", energy.ToString())
            }
        }
    };

    private static JsonObject Field(int value) => new()
    {
        ["status"] = "available",
        ["value"] = value
    };

    private static JsonObject Parameter(string name, string value) => new()
    {
        ["name"] = name,
        ["value"] = value
    };
}
