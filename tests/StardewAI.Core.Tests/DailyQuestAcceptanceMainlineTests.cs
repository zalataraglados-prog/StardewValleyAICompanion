using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class DailyQuestAcceptanceMainlineTests
{
    [Fact]
    public void DailyQuestUsesRollingApproachThenNativeBoardAcceptance()
    {
        var approachSnapshot = Snapshot(StateJson(playerX: 40, canAccept: true));
        var approach = Evaluate(approachSnapshot);
        var approachCandidate = Assert.Single(approach.Options.Single().EventCandidates);
        Assert.True(approachCandidate.Available, string.Join(";", approachCandidate.BlockReasons));
        Assert.Equal("daily_quest_board_approach", approachCandidate.Kind);
        var approachPlan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), approach),
            approachSnapshot.StateHash);
        Assert.Equal(new[] { "move_to_tile" }, approachPlan.Steps.Select(step => step.Kind));

        var terminalSnapshot = Snapshot(StateJson(playerX: 42, canAccept: true));
        var terminal = Evaluate(terminalSnapshot);
        var terminalCandidate = Assert.Single(terminal.Options.Single().EventCandidates);
        Assert.True(terminalCandidate.Available, string.Join(";", terminalCandidate.BlockReasons));
        Assert.Equal("accept_daily_quest", terminalCandidate.Kind);

        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), terminal),
            terminalSnapshot.StateHash);
        Assert.Equal(new[] { "interact", "accept_daily_quest" }, plan.Steps.Select(step => step.Kind));

        var queue = new ActionQueueCompiler().Compile(plan, terminalSnapshot);
        Assert.True(
            queue.Status == "pending",
            string.Join(";", queue.Items.Select(item =>
                item.OptionId + ":missing=" + string.Join(",", item.MissingStateFactors) +
                ":blocked=" + string.Join(",", item.BlockingReasons))));
        Assert.All(queue.Items, item => Assert.Contains(item.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "precondition" && parameter.Value == "candidate_id:" + terminalCandidate.CandidateId));
        var nativeAccept = Assert.Single(queue.Items.Where(item =>
            item.OptionId == "executor.accept_daily_quest"));
        Assert.Empty(nativeAccept.BlockingReasons);
        Assert.Equal("accept_daily_quest", Assert.Single(nativeAccept.NormalizedCommand.Steps).StepType);
        Assert.Contains(nativeAccept.NormalizedCommand.Parameters, parameter =>
            parameter.Name == "quest_offer_fingerprint" && parameter.Value == "fixture-fingerprint");
    }

    [Theory]
    [InlineData("calendar")]
    [InlineData("disagree")]
    [InlineData("offerChanged")]
    [InlineData("duplicate")]
    [InlineData("map")]
    [InlineData("source")]
    [InlineData("stand")]
    [InlineData("accepted")]
    [InlineData("missing")]
    [InlineData("fingerprint")]
    [InlineData("generic")]
    [InlineData("secondIdentity")]
    [InlineData("questType")]
    public void DailyBoardRejectsUnboundOrStaleOpen(string scenario)
    {
        var state = JsonNode.Parse(StateJson(42, true))!;
        var original = Snapshot(state.ToJsonString());
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), Evaluate(original)), original.StateHash);
        var open = plan.Steps[0];
        var coverage = state["locations"]!["route_action_branch_coverage"]!["value"]!;
        var rows = coverage["rows"]!.AsArray();
        var offer = state["quests"]!["daily_quest_offer"]!["value"]!;
        switch (scenario)
        {
            case "disagree": open.Parameters.Single(p => p.Name == "target_tile_y").Value = "53"; break;
            case "calendar": rows[0]!["raw_action"] = "Billboard 2"; break;
            case "offerChanged": offer["board_action_raw"] = "Billboard 2"; break;
            case "duplicate": rows.Add(rows[0]!.DeepClone()); break;
            case "map": coverage["location_id"] = "Forest"; break;
            case "source": rows[0]!["source_property"] = "Back.TouchAction"; break;
            case "stand": offer["stand_tile_x"] = 43; break;
            case "accepted": offer["accepted_daily_quest"] = true; break;
            case "missing": rows.Clear(); break;
            case "fingerprint": offer["offer_fingerprint"] = "changed"; break;
            case "generic": open.Parameters = open.Parameters.Where(p => !p.Name.StartsWith("quest_", StringComparison.Ordinal)).ToArray(); break;
            case "secondIdentity": open.Parameters = open.Parameters.Append(open.Parameters.Single(p => p.Name == "quest_offer_fingerprint")).ToArray(); break;
            case "questType": offer["quest"]!["runtime_type"] = "Other"; break;
        }
        var frame = Snapshot(state.ToJsonString());
        plan.StateHash = frame.StateHash;
        var result = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal("blocked", result.Items[0].Status);
        Assert.NotEmpty(result.Items[0].BlockingReasons);
    }

    [Theory]
    [InlineData("accepted", true)]
    [InlineData("calendar", false)]
    [InlineData("unaccepted", false)]
    [InlineData("unknown_mode", false)]
    [InlineData("unknown_acceptance", false)]
    [InlineData("missing_details", false)]
    [InlineData("wrong_menu", false)]
    public void MandatoryRecoveryClosesOnlyAnAcceptedDailyBoard(string scenario, bool close)
    {
        var state = JsonNode.Parse(StateJson(42, canAccept: scenario == "unaccepted"))!;
        var menu = state["menus"]!;
        menu["active_menu"]!["value"] = JsonNode.Parse("""{"is_open":true,"type":"Billboard"}""");
        menu["sleep_prompt_context"] = JsonNode.Parse("""{"value":{},"status":"available"}""");
        state["player"]!["energy"] = JsonNode.Parse("""{"value":150,"status":"available"}""");
        state["current_location"]!["home_context"] = JsonNode.Parse("""{"value":{},"status":"available"}""");
        state["time"] = JsonNode.Parse("""{"time":{"value":1600,"status":"available"}}""");
        if (scenario != "missing_details")
        {
            var details = new JsonObject { ["kind"] = scenario == "wrong_menu" ? "game_menu" : "billboard" };
            if (scenario != "unknown_mode")
                details["daily_quest_board"] = scenario != "calendar";
            if (scenario != "unknown_acceptance")
                details["accepted_daily_quest"] = scenario != "unaccepted";
            menu["menu_specific_state"] = new JsonObject { ["value"] = details, ["status"] = "available" };
        }
        var snapshot = Snapshot(state.ToJsonString());
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            ["recovery.stabilize_day"], includeExecutorCalibrationOptions: true);
        var ranking = StageOneMandatoryMenuRecovery.BuildRanking(availability, "goal.grandpa_max_score_year3");
        var selected = StageOneMandatoryMenuRecovery.TrySelect(ranking);
        if (!close)
        {
            Assert.Null(selected);
            return;
        }
        Assert.NotNull(selected);
        var plan = new DailyPlanCompiler().Compile([selected], snapshot.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.close_menu", Assert.Single(queue.Items).OptionId);
    }

    [Fact]
    public void AlreadyAcceptedDailyQuestIsExcludedUpstream()
    {
        var snapshot = Snapshot(StateJson(playerX: 42, canAccept: false));
        var candidate = Assert.Single(Evaluate(snapshot).Options.Single().EventCandidates);

        Assert.False(candidate.Available);
        Assert.Contains("daily_quest_already_accepted_today", candidate.BlockReasons);
        Assert.Contains("daily_quest_native_can_accept_false", candidate.BlockReasons);
    }

    [Fact]
    public void BridgeScansLiveBoardAndRuntimeOnlyUsesNativeAcceptClick()
    {
        var bridge = File.ReadAllText(FindRepositoryFile(
            "src", "StardewAI.TransparentBridge", "Adapters", "ProgressReadAdapter.DailyQuest.cs"));
        Assert.Contains("Game1.questOfTheDay", bridge, StringComparison.Ordinal);
        Assert.Contains("Game1.CanAcceptDailyQuest()", bridge, StringComparison.Ordinal);
        Assert.Contains("doesTileHaveProperty", bridge, StringComparison.Ordinal);
        Assert.Contains("\"Billboard\"", bridge, StringComparison.Ordinal);
        Assert.Contains("\"3\"", bridge, StringComparison.Ordinal);
        Assert.DoesNotContain("42, 56", bridge, StringComparison.Ordinal);

        var runtime = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.DailyQuestAcceptance.cs"));
        Assert.Contains("menu.receiveLeftClick", runtime, StringComparison.Ordinal);
        Assert.Contains("Game1.CanAcceptDailyQuest()", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("quest.accepted.Value = true", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("quest.daysLeft.Value = 2", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("questLog.Add", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("acceptedDailyQuest.Value =", runtime, StringComparison.Ordinal);
    }

    private static StardewAI.Contracts.Options.OptionAvailabilityEnvelope Evaluate(
        SnapshotEnvelope snapshot) =>
        new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "quest.accept_daily" },
            includeExecutorCalibrationOptions: true);

    internal static string StateJson(int playerX, bool canAccept) => $$"""
    {
      "player": {
        "location_id":{"value":"Town","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "tile_x":{"value":{{playerX}},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "tile_y":{"value":57,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
        ,"facing_direction":{"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "current_location": {
        "route_context":{"value":{},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "locations": {
        "route_graph":{"value":{"edges":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "route_connectors":{"value":{"location_id":"Town","connectors":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "collision_grid":{"value":{"location_id":"Town","width":100,"height":100,"notable_tiles":[]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
        "route_action_branch_coverage":{"value":{"location_id":"Town","rows":[{"tile_x":42,"tile_y":56,"source_property":"Buildings.Action","raw_action":"Billboard 3","branch":"Billboard","route_training_blocked":true}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "quests": {
        "daily_quest_offer":{"value":{"available":true,"can_accept":{{canAccept.ToString().ToLowerInvariant()}},"accepted_daily_quest":{{(!canAccept).ToString().ToLowerInvariant()}},"offer_fingerprint":"fixture-fingerprint","quest":{"id":"fixture-daily","title":"Help Wanted","description":"Bring wood.","current_objective":"Bring wood.","runtime_type":"ItemDeliveryQuest"},"board_location_id":"Town","board_action_tile_x":42,"board_action_tile_y":56,"board_action_raw":"Billboard 3","stand_tile_x":42,"stand_tile_y":57,"menu_clear":true,"status":"{{(canAccept ? "ready" : "blocked")}}","blocked_diagnostics":[{{(canAccept ? string.Empty : "\"daily_quest_already_accepted_today\"")}}]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      },
      "menus": {
        "active_menu":{"value":{"is_open":false,"type":"none"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
      }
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
        while (directory is not null &&
            !File.Exists(Path.Combine(directory.FullName, "StardewValleyAICompanion.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Cannot find repository root."),
            Path.Combine(segments));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
