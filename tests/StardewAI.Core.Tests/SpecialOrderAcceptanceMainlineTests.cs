using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class SpecialOrderAcceptanceMainlineTests
{
    private static JsonObject Frame(bool open, bool accepted = false)
    {
        var state = JsonNode.Parse(StateJson(61, open, accepted))!;
        state["time"] = JsonNode.Parse("""
            {"year":{"value":1},"season":{"value":"spring"},"day":{"value":19},
             "total_days":{"value":18,"status":"available"},"time":{"value":940,"status":"available"}}
            """);
        return new JsonObject { ["state"] = state };
    }

    private static JsonObject OpenReceipt() => new()
    {
        ["source_planning_option_id"] = "quest.accept_special_order",
        ["option_id"] = "executor.interact",
        ["effective_selected_candidate_id"] = "quest.accept_special_order:open:town",
        ["status"] = "applied",
        ["primitive_verification_status"] = "verified",
        ["selected_queue_candidate_completed"] = true
    };

    [Fact]
    public void OnlyVerifiedOwnBoardCanResumeBeforeGenericMenuRecovery()
    {
        var receipt = OpenReceipt();
        var before = Frame(false);
        var pending = SpecialOrderBoardContinuation.FromVerifiedOpen(receipt, before);
        Assert.NotNull(pending);
        var fresh = Frame(true);
        Assert.Equal("accept_special_order", pending.NextKind(fresh));
        Assert.Null(pending.NextKind(Frame(false)));
        Assert.Null(pending.NextKind(Frame(true, accepted: true)));
        fresh["state"]!["time"]!["day"]!["value"] = 20;
        Assert.Null(pending.NextKind(fresh));
        fresh = Frame(true);
        fresh["state"]!["quests"]!["special_order_boards"]!["value"]![0]!["board_type"] = "Qi";
        Assert.Null(pending.NextKind(fresh));
        fresh = Frame(true);
        fresh["state"]!["menus"]!["menu_specific_state"] = JsonNode.Parse("""
            {"value":{"board_type":"","accepted_this_cycle":true},"status":"available"}
            """);
        Assert.Null(pending.NextKind(fresh));
        var details = fresh["state"]!["menus"]!["menu_specific_state"]!["value"]!;
        details["accepted_this_cycle"] = false;
        Assert.Equal("accept_special_order", pending.NextKind(fresh));
        details["board_type"] = "Qi";
        Assert.Null(pending.NextKind(fresh));
        receipt["primitive_verification_status"] = "observed_mismatch";
        Assert.Null(SpecialOrderBoardContinuation.FromVerifiedOpen(receipt, before));
        receipt = OpenReceipt();
        receipt["source_planning_option_id"] = "economy.purchase";
        Assert.Null(SpecialOrderBoardContinuation.FromVerifiedOpen(receipt, before));
    }

    [Fact]
    public void MarlonNeedsNativeBoardCallbackAndCannotAdvanceTheSameDialogueTwice()
    {
        var frame = Frame(false);
        frame["state"]!["player"]!["location_id"]!["value"] = "Desert";
        var board = frame["state"]!["quests"]!["special_order_boards"]!["value"]![0]!;
        board["board_type"] = "DesertFestivalMarlon";
        board["location_id"] = "Desert";
        var receipt = OpenReceipt();
        receipt["effective_selected_candidate_id"] = "quest.accept_special_order:open:DesertFestivalMarlon";
        var opened = SpecialOrderBoardContinuation.FromVerifiedOpen(receipt, frame)!;
        var menu = frame["state"]!["menus"]!["active_menu"]!["value"]!;
        menu["is_open"] = true;
        menu["type"] = "DialogueBox";
        Assert.Null(opened.NextKind(frame));
        board["dialogue_ready_for_board"] = true;
        Assert.Equal("special_order_board_dialogue_advance", opened.NextKind(frame));
        receipt["option_id"] = "executor.close_menu";
        receipt["effective_selected_candidate_id"] = "quest.accept_special_order:dialogue:DesertFestivalMarlon";
        var advanced = SpecialOrderBoardContinuation.FromVerifiedOpen(receipt, frame)!;
        Assert.Null(advanced.NextKind(frame));
        board["dialogue_ready_for_board"] = false;
        board["menu_open"] = true;
        menu["type"] = "SpecialOrdersBoard";
        Assert.Equal("accept_special_order", advanced.NextKind(frame));
    }

    [Theory]
    [InlineData("due_date", "18")]
    [InlineData("selection_side", "\"right\"")]
    [InlineData("generation_seed", "null")]
    [InlineData("selection_index", "null")]
    [InlineData("left_visible", "false")]
    public void FreshRankingSkipsInvalidOfferAndBindsOnlyOtherVisibleSide(string key, string value)
    {
        var state = Frame(true)["state"]!;
        var offer = state["quests"]!["special_order_boards"]!["value"]![0]!["offers"]![0]!;
        var menu = JsonNode.Parse("""{"value":{"left_visible":true,"right_visible":true},"status":"available"}""")!;
        state["menus"]!["menu_specific_state"] = menu;
        var target = key switch
        {
            "left_visible" => menu["value"]!,
            "generation_seed" or "due_date" => offer["order"]!,
            _ => offer
        };
        target[key] = JsonNode.Parse(value);
        var snapshot = Snapshot(state.ToJsonString());
        var availability = Evaluate(snapshot);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates, c => c.Available);
        Assert.Equal("Robin's Project", candidate.DisplayName);
        var ranking = new EventCandidateRanker().Rank(new(), availability);
        var plan = new DailyPlanCompiler().Compile(ranking, snapshot.StateHash, maxCandidates: 1);
        var item = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Equal("pending", item.Status);
        Assert.Equal("executor.accept_special_order", item.OptionId);
        Assert.Contains(item.NormalizedCommand.Parameters, p =>
            p.Name == "quest_offer_fingerprint" && p.Value == "right-fingerprint");
    }

    [Fact]
    public void BoardAfterAcceptanceCanCloseThroughOrdinaryRecoveryWithoutTakingAnotherOffer()
    {
        var state = Frame(true, accepted: true)["state"]!;
        state["menus"]!["menu_specific_state"] = JsonNode.Parse("""
            {"value":{"board_type":"","left_visible":false,"right_visible":false,"accepted_this_cycle":true},"status":"available"}
            """);
        state["menus"]!["sleep_prompt_context"] = JsonNode.Parse("""{"value":{},"status":"available"}""");
        state["player"]!["energy"] = JsonNode.Parse("""{"value":150,"status":"available"}""");
        state["current_location"]!["home_context"] = JsonNode.Parse("""{"value":{},"status":"available"}""");
        var snapshot = Snapshot(state.ToJsonString());
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["recovery.stabilize_day"], includeExecutorCalibrationOptions: true);
        var ranking = StageOneMandatoryMenuRecovery.BuildRanking(availability, "goal.grandpa_max_score_year3");
        var selected = StageOneMandatoryMenuRecovery.TrySelect(ranking);
        Assert.NotNull(selected);
        var plan = new DailyPlanCompiler().Compile([selected], snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.close_menu", Assert.Single(queue.Items).OptionId);
    }

    [Fact]
    public void TownBoardUsesRollingApproachOpenAndExactOfferAcceptance()
    {
        var approach = Snapshot(StateJson(playerX: 58, menuOpen: false, accepted: false));
        AssertStage(approach, "special_order_board_approach", "move_to_tile");

        var open = Snapshot(StateJson(playerX: 61, menuOpen: false, accepted: false));
        AssertStage(open, "special_order_board_open", "interact");

        var terminal = Snapshot(StateJson(playerX: 61, menuOpen: true, accepted: false));
        var availability = Evaluate(terminal);
        var candidates = availability.Options.Single().EventCandidates;
        Assert.Equal(2, candidates.Length);
        Assert.All(candidates, candidate => Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons)));
        var selected = candidates.Single(candidate => candidate.DisplayName == "Robin's Project");
        var prediction = new PolicyEventCandidatePrediction
        {
            OptionId = "quest.accept_special_order",
            CandidateId = selected.CandidateId,
            Kind = selected.Kind,
            Available = true,
            LocationId = selected.LocationId,
            DisplayName = selected.DisplayName,
            Parameters = selected.Parameters
        };
        var plan = new DailyPlanCompiler().Compile(new[] { prediction }, terminal.StateHash);
        Assert.Equal(new[] { "accept_special_order" }, plan.Steps.Select(step => step.Kind));
        var queue = new ActionQueueCompiler().Compile(plan, terminal);
        AssertRetainsSelectedCandidate(plan, queue, new[] { prediction }, selected.CandidateId);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.accept_special_order", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("accept_special_order", Assert.Single(item.NormalizedCommand.Steps).StepType);
        Assert.Contains(item.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "quest_offer_fingerprint" && parameter.Value == "right-fingerprint");
        Assert.Contains(item.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "special_order_generation_seed" && parameter.Value == "222");
    }

    [Fact]
    public void OpeningBoardEndsThisPlanAndRequiresFreshMenuBeforeAnyOtherWork()
    {
        var snapshot = Snapshot(StateJson(61, false, false));
        var open = Assert.Single(new EventCandidateRanker().Rank(new(), Evaluate(snapshot)));
        var approach = Assert.Single(new EventCandidateRanker().Rank(new(), Evaluate(Snapshot(StateJson(58, false, false)))));
        var plan = new DailyPlanCompiler().Compile(new[] { open, approach }, snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("interact", step.Kind);
        Assert.Equal("pending", new ActionQueueCompiler().Compile(plan, snapshot).Status);
        step.Parameters = step.Parameters.Where(p => p.Name != "special_order_board_key").ToArray();
        var blocked = Assert.Single(new ActionQueueCompiler().Compile(plan, snapshot).Items);
        Assert.Contains("special_order_board_open_binding_mismatch", blocked.BlockingReasons);
    }

    [Theory]
    [InlineData("\"unlocked\":true", "\"unlocked\":false")]
    [InlineData("\"accepted_this_cycle\":false", "\"accepted_this_cycle\":true")]
    [InlineData("\"branch\":\"SpecialOrders\"", "\"branch\":\"SpecialOrdersPrizeTickets\"")]
    [InlineData("\"source_property\":\"Buildings.Action\"", "\"source_property\":\"Back.TouchAction\"")]
    [InlineData("\"action_tile_x\":61", "\"action_tile_x\":null")]
    [InlineData("\"action_raw\":\"SpecialOrders\"", "\"action_raw\":\"SpecialOrdersPrizeTickets\"")]
    [InlineData("\"stand_tile_x\":61", "\"stand_tile_x\":60")]
    public void StaleBoardRequestDoesNotBypassMapValidation(string from, string to)
    {
        var original = Snapshot(StateJson(61, false, false));
        var changed = Snapshot(StateJson(61, false, false).Replace(from, to, StringComparison.Ordinal));
        Assert.DoesNotContain(Evaluate(changed).Options.Single().EventCandidates,
            candidate => candidate.Kind == "special_order_board_open" && candidate.Available);
        var ranked = new EventCandidateRanker().Rank(new(), Evaluate(original));
        var stale = new DailyPlanCompiler().Compile(ranked, changed.StateHash);
        var item = Assert.Single(new ActionQueueCompiler().Compile(stale, changed).Items);
        Assert.Contains("special_order_board_open_binding_mismatch", item.BlockingReasons);
    }

    [Fact]
    public void AcceptedBoardTypeIsExcludedUpstream()
    {
        var snapshot = Snapshot(StateJson(playerX: 61, menuOpen: false, accepted: true));
        var candidate = Assert.Single(Evaluate(snapshot).Options.Single().EventCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("special_order_type_already_accepted_this_cycle", candidate.BlockReasons);
    }

    [Fact]
    public void BridgeCoversAllNativeBoardTokensAndRuntimeOnlyClicksNativeButton()
    {
        var bridge = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ProgressReadAdapter.SpecialOrderBoards.cs"));
        Assert.Contains("\"SpecialOrders\"", bridge, StringComparison.Ordinal);
        Assert.Contains("\"QiChallengeBoard\"", bridge, StringComparison.Ordinal);
        Assert.Contains("\"DesertMarlon\"", bridge, StringComparison.Ordinal);
        Assert.Contains("availableSpecialOrders", bridge, StringComparison.Ordinal);
        Assert.DoesNotContain("AddSpecialOrder", bridge, StringComparison.Ordinal);

        var runtime = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.SpecialOrderAcceptance.cs"));
        Assert.Contains("menu.receiveLeftClick", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain(".AddSpecialOrder(", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("acceptedSpecialOrderTypes.Add", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("specialOrders.Add", runtime, StringComparison.Ordinal);
    }

    private static void AssertStage(SnapshotEnvelope snapshot, string expectedCandidateKind, string expectedStepKind)
    {
        var availability = Evaluate(snapshot);
        var candidate = Assert.Single(availability.Options.Single().EventCandidates);
        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal(expectedCandidateKind, candidate.Kind);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal(new[] { expectedStepKind }, plan.Steps.Select(step => step.Kind));
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        AssertRetainsSelectedCandidate(plan, queue, ranked, candidate.CandidateId);
    }

    private static void AssertRetainsSelectedCandidate(
        SmallModelPlanEnvelope plan,
        ActionQueueEnvelope queue,
        PolicyEventCandidatePrediction[] ranked,
        string candidateId)
    {
        var ranking = JsonSerializer.SerializeToNode(new { ranked_event_candidates = ranked }, JsonOptions)!.AsObject();
        var compiled = JsonSerializer.SerializeToNode(queue, JsonOptions)!.AsObject();
        Assert.Equal(candidateId, SelectedQueueDecisionLease.CreateFromPlan(plan, ranking).CandidateAt(0).CandidateId);
        Assert.Equal(candidateId, SelectedQueueDecisionLease.Create(compiled, ranking).CandidateAt(0).CandidateId);
    }

    private static StardewAI.Contracts.Options.OptionAvailabilityEnvelope Evaluate(SnapshotEnvelope snapshot) =>
        new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "quest.accept_special_order" },
            includeExecutorCalibrationOptions: true);

    private static string StateJson(int playerX, bool menuOpen, bool accepted) => $$$"""
    {
      "player": {
        "location_id":{"value":"Town","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "tile_x":{"value":{{{playerX}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "tile_y":{"value":94,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "facing_direction":{"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "current_location": {
        "map":{"value":{"width":140,"height":120},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "route_context":{"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "locations": {
        "route_graph":{"value":{"edges":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "route_connectors":{"value":{"location_id":"Town","connectors":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "collision_grid":{"value":{"location_id":"Town","width":140,"height":120,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "route_action_branch_coverage":{"value":{"rows":[{"tile_x":61,"tile_y":93,"source_property":"Buildings.Action","raw_action":"SpecialOrders","branch":"SpecialOrders","route_training_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "quests": {
        "special_orders":{"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "accepted_special_order_types":{"value":{{{(accepted ? "[\"\"]" : "[]")}}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "special_order_boards":{"value":[{
          "board_type":"","location_id":"Town","action_token":"SpecialOrders","action_raw":"SpecialOrders",
          "action_tile_x":61,"action_tile_y":93,"stand_tile_x":61,"stand_tile_y":94,
          "unlocked":true,"accepted_this_cycle":{{{accepted.ToString().ToLowerInvariant()}}},"menu_open":{{{menuOpen.ToString().ToLowerInvariant()}}},"dialogue_ready_for_board":false,
          "offers":[
            {"selection_index":0,"selection_side":"left","offer_fingerprint":"left-fingerprint","order":{"quest_key":"Caroline","quest_name":"Island Ingredients","requester":"Caroline","order_type":"","generation_seed":111,"due_date":20,"duration":"Week"}},
            {"selection_index":1,"selection_side":"right","offer_fingerprint":"right-fingerprint","order":{"quest_key":"Robin","quest_name":"Robin's Project","requester":"Robin","order_type":"","generation_seed":222,"due_date":20,"duration":"Week"}}
          ],"status":"{{{(accepted ? "blocked" : "ready")}}}","blocked_diagnostics":[{{{(accepted ? "\"special_order_type_already_accepted_this_cycle\"" : string.Empty)}}}]
        }],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "menus": {"active_menu":{"value":{"is_open":{{{menuOpen.ToString().ToLowerInvariant()}}},"type":"{{{(menuOpen ? "SpecialOrdersBoard" : "none")}}}"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}}
    }
    """;

    private static SnapshotEnvelope Snapshot(string json)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, JsonOptions)!;
        return new SnapshotEnvelope
        {
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-08-11T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static string FindRepositoryFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
            directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Cannot find repository root."), Path.Combine(segments));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
