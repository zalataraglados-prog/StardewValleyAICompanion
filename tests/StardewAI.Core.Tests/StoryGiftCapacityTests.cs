using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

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

    [Theory]
    [InlineData("gift", 1, true)]
    [InlineData("gift", 2, false)]
    [InlineData("drop", 2, true)]
    [InlineData("drop", 3, false)]
    [InlineData("same_stack", 2, false)]
    [InlineData("different_quality", 2, true)]
    [InlineData("full_stack", 2, true)]
    [InlineData("far", 2, false)]
    [InlineData("sinking", 2, false)]
    [InlineData("stale", 2, false)]
    [InlineData("no-mail", 1, false)]
    [InlineData("done", 1, false)]
    [InlineData("wrong-version", 1, false)]
    [InlineData("unknown-bag", 1, false)]
    [InlineData("in-event", 1, false)]
    public void EntryWorkRoomIsOnlyAPreferenceAndSharesRealStackSpace(string condition, int free, bool expected)
    {
        var snapshot = Frame(640, condition, free);
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!;
        player["tile_x"] = JsonSerializer.SerializeToNode(new { status = "available", value = 5 });
        player["tile_y"] = JsonSerializer.SerializeToNode(new { status = "available", value = 6 });
        var inventory = Enumerable.Range(0, 12 - free).Select(i => new
        {
            slot_index = i, is_empty = false,
            qualified_item_id = i == 0 && (condition is "same_stack" or "different_quality" or "full_stack")
                ? "(O)388" : "(T)Axe",
            quality = condition == "different_quality" ? 1 : 0,
            stack = condition == "full_stack" ? 999 : 1, maximum_stack_size = 999
        }).ToArray();
        player["inventory"] = JsonSerializer.SerializeToNode(new { status = "available", value = inventory });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        if (condition != "gift")
            snapshot.State["current_location"] = JsonSerializer.SerializeToElement(new
            {
                debris = new { status = condition == "stale" ? "unavailable" : "available", value = new[]
                {
                    new { debris_type = "RESOURCE", is_sinking = condition == "sinking",
                        pickup_executor_status = "covered_by_current_location_debris_pickup",
                        item_projection_status = "exact_item_registry_projection", qualified_item_id = "(O)388",
                        item_quality = 0, chunk_count = 1,
                        chunks = new[] { new { tile_x = condition == "far" ? 7 : 6, tile_y = 6 } } }
                } }
            });

        Assert.Equal(expected, EntryGiftCapacity.Preparation(snapshot) is not null);
        Assert.True(Check(Route("Beach"), snapshot).Ready);
    }

    [Theory]
    [InlineData("gift", 1, true)]
    [InlineData("gift", 0, false)]
    [InlineData("unknown-bag", 1, false)]
    [InlineData("no-mail", 1, false)]
    [InlineData("done", 1, false)]
    [InlineData("in-event", 1, false)]
    [InlineData("stale-quests", 1, false)]
    public void EntryIntroductionNeedsLiveQuestAndRealRewardRoom(string state, int empty, bool eligible)
    {
        var route = EntryGiftCapacity.AvailableIntroduction(Frame(1420, state, empty));
        Assert.Equal(eligible ? "Willy" : null, route?.IntroducesNpc);
    }

    [Theory]
    [InlineData(99, 139, true)]
    [InlineData(170, 155, true)] // exactly 17:10 and the same trip plus return cost
    [InlineData(171, 139, false)]
    [InlineData(99, 227, false)]
    [InlineData(99, 0, false)]
    [InlineData(0, 100, false)]
    [InlineData(99, 139, false, true)]
    public void EntryComparesItsOwnDeadlineAndBothReturnTrips(int duration, int home, bool allowed, bool extra = false)
    {
        var route = EntryGiftCapacity.AvailableIntroduction(Frame(1420, empty: 1))!;
        static SmallModelPlanStep Exit(int minutes, int reserve) => new()
        {
            Kind = "traverse_connector", EstimatedMinutes = minutes,
            Parameters = [new() { Name = PlannedDayClose.ReserveParameter, Value = reserve.ToString() }]
        };
        var before = new SmallModelPlanEnvelope { Steps = [Exit(212, 113)] };
        var next = new SmallModelPlanEnvelope { Steps = [Exit(duration, home)] };
        if (extra) next.Steps = [.. next.Steps, Exit(10, 10)];
        Assert.Equal(allowed, DailyPlanCompiler.FitsEntryWindow(before, next, route, 1420));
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
