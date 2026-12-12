using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.Testing;

namespace StardewAI.Backend.Tests;

public sealed class NativeTownMapInitializationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerifiedTownEntryMayDiscoverNativeBoardWithoutGrantingProgress(bool alreadyAccepted)
    {
        var f = new Fixture(alreadyAccepted);
        var before = JsonSerializer.Serialize(f.Before, Json);
        var after = JsonSerializer.Serialize(f.After, Json);
        Assert.True(f.Matches());
        Assert.Equal(before, JsonSerializer.Serialize(f.Before, Json));
        Assert.Equal(after, JsonSerializer.Serialize(f.After, Json));
    }

    [Theory]
    [InlineData("money")]
    [InlineData("inventory")]
    [InlineData("active_order")]
    [InlineData("accepted_type")]
    [InlineData("accepted_board")]
    [InlineData("reward_count")]
    [InlineData("pending_count")]
    [InlineData("reward_item")]
    [InlineData("unknown_reward")]
    [InlineData("unknown_board")]
    [InlineData("unknown_progress")]
    [InlineData("existing_offer")]
    [InlineData("bad_offer_fingerprint")]
    [InlineData("wrong_board_tile")]
    [InlineData("wrong_ticket_tile")]
    [InlineData("wrong_action")]
    [InlineData("duplicate_board")]
    [InlineData("missing_ticket")]
    [InlineData("preexisting_board")]
    [InlineData("locked_calendar")]
    [InlineData("missing_calendar")]
    [InlineData("wrong_source")]
    [InlineData("wrong_destination")]
    [InlineData("wrong_version")]
    [InlineData("wrong_actor")]
    [InlineData("wrong_save")]
    [InlineData("wrong_option")]
    [InlineData("stale")]
    [InlineData("unverified")]
    [InlineData("wrong_hash")]
    [InlineData("wrong_tick")]
    public void MapInitializationCannotExcuseResourceProgressOrUnverifiedExecution(string fault)
    {
        var f = new Fixture();
        switch (fault)
        {
            case "money": Set(f.After, "player", "money", JsonValue.Create(501)!); break;
            case "inventory": Change(f.After, "player", "inventory", value => value.AsArray().Add(new JsonObject { ["stack"] = 1 })); break;
            case "active_order": Change(f.After, "quests", "special_orders", value => value.AsArray().Add("new_order")); break;
            case "accepted_type": Change(f.After, "quests", "accepted_special_order_types", value => value.AsArray().Add("")); break;
            case "accepted_board": Change(f.After, "quests", "special_order_boards", value => value[0]!["accepted_this_cycle"] = true); break;
            case "reward_count": Change(f.After, "player", "prize_ticket_reward", value => value["ticket_prizes_claimed"] = 1); break;
            case "pending_count": Change(f.After, "player", "prize_ticket_reward", value => value["pending_special_order_ticket_count"] = 1); break;
            case "reward_item": Change(f.After, "player", "prize_ticket_reward", value => value["current_reward"]!["stack"] = 9); break;
            case "unknown_reward": Change(f.After, "player", "prize_ticket_reward", value => value["future_progress"] = 1); break;
            case "unknown_board": Change(f.After, "quests", "special_order_boards", value => value[0]!["future_progress"] = 1); break;
            case "unknown_progress": Set(f.After, "quests", "future_progress", JsonValue.Create(1)!); break;
            case "existing_offer": Change(f.After, "quests", "special_order_boards", value => value[1]!["offers"]!.AsArray().Add("changed")); break;
            case "bad_offer_fingerprint": Change(f.After, "quests", "special_order_boards", value => value[0]!["offers"]![0]!["offer_fingerprint"] = "foreign"); break;
            case "wrong_board_tile": Change(f.After, "quests", "special_order_boards", value => value[0]!["action_tile_x"] = 1); break;
            case "wrong_ticket_tile": Change(f.After, "player", "prize_ticket_reward", value => value["special_order_ticket_action_tiles"]![0]!["tile_x"] = 1); break;
            case "wrong_action": Change(f.After, "quests", "special_order_boards", value => value[0]!["action_raw"] = "QiChallengeBoard"); break;
            case "duplicate_board": Change(f.After, "quests", "special_order_boards", value => value.AsArray().Add(value[0]!.DeepClone())); break;
            case "missing_ticket": Change(f.After, "player", "prize_ticket_reward", value => value["special_order_ticket_action_tiles"]!.AsArray().Clear()); break;
            case "preexisting_board": Change(f.Before, "quests", "special_order_boards", value => value.AsArray().Add(Board())); break;
            case "locked_calendar": Change(f.Before, "world_progress", "game_state_query_calendar_state", value => value["days_played"] = 57); break;
            case "missing_calendar": Set(f.Before, "world_progress", "game_state_query_calendar_state", new JsonObject()); break;
            case "wrong_source": Set(f.Before, "player", "location_id", JsonValue.Create("Town")!); break;
            case "wrong_destination": Set(f.After, "player", "location_id", JsonValue.Create("Forest")!); break;
            case "wrong_version": f.Before.GameVersion = f.After.GameVersion = "1.6.16"; break;
            case "wrong_actor": f.After.PlayerId.Value = "foreign"; break;
            case "wrong_save": f.After.SaveId.Value = "foreign"; break;
            case "wrong_option": f.Item.OptionId = f.Step.OptionId = "executor.wait_ticks"; break;
            case "stale": f.Step.AfterSnapshotFresh = false; break;
            case "unverified": f.Step.PrimitiveVerificationStatus = "blocked"; break;
        }
        f.Stamp();
        if (fault == "wrong_hash") f.Step.AfterStateHash = "foreign";
        if (fault == "wrong_tick") f.Step.AfterGameTick++;
        Assert.False(f.Matches());
    }

    private static JsonNode Board(bool accepted = false)
    {
        var order = new SpecialOrderProgressRef { QuestKey = "Example", OrderType = "", GenerationSeed = 7, DueDate = 147, Duration = "Week" };
        return JsonSerializer.SerializeToNode(new SpecialOrderBoardRef
        {
            LocationId = "Town", ActionToken = "SpecialOrders", ActionRaw = "SpecialOrders",
            ActionTileX = 61, ActionTileY = 93, StandTileX = 61, StandTileY = 94, Unlocked = true,
            AcceptedThisCycle = accepted,
            Offers = [new() { SelectionSide = "left", Order = order, OfferFingerprint = SpecialOrderOfferIdentity.Compute(order) }]
        }, Json)!;
    }

    private static void Set(SnapshotEnvelope snapshot, string domain, string field, JsonNode value)
    {
        var group = snapshot.State.TryGetValue(domain, out var raw) ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
        group[field] = new JsonObject { ["status"] = "available", ["value"] = value };
        snapshot.State[domain] = JsonSerializer.SerializeToElement(group, Json);
    }
    private static void Change(SnapshotEnvelope snapshot, string domain, string field, Action<JsonNode> change)
    {
        var group = JsonNode.Parse(snapshot.State[domain].GetRawText())!.AsObject();
        change(group[field]!["value"]!);
        snapshot.State[domain] = JsonSerializer.SerializeToElement(group, Json);
    }

    private sealed class Fixture
    {
        internal SnapshotEnvelope Before { get; }
        internal SnapshotEnvelope After { get; }
        internal ActionQueueItem Item { get; } = new() { OptionId = "executor.traverse_connector" };
        internal QueueExecutionStepReceipt Step { get; } = new()
        {
            OptionId = "executor.traverse_connector", Status = "applied", AfterSnapshotFresh = true,
            PrimitiveVerificationStatus = "verified"
        };
        internal Fixture(bool accepted = false)
        {
            Before = MoneyCropTeacherFixture.CreateSnapshot("MoneyCropProductionSnapshot");
            CropTeacherNativeSupportFixture.CompleteResources(Before, 500);
            Before.GameVersion = "1.6.15";
            Set(Before, "player", "location_id", JsonValue.Create("BusStop")!);
            Set(Before, "quests", "special_orders", new JsonArray());
            Set(Before, "quests", "accepted_special_order_types", accepted ? new JsonArray("") : new JsonArray());
            Set(Before, "quests", "special_order_boards", new JsonArray(JsonSerializer.SerializeToNode(new SpecialOrderBoardRef
                { BoardType = "Qi", LocationId = "QiNutRoom" }, Json)));
            Set(Before, "world_progress", "game_state_query_calendar_state", new JsonObject { ["days_played"] = 140 });
            Set(Before, "player", "prize_ticket_reward", JsonSerializer.SerializeToNode(new PrizeTicketRewardProjectionRef
                { CurrentReward = new() { QualifiedItemId = "(O)388", Stack = 1 } }, Json)!);
            After = JsonSerializer.Deserialize<SnapshotEnvelope>(JsonSerializer.Serialize(Before, Json), Json)!;
            After.GameTick = Before.GameTick + 10;
            Set(After, "player", "location_id", JsonValue.Create("Town")!);
            Change(After, "quests", "special_order_boards", value => value.AsArray().Insert(0, Board(accepted)));
            Change(After, "player", "prize_ticket_reward", value =>
                value["special_order_ticket_action_tiles"]!.AsArray().Add(JsonSerializer.SerializeToNode(new PrizeTicketActionTileRef
                    { LocationId = "Town", TileX = 60, TileY = 93, ActionRaw = "SpecialOrdersPrizeTickets" }, Json)));
            Stamp();
        }
        internal void Stamp()
        {
            Before.StateHash = SnapshotHash.ComputeStateHash(Before.State);
            After.StateHash = SnapshotHash.ComputeStateHash(After.State);
            Step.SourceStateHash = Before.StateHash; Step.AfterStateHash = After.StateHash;
            Step.BeforeGameTick = Before.GameTick; Step.AfterGameTick = After.GameTick;
        }
        internal bool Matches() => (bool)typeof(MoneyRevenueCropSeedAcquisitionProofBuilder)
            .GetMethod("IsVerifiedNativeMapInitializationStep", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [Before, After, Step, Item])!;
    }
}
