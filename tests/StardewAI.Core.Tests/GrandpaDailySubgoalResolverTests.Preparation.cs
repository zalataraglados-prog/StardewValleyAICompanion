using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class GrandpaDirectionDailyCandidateBindingTests
{
    [Theory]
    [InlineData(1, 20, true, true)]
    [InlineData(28, 20, true, false)]
    [InlineData(1, 501, true, false)]
    [InlineData(1, 20, false, false)]
    public void CropHandoffCanAcquireSeedsWithoutRequiringSeedsInInventory(
        int day, int price, bool allowedToday, bool expected)
    {
        var snapshot = CropWindowSnapshot(day,
            new { seed_id = "472", seasons = new[] { "spring" }, grow_days = 4 });
        var player = JsonNode.Parse(snapshot.State["player"].GetRawText())!.AsObject();
        player["seed_inventory"]!["value"] = new JsonArray();
        snapshot.State["player"] = JsonSerializer.SerializeToElement(player);
        snapshot = SnapshotFromState(snapshot.State);
        var purchase = new PolicyEventCandidatePrediction
        {
            CandidateId = "purchase:SeedShop:472", OptionId = "economy.buy_supplies",
            Kind = "route_connector_tile", QualifiedItemId = "(O)472",
            UnitPrice = price, TotalValue = price, Quantity = 1,
            Available = true, AllowedNow = false, AllowedToday = allowedToday, TimelineStatus = "deferred"
        };
        var result = new GrandpaDailySubgoalResolver().Resolve(
            snapshot, GrandpaEvaluationGoalDefinition.StrategicGoal, new[] { purchase });
        Assert.Equal(expected ? "planning_handoff_required" : "no_actionable_direction", result.Status);
    }

    [Fact]
    public void ReselectionExcludesOnlyExplicitDirectionsOnTheOriginalSnapshot()
    {
        var snapshot = GrandpaSnapshot();
        var gift = new PolicyEventCandidatePrediction
        {
            CandidateId = "gift", OptionId = "rewards.claim_starter_gift", Kind = "claim_starter_gift",
            Available = true, AllowedNow = true, AllowedToday = true, TimelineStatus = "ready_now"
        };
        var resolver = new GrandpaDailySubgoalResolver();
        Assert.Equal("earn_money", resolver.Resolve(snapshot,
            GrandpaEvaluationGoalDefinition.StrategicGoal, new[] { gift }).DirectionId);
        Assert.Equal("no_actionable_direction", resolver.ResolveWithBinding(snapshot,
            GrandpaEvaluationGoalDefinition.StrategicGoal, new[] { gift }, new[] { "earn_money" }).GoalResolution.Status);
        Assert.Throws<ArgumentException>(() => resolver.ResolveWithBinding(snapshot,
            GrandpaEvaluationGoalDefinition.StrategicGoal, new[] { gift }, new[] { "unknown" }));
        Assert.Throws<ArgumentException>(() => resolver.ResolveWithBinding(snapshot,
            GrandpaEvaluationGoalDefinition.StrategicGoal, new[] { gift }, new[] { "earn_money", "earn_money" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public void CurrentNativeGoalSurfaceBindsButTamperedPreparationDoesNot(bool museum, bool donation = false)
    {
        var original = GrandpaSnapshot();
        var payment = museum
            ? MuseumDonationMainlineTests.RemoteSnapshot(MuseumDonationMainlineTests.Snapshot(0, 95))
            : donation ? CommunityCenterDonationMainlineTests.Snapshot(1)
            : CommunityCenterVaultPaymentMainlineTests.Snapshot();
        foreach (var section in payment.State)
        {
            var merged = original.State.TryGetValue(section.Key, out var value)
                ? JsonNode.Parse(value.GetRawText())!.AsObject() : new JsonObject();
            foreach (var field in JsonNode.Parse(section.Value.GetRawText())!.AsObject())
            {
                var envelope = field.Value!.DeepClone().AsObject();
                envelope["source"] = new JsonObject { ["kind"] = "game_object", ["path"] = "test" };
                envelope["adapter"] = "test";
                envelope["read_at_tick"] = 1;
                envelope["confidence"] = 1;
                merged[field.Key] = envelope;
            }
            original.State[section.Key] = JsonSerializer.SerializeToElement(merged);
        }
        var world = JsonNode.Parse(original.State["world_progress"].GetRawText())!.AsObject();
        world["community_center"]!["value"]!["location_accessible"] = false;
        if (donation)
        {
            var bundle = world["community_center"]!["value"]!["bundle_rows"]![0]!;
            bundle["required_slot_count"] = 2;
            var offer = bundle["donation_candidates"]![0]!;
            offer["completes_bundle"] = true;
            offer["expected_bundle_reward_available_after"] = true;
            offer["completed_ingredient_count_after"] = bundle["ingredients"]!.AsArray().Count;
            offer["expected_complete_bundle_count_after"] = 1;
        }
        world["community_center"]!["value"]!["completed"] = false;
        original.State["world_progress"] = JsonSerializer.SerializeToElement(world);
        var snapshot = SnapshotFromState(original.State);
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot,
            new[] { museum ? "museum.donate_items" : "community_center.donate_bundle_items" }, true);
        var ranked = new EventCandidateRanker().Rank(new(), availability);
        var candidate = Assert.Single(ranked);
        Assert.Equal(museum ? "route_connector_tile" :
            donation ? "donate_community_center_item" : "pay_community_center_vault_bundle", candidate.Kind);
        var request = new GrandpaDirectionBindingRequest
        {
            StateHash = snapshot.StateHash,
            DirectionId = museum ? "complete_museum_collection" : "complete_community_center", RankedCandidates = ranked
        };
        var binding = new GrandpaDirectionDailyCandidateBinding();
        var result = binding.Bind(request, snapshot);
        Assert.True(result.BindingStatus == "ready", string.Join(";", result.BlockReasons));
        if (donation)
        {
            var resultGoal = new GrandpaDailySubgoalResolver().Resolve(snapshot, "grandpa.maximum_21", ranked);
            Assert.Equal("complete_community_center", resultGoal.DirectionId);
            var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash, resultGoal.EffectiveGoalId);
            var queue = new StardewAI.Core.Execution.ActionQueueCompiler().Compile(plan, snapshot);
            Assert.Equal("pending", queue.Status);
            Assert.Equal("executor.donate_community_center_item", Assert.Single(queue.Items).OptionId);
        }
        candidate.Quantity++;
        Assert.Equal("blocked", binding.Bind(request, snapshot).BindingStatus);
    }
}
