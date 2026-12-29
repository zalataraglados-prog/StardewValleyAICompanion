using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;
using Xunit;

namespace StardewAI.Backend.Tests;

public sealed class DailyBoardTripTests
{
    private static readonly string Id = new('a', 64);
    private static readonly string Other = new('b', 64);

    [Theory]
    [InlineData("move_to_tile", "")]
    [InlineData("traverse_connector", "")]
    [InlineData("interact", "terminal")]
    [InlineData("move_to_tile", "changed")]
    [InlineData("move_to_tile", "taken")]
    [InlineData("move_to_tile", "calendar")]
    [InlineData("traverse_connector", "different_command")]
    public void TripRetainsOnlyTheSelectedAvailableOffer(string action, string fault)
    {
        var snapshot = Fresh(fault == "taken", fault == "changed" ? Other : Id);
        if (fault == "calendar") Offer(snapshot)["board_action_raw"] = "Billboard";
        var item = Item(action, fault == "different_command" ? Other : Id);
        var trip = QueueReplanFilter.DailyBoardTrip(item, snapshot);
        if (fault.Length != 0)
        {
            Assert.Null(trip);
            return;
        }
        Assert.NotNull(trip);
        Assert.False(QueueReplanFilter.CompletesSelectedQueueCandidate("applied", trip, "original", ""));
        var candidates = new JsonArray(
            Row("daily_quest_board_approach", Other), Row("accept_daily_quest", Other),
            Row("accept_daily_quest", Id), Row("quest_npc_interaction", Id));
        var selected = Assert.Single(QueueReplanFilter.FilterRankedCandidates(candidates, trip));
        Assert.Equal("accept_daily_quest", (string?)selected!["kind"]);
        Assert.Equal(Id, (string?)selected["parameters"]![2]!["value"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("calendar")]
    [InlineData("already_accepted")]
    [InlineData("different_board")]
    [InlineData("different_offer")]
    [InlineData("different_selection")]
    [InlineData("blocked")]
    [InlineData("missing_menu")]
    [InlineData("closed")]
    public void OpenBoardRetainsOnlyItsCompiledClick(string fault)
    {
        var trip = QueueReplanFilter.DailyBoardTrip(Item("move_to_tile", Id), Fresh());
        var open = Item("interact", Id);
        var next = Item("accept_daily_quest", fault == "different_offer" ? Other : Id);
        Assert.True(QueueReplanFilter.WouldSplitBoardAcceptance(open, next, 1));
        Assert.False(QueueReplanFilter.WouldSplitBoardAcceptance(open, next, 2));
        Assert.False(QueueReplanFilter.WouldSplitBoardAcceptance(next, null, 1));
        var snapshot = Fresh(fault == "already_accepted", fault == "different_board" ? Other : Id);
        var menus = snapshot["state"]!["menus"]!;
        if (fault == "blocked") next["status"] = "blocked";
        if (fault == "different_selection") next["selected_queue_index"] = 2;
        if (fault == "calendar") menus["menu_specific_state"]!["value"]!["daily_quest_board"] = false;
        if (fault == "closed") menus["active_menu"]!["value"]!["is_open"] = false;
        if (fault == "missing_menu") menus["menu_specific_state"] = null;
        Assert.Equal(fault.Length == 0, QueueReplanFilter.CanContinueBoardAcceptance(trip, open, next, snapshot));
    }

    [Theory]
    [InlineData("accept_daily_quest", "applied", true, true, true, true)]
    [InlineData("accept_daily_quest", "applied", true, false, true, false)]
    [InlineData("accept_daily_quest", "applied", true, true, false, false)]
    [InlineData("accept_daily_quest", "applied", false, true, true, false)]
    [InlineData("accept_daily_quest", "blocked", true, true, true, false)]
    [InlineData("quest_npc_interact", "applied", true, true, true, false)]
    [InlineData("interact", "applied", true, true, true, false)]
    public void OnlyTheAcceptedOfferFinishesTheTrip(
        string action, string status, bool fresh, bool accepted, bool same, bool complete)
    {
        var trip = QueueReplanFilter.DailyBoardTrip(Item("move_to_tile", Id), Fresh());
        Assert.NotNull(trip);
        Assert.Equal(complete, QueueReplanFilter.CompletesObjectiveContinuation(
            Item(action, Id), trip, status, Fresh(accepted, same ? Id : Other), fresh));
    }

    private static JsonObject Parameter(string key, string value) => new() { ["name"] = key, ["value"] = value };

    private static JsonObject Row(string kind, string id) => new()
    {
        ["option_id"] = "quest.accept_daily", ["kind"] = kind, ["available"] = true,
        ["parameters"] = new JsonArray(Parameter("quest_interaction_kind", "accept_daily"),
            Parameter("quest_candidate_id", "daily_quest_offer:" + Id), Parameter("quest_offer_fingerprint", id))
    };

    private static JsonObject Item(string action, string id)
    {
        var parameters = Row(action, id)["parameters"]!.DeepClone().AsArray();
        var source = action switch
        {
            "move_to_tile" => "approach:" + Id,
            "traverse_connector" => "route:" + Id + ":Farm:80,15",
            _ => Id
        };
        parameters.Add(Parameter("precondition", "candidate_id:quest.accept_daily:" + source));
        parameters.Add(Parameter("target_location", "Town"));
        parameters.Add(Parameter("expected_action_type", "Billboard"));
        parameters.Add(Parameter("continuation.option_id", "quest.accept_daily"));
        parameters.Add(Parameter("continuation.target_location", "Town"));
        return new JsonObject
        {
            ["option_id"] = "executor." + action, ["status"] = "pending", ["selected_queue_index"] = 0,
            ["selected_queue_candidate_id"] = "quest.accept_daily:approach:" + Id,
            ["normalized_command"] = new JsonObject { ["parameters"] = parameters }
        };
    }

    private static JsonNode Offer(JsonObject fresh) => fresh["state"]!["quests"]!["daily_quest_offer"]!["value"]!;

    private static JsonObject Fresh(bool accepted = false, string? id = null) => JsonSerializer.SerializeToNode(new
    {
        state = new
        {
            player = new { location_id = new { value = "Town" } },
            quests = new { daily_quest_offer = new { status = "available", value = new
            {
                available = true, can_accept = !accepted, accepted_daily_quest = accepted,
                offer_fingerprint = id ?? Id, board_action_raw = "Billboard 3"
            } } },
            menus = new
            {
                active_menu = new { status = "available", value = new { is_open = true, type = "Billboard" } },
                menu_specific_state = new { status = "available", value = new
                {
                    kind = "billboard", daily_quest_board = true, accepted_daily_quest = accepted
                } }
            }
        }
    })!.AsObject();
}
