using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData("current", true)]
    [InlineData("joja", false)]
    [InlineData("no_note", false)]
    [InlineData("mail_missing", false)]
    [InlineData("letter_pending", false)]
    [InlineData("event_active", false)]
    [InlineData("event_seen", false)]
    [InlineData("other_event", false)]
    [InlineData("unlocked_script", false)]
    [InlineData("can_read", false)]
    [InlineData("missing_log", false)]
    [InlineData("other_target", false)]
    [InlineData("other_quest", false)]
    [InlineData("changed_target", false)]
    [InlineData("extra_key", false)]
    [InlineData("missing_key", false)]
    [InlineData("changed_route", false)]
    public void BindOnlyCurrentInvitationRouteToTheCommunityCenter(string scenario, bool expected)
    {
        var state = GrandpaSnapshot().State;
        static JsonNode Field(object value) => JsonSerializer.SerializeToNode(new
        {
            status = "available", value, source = new { kind = "game_object", path = "test" },
            adapter = "test", read_at_tick = 1, confidence = 1
        })!;
        var player = JsonSerializer.SerializeToNode(state["player"])!;
        player["location_id"] = Field("Forest");
        player["tile_x"] = Field(1);
        player["tile_y"] = Field(1);
        state["player"] = JsonSerializer.SerializeToElement(player);
        var target = scenario == "other_target" ? "Town" : "WizardHouse";
        state["locations"] = JsonSerializer.SerializeToElement(new
        {
            collision_grid = Field(new { location_id = "Forest", width = 5, height = 5, notable_tiles = Array.Empty<int>() }),
            route_action_branch_coverage = Field(new
            {
                rows = new[] { new { tile_x = 2, tile_y = 1, branch = "Warp", route_training_blocked = false } }
            }),
            route_graph = Field(new { edges = new[] { new
            {
                kind = "warp", from_location = "Forest", from_x = 2, from_y = 1, target_location = target,
                target_x = 8, target_y = 24, resolved = true
            } } }),
            route_connectors = Field(new { location_id = "Forest", connectors = new[] { new
            {
                kind = "warp", tile_x = 2, tile_y = 1, target_location = target,
                target_x = 8, target_y = 24, resolved = true
            } } })
        });
        var world = JsonSerializer.SerializeToNode(state["world_progress"])!;
        world["community_center"] = Field(new
        {
            route_state = scenario == "joja" ? "joja_locked" : "undecided",
            location_accessible = false, completed = false, joja_membership_received = false,
            can_read_junimo_text = scenario == "can_read",
            lifecycle = new
            {
                projection_status = "complete_locked_base_1.6.15", door_unlock_received = true,
                first_junimo_note_seen = scenario != "no_note", wizard_letter_received = scenario != "letter_pending",
                can_read_junimo_text_received = false, all_area_completion_mails_received = false,
                junimo_text_event = new { event_id = scenario == "other_event" ? "111" : "112",
                    asset_locked = scenario != "unlocked_script", event_active = scenario == "event_active",
                    event_seen = scenario == "event_seen" }
            }
        });
        state["world_progress"] = JsonSerializer.SerializeToElement(world);
        state["quests"] = JsonSerializer.SerializeToElement(new
        {
            special_orders = Field(Array.Empty<object>()),
            completed_special_orders = Field(Array.Empty<string>()),
            accepted_special_order_types = Field(Array.Empty<string>()),
            mail_received = Field(scenario == "mail_missing" ? Array.Empty<string>() : new[] { "seenJunimoNote", "wizardJunimoNote" }),
            active_quests = Field(new[] { new QuestProgressRef
            {
                Id = scenario == "other_quest" ? "37" : "1", RuntimeType = "GoSomewhereQuest", QuestType = 6,
                Accepted = false, Completed = false, Destroy = false, DailyQuest = false,
                PerTypeFields = new() { Available = true, TargetLocation = target }
            } })
        });
        var snapshot = SnapshotFromState(state);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "quest.advance" }, true);
        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var route = Assert.Single(ranked);
        Assert.Equal("route_connector_tile", route.Kind);
        if (scenario == "missing_log")
        {
            var quests = JsonSerializer.SerializeToNode(state["quests"])!;
            quests["active_quests"] = Field(Array.Empty<QuestProgressRef>());
            state["quests"] = JsonSerializer.SerializeToElement(quests);
            snapshot = SnapshotFromState(state);
        }
        if (scenario == "changed_target")
            route.Parameters.Single(p => p.Name == "quest_target_location").Value = "Town";
        if (scenario == "extra_key")
            route.Parameters = [..route.Parameters, new() { Name = "quest_key", Value = "" }];
        if (scenario == "missing_key")
            route.Parameters = route.Parameters.Where(p => p.Name != "quest_key").ToArray();
        if (scenario == "changed_route")
            route.Parameters.Single(p => p.Name == "expected_arrival_tile_x").Value = "999";
        var choice = new GrandpaDirectionDailyCandidateBinding().Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash, DirectionId = "complete_community_center", RankedCandidates = ranked
        }, snapshot);
        Assert.Equal(expected ? "ready" : "blocked", choice.BindingStatus);
        if (expected)
        {
            var resolved = new GrandpaDailySubgoalResolver().Resolve(snapshot, "grandpa.maximum_21", ranked);
            Assert.Equal("complete_community_center", resolved.DirectionId);
            Assert.Equal(route.CandidateId, Assert.Single(choice.BoundCandidates).CandidateId);
        }
    }
}
