using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    private static void SetContactQuest(SnapshotEnvelope snapshot, string kind = "introduction")
    {
        AddQuestFields(snapshot, "Loved");
        if (kind == "gift")
        {
            var player = snapshot.State["player"].Deserialize<JsonObject>()!;
            player["inventory"]!["value"]![0]!["context_tags"] = new JsonArray("category_gem");
            snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        }
        else
        {
            var log = snapshot.State["quests"].Deserialize<JsonObject>()!;
            var (type, runtime) = kind switch
            {
                "delivery" => (3, "ItemDeliveryQuest"),
                "report" => (4, "SlayMonsterQuest"),
                _ => (5, "SocializeQuest")
            };
            log["special_orders"]!["value"] = new JsonArray();
            log["active_quests"]!["value"] = JsonSerializer.SerializeToNode(new[] { new
            {
                id = "contact", quest_type = type, runtime_type = runtime, daily_quest = false,
                accepted = false, destroy = false, completed = false, per_type_fields = kind switch
                {
                    "delivery" => (object)new { available = true, target_npc = "Abigail", item_id = "(O)66", target_count = 1 },
                    "report" => new { available = true, target_npc = "Abigail", monster_name = "Green Slime",
                        number_to_kill = 2, current_count = 2, target_count = 2 },
                    _ => new { available = true, total_to_greet = 28, who_to_greet = new[] { "Abigail", "Lewis" } }
                }
            } });
            snapshot.State["quests"] = JsonSerializer.SerializeToElement(log);
        }
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
    }

    private static SnapshotEnvelope QuestContactRoute(string kind, string? destination, string name = "Abigail")
    {
        var snapshot = CompleteSocialSnapshot(
            collisionValue: """{"location_id":"Town","width":20,"height":20,"notable_tiles":[]}""",
            routeConnectorsValue: """{"location_id":"Town","connectors":[{"kind":"warp","tile_x":12,"tile_y":10,"target_location":"Farm","target_x":4,"target_y":12,"resolved":true}]}""",
            routeGraphValue: """
            {"edges":[{"kind":"warp","from_location":"Town","from_x":12,"from_y":10,"target_location":"Farm","target_x":4,"target_y":12,"resolved":true},
             {"kind":"building_door","from_location":"Farm","from_x":6,"from_y":5,"target_location":"SeedShop","target_x":3,"target_y":9,"resolved":true}]}
            """);
        var npcs = snapshot.State["npcs"].Deserialize<JsonObject>()!;
        var rows = npcs["social_interaction"]!["value"]!.AsArray();
        if (destination is null) rows.Clear();
        else
        {
            rows[0]!["location_id"] = destination;
            rows[0]!["name"] = name;
        }
        snapshot.State["npcs"] = JsonSerializer.SerializeToElement(npcs);
        SetContactQuest(snapshot, kind);
        return snapshot;
    }

    [Theory]
    [InlineData("introduction")]
    [InlineData("delivery")]
    [InlineData("report")]
    [InlineData("gift")]
    public void QuestContactPreservesTheObservedDestinationBeyondTheNextHop(string kind)
    {
        var frame = QuestContactRoute(kind, "SeedShop");
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var normal = evaluator.Evaluate(frame, [kind == "gift" ? "social.gift_npc" : "social.talk_npc"]);
        var contact = Assert.Single(normal.Options[0].SocialCandidates, c => c.Available);
        Assert.Contains(contact.Parameters, p => p.Name == "continuation.target_location" && p.Value == "SeedShop");
        var options = evaluator.Evaluate(frame, ["quest.advance"]);
        var row = Assert.Single(options.Options[0].EventCandidates, c => c.Available);
        Assert.Equal("Town", row.LocationId);
        Assert.Contains(row.Parameters, p => p.Name == "target_location" && p.Value == "SeedShop");
        Assert.Contains(row.Parameters, p => p.Name == "expected_target_location" && p.Value == "Farm");
        Assert.Equal("SeedShop", Assert.Single(row.Parameters, p => p.Name == "continuation.target_location").Value);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), options), frame.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal("pending", queue.Status);
        var step = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", step.OptionId);
        string Bound(string key) => Assert.Single(step.NormalizedCommand.Parameters, p => p.Name == key).Value;
        Assert.Equal("Farm", Bound("expected_target_location"));
        Assert.Equal("SeedShop", Bound("continuation.target_location"));
        Assert.Equal("quest.advance", Bound("continuation.option_id"));
        Assert.Equal("Abigail", Bound("continuation.npc_name"));
        Assert.Equal(Assert.Single(row.Parameters, p => p.Name == "quest_candidate_id").Value, Bound("continuation.quest_candidate_id"));
        if (kind is "delivery" or "gift")
        {
            Assert.Equal("0", Bound("continuation.slot_index"));
            Assert.Equal("(O)66", Bound("continuation.qualified_item_id"));
        }
    }

    [Theory]
    [InlineData("Farm", "Abigail", true)]
    [InlineData("Farm", "Robin", false)]
    [InlineData("Unreachable", "Abigail", false)]
    [InlineData(null, "Abigail", false)]
    public void BoundQuestContactMustNotSynthesizeAnUnownedRoute(string? location, string name, bool reachable)
    {
        var frame = QuestContactRoute("introduction", location, name);
        var binding = new OptionAvailabilityCandidate { OptionId = "quest.advance", Parameters =
        [
            new() { Name = "continuation.option_id", Value = "quest.advance" },
            new() { Name = "continuation.quest_candidate_id", Value = "quest:contact:SocializeQuest" },
            new() { Name = "continuation.npc_name", Value = "Abigail" },
            new() { Name = "continuation.target_location", Value = "SeedShop" }
        ] };
        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(frame, [binding]).Options);
        Assert.Empty(option.SocialCandidates);
        Assert.Equal(reachable, option.EventCandidates.Any(c => c.Available));
        if (reachable)
            Assert.Contains(Assert.Single(option.EventCandidates).Parameters,
                p => p.Name == "continuation.target_location" && p.Value == location);
    }

    private static SnapshotEnvelope TowerRoute(string kind = "introduction", bool? letter = false,
        bool membership = false, bool allRooms = false, bool? statueGone = null, bool? nativeLock = null)
    {
        var frame = QuestContactRoute(kind, "WizardHouse");
        var locations = frame.State["locations"].Deserialize<JsonObject>()!;
        var edges = locations["route_graph"]!["value"]!["edges"]!.AsArray();
        edges[1] = JsonNode.Parse("""
            {"kind":"warp","from_location":"Farm","from_x":6,"from_y":5,"target_location":"Forest","target_x":2,"target_y":3,"resolved":true}
            """);
        var entrance = JsonNode.Parse("""
            {"kind":"locked_door_warp","from_location":"Forest","from_x":3,"from_y":4,
             "source_property":"Buildings.Action","target_location":"WizardHouse","target_x":8,"target_y":24,
             "resolved":true,"gate":{"has_town_key":true,"allowed_now":true,"allowed_on_capture_date":true}}
            """)!;
        if (nativeLock.HasValue) entrance["gate"]!["wizard_house_locked"] = nativeLock.Value;
        edges.Add(entrance);
        if (statueGone.HasValue)
        {
            foreach (var (from, to) in new[] { ("Farm", "Railroad"), ("Railroad", "WitchWarpCave"),
                ("WitchWarpCave", "WitchSwamp"), ("WitchSwamp", "WitchHut"),
                ("WitchHut", "WizardHouseBasement"), ("WizardHouseBasement", "WizardHouse") })
                edges.Add(JsonSerializer.SerializeToNode(new { kind = "warp", from_location = from,
                    from_x = 5, from_y = 6, target_location = to, target_x = 3, target_y = 9, resolved = true }));
            locations["dark_talisman_access"] = JsonSerializer.SerializeToNode(new { status = "available",
                value = new { projection_status = "complete_locked_base_1.6.15_native_contract",
                    railroad_statue = new { identity_exact = true, location_loaded = true, gone = statueGone } } });
        }
        frame.State["locations"] = JsonSerializer.SerializeToElement(locations);
        var world = frame.State["world_progress"].Deserialize<JsonObject>()!;
        world["community_center"]!["value"] = JsonSerializer.SerializeToNode(new { joja_membership_received = membership,
                lifecycle = new { projection_status = "complete_locked_base_1.6.15", wizard_letter_received = letter,
                    wizard_letter_pending = letter == false, all_area_completion_mails_received = allRooms } });
        frame.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        frame.StateHash = SnapshotHash.ComputeStateHash(frame.State);
        return frame;
    }

    [Theory]
    [InlineData("introduction")]
    [InlineData("gift")]
    [InlineData("delivery")]
    [InlineData("report")]
    public void TowerEntryCannotBePurchasedWithTimeOrATownKey(string kind)
    {
        var frame = TowerRoute(kind);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var action = kind == "gift" ? "social.gift_npc" : "social.talk_npc";
        var blocked = Assert.Single(evaluator.Evaluate(frame, [action]).Options[0].SocialCandidates);
        Assert.False(blocked.Available);
        Assert.False(blocked.AllowedToday);
        Assert.Contains("social_cross_map_route_gate_unavailable_on_capture_date", blocked.BlockReasons);
        var quest = evaluator.Evaluate(frame, ["quest.advance"]);
        Assert.DoesNotContain(quest.Options[0].EventCandidates, c => c.Available);
        var binding = new OptionAvailabilityCandidate { OptionId = action, Parameters =
        [
            new() { Name = "continuation.option_id", Value = action },
            new() { Name = "continuation.npc_name", Value = "Abigail" },
            new() { Name = "continuation.target_location", Value = "WizardHouse" }
        ] };
        Assert.DoesNotContain(evaluator.Evaluate(frame, [binding]).Options[0].SocialCandidates, c => c.Available);
    }

    [Theory]
    [InlineData(true, false, false, null, null, true)]
    [InlineData(false, true, false, null, null, true)]
    [InlineData(false, false, true, null, null, true)]
    [InlineData(null, false, false, null, null, true)]
    [InlineData(null, false, false, null, true, false)]
    [InlineData(false, false, false, null, false, true)]
    [InlineData(false, false, false, false, null, false)]
    [InlineData(false, false, false, true, null, true)]
    public void TowerRouteRespectsNativeEvidenceAndIndependentEntrances(
        bool? letter, bool membership, bool rooms, bool? gone, bool? nativeLock, bool expected)
    {
        var frame = TowerRoute("introduction", letter, membership, rooms, gone, nativeLock);
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var contact = Assert.Single(evaluator.Evaluate(frame, ["social.talk_npc"]).Options[0].SocialCandidates);
        Assert.Equal(expected, contact.Available);
        var quest = evaluator.Evaluate(frame, ["quest.advance"]);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), quest), frame.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, frame);
        Assert.Equal(expected, queue.Items.Any(s => s.OptionId == "executor.traverse_connector"));
    }

    [Fact]
    public void RemoteNpcWithoutTransparentRouteIsBlockedForTalk()
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"friendship_row_exists\":true,\"friendship_points\":250,\"talked_to_today\":false,\"expected_talk_friendship_delta\":20,\"expected_talk_friendship_delta_complete\":true,\"expected_talk_friendship_points_after\":270,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var snapshot = CompleteSocialSnapshot(socialInteractionValue: remoteSocial);

        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "social.talk_npc" });
        var option = Assert.Single(availability.Options);
        var candidate = Assert.Single(option.SocialCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("social_cross_map_route_unavailable", candidate.BlockReasons);
        Assert.DoesNotContain("social_npc_not_in_player_location", candidate.BlockReasons);
        Assert.DoesNotContain(candidate.Parameters, p => p.Name == "stand_tile_x" && !string.IsNullOrEmpty(p.Value));
        Assert.DoesNotContain(candidate.Parameters, p => p.Name == "stand_tile_y" && !string.IsNullOrEmpty(p.Value));
    }

    [Fact]
    public void RemoteNpcWithoutTransparentRouteIsBlockedForGift()
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"friendship_row_exists\":true,\"friendship_points\":250,\"talked_to_today\":false,\"expected_talk_friendship_delta\":20,\"expected_talk_friendship_delta_complete\":true,\"expected_talk_friendship_points_after\":270,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var snapshot = CompleteSocialSnapshot(socialInteractionValue: remoteSocial);

        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "social.gift_npc" });
        var option = Assert.Single(availability.Options);
        var candidate = Assert.Single(option.SocialCandidates);
        Assert.False(candidate.Available);
        Assert.Contains("social_cross_map_route_unavailable", candidate.BlockReasons);
        Assert.DoesNotContain("social_npc_not_in_player_location", candidate.BlockReasons);
        Assert.DoesNotContain(candidate.Parameters, p => p.Name == "stand_tile_x" && !string.IsNullOrEmpty(p.Value));
        Assert.DoesNotContain(candidate.Parameters, p => p.Name == "stand_tile_y" && !string.IsNullOrEmpty(p.Value));
    }

    [Theory]
    [InlineData(false, false, "")]
    [InlineData(false, true, "Farm")]
    [InlineData(true, false, "Beach")]
    [InlineData(null, false, "Beach")]
    public void SocialRoutePreflightOnlyExcludesKnownDateBlockedEdges(
        bool? allowedOnCaptureDate, bool alternate, string expectedFirstHop)
    {
        var npc = JsonNode.Parse("""
            [{"name":"Abigail","display_name":"Abigail","master_data_present":true,
              "gift_taste_master_data_present":true,"current_instance_loaded":true,"location_id":"SeedShop",
              "tile_x":10,"tile_y":10,"facing_direction":2,"is_villager":true,"simple_non_villager_npc":false,
              "is_invisible":false,"is_sleeping":false,"has_controller":false,"is_busy":false,
              "schedule_loaded":true,"can_socialize":true,"can_socialize_complete":true,
              "can_receive_gifts":true,"can_receive_gifts_complete":true,"friendship_row_exists":true,
              "friendship_points":250,"talked_to_today":false,"expected_talk_friendship_delta":20,
              "expected_talk_friendship_delta_complete":true,"expected_talk_friendship_points_after":270,"is_birthday":false,
              "current_route_window_complete":true}]
            """)!;
        var graph = JsonNode.Parse("""
            {"edges":[
              {"kind":"warp","from_location":"Town","from_x":19,"from_y":10,
                "target_location":"Beach","target_x":1,"target_y":2,"resolved":true},
              {"kind":"locked_door_warp","from_location":"Beach","from_x":2,"from_y":2,
                "target_location":"SeedShop","target_x":3,"target_y":9,"resolved":true,
                "gate":{"allowed_now":false}}
            ]}
            """)!;
        graph["edges"]![1]!["gate"]!["allowed_on_capture_date"] = JsonValue.Create(allowedOnCaptureDate);
        if (alternate)
        {
            var alternateEdges = JsonNode.Parse("""
                [
                  {"kind":"warp","from_location":"Town","from_x":0,"from_y":10,
                    "target_location":"Farm","target_x":4,"target_y":12,"resolved":true},
                  {"kind":"warp","from_location":"Farm","from_x":4,"from_y":13,
                    "target_location":"BusStop","target_x":5,"target_y":14,"resolved":true},
                  {"kind":"warp","from_location":"BusStop","from_x":5,"from_y":15,
                    "target_location":"SeedShop","target_x":3,"target_y":9,"resolved":true}
                ]
                """)!.AsArray();
            foreach (var edge in alternateEdges)
                graph["edges"]!.AsArray().Add(edge!.DeepClone());
        }
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: npc.ToJsonString(),
            routeConnectorsValue: """
                {"location_id":"Town","connectors":[
                  {"kind":"warp","tile_x":19,"tile_y":10,"target_location":"Beach","target_x":1,"target_y":2,"resolved":true},
                  {"kind":"warp","tile_x":0,"tile_y":10,"target_location":"Farm","target_x":4,"target_y":12,"resolved":true}
                ]}
                """,
            routeGraphValue: graph.ToJsonString(),
            currentTime: 620);
        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "social.talk_npc" }).Options).SocialCandidates);
        if (expectedFirstHop.Length == 0)
        {
            Assert.False(candidate.Available);
            Assert.False(candidate.AllowedToday);
            Assert.Contains("social_cross_map_route_gate_unavailable_on_capture_date", candidate.BlockReasons);
        }
        else
        {
            Assert.True(candidate.Available, string.Join(",", candidate.BlockReasons));
            Assert.Contains(candidate.Parameters, p => p.Name == "expected_target_location" && p.Value == expectedFirstHop);
        }
    }

    [Fact]
    public void RemoteTalkCandidateCompilesOneTransparentConnectorThenReplans()
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"friendship_row_exists\":true,\"friendship_points\":250,\"talked_to_today\":false,\"expected_talk_friendship_delta\":20,\"expected_talk_friendship_delta_complete\":true,\"expected_talk_friendship_points_after\":270,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: remoteSocial,
            collisionValue: "{\"location_id\":\"Town\",\"width\":20,\"height\":20,\"notable_tiles\":[]}",
            routeConnectorsValue: "{\"location_id\":\"Town\",\"connectors\":[{\"kind\":\"warp\",\"tile_x\":12,\"tile_y\":10,\"target_location\":\"Farm\",\"target_x\":4,\"target_y\":12,\"resolved\":true}]}",
            routeGraphValue: "{\"edges\":[{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":12,\"from_y\":10,\"target_location\":\"Farm\",\"target_x\":4,\"target_y\":12,\"resolved\":true},{\"kind\":\"building_door\",\"from_location\":\"Farm\",\"from_x\":6,\"from_y\":5,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true}]}");

        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "social.talk_npc" })
            .Options);
        var candidate = Assert.Single(option.SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal("Town", candidate.LocationId);
        Assert.Equal(12, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        Assert.True(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.option_id" && parameter.Value == "social.talk_npc");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.target_location" && parameter.Value == "SeedShop");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "social_route.remaining_connector_count" && parameter.Value == "2");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "social_route.future_schedule_projection" && parameter.Value == "not_used");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "npc_name" && parameter.Value == "Abigail");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "friendship_points_before" && parameter.Value == "250");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_friendship_delta" && parameter.Value == "20");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_friendship_points_after" && parameter.Value == "270");
        Assert.DoesNotContain(candidate.Parameters, parameter => parameter.Name == "stand_tile_x" && !string.IsNullOrWhiteSpace(parameter.Value));

        var plan = new StardewAI.Core.Training.DailyPlanCompiler().Compile(
            new[] { ToPrediction(candidate, "social.talk_npc") },
            snapshot.StateHash);
        var step = Assert.Single(plan.Steps);
        Assert.Equal("traverse_connector", step.Kind);
        Assert.Contains(step.Parameters, parameter => parameter.Name == "expected_target_location" && parameter.Value == "Farm");
        Assert.Contains(step.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
        Assert.Contains(step.Parameters, parameter => parameter.Name == "continuation.target_location" && parameter.Value == "SeedShop");
        Assert.Contains(step.ExpectedEffects, effect => effect == "fresh_snapshot_replan_required=true");

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.traverse_connector", item.OptionId);
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "continuation.target_location" && parameter.Value == "SeedShop");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    public void RemoteTalkAtClosedDoorDefersSameNpcWithOneRollingWait(int unrelatedTargets)
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var villagers = JsonNode.Parse(remoteSocial)!.AsArray();
        for (var i = 0; i < unrelatedTargets; i++)
        {
            var otherNpc = villagers[0]!.DeepClone();
            otherNpc["name"] = $"Aardvark{i:D2}";
            otherNpc["display_name"] = $"Aardvark{i:D2}";
            villagers.Add(otherNpc);
        }
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: villagers.ToJsonString(),
            routeConnectorsValue: "{\"location_id\":\"Town\",\"connectors\":[{\"kind\":\"locked_door_warp\",\"tile_x\":11,\"tile_y\":10,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true},{\"kind\":\"warp\",\"tile_x\":19,\"tile_y\":10,\"target_location\":\"Beach\",\"target_x\":1,\"target_y\":1,\"resolved\":true}]}",
            routeGraphValue: "{\"edges\":[{\"kind\":\"locked_door_warp\",\"from_location\":\"Town\",\"from_x\":11,\"from_y\":10,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":19,\"from_y\":10,\"target_location\":\"Beach\",\"target_x\":1,\"target_y\":1,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"Beach\",\"from_x\":2,\"from_y\":2,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true}]}",
            routeGateContextValue: "{\"location_id\":\"Town\",\"action_gates\":[{\"kind\":\"locked_door_warp\",\"tile_x\":11,\"tile_y\":10,\"target_location\":\"SeedShop\",\"open_time\":900,\"effective_open_time\":900,\"close_time\":1700,\"festival_closed\":false,\"seed_shop_wednesday_closed\":false,\"friendship_allowed\":true,\"green_rain_override\":false,\"allowed_now\":false,\"unresolved_reason\":null}]}",
            currentTime: 620);

        const string optionId = "social.talk_npc";
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var unbound = Assert.Single(evaluator.Evaluate(snapshot, new[] { optionId }).Options).SocialCandidates;
        EventCandidate candidate;
        if (unrelatedTargets == 0)
        {
            candidate = Assert.Single(unbound);
        }
        else
        {
            Assert.Equal(64, unbound.Length);
            Assert.DoesNotContain(unbound, row => row.CandidateId.Contains(":Abigail:", StringComparison.Ordinal));
            var binding = new OptionAvailabilityCandidate
            {
                OptionId = optionId,
                Parameters = new[]
                {
                    new SmallModelActionParameter { Name = "continuation.option_id", Value = optionId },
                    new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                    new SmallModelActionParameter { Name = "continuation.target_location", Value = "SeedShop" }
                }
            };
            var rebound = Assert.Single(evaluator.Evaluate(snapshot, new[] { binding }).Options).SocialCandidates;
            Assert.Equal(64, rebound.Length);
            candidate = Assert.Single(rebound, row => row.CandidateId.Contains(":Abigail:", StringComparison.Ordinal));
            Assert.Equal(unbound.Take(63).Select(row => row.CandidateId),
                rebound.Where(row => !ReferenceEquals(row, candidate)).Select(row => row.CandidateId));
        }

        Assert.False(candidate.Available);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(900, candidate.NextOpenTime);
        Assert.Equal(11, candidate.TileX);
        Assert.Equal(9600, candidate.WaitCost);
        Assert.Contains("route_gate_not_open_yet", candidate.GateReasons);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");

        var plan = new StardewAI.Core.Training.DailyPlanCompiler().Compile(
            new[] { ToPrediction(candidate, "social.talk_npc") },
            snapshot.StateHash);
        var wait = Assert.Single(plan.Steps);
        Assert.Equal("wait_ticks", wait.Kind);
        Assert.Equal(600, wait.WaitTicks);
        Assert.Contains(wait.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.Equal("pending", queue.Status);
        var item = Assert.Single(queue.Items);
        Assert.Equal("executor.wait_ticks", item.OptionId);
        Assert.Contains(item.NormalizedCommand.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
    }

    [Fact]
    public void BoundTalkContinuationRoutesToLastObservedLocationWhenNpcInstanceUnloads()
    {
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: "[]",
            routeConnectorsValue: "{\"location_id\":\"Town\",\"connectors\":[{\"kind\":\"door\",\"tile_x\":null,\"tile_y\":null,\"target_location\":\"Unknown\",\"resolved\":false},{\"kind\":\"warp\",\"tile_x\":20,\"tile_y\":10,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true}]}",
            routeGraphValue: "{\"edges\":[{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":20,\"from_y\":10,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":9,\"resolved\":true}]}" );
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters = new[]
            {
                new SmallModelActionParameter { Name = "continuation.option_id", Value = "social.talk_npc" },
                new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                new SmallModelActionParameter { Name = "continuation.target_location", Value = "SeedShop" }
            }
        };

        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { binding })
            .Options);
        var candidate = Assert.Single(option.SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Equal("route_connector_tile", candidate.Kind);
        Assert.Equal(20, candidate.TileX);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "social_route.position_source" && parameter.Value == "continuation.last_observed_current_loaded_instance");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "social_route.future_schedule_projection" && parameter.Value == "not_used");
    }

    [Fact]
    public void BoundTalkContinuationWaitsWhenCurrentNpcIsTemporarilyUnreachable()
    {
        var collision = "{\"width\":20,\"height\":20,\"notable_tiles\":[{\"tile_x\":9,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":11,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":9,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":11,\"collision_blocked\":true}]}";
        var snapshot = CompleteSocialSnapshot(collisionValue: collision);
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters = new[]
            {
                new SmallModelActionParameter { Name = "continuation.option_id", Value = "social.talk_npc" },
                new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                new SmallModelActionParameter { Name = "continuation.target_location", Value = "Town" }
            }
        };

        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { binding })
            .Options).SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Equal("social_continuation_retry_wait", candidate.Kind);
        Assert.Equal("current_loaded_social_target_temporarily_unreachable_retry", candidate.AvailabilityClass);
        Assert.Contains("social_no_reachable_adjacent_stand_tile", candidate.GateReasons);
        Assert.Empty(candidate.BlockReasons);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.retry_count" &&
            parameter.Value == "1");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.retry_game_time" &&
            parameter.Value == "900");

        var plan = new StardewAI.Core.Training.DailyPlanCompiler().Compile(
            new[] { ToPrediction(candidate, "social.talk_npc") },
            snapshot.StateHash);
        var wait = Assert.Single(plan.Steps);
        Assert.Equal("wait_ticks", wait.Kind);
        Assert.Equal(600, wait.WaitTicks);
        Assert.Contains(wait.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");
    }

    [Fact]
    public void BoundTalkContinuationStopsRetryingWhenGameTimeDidNotAdvance()
    {
        var collision = "{\"width\":20,\"height\":20,\"notable_tiles\":[{\"tile_x\":9,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":11,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":9,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":11,\"collision_blocked\":true}]}";
        var snapshot = CompleteSocialSnapshot(
            collisionValue: collision,
            currentTime: 900);
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters = new[]
            {
                new SmallModelActionParameter { Name = "continuation.option_id", Value = "social.talk_npc" },
                new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                new SmallModelActionParameter { Name = "continuation.target_location", Value = "Town" },
                new SmallModelActionParameter { Name = "continuation.retry_count", Value = "1" },
                new SmallModelActionParameter { Name = "continuation.retry_game_time", Value = "900" }
            }
        };

        var candidate = Assert.Single(Assert.Single(
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(snapshot, new[] { binding })
                .Options).SocialCandidates);

        Assert.False(candidate.Available);
        Assert.Equal(
            "social_continuation_retry_exhausted",
            candidate.AvailabilityClass);
        Assert.Contains(
            "social_continuation_game_time_not_advancing",
            candidate.BlockReasons);
    }

    [Fact]
    public void BoundTalkContinuationCarriesRetryForwardWhenGameTimeAdvances()
    {
        var collision = "{\"width\":20,\"height\":20,\"notable_tiles\":[{\"tile_x\":9,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":11,\"tile_y\":10,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":9,\"collision_blocked\":true},{\"tile_x\":10,\"tile_y\":11,\"collision_blocked\":true}]}";
        var snapshot = CompleteSocialSnapshot(
            collisionValue: collision,
            currentTime: 910);
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters = new[]
            {
                new SmallModelActionParameter { Name = "continuation.option_id", Value = "social.talk_npc" },
                new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                new SmallModelActionParameter { Name = "continuation.target_location", Value = "Town" },
                new SmallModelActionParameter { Name = "continuation.retry_count", Value = "1" },
                new SmallModelActionParameter { Name = "continuation.retry_game_time", Value = "900" }
            }
        };

        var candidate = Assert.Single(Assert.Single(
            new CandidateOptionAvailabilityEvaluator()
                .Evaluate(snapshot, new[] { binding })
                .Options).SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.retry_count" &&
            parameter.Value == "2");
        Assert.Contains(candidate.Parameters, parameter =>
            parameter.Name == "continuation.retry_game_time" &&
            parameter.Value == "910");
    }

    [Fact]
    public void BoundTalkContinuationClosesDialogueMenuBeforeRetryingNpc()
    {
        var snapshot = CompleteSocialSnapshot(
            activeMenuValue: "{\"is_open\":true,\"type\":\"DialogueBox\",\"last_question_key\":null,\"is_sleep_prompt\":false,\"event_up\":false,\"dialogue_is_question\":false,\"dialogue_response_count\":0,\"dialogue_transitioning\":false,\"dialogue_character_present\":false,\"dialogue_speaker_name\":null}");
        var binding = new OptionAvailabilityCandidate
        {
            OptionId = "social.talk_npc",
            Parameters = new[]
            {
                new SmallModelActionParameter { Name = "continuation.option_id", Value = "social.talk_npc" },
                new SmallModelActionParameter { Name = "continuation.npc_name", Value = "Abigail" },
                new SmallModelActionParameter { Name = "continuation.target_location", Value = "Town" }
            }
        };

        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { binding })
            .Options).SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Equal("recovery_close_menu", candidate.Kind);
        Assert.Equal("social_continuation_menu_recovery", candidate.AvailabilityClass);
        Assert.Contains("social_menu_must_be_clear", candidate.GateReasons);

        var plan = new StardewAI.Core.Training.DailyPlanCompiler().Compile(
            new[] { ToPrediction(candidate, "social.talk_npc") },
            snapshot.StateHash);
        var close = Assert.Single(plan.Steps);
        Assert.Equal("close_menu", close.Kind);
        Assert.Contains(close.Parameters, parameter => parameter.Name == "continuation.npc_name" && parameter.Value == "Abigail");

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        Assert.True(queue.Status == "pending", string.Join(",", queue.CompilerDiagnostics.Concat(queue.Items.SelectMany(item => item.BlockingReasons))));
        Assert.Equal("executor.close_menu", Assert.Single(queue.Items).OptionId);
    }

    [Theory]
    [InlineData(830, null)]
    [InlineData(930, null)]
    [InlineData(830, "introduction")]
    [InlineData(930, "introduction")]
    [InlineData(930, "delivery")]
    [InlineData(930, "report")]
    [InlineData(930, "gift")]
    public void ScheduledDepartureOnlyVetoesPlannedRemoteVisitNotContactOnSite(int departure, string? quest)
    {
        var npc = JsonNode.Parse(CompleteSocialSnapshot().State["npcs"]
            .GetProperty("social_interaction").GetProperty("value").GetRawText())!;
        var schedule = JsonNode.Parse(CompleteSocialSnapshot().State["npcs"].GetProperty("schedules").GetRawText())!;
        schedule["value"]![0]!["entries"] = new JsonArray(new JsonObject
            { ["time"] = departure, ["target_location_name"] = "OtherMap" });
        SmallModelPlanEnvelope Plan(bool local, bool planned)
        {
            npc[0]!["location_id"] = local ? "Town" : "Destination";
            var snapshot = CompleteSocialSnapshot(socialInteractionValue: npc.ToJsonString(), scheduleField: schedule.ToJsonString(),
                routeConnectorsValue: """{"location_id":"Town","connectors":[{"kind":"warp","tile_x":12,"tile_y":10,"target_location":"Hall","target_x":4,"target_y":12,"resolved":true}]}""",
                routeGraphValue: """
                    {"edges":[
                      {"kind":"warp","from_location":"Town","from_x":12,"from_y":10,"target_location":"Hall","target_x":4,"target_y":12,"resolved":true},
                      {"kind":"building_door","from_location":"Hall","from_x":6,"from_y":5,"target_location":"Destination","target_x":3,"target_y":9,"resolved":true}]}
                    """);
            if (quest is not null) SetContactQuest(snapshot, quest);
            var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, [quest is null ? "social.talk_npc" : "quest.advance"]);
            var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability, "grandpa.maximum_21");
            return new DailyPlanCompiler().CompileJointRequest(new DailyPlanCompileRequest
            {
                StateHash = snapshot.StateHash, UseJointCalendar = true, PlanDayClose = planned, RankedEventCandidates = ranked
            }, snapshot, 900, 480, 270);
        }
        Assert.Equal("traverse_connector", Assert.Single(Plan(false, false).Steps).Kind);
        var conflict = Plan(false, true);
        Assert.Empty(conflict.Steps);
        Assert.Contains("projected_social_schedule_conflict", Assert.Single(conflict.CandidateAudit).Reasons);
        Assert.Contains(Plan(true, true).Steps, step => step.Kind == (quest is null ? "social_interact" : "quest_npc_interact"));
    }

    [Fact]
    public void ProjectedDoorUsesFirstLiveGateAndOnlyItsVerifiedTimeOverride()
    {
        var social = JsonNode.Parse(CompleteSocialSnapshot().State["npcs"]
            .GetProperty("social_interaction").GetProperty("value").GetRawText())!;
        social[0]!["location_id"] = "Destination";
        PolicyEventCandidatePrediction Rank(bool unrestricted)
        {
            var source = CompleteSocialSnapshot(socialInteractionValue: social.ToJsonString(),
                routeConnectorsValue: """{"location_id":"Town","connectors":[{"kind":"locked_door_warp","tile_x":11,"tile_y":10,"target_location":"Destination","target_x":3,"target_y":9,"resolved":true}]}""",
                routeGraphValue: """{"edges":[{"kind":"locked_door_warp","from_location":"Town","from_x":11,"from_y":10,"target_location":"Destination","target_x":3,"target_y":9,"resolved":true}]}""",
                routeGateContextValue: JsonSerializer.Serialize(new { location_id = "Town", has_town_key = true, action_gates = new[]
                {
                    new { kind = "locked_door_warp", tile_x = 11, tile_y = 10, target_location = "Destination",
                        open_time = 900, close_time = 1200, effective_close_time = 1000, allowed_now = true,
                        allowed_on_capture_date = true, time_unrestricted_on_capture_date = unrestricted }
                }}));
            var option = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(source, ["social.talk_npc"]).Options);
            return ToPrediction(Assert.Single(option.SocialCandidates), "social.talk_npc");
        }
        SmallModelPlanEnvelope Plan(int start, PolicyEventCandidatePrediction row) =>
            new DailyPlanCompiler().CompileWithJointCalendar([row], "source", start, availableMinutes: 300);
        var gate = Rank(false);
        var cost = Assert.Single(Plan(900, gate).CandidateAudit).CandidateMinutes;
        var cutoff = 60 - cost;
        Assert.InRange(cutoff, 1, 59);
        Assert.Single(Plan(900 + cutoff - 1, gate).Steps);
        Assert.Empty(Plan(900 + cutoff, gate).Steps);
        Assert.Single(Plan(900 + cutoff, Rank(true)).Steps);
    }

    [Fact]
    public void ProjectedDoorChecksEverySocialHopAtPassageNotAtTripEnd()
    {
        var social = JsonNode.Parse(CompleteSocialSnapshot().State["npcs"]
            .GetProperty("social_interaction").GetProperty("value").GetRawText())!;
        social[0]!["location_id"] = "Destination";
        var graph = JsonNode.Parse("""
            {"edges":[
              {"kind":"warp","from_location":"Town","from_x":12,"from_y":10,"target_location":"Hall","target_x":4,"target_y":12,"resolved":true},
              {"kind":"locked_door_warp","from_location":"Hall","from_x":6,"from_y":5,"target_location":"Lobby","target_x":3,"target_y":9,"resolved":true},
              {"kind":"locked_door_warp","from_location":"Lobby","from_x":4,"from_y":9,"target_location":"Destination","target_x":2,"target_y":3,"resolved":true}]}
            """)!;
        var edges = graph["edges"]!.AsArray();
        SmallModelPlanEnvelope Plan()
        {
            var source = CompleteSocialSnapshot(socialInteractionValue: social.ToJsonString(),
                routeConnectorsValue: """{"location_id":"Town","connectors":[{"kind":"warp","tile_x":12,"tile_y":10,"target_location":"Hall","target_x":4,"target_y":12,"resolved":true}]}""",
                routeGraphValue: graph.ToJsonString());
            var option = Assert.Single(new CandidateOptionAvailabilityEvaluator().Evaluate(source, ["social.talk_npc"]).Options);
            var route = ToPrediction(Assert.Single(option.SocialCandidates), "social.talk_npc");
            return new DailyPlanCompiler().CompileWithJointCalendar([route], source.StateHash, 900, availableMinutes: 600);
        }
        var first = Assert.Single(Plan().CandidateAudit).CandidateMinutes;
        // To Hall's exit: 9 Manhattan tiles, less one stand tile and plus detour allowance.
        var second = first + GameClockBudgetPolicy.TicksToGameMinutes(ConnectorRouteExecutionBudgetPolicy.EstimatedTicks(8));
        int At(int offset) => GameClockBudgetPolicy.AddClockMinutes(900, offset);
        JsonNode Door(int open, int close, bool unrestricted = false) => new JsonObject
        {
            ["effective_open_time"] = open, ["close_time"] = close, ["allowed_on_capture_date"] = true,
            ["allowed_now"] = unrestricted || open <= 900, ["time_unrestricted_on_capture_date"] = unrestricted
        };
        edges[1]!["gate"] = Door(At(second), At(second + 1));
        Assert.Single(Plan().Steps);
        edges[1]!["gate"] = Door(At(second + 1), 2100);
        Assert.Empty(Plan().Steps);
        edges[1]!["gate"] = Door(900, At(second));
        Assert.Empty(Plan().Steps);
        edges[1]!["gate"] = Door(900, At(second), unrestricted: true);
        Assert.Single(Plan().Steps);
        edges[2]!["gate"] = Door(900, At(second + 1));
        Assert.Empty(Plan().Steps);
    }

    [Fact]
    public void RemoteTalkPrefersExecutableFirstConnectorOverShorterUnavailableRoute()
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"friendship_row_exists\":true,\"friendship_points\":250,\"talked_to_today\":false,\"expected_talk_friendship_delta\":20,\"expected_talk_friendship_delta_complete\":true,\"expected_talk_friendship_points_after\":270,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: remoteSocial,
            collisionValue: "{\"location_id\":\"Town\",\"width\":20,\"height\":20,\"notable_tiles\":[]}",
            routeConnectorsValue: "{\"location_id\":\"Town\",\"connectors\":[{\"kind\":\"warp\",\"tile_x\":13,\"tile_y\":10,\"target_location\":\"B\",\"target_x\":2,\"target_y\":2,\"resolved\":true}]}",
            routeGraphValue: "{\"edges\":[{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":12,\"from_y\":10,\"target_location\":\"A\",\"target_x\":1,\"target_y\":1,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"A\",\"from_x\":2,\"from_y\":2,\"target_location\":\"SeedShop\",\"target_x\":3,\"target_y\":3,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":13,\"from_y\":10,\"target_location\":\"B\",\"target_x\":2,\"target_y\":2,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"B\",\"from_x\":3,\"from_y\":3,\"target_location\":\"C\",\"target_x\":4,\"target_y\":4,\"resolved\":true},{\"kind\":\"warp\",\"from_location\":\"C\",\"from_x\":5,\"from_y\":5,\"target_location\":\"SeedShop\",\"target_x\":6,\"target_y\":6,\"resolved\":true}]}");

        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "social.talk_npc" })
            .Options).SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Equal(13, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_target_location" && parameter.Value == "B");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "social_route.remaining_connector_count" && parameter.Value == "3");
    }

    [Fact]
    public void RemoteGiftRoutePreservesExactGiftContinuation()
    {
        var remoteSocial = "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"SeedShop\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: remoteSocial,
            collisionValue: "{\"location_id\":\"Town\",\"width\":20,\"height\":20,\"notable_tiles\":[]}",
            routeConnectorsValue: "{\"location_id\":\"Town\",\"connectors\":[{\"kind\":\"warp\",\"tile_x\":12,\"tile_y\":10,\"target_location\":\"SeedShop\",\"target_x\":4,\"target_y\":12,\"resolved\":true}]}",
            routeGraphValue: "{\"edges\":[{\"kind\":\"warp\",\"from_location\":\"Town\",\"from_x\":12,\"from_y\":10,\"target_location\":\"SeedShop\",\"target_x\":4,\"target_y\":12,\"resolved\":true}]}");

        var candidate = Assert.Single(Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "social.gift_npc" })
            .Options).SocialCandidates);

        Assert.True(candidate.Available);
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.option_id" && parameter.Value == "social.gift_npc");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.slot_index" && parameter.Value == "0");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "continuation.qualified_item_id" && parameter.Value == "(O)66");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "friendship_points_before" && parameter.Value == "250");
        Assert.Contains(candidate.Parameters, parameter => parameter.Name == "expected_friendship_delta" && parameter.Value == "80");
    }

    [Fact]
    public void GiftCandidateCapKeepsAvailableCurrentLocationCandidateAheadOfRemoteDiagnostics()
    {
        var remoteNpcs = Enumerable.Range(0, 65).Select(index => new
        {
            name = $"Remote{index:D3}",
            display_name = $"Remote{index:D3}",
            master_data_present = true,
            gift_taste_master_data_present = true,
            current_instance_loaded = true,
            location_id = "AnimalShop",
            tile_x = 10,
            tile_y = 10,
            facing_direction = 2,
            is_villager = true,
            simple_non_villager_npc = false,
            is_invisible = false,
            is_sleeping = false,
            has_controller = false,
            is_busy = false,
            schedule_loaded = true,
            can_socialize = true,
            can_socialize_complete = true,
            can_receive_gifts = true,
            can_receive_gifts_complete = true,
            is_birthday = false,
            current_route_window_complete = true
        });
        var currentNpc = new
        {
            name = "Abigail",
            display_name = "Abigail",
            master_data_present = true,
            gift_taste_master_data_present = true,
            current_instance_loaded = true,
            location_id = "Town",
            tile_x = 10,
            tile_y = 10,
            facing_direction = 2,
            is_villager = true,
            simple_non_villager_npc = false,
            is_invisible = false,
            is_sleeping = false,
            has_controller = false,
            is_busy = false,
            schedule_loaded = true,
            can_socialize = true,
            can_socialize_complete = true,
            can_receive_gifts = true,
            can_receive_gifts_complete = true,
            is_birthday = false,
            current_route_window_complete = true
        };
        var snapshot = CompleteSocialSnapshot(
            socialInteractionValue: JsonSerializer.Serialize(remoteNpcs.Append(currentNpc), JsonOptions));

        var option = Assert.Single(new CandidateOptionAvailabilityEvaluator()
            .Evaluate(snapshot, new[] { "social.gift_npc" })
            .Options);

        Assert.Equal(64, option.SocialCandidates.Length);
        var available = Assert.Single(option.SocialCandidates.Where(candidate => candidate.Available));
        Assert.Contains(available.Parameters, parameter => parameter.Name == "npc_name" && parameter.Value == "Abigail");
        Assert.DoesNotContain("no_available_social_current_state_candidates", option.BlockingReasons);
    }

    private static SnapshotEnvelope CompleteSocialSnapshot(
        string? socialInteractionValue = null,
        string? friendshipValue = null,
        string? inventoryValue = null,
        string? giftTasteField = null,
        string? scheduleField = null,
        string? collisionValue = null,
        string? routeActionCoverageValue = null,
        string? routeConnectorsValue = null,
        string? routeGraphValue = null,
        string? routeGateContextValue = null,
        string? activeMenuValue = null,
        int currentTime = 900,
        int playerTileX = 8,
        int playerTileY = 10,
        bool playerMarriedOrRoommate = false,
        bool playerEngaged = false,
        int farmhouseUpgradeLevel = 0)
    {
        socialInteractionValue ??= "[{\"name\":\"Abigail\",\"display_name\":\"Abigail\",\"master_data_present\":true,\"gift_taste_master_data_present\":true,\"current_instance_loaded\":true,\"location_id\":\"Town\",\"tile_x\":10,\"tile_y\":10,\"facing_direction\":2,\"is_villager\":true,\"simple_non_villager_npc\":false,\"is_invisible\":false,\"is_sleeping\":false,\"has_controller\":false,\"is_busy\":false,\"schedule_loaded\":true,\"can_socialize\":true,\"can_socialize_complete\":true,\"can_receive_gifts\":true,\"can_receive_gifts_complete\":true,\"friendship_row_exists\":true,\"friendship_points\":250,\"talked_to_today\":false,\"expected_talk_friendship_delta\":20,\"expected_talk_friendship_delta_complete\":true,\"expected_talk_friendship_points_after\":270,\"is_birthday\":false,\"current_route_window_complete\":true}]";
        friendshipValue ??= "[{\"npc_name\":\"Abigail\",\"points\":250,\"heart_level\":1,\"gifts_this_week\":0,\"gifts_today\":0,\"talked_to_today\":false,\"is_divorced\":false}]";
        inventoryValue ??= "[{\"slot_index\":0,\"item_id\":\"66\",\"qualified_item_id\":\"(O)66\",\"display_name\":\"Amethyst\",\"stack\":1,\"quality\":0,\"maximum_stack_size\":999,\"is_object\":true,\"object_quest_item\":false,\"object_big_craftable\":false,\"is_furniture\":false,\"is_wallpaper\":false,\"protected_from_auto_sell\":false,\"can_be_given_as_gift\":true,\"base_tag_not_giftable\":false,\"context_tags\":[],\"is_empty\":false}]";
        giftTasteField ??= "{\"value\":[{\"npc_name\":\"Abigail\",\"slot_index\":0,\"qualified_item_id\":\"(O)66\",\"quality\":0,\"taste\":\"love\",\"expected_friendship_delta\":\"80\",\"expected_friendship_delta_complete\":true,\"complete\":true}],\"status\":\"available\",\"source\":{\"kind\":\"test\",\"path\":\"test\"},\"adapter\":\"test\",\"read_at_tick\":1,\"confidence\":1}";
        scheduleField ??= "{\"value\":[{\"name\":\"Abigail\",\"schedule_key\":\"spring\",\"follow_schedule\":true,\"ignore_schedule_today\":false,\"schedule_loaded\":true,\"entries\":[]}],\"status\":\"available\",\"source\":{\"kind\":\"test\",\"path\":\"test\"},\"adapter\":\"test\",\"read_at_tick\":1,\"confidence\":1}";
        collisionValue ??= "{\"width\":20,\"height\":20,\"notable_tiles\":[]}";
        routeActionCoverageValue ??= "{\"rows\":[]}";
        routeConnectorsValue ??= "{\"location_id\":\"Town\",\"connectors\":[]}";
        routeGraphValue ??= "{\"edges\":[]}";
        routeGateContextValue ??= "{\"location_id\":\"Town\",\"action_gates\":[]}";
        activeMenuValue ??= "{\"is_open\":false,\"type\":\"none\"}";

        return Snapshot("""
        {
            "player": {
            "location_id": {"value":"Town","status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_x": {"value":PLAYER_TILE_X,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "tile_y": {"value":PLAYER_TILE_Y,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":INVENTORY_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"spouse": {"value":"","status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"married_or_roommate": {"value":PLAYER_MARRIED_OR_ROOMMATE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"engaged": {"value":PLAYER_ENGAGED,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"farmhouse_upgrade_level": {"value":FARMHOUSE_UPGRADE_LEVEL,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
            ,"active_dialogue_events": {"value":[],"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "time": {"value":CURRENT_TIME,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "year": {"value":2,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "is_green_rain": {"value":false,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "npcs": {
            "social_interaction": {"value":SOCIAL_INTERACTION_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "friendships": {"value":FRIENDSHIP_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "schedules": SCHEDULE_FIELD,
            "gift_tastes": GIFT_TASTE_FIELD
          },
          "menus": {
            "active_menu": {"value":ACTIVE_MENU_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "sleep_prompt_context": {"value":{"prompt_open":false},"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "locations": {
            "collision_grid": {"value":COLLISION_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_action_branch_coverage": {"value":ROUTE_ACTION_COVERAGE_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_connectors": {"value":ROUTE_CONNECTORS_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_gate_context": {"value":ROUTE_GATE_CONTEXT_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "route_graph": {"value":ROUTE_GRAPH_VALUE,"status":"available","source":{"kind":"test","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """
        .Replace("SOCIAL_INTERACTION_VALUE", socialInteractionValue)
        .Replace("FRIENDSHIP_VALUE", friendshipValue)
        .Replace("INVENTORY_VALUE", inventoryValue)
        .Replace("GIFT_TASTE_FIELD", giftTasteField)
        .Replace("SCHEDULE_FIELD", scheduleField)
        .Replace("COLLISION_VALUE", collisionValue)
        .Replace("ROUTE_ACTION_COVERAGE_VALUE", routeActionCoverageValue)
        .Replace("ROUTE_CONNECTORS_VALUE", routeConnectorsValue)
        .Replace("ROUTE_GATE_CONTEXT_VALUE", routeGateContextValue)
        .Replace("ACTIVE_MENU_VALUE", activeMenuValue)
        .Replace("ROUTE_GRAPH_VALUE", routeGraphValue)
        .Replace("CURRENT_TIME", currentTime.ToString())
        .Replace("PLAYER_TILE_X", playerTileX.ToString())
        .Replace("PLAYER_TILE_Y", playerTileY.ToString())
        .Replace("PLAYER_MARRIED_OR_ROOMMATE", playerMarriedOrRoommate.ToString().ToLowerInvariant())
        .Replace("PLAYER_ENGAGED", playerEngaged.ToString().ToLowerInvariant())
        .Replace("FARMHOUSE_UPGRADE_LEVEL", farmhouseUpgradeLevel.ToString()));
    }

    private static SmallModelActionEnvelope Request(string stateHash, string optionId)
    {
        return new SmallModelActionEnvelope
        {
            ModelOutputId = "model.social.test",
            SourceModel = "test",
            StateHash = stateHash,
            GoalId = "goal.social.test",
            ExecutionMode = "training_singleplayer",
            Actor = new ActionActorRef
            {
                ActorId = "training_farmer.test",
                ActorType = "training_farmer",
                ControlSurface = "training_sandbox"
            },
            Actions = new[]
            {
                new SmallModelAction
                {
                    ActionId = "action.social.test",
                    OptionId = optionId,
                    Rationale = "test"
                }
            }
        };
    }

    private static SnapshotEnvelope Snapshot(string stateJson)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stateJson, JsonOptions)!;
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-05T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);}
