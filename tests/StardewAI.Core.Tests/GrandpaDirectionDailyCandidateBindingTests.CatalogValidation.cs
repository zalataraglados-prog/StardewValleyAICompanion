using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.Training;
using StardewAI.Core.WorldModel;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Fact]
    public void All11DirectionsExistInCatalogAndCorrespondToAdapter()
    {
        var snapshot = GrandpaSnapshot();
        var worldModel = new WorldModelProjector().Project(snapshot, "grandpa_max_score_year3", "training_singleplayer");
        var report = new GrandpaEvaluationGoalEvaluator().Evaluate(worldModel);
        var sample = new GrandpaTrainingSampleAdapter().Build(worldModel, report);

        var catalogIds = GrandpaDirectionCatalog.Entries
            .Select(e => e.DirectionId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var adapterIds = sample.CandidateDirections
            .Select(c => c.DirectionId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(catalogIds, adapterIds);

        foreach (var adapterDir in sample.CandidateDirections)
        {
            var catalogEntry = GrandpaDirectionCatalog.Entries
                .First(e => e.DirectionId == adapterDir.DirectionId);
            Assert.False(string.IsNullOrWhiteSpace(catalogEntry.BindingRuleId));
        }
    }

    [Fact]
    public void DirectionMetadataAndCriteriaAreSourcedFromUnifiedCatalog()
    {
        var snapshot = GrandpaSnapshot();
        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = Array.Empty<PolicyEventCandidatePrediction>()
        }, snapshot);

        Assert.True(result.DirectionKnown);
        Assert.False(result.DirectionBlocked);
        Assert.True(result.DirectionPriorityScore > 0);
        Assert.True(result.PotentialPoints > 0);
        Assert.Equal("economy", result.DirectionDomain);
        Assert.Equal("Increase total money earned", result.DirectionLabel);
        Assert.Equal("grandpa.money", result.FeedbackKey);
        Assert.NotEmpty(result.RelatedFactorIds);

        var catalog = GrandpaDirectionCatalog.Entries.Single(entry => entry.DirectionId == "earn_money");
        Assert.Equal(catalog.Domain, result.DirectionDomain);
        Assert.Equal(catalog.Label, result.DirectionLabel);
        Assert.Equal(catalog.FeedbackKey, result.FeedbackKey);
        Assert.Equal(catalog.CriterionIds.OrderBy(value => value), result.RelatedFactorIds.OrderBy(value => value));
    }

    [Fact]
    public void UnifiedCatalogCoversEveryGrandpaCriterionExactlyOncePerDirection()
    {
        var criteria = GrandpaDirectionCatalog.Entries
            .SelectMany(entry => entry.CriterionIds)
            .ToArray();

        Assert.Equal(19, criteria.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(19, criteria.Length);
        Assert.All(GrandpaDirectionCatalog.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.ProgressionFamilyId));
            Assert.False(string.IsNullOrWhiteSpace(entry.Domain));
            Assert.False(string.IsNullOrWhiteSpace(entry.Label));
            Assert.False(string.IsNullOrWhiteSpace(entry.FeedbackKey));
            Assert.False(string.IsNullOrWhiteSpace(entry.EffectiveGoalId));
            Assert.False(string.IsNullOrWhiteSpace(entry.DemandFamily));
            Assert.NotEmpty(entry.CriterionIds);
        });
    }

    [Fact]
    public void BindSingleCandidateIsReadyNotFull()
    {
        var snapshot = GrandpaSnapshot();
        var candidate = new PolicyEventCandidatePrediction
        {
            CandidateId = "sell:item:1:0",
            OptionId = "economy.sell_items",
            Kind = "sell_shop_item",
            Available = true,
            AllowedNow = true,
            AllowedToday = true,
            TimelineStatus = "ready_now"
        };

        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = new[] { candidate }
        }, snapshot);

        Assert.Equal("ready", result.BindingStatus);
        Assert.Equal("ready", result.BindingCoverageStatus);
        Assert.Single(result.BoundCandidates);
    }

    [Fact]
    public void BindClonesCandidateArraysToPreventAliasing()
    {
        var snapshot = GrandpaSnapshot();
        var original = new PolicyEventCandidatePrediction
        {
            CandidateId = "sell:item:1:0",
            OptionId = "economy.sell_items",
            Kind = "sell_shop_item",
            Available = true,
            AllowedNow = true,
            AllowedToday = true,
            TimelineStatus = "ready_now",
            Parameters = new[]
            {
                Parameter("p1", "v1")
            },
            GateReasons = new[] { "g1" },
            TimelineReasons = new[] { "t1" }
        };

        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = new[] { original }
        }, snapshot);

        Assert.Equal("ready", result.BindingStatus);
        var bound = result.BoundCandidates[0];

        Assert.NotSame(original.Parameters, bound.Parameters);
        Assert.NotSame(original.GateReasons, bound.GateReasons);
        Assert.NotSame(original.BlockReasons, bound.BlockReasons);
        Assert.NotSame(original.TimelineReasons, bound.TimelineReasons);
    }

    [Fact]
    public void BindMarriageAndHouseUpgradeAcceptsOnlyTypedFarmhouseAxisCandidate()
    {
        var snapshot = GrandpaSnapshot();
        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "marriage_and_house_upgrade",
            RankedCandidates = new[]
            {
                new PolicyEventCandidatePrediction
                {
                    CandidateId = "farmhouse-upgrade:farmhouse_level_1",
                    OptionId = "housing.advance_farmhouse",
                    Kind = "purchase_farmhouse_upgrade",
                    Available = true,
                    AllowedNow = true,
                    AllowedToday = true,
                    TimelineStatus = "ready_now"
                }
            }
        }, snapshot);

        Assert.Equal("ready", result.BindingStatus);
        Assert.Equal("ready", result.BindingCoverageStatus);
        Assert.Equal("housing.advance_farmhouse", Assert.Single(result.BoundCandidates).OptionId);
        Assert.Empty(result.MissingTransparentFields);
        Assert.Empty(result.MissingCapabilities);
    }

    [Fact]
    public void BindMarriageAndHouseUpgradeRejectsLevelThreeExpansionCandidate()
    {
        var snapshot = GrandpaSnapshot();
        var result = new GrandpaDirectionDailyCandidateBinding().Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "marriage_and_house_upgrade",
            RankedCandidates = new[]
            {
                new PolicyEventCandidatePrediction
                {
                    CandidateId = "farmhouse-upgrade:farmhouse_level_3",
                    OptionId = "housing.advance_farmhouse",
                    Kind = "purchase_farmhouse_expansion",
                    Available = true,
                    AllowedNow = true,
                    AllowedToday = true,
                    TimelineStatus = "ready_now"
                }
            }
        }, snapshot);

        Assert.Equal("blocked", result.BindingStatus);
        Assert.Contains("no_current_permitted_candidate", result.BlockReasons);
    }

    [Fact]
    public void BindCommunityCenterDonationWhenTransparentRouteAllowsIt()
    {
        var snapshot = GrandpaSnapshot();
        var state = snapshot.State.ToDictionary(pair => pair.Key, pair => pair.Value);
        var worldProgressJson = state["world_progress"].GetRawText().Replace(
            "\"location_accessible\":false,\"completed\":false",
            "\"location_accessible\":false,\"completed\":false,\"route_state\":\"undecided\"",
            StringComparison.Ordinal);
        state["world_progress"] = JsonSerializer.Deserialize<JsonElement>(worldProgressJson, JsonOptions);
        snapshot = SnapshotFromState(state);

        var result = new GrandpaDirectionDailyCandidateBinding().Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "complete_community_center",
            RankedCandidates = new[]
            {
                new PolicyEventCandidatePrediction
                {
                    CandidateId = "community-center-donate:0:1:0",
                    OptionId = "community_center.donate_bundle_items",
                    Kind = "donate_community_center_item",
                    Available = true,
                    AllowedNow = true,
                    AllowedToday = true,
                    TimelineStatus = "ready_now"
                }
            }
        }, snapshot);

        Assert.Equal("ready", result.BindingStatus);
        Assert.Equal("grandpa.direct.complete_community_center", result.BindingRuleId);
        Assert.True(result.Audit.CcJojaRouteCommitmentResolved);
        Assert.Single(result.BoundCandidates);
    }

    [Fact]
    public void BindCommunityCenterReportsUnresolvedRouteCommitment()
    {
        var snapshot = GrandpaSnapshot();
        var binding = new GrandpaDirectionDailyCandidateBinding();

        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "complete_community_center"
        }, snapshot);

        Assert.Equal("blocked", result.BindingStatus);
        Assert.Contains("cc_joja_route_commitment_unavailable", result.BlockReasons);
        Assert.False(result.Audit.CcJojaRouteCommitmentResolved);
    }

    [Fact]
    public void BindProvidesRejectionDetailForBlockedCandidate()
    {
        var snapshot = GrandpaSnapshot();
        var blockedCandidate = new PolicyEventCandidatePrediction
        {
            CandidateId = "sell:blocked:1",
            OptionId = "economy.sell_items",
            Kind = "sell_shop_item",
            Available = true,
            AllowedNow = true,
            AllowedToday = true,
            TimelineStatus = "blocked"
        };

        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = new[] { blockedCandidate }
        }, snapshot);

        Assert.Contains(result.BlockReasons, r => r.Contains("candidate_blocked_timeline:"));
    }

    [Fact]
    public void BindRejectsCandidateWithBlockReasonsEvenWhenTimelineNotBlocked()
    {
        var snapshot = GrandpaSnapshot();
        var candidateWithBlockReasons = new PolicyEventCandidatePrediction
        {
            CandidateId = "sell:has_block_reasons",
            OptionId = "economy.sell_items",
            Kind = "sell_shop_item",
            Available = true,
            AllowedNow = true,
            AllowedToday = true,
            TimelineStatus = "ready_now",
            BlockReasons = new[] { "item_not_found_in_inventory" }
        };

        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = new[] { candidateWithBlockReasons }
        }, snapshot);

        Assert.Equal("blocked", result.BindingStatus);
        Assert.Contains(result.BlockReasons, r => r.Contains("candidate_has_block_reasons:"));
    }

    [Fact]
    public void BindPreservesCandidateIdScoreRankExpectedRewardAndActions()
    {
        var snapshot = GrandpaSnapshot();
        var original = new PolicyEventCandidatePrediction
        {
            CandidateId = "sell:preserved:3:0",
            OptionId = "economy.sell_items",
            Kind = "sell_shop_item",
            Rank = 3,
            Score = 1.75,
            ExpectedReward = 0.95,
            Available = true,
            AllowedNow = true,
            AllowedToday = true,
            TimelineStatus = "ready_now",
            ItemId = "Parsnip",
            QualifiedItemId = "(O)24",
            LocationId = "Farm",
            Quantity = 1,
            TotalValue = 35,
            Parameters = new[]
            {
                Parameter("source_kind", "inventory_sale")
            }
        };

        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = "earn_money",
            RankedCandidates = new[] { original }
        }, snapshot);

        Assert.Equal("ready", result.BindingStatus);
        var bound = result.BoundCandidates[0];
        Assert.Equal("sell:preserved:3:0", bound.CandidateId);
        Assert.Equal(3, bound.Rank);
        Assert.Equal(1.75, bound.Score);
        Assert.Equal(0.95, bound.ExpectedReward);
        Assert.Equal("economy.sell_items", bound.OptionId);
        Assert.Equal("sell_shop_item", bound.Kind);
        Assert.Equal("Parsnip", bound.ItemId);
        Assert.Equal("(O)24", bound.QualifiedItemId);
        Assert.Equal("Farm", bound.LocationId);
        Assert.Equal(1, bound.Quantity);
        Assert.Equal(35, bound.TotalValue);
    }

    internal static SnapshotEnvelope GrandpaSnapshot(
        bool withUnplantedSeedInventory = false,
        bool withExistingCrop = false)
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""
        {
          "identity": {
            "save_id": {"value":"test-save","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "player_id": {"value":"test-player","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "year": {"value":1,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "season": {"value":"spring","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "day": {"value":1,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "time": {"value":600,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "weather": {"value":"sunny","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "money": {"value":500,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "total_money_earned": {"value":10000,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "level": {"value":1,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "has_skull_key": {"value":false,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "has_rusty_key": {"value":false,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "married_or_roommate": {"value":false,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "farmhouse_upgrade_level": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "active_object_qualified_id": {"value":"","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "crops": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "grandpa_score": {"value":0,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "achievements": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "community_center": {"value":{"location_accessible":false,"completed":false},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "joja_membership": {"value":false,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "fish_collection_progress": {"value":{"eligible_species_count":2,"caught_eligible_species_count":1,"missing_species_count":1,"completion_ratio":0.5,"complete":false,"items":[{"item_id":"128","qualified_item_id":"(O)128","display_name":"Pufferfish","caught":true,"caught_count":1,"max_size":36},{"item_id":"136","qualified_item_id":"(O)136","display_name":"Largemouth Bass","caught":false,"caught_count":0,"max_size":0}],"missing_item_ids":["136"]},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "npcs": {
            "grandpa_friendship_progress": {"value":{"threshold_points":1975,"maximum_points":999999,"romance_only":false,"eligible_villager_count":1,"qualifying_count":0,"eligible_villager_rows":[{"native_iteration_index":0,"npc_name":"Abigail","runtime_type":"StardewValley.NPC","is_villager":true,"event_actor":false,"friendship_points":null,"qualifies":false}],"projection_status":"complete_live_native_iteration"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "friendships": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "mail_received": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":null,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "transport": {
            "event_stream_websocket": {"value":"ws://localhost/test","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """, JsonOptions)!;
        if (withUnplantedSeedInventory)
        {
            var player = JsonNode.Parse(state["player"].GetRawText())!
                .AsObject();
            player["seed_inventory"] = JsonNode.Parse("""
                {
                  "value":[{
                    "slot_index":5,
                    "item_id":"472",
                    "qualified_item_id":"(O)472",
                    "display_name":"Parsnip Seeds",
                    "stack":15,
                    "quality":0,
                    "category":-74,
                    "seed_id":"472",
                    "crop_catalog_match":true
                  }],
                  "status":"available",
                  "source":{"kind":"game_object","path":"test"},
                  "adapter":"test",
                  "read_at_tick":1,
                  "confidence":1
                }
                """);
            state["player"] = JsonSerializer.Deserialize<JsonElement>(
                player.ToJsonString(),
                JsonOptions);
        }

        if (withExistingCrop)
        {
            var farm = JsonNode.Parse(state["farm"].GetRawText())!
                .AsObject();
            farm["crops"] = JsonNode.Parse("""
                {
                  "value":[{
                    "location_id":"Farm",
                    "tile_x":10,
                    "tile_y":10,
                    "seed_id":"472",
                    "current_phase":0,
                    "day_of_current_phase":0
                  }],
                  "status":"available",
                  "source":{"kind":"game_object","path":"test"},
                  "adapter":"test",
                  "read_at_tick":1,
                  "confidence":1
                }
                """);
            state["farm"] = JsonSerializer.Deserialize<JsonElement>(
                farm.ToJsonString(),
                JsonOptions);
        }

        return SnapshotFromState(state);
    }

    private static SnapshotEnvelope TargetCompleteSnapshot()
    {
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""
        {
          "identity": {
            "save_id": {"value":"test-save","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "player_id": {"value":"test-player","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "time": {
            "year": {"value":3,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "season": {"value":"spring","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "day": {"value":1,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "time": {"value":600,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "weather": {"value":"sunny","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "player": {
            "location_id": {"value":"Farm","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "money": {"value":500,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "total_money_earned": {"value":1200000,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "energy": {"value":270,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "inventory": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "level": {"value":25,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "has_skull_key": {"value":true,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "has_rusty_key": {"value":true,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "married_or_roommate": {"value":true,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "farmhouse_upgrade_level": {"value":2,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "active_object_qualified_id": {"value":"","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "farm": {
            "crops": {"value":[],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "grandpa_score": {"value":4,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "shipping_bins": {"value":[{"days_of_construction_left":0,"player_within_shipping_range":true,"tile_x":68,"tile_y":15,"tile_width":2,"tile_height":1}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "world_progress": {
            "achievements": {"value":[5,26,34],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "community_center": {"value":{"location_accessible":true,"completed":true},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "joja_membership": {"value":true,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "shipping_collection": {"value":{"status":"available"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "npcs": {
            "grandpa_friendship_progress": {"value":{"threshold_points":1975,"maximum_points":999999,"romance_only":false,"qualifying_count":10,"projection_status":"complete_live_native_iteration"},"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1},
            "friendships": {"value":[{"npc":"A","points":2500},{"npc":"B","points":2500},{"npc":"C","points":2500},{"npc":"D","points":2500},{"npc":"E","points":2500},{"npc":"F","points":2500},{"npc":"G","points":2500},{"npc":"H","points":2500},{"npc":"I","points":2500},{"npc":"J","points":2500}],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "quests": {
            "mail_received": {"value":["petLoveMessage"],"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "menus": {
            "active_menu": {"value":null,"status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          },
          "transport": {
            "event_stream_websocket": {"value":"ws://localhost/test","status":"available","source":{"kind":"game_object","path":"test"},"adapter":"test","read_at_tick":1,"confidence":1}
          }
        }
        """, JsonOptions)!;
        return SnapshotFromState(state);
    }

    private static SnapshotEnvelope SnapshotFromState(Dictionary<string, JsonElement> state)
    {
        return new SnapshotEnvelope
        {
            SchemaVersion = "snapshot.v1",
            StateHash = SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-07-14T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static SmallModelActionParameter Parameter(string name, string value) => new()
    {
        Name = name,
        Value = value
    };

    private static ActionActorRef Actor()
    {
        return new ActionActorRef
        {
            ActorId = "training_farmer.main",
            ActorType = "training_farmer",
            ControlSurface = "training_sandbox"
        };
    }

}
