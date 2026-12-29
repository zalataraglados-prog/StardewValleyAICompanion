using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Tests;

public sealed class StoryGiftCapacityTests
{
    private const string MissingRoom = "entry_event_requires_inventory_space:739330";

    [Theory]
    [InlineData(600)]
    [InlineData(630)]
    [InlineData(1710)]
    public void RecheckTheSameVisitOnTheCurrentBag(int clock)
    {
        var row = Route("Beach");
        Assert.True(Check(row, Frame(clock, empty: 1)).Ready);
        var blocked = Check(row, Frame(clock));
        Assert.False(blocked.Ready);
        Assert.Equal("blocked", blocked.Status);
        Assert.Equal(MissingRoom, Assert.Single(blocked.BlockingReasons));
        Assert.True(Check(row, Frame(clock, empty: 1)).Ready);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("wrong-version")]
    [InlineData("done")]
    [InlineData("hidden")]
    [InlineData("removed")]
    [InlineData("other")]
    [InlineData("daily")]
    [InlineData("custom")]
    [InlineData("no-mail")]
    [InlineData("stale-mail")]
    [InlineData("stale-quests")]
    [InlineData("unknown-bag")]
    [InlineData("inconsistent-bag")]
    [InlineData("in-event")]
    [InlineData("intermediate")]
    [InlineData("other-action")]
    public void DoNotInferAnEntryGiftFromTheFinalDestinationOrAnUnprovenCondition(string scenario)
    {
        var row = Route(scenario == "intermediate" ? "Town" : "Beach");
        if (scenario == "other-action") row.OptionId = row.NormalizedCommand.OptionId = "executor.move_to_tile";
        var clock = scenario switch { "before" => 550, "after" => 1720, _ => 640 };
        Assert.True(Check(row, Frame(clock, scenario)).Ready);
    }

    private static ActionQueueDispatchReadiness Check(ActionQueueItem item, SnapshotEnvelope snapshot) =>
        new ActionQueueDispatchReadinessService().Evaluate(new(), item, new(), snapshot.StateHash, snapshot);

    private static ActionQueueItem Route(string next) => new()
    {
        Status = "pending", OptionId = "executor.traverse_connector",
        NormalizedCommand = new()
        {
            OptionId = "executor.traverse_connector", StateHash = "initial",
            Parameters =
            [
                new() { Name = "target_location", Value = "Beach" },
                new() { Name = "route.source_location_id", Value = "Town" },
                new() { Name = "route.target_location_id", Value = next },
                new() { Name = "route.connector_resolved", Value = "true" },
                new() { Name = "connector_kind", Value = "warp" },
                new() { Name = "expected_target_location", Value = next }
            ]
        }
    };

    private static SnapshotEnvelope Frame(int clock, string scenario = "", int empty = 0)
    {
        object Field(object value, string invalid = "-") =>
            new { status = scenario == invalid ? "unavailable" : "available", value };
        var quest = new
        {
            id = scenario == "other" ? "9" : "13", runtime_type = scenario == "custom" ? "ModQuest" : "Quest",
            quest_type = 1, accepted = false, completed = scenario == "done", destroy = scenario == "removed",
            hidden = scenario == "hidden", daily_quest = scenario == "daily"
        };
        return new SnapshotEnvelope
        {
            StateHash = "current", GameVersion = scenario == "wrong-version" ? "1.5" : "1.6.15",
            State = new()
            {
                ["time"] = JsonSerializer.SerializeToElement(new { time = Field(clock) }),
                ["player"] = JsonSerializer.SerializeToElement(new
                {
                    location_id = Field("Town"), story_event = Field(new { active = scenario == "in-event" }),
                    inventory_capacity = Field(new { empty_slots = empty, has_empty_slot = empty > 0 ||
                        scenario == "inconsistent-bag", max_items = 12, occupied_item_stacks = 12 - empty }, "unknown-bag")
                }),
                ["quests"] = JsonSerializer.SerializeToElement(new
                {
                    active_quests = Field(new[] { quest }, "stale-quests"),
                    mail_received = Field(new[] { scenario == "no-mail" ? "other" : "spring_2_1" }, "stale-mail")
                })
            }
        };
    }
}
