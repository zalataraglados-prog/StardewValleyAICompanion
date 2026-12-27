using System.Text.Json;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed class SpringOnionHarvestMainlineTests
{
    [Fact]
    public void HighLevelCandidateSelectsOnlyExactNativeSpringOnionsAndReusesCropHarvestQueue()
    {
        var spec = new StardewAI.Core.OptionRegistry.OptionRegistry()
            .GetRequired("foraging.harvest_spring_onions");
        Assert.Contains(
            "vanilla_1_6_current_location_crops",
            spec.RequiredFactPolicy.DefaultRule.AllowedAdapterIds);
        Assert.Equal(new[] { "EVD-335" }, spec.RuntimeEvidenceIds);
        Assert.Equal(OptionRuntimeStatus.RuntimeVerified, spec.RuntimeStatus);
        Assert.Equal(OptionTrainingEligibility.Eligible, spec.TrainingEligibility);
        Assert.Contains(spec.OptionId, OptionCapabilityRegistrySource.TrainingAllowlist);

        var snapshot = Snapshot(SpringOnionCrop() + "," + OrdinaryCrop() + "," + GingerCrop());
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "foraging.harvest_spring_onions" },
            includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);

        Assert.True(candidate.Available, string.Join(";", candidate.BlockReasons));
        Assert.Equal("harvest:Forest:11,10", candidate.CandidateId);
        Assert.Equal("harvest_crop_tile", candidate.Kind);
        Assert.Equal("399", candidate.ItemId);
        Assert.Equal("(O)399", candidate.QualifiedItemId);
        Assert.Contains("forage_crop=true", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.Contains("forage_crop_id=1", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.Contains(
            "harvest_item_projection_status=exact_from_decompiled_native_spring_onion_branch",
            candidate.ExpectedEffect,
            StringComparison.Ordinal);
        Assert.Contains("skill_experience_skill_id=foraging", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.Contains("skill_experience_on_success_min=3", candidate.ExpectedEffect, StringComparison.Ordinal);
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "authoritative_route_sources_json" &&
            value.Value.Contains(
                "native_spring_onion_harvest",
                StringComparison.Ordinal));
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "stand_tile_x" && value.Value == "10");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "stand_tile_y" && value.Value == "10");
        Assert.Contains(candidate.Parameters, value =>
            value.Name == "route_distance_tiles" && value.Value == "0");

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        Assert.Equal("harvest_crop", Assert.Single(plan.Steps).Kind);

        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var item = Assert.Single(queue.Items);
        Assert.Equal("pending", queue.Status);
        Assert.Equal("executor.harvest_crop", item.OptionId);
        Assert.Empty(item.BlockingReasons);
        Assert.Equal("harvest_crop", Assert.Single(item.NormalizedCommand.Steps).StepType);
        Assert.Contains(item.NormalizedCommand.Parameters, value =>
            value.Name == "harvest_item_qualified_id" && value.Value == "(O)399");
        Assert.Contains(item.NormalizedCommand.Parameters, value =>
            value.Name == "harvest_item_projection_status" &&
            value.Value == "exact_from_decompiled_native_spring_onion_branch");
        Assert.Contains(item.NormalizedCommand.Parameters, value =>
            value.Name == "forage_crop" && value.Value == "true");
        Assert.Contains(item.NormalizedCommand.Parameters, value =>
            value.Name == "forage_crop_id" && value.Value == "1");
    }

    [Fact]
    public void TransparentBridgePublishesOnlyTheExactNativeSpringOnionRoute()
    {
        var source = FarmReadAdapterSources.Read(
            "FarmReadAdapter.CropsWorld.cs");

        Assert.Contains(
            "crop.GetType() == typeof(Crop)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "harvestIdentity.QualifiedItemId == \"(O)399\"",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "route_kind = \"native_spring_onion_harvest\"",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "source_id = \"Crop.harvest\"",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void HighLevelCandidateFailsClosedForOtherOrInexactCrops()
    {
        var snapshot = Snapshot(
            OrdinaryCrop() + "," +
            GingerCrop() + "," +
            SpringOnionCrop(skillStatus: "unavailable"));
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot,
            new[] { "foraging.harvest_spring_onions" },
            includeExecutorCalibrationOptions: true);
        var option = Assert.Single(availability.Options);

        Assert.False(option.Available);
        Assert.Empty(option.EventCandidates);
        Assert.Contains("no_spring_onion_harvest_candidates", option.BlockingReasons);
    }

    [Fact]
    public void FreshQueueCompilationRejectsSpringOnionIdentityDrift()
    {
        var selectedSnapshot = Snapshot(SpringOnionCrop());
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            selectedSnapshot,
            new[] { "foraging.harvest_spring_onions" },
            includeExecutorCalibrationOptions: true);
        var plan = new DailyPlanCompiler().Compile(
            new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability),
            selectedSnapshot.StateHash);
        var driftedSnapshot = Snapshot(
            OrdinaryCrop(tileX: 11, tileY: 10),
            selectedSnapshot.StateHash);

        var queue = new ActionQueueCompiler().Compile(plan, driftedSnapshot);
        var item = Assert.Single(queue.Items);

        Assert.Equal("blocked", queue.Status);
        Assert.Contains("harvest_crop_item_identity_drifted", item.BlockingReasons);
        Assert.Contains("harvest_crop_item_projection_drifted", item.BlockingReasons);
        Assert.Contains("harvest_crop_forage_identity_drifted", item.BlockingReasons);
    }

    [Theory]
    [InlineData(-1, 0, true, true)]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, true, false)]
    [InlineData(0, 0, false, false, 1)]
    [InlineData(0, 0, false, false, 2)]
    [InlineData(0, 1, false, true)]
    [InlineData(0, 999, false, false)]
    [InlineData(1, 999, true, false)]
    [InlineData(999, 1, false, true)]
    [InlineData(1, 1, true, true)]
    public void GrabChecksTheActualYieldAtSelectionRecompileAndDispatch(
        int normal, int iridium, bool noviceFits, bool botanistFits, int otherQuality = 0)
    {
        const string option = "foraging.harvest_spring_onions";
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var compiler = new ActionQueueCompiler();
        var dispatch = new ActionQueueDispatchReadinessService();
        foreach (var botanist in new[] { false, true })
        {
            var expected = botanist ? botanistFits : noviceFits;
            var fresh = WithInventory(normal, iridium, otherQuality, botanist);
            var selected = Snapshot(SpringOnionCrop(), fresh.StateHash);
            var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(
                new BaselineTrainingReport(), evaluator.Evaluate(selected, [option])), selected.StateHash);
            var oldQueue = compiler.Compile(plan, selected);
            var oldItem = Assert.Single(oldQueue.Items);
            Assert.Equal("pending", oldQueue.Status);

            var available = evaluator.Evaluate(fresh, [option]);
            var candidate = Assert.Single(Assert.Single(available.Options).EventCandidates);
            var rebuilt = compiler.Compile(plan, fresh);
            var check = dispatch.Evaluate(oldQueue, oldItem, new(), fresh.StateHash, fresh);
            Assert.Equal((expected, expected, expected),
                (candidate.Available, rebuilt.Status == "pending", check.Ready));
            if (expected)
            {
                var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), available);
                var queue = compiler.Compile(new DailyPlanCompiler().Compile(ranked, fresh.StateHash), fresh);
                var item = Assert.Single(queue.Items);
                Assert.Equal("pending", queue.Status);
                Assert.True(dispatch.Evaluate(queue, item, new(), fresh.StateHash, fresh).Ready);
            }
            else
            {
                const string blocked = "harvest_crop_inventory_cannot_accept_grab_yield";
                Assert.Contains(blocked, candidate.BlockReasons);
                Assert.Contains(blocked, Assert.Single(rebuilt.Items).BlockingReasons);
            }
        }
    }

    [Fact]
    public void UncertainQualityNeedsSpaceWithoutDrawingOrAssumingANormalRoll()
    {
        bool Available(SnapshotEnvelope snapshot) => Assert.Single(Assert.Single(
            new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, ["foraging.harvest_spring_onions"])
                .Options).EventCandidates).Available;
        Assert.False(Available(WithInventory(1, 0, 1, false, 5)));
        Assert.True(Available(WithInventory(-1, 0, 0, false, 5)));
        var full = WithInventory(1, 0, 0, false);
        var player = JsonSerializer.SerializeToNode(full.State["player"])!;
        player.AsObject().Remove("skills_detail");
        full.State["player"] = JsonSerializer.SerializeToElement(player);
        full.StateHash = SnapshotHash.ComputeStateHash(full.State);
        Assert.False(Available(full));
        Assert.True(SpringOnionHarvestPolicy.CanAccept(false, 5, q => q is 0 or 1 or 2));
        Assert.False(SpringOnionHarvestPolicy.CanAccept(false, 5, q => q is 0 or 1));
    }

    [Fact]
    public void FreshReadIsRequiredOnlyForTheForageHarvest()
    {
        var s = WithInventory(0, 1, 0, true);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(s, ["foraging.harvest_spring_onions"]);
        var plan = new DailyPlanCompiler().Compile(new EventCandidateRanker().Rank(new(), availability), s.StateHash);
        var queue = new ActionQueueCompiler().Compile(plan, s);
        var item = Assert.Single(queue.Items);
        var dispatch = new ActionQueueDispatchReadinessService();
        Assert.False(dispatch.Evaluate(queue, item, new(), s.StateHash).Ready);
        var changed = WithInventory(0, 2, 0, true);
        Assert.False(dispatch.Evaluate(queue, item, new(), changed.StateHash, changed).Ready);
        Assert.False(ActionQueueDispatchReadinessService.RequiresHarvestCheck("executor.harvest_crop", _ => ""));
        Assert.False(ActionQueueDispatchReadinessService.RequiresHarvestCheck("executor.harvest_crop",
            name => name == "harvest_method" ? "Scythe" : SpringOnionHarvestPolicy.Projection));
        Assert.False(ActionQueueDispatchReadinessService.RequiresHarvestCheck("executor.collect_spawned_object",
            _ => SpringOnionHarvestPolicy.Projection));
    }

    internal static SnapshotEnvelope WithInventory(int normal, int iridium, int otherQuality, bool botanist, int level = 0)
    {
        var snapshot = Snapshot(SpringOnionCrop());
        var player = JsonSerializer.SerializeToNode(snapshot.State["player"])!;
        var items = Enumerable.Range(0, 12).Select(slot =>
        {
            var (quantity, quality) = slot switch
            {
                0 => (normal, 0),
                1 => (iridium, 4),
                2 when otherQuality > 0 => (1, otherQuality),
                _ => (0, 0)
            };
            return new
            {
                slot_index = slot, is_empty = quantity < 0, quality,
                qualified_item_id = quantity > 0 ? "(O)399" : quantity < 0 ? "" : "(O)388",
                stack = quantity == 0 ? 999 : Math.Max(0, quantity), maximum_stack_size = 999
            };
        });
        player["inventory"]!["value"] = JsonSerializer.SerializeToNode(items);
        player["inventory_capacity"]!["value"] = JsonSerializer.SerializeToNode(new
        {
            has_empty_slot = normal < 0, empty_slots = normal < 0 ? 1 : 0
        });
        player["skills_detail"] = JsonSerializer.SerializeToNode(new
        {
            status = "available",
            value = new
            {
                profession_ids = botanist ? new[] { 13, 16 } : Array.Empty<int>(),
                skills = new[] { new { skill_id = "foraging", skill_index = 2, effective_level = botanist ? 10 : level } }
            }
        });
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
        return snapshot;
    }

    private static SnapshotEnvelope Snapshot(string crops, string? stateHash = null)
    {
        var json = $$$"""
        {
          "player": {
            "location_id":{"value":"Forest","status":"available"},
            "tile_x":{"value":10,"status":"available"},
            "tile_y":{"value":10,"status":"available"},
            "inventory":{"value":[],"status":"available"},
            "inventory_capacity":{"value":{"has_empty_slot":true,"empty_slots":12},"status":"available"}
          },
          "time":{"time":{"value":900,"status":"available"}},
          "menus":{"active_menu":{"value":{"is_open":false,"type":"none"},"status":"available"}},
          "current_location":{"crops":{"value":[{{{crops}}}],"status":"available"}},
          "locations":{"collision_grid":{"value":{"location_id":"Forest","width":120,"height":120,"notable_tiles":[]},"status":"available"}}
        }
        """;
        var state = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return new SnapshotEnvelope
        {
            StateHash = stateHash ?? SnapshotHash.ComputeStateHash(state),
            GameTick = 1,
            RealTimestamp = "2026-09-08T00:00:00Z",
            Completeness = "complete",
            State = state
        };
    }

    private static string SpringOnionCrop(
        int tileX = 11,
        int tileY = 10,
        string skillStatus = "exact_from_decompiled_native_harvest")
    {
        return $$$"""
        {
          "tile_x":{{{tileX}}},"tile_y":{{{tileY}}},"ready_for_harvest":true,
          "harvest_item_id":"399","harvest_item_qualified_id":"(O)399","harvest_item_category":-81,
          "harvest_item_projection_status":"exact_from_decompiled_native_spring_onion_branch",
          "harvest_authoritative_route_sources":[{"route_kind":"native_spring_onion_harvest","source_id":"Crop.harvest","qualified_item_id":"(O)399"}],
          "harvest_context_tags":["forage_item"],"harvest_min_stack":1,"harvest_method":"Grab",
          "forage_crop":true,"forage_crop_id":"1",
          "harvest_experience_skill_id":"foraging","harvest_experience_on_success_min":3,
          "harvest_experience_on_success_max":3,"harvest_experience_condition":"native_player_harvest_of_spring_onion_crop",
          "harvest_experience_projection_status":"{{{skillStatus}}}"
        }
        """;
    }

    private static string OrdinaryCrop(int tileX = 12, int tileY = 10)
    {
        return $$$"""
        {
          "tile_x":{{{tileX}}},"tile_y":{{{tileY}}},"ready_for_harvest":true,
          "harvest_item_id":"24","harvest_item_qualified_id":"(O)24","harvest_item_category":-75,
          "harvest_item_projection_status":"exact_from_live_index_of_harvest",
          "harvest_context_tags":[],"harvest_min_stack":1,"harvest_method":"Grab",
          "forage_crop":false,"forage_crop_id":"",
          "harvest_experience_skill_id":"farming","harvest_experience_on_success_min":8,
          "harvest_experience_on_success_max":8,"harvest_experience_projection_status":"exact"
        }
        """;
    }

    private static string GingerCrop()
    {
        return """
        {
          "tile_x":13,"tile_y":10,"ready_for_harvest":true,
          "harvest_item_id":"829","harvest_item_qualified_id":"(O)829","harvest_item_category":-81,
          "harvest_item_projection_status":"unavailable_no_live_harvest_item_id",
          "harvest_context_tags":["forage_item"],"harvest_min_stack":1,"harvest_method":"Grab",
          "forage_crop":true,"forage_crop_id":"2",
          "harvest_experience_skill_id":"foraging","harvest_experience_on_success_min":7,
          "harvest_experience_on_success_max":7,"harvest_experience_projection_status":"unavailable"
        }
        """;
    }
}
