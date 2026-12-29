using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed class StageOneInventoryCapacityRecoveryTests
{
    [Fact]
    public void SelectsExactLatestCatchShippingChainWithoutLearnerSignals()
    {
        var ranking = Ranking(
            ShippingCandidate(
                "ship:Farm:slot-8:fiber",
                "(O)771",
                slotIndex: 8,
                estimatedTicks: 200),
            ShippingCandidate(
                "ship:Farm:slot-11:seaweed",
                "(O)152",
                slotIndex: 11,
                estimatedTicks: 400));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)152"));

        Assert.NotNull(decision);
        Assert.Equal("(O)152", decision!.CaughtQualifiedItemId);
        Assert.Equal("(O)152", decision.ReleasedQualifiedItemId);
        Assert.Equal(1, decision.TargetStackQuantityBefore);
        Assert.Equal(
            "exact_latest_catch_singleton",
            decision.SelectionReason);
        Assert.Equal(
            "ship:Farm:slot-11:seaweed",
            decision.Candidate.CandidateId);
        Assert.Equal(1, decision.Candidate.Rank);
        Assert.Equal(0, decision.Candidate.Score);
        Assert.Null(decision.Candidate.ModelScore);
        Assert.Equal(
            "stage_one_inventory_capacity_recovery",
            decision.Candidate.PolicyModelSource);
        Assert.Equal(0, decision.Candidate.ExpectedReward);
    }

    [Fact]
    public void ExactLatestCatchStackRecoveryKeepsTheNativeActionSingleUnit()
    {
        var ranking = Ranking(ShippingCandidate(
            "ship:Farm:slot-11:seaweed",
            "(O)152",
            slotIndex: 11,
            estimatedTicks: 400,
            availableStack: 3));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)152"));

        Assert.NotNull(decision);
        Assert.Equal(3, decision!.TargetStackQuantityBefore);
        Assert.Equal(1, decision.Candidate.Quantity);
        Assert.Equal(20, decision.Candidate.TotalValue);
        Assert.Equal(
            "exact_latest_catch_stack_drain",
            decision.SelectionReason);
        Assert.Equal(
            "1",
            decision.Candidate.Parameters.Single(parameter =>
                parameter.Name == "quantity").Value);
        Assert.Equal(
            "1",
            decision.Candidate.Parameters.Single(parameter =>
                parameter.Name == "continuation.quantity").Value);
        Assert.Contains("quantity=1", decision.Candidate.ExpectedEffect);
        Assert.Contains(
            "total_shipping_value=20",
            decision.Candidate.ExpectedEffect);
    }

    [Fact]
    public void StackRecoveryCanUseTheExistingCrossMapSingleUnitRoute()
    {
        var ranking = Ranking(ShippingCandidate(
            "ship:Farm:slot-11:seaweed:route",
            "(O)152",
            slotIndex: 11,
            estimatedTicks: 400,
            availableStack: 3,
            kind: "route_connector_tile"));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)152"));

        Assert.NotNull(decision);
        Assert.Equal(1, decision!.Candidate.Quantity);
        Assert.Equal(3, decision.TargetStackQuantityBefore);
    }

    [Fact]
    public void FailsClosedWithoutAnExactLatestCatchShippingChain()
    {
        var ranking = Ranking(ShippingCandidate(
            "ship:Farm:slot-8:fiber",
            "(O)771",
            slotIndex: 8,
            estimatedTicks: 200));

        Assert.Null(StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)152")));
        Assert.Null(StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty)));

        ranking.Availability.Options[0].EventCandidates[0].BlockReasons =
            Array.Empty<string>();
        Assert.Null(StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)771")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CapacityNeverConvertsACollectionOnlyUnitToAnOrdinarySale(bool fishing, bool hasAlternative)
    {
        var clay = ShippingCandidate("ship:Farm:slot-7:clay", "(O)330", 7, 10,
            fullShipmentContributes: true);
        clay.Parameters = [.. clay.Parameters, new() { Name = "teacher_first_shipment_only", Value = "true" }];
        var surplus = ShippingCandidate("ship:Farm:slot-6:surplus", "(O)190", 6, 100);
        var offers = hasAlternative ? Ranking(clay, surplus) : Ranking(clay);
        var decision = StageOneInventoryCapacityRecovery.TrySelect(offers,
            Snapshot(fishing ? "(O)330" : string.Empty), allowObjectiveSafeRelease: true,
            requireFishingAttemptBlocked: fishing);

        Assert.Equal(hasAlternative ? surplus.CandidateId : null, decision?.Candidate.CandidateId);
        Assert.Equal("true", clay.Parameters.Single(p => p.Name == "teacher_first_shipment_only").Value);
    }

    [Fact]
    public void CropHarvestRecoverySelectsOneAvailableUnprotectedSingleton()
    {
        var ranking = Ranking(
            ShippingCandidate(
                "ship:Farm:slot-6:cauliflower",
                "(O)190",
                slotIndex: 6,
                estimatedTicks: 100,
                availableStack: 6,
                fullShipmentContributes: true),
            ShippingCandidate(
                "ship:Farm:slot-7:clay",
                "(O)330",
                slotIndex: 7,
                estimatedTicks: 200,
                availableStack: 1,
                fullShipmentContributes: true),
            ShippingCandidate(
                "ship:Farm:slot-11:rare",
                "(O)999",
                slotIndex: 11,
                estimatedTicks: 50,
                availableStack: 1,
                unitPrice: 500));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true,
            requireFishingAttemptBlocked: false);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-7:clay",
            decision!.Candidate.CandidateId);
        Assert.Equal("(O)330", decision.ReleasedQualifiedItemId);
        Assert.Equal(string.Empty, decision.CaughtQualifiedItemId);
        Assert.Equal(
            "available_unprotected_singleton",
            decision.SelectionReason);
        Assert.Equal(
            StageOneInventoryCapacityRecovery.CropHarvestTriggerReason,
            decision.TriggerReason);
    }

    [Fact]
    public void CropHarvestRecoveryTargetsCheapestObjectiveSafeStack()
    {
        var ranking = Ranking(
            ShippingCandidate(
                "ship:Farm:slot-6:cauliflower",
                "(O)190",
                slotIndex: 6,
                estimatedTicks: 100,
                availableStack: 5,
                fullShipmentContributes: true,
                unitPrice: 175),
            ShippingCandidate(
                "ship:Farm:slot-7:wood",
                "(O)388",
                slotIndex: 7,
                estimatedTicks: 100,
                availableStack: 10,
                fullShipmentContributes: true,
                unitPrice: 2),
            ShippingCandidate(
                "ship:Farm:slot-9:fiber",
                "(O)771",
                slotIndex: 9,
                estimatedTicks: 100,
                availableStack: 4,
                fullShipmentContributes: true,
                unitPrice: 1));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true,
            requireFishingAttemptBlocked: false);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-9:fiber",
            decision!.Candidate.CandidateId);
        Assert.Equal(4, decision.TargetStackQuantityBefore);
        Assert.Equal(1, decision.Candidate.Quantity);
        Assert.Equal(1, decision.Candidate.TotalValue);
        Assert.Equal(
            "available_unprotected_stack_drain",
            decision.SelectionReason);
    }

    [Fact]
    public void CropHarvestRecoveryFreesASlotBeforeDrainingAFullShipmentStack()
    {
        var ranking = Ranking(
            ShippingCandidate(
                "ship:Farm:slot-8:wood",
                "(O)388",
                slotIndex: 8,
                estimatedTicks: 100,
                availableStack: 20,
                fullShipmentContributes: true,
                unitPrice: 2),
            ShippingCandidate(
                "ship:Farm:slot-10:fish",
                "(O)129",
                slotIndex: 10,
                estimatedTicks: 100,
                availableStack: 1,
                fullShipmentContributes: false,
                unitPrice: 37));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true,
            requireFishingAttemptBlocked: false);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-10:fish",
            decision!.Candidate.CandidateId);
        Assert.Equal(1, decision.TargetStackQuantityBefore);
        Assert.Equal(
            "available_unprotected_singleton",
            decision.SelectionReason);
    }

    [Fact]
    public void StackDrainRemainsLockedToTheCheapestSlotUntilItIsEmpty()
    {
        foreach (var fiberStack in new[] { 4, 3, 2, 1 })
        {
            var ranking = Ranking(
                ShippingCandidate(
                    "ship:Farm:slot-7:wood",
                    "(O)388",
                    slotIndex: 7,
                    estimatedTicks: 100,
                    availableStack: 9,
                    fullShipmentContributes: true,
                    unitPrice: 2),
                ShippingCandidate(
                    "ship:Farm:slot-9:fiber",
                    "(O)771",
                    slotIndex: 9,
                    estimatedTicks: 100,
                    availableStack: fiberStack,
                    fullShipmentContributes: true,
                    unitPrice: 1));

            var decision = StageOneInventoryCapacityRecovery.TrySelect(
                ranking,
                Snapshot(string.Empty),
                allowObjectiveSafeRelease: true,
                requireFishingAttemptBlocked: false);

            Assert.NotNull(decision);
            Assert.Equal(
                "ship:Farm:slot-9:fiber",
                decision!.Candidate.CandidateId);
            Assert.Equal(1, decision.Candidate.Quantity);
            Assert.Equal(fiberStack, decision.TargetStackQuantityBefore);
        }
    }

    [Fact]
    public void FishingRecoverySelectsAvailableSingletonWithoutLatestCatch()
    {
        var ranking = RankingWithFishingBlock(
            "fishing_inventory_full_requires_storage_transfer",
            ShippingCandidate(
                "ship:Farm:slot-7:clay",
                "(O)330",
                slotIndex: 7,
                estimatedTicks: 200,
                availableStack: 1,
                fullShipmentContributes: true));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-7:clay",
            decision!.Candidate.CandidateId);
        Assert.Equal(
            "available_unprotected_singleton",
            decision.SelectionReason);
        Assert.Equal(
            StageOneInventoryCapacityRecovery.PreAttemptTriggerReason,
            decision.TriggerReason);
    }

    [Fact]
    public void FishingRecoveryTargetsDirectStackWithoutLatestCatch()
    {
        var ranking = RankingWithFishingBlock(
            "fishing_inventory_full_requires_storage_transfer",
            ShippingCandidate(
                "ship:Farm:slot-9:fiber",
                "(O)771",
                slotIndex: 9,
                estimatedTicks: 100,
                availableStack: 4,
                fullShipmentContributes: true,
                unitPrice: 1));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true);

        Assert.NotNull(decision);
        Assert.Equal(4, decision!.TargetStackQuantityBefore);
        Assert.Equal(1, decision.Candidate.Quantity);
        Assert.Equal(
            "available_unprotected_stack_drain",
            decision.SelectionReason);
        Assert.Equal(
            StageOneInventoryCapacityRecovery.PreAttemptTriggerReason,
            decision.TriggerReason);
    }

    [Fact]
    public void FestivalTransitWaitPreservesObjectiveSafeCapacityRecovery()
    {
        var ranking = RankingWithFishingBlock(
            "fishing_inventory_full_requires_storage_transfer",
            ShippingCandidate(
                "ship:Farm:slot-8:stone:route:Beach",
                "(O)390",
                slotIndex: 8,
                estimatedTicks: 3720,
                availableStack: 1,
                unitPrice: 2,
                kind: "route_connector_tile",
                available: false,
                allowedNow: false,
                allowedToday: true,
                timelineStatus: "deferred",
                scheduledStartTime: 1410,
                scheduledWaitCost: 25800,
                blockReasons: new[]
                {
                    "connector_active_festival_transit_closed"
                }));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true);

        Assert.NotNull(decision);
        Assert.Equal(
            "deferred_festival_transit_available_unprotected_singleton",
            decision!.SelectionReason);
        var plan = new DailyPlanCompiler().Compile(
            new[] { decision.Candidate },
            "state.festival-capacity-recovery");
        var wait = Assert.Single(plan.Steps);
        Assert.Equal("wait_ticks", wait.Kind);
        Assert.Equal(600, wait.WaitTicks);
        Assert.Contains(wait.Parameters, parameter =>
            parameter.Name == "continuation.option_id" &&
            parameter.Value == "economy.ship_items");
    }

    [Fact]
    public void ImmediateSafeReleaseBeatsDeferredExactCatch()
    {
        var ranking = RankingWithFishingBlock(
            "fishing_inventory_full_requires_storage_transfer",
            ShippingCandidate(
                "ship:Farm:slot-8:fish:route:Beach",
                "(O)152",
                slotIndex: 8,
                estimatedTicks: 3720,
                availableStack: 1,
                unitPrice: 75,
                kind: "route_connector_tile",
                available: false,
                allowedNow: false,
                allowedToday: true,
                timelineStatus: "deferred",
                scheduledStartTime: 1410,
                scheduledWaitCost: 25800,
                blockReasons: new[]
                {
                    "connector_active_festival_transit_closed"
                }),
            ShippingCandidate(
                "ship:Farm:slot-9:stone",
                "(O)390",
                slotIndex: 9,
                estimatedTicks: 200,
                availableStack: 1,
                unitPrice: 2));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot("(O)152"),
            allowObjectiveSafeRelease: true);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-9:stone",
            decision!.Candidate.CandidateId);
        Assert.Equal(
            "available_unprotected_singleton",
            decision.SelectionReason);
    }

    [Fact]
    public void FestivalTransitRecoveryRejectsProtectedInventory()
    {
        var ranking = RankingWithFishingBlock(
            "fishing_inventory_full_requires_storage_transfer",
            ShippingCandidate(
                "ship:Farm:slot-5:seed:route:Beach",
                "(O)472",
                slotIndex: 5,
                estimatedTicks: 3720,
                availableStack: 15,
                unitPrice: 10,
                kind: "route_connector_tile",
                available: false,
                allowedNow: false,
                allowedToday: true,
                timelineStatus: "deferred",
                scheduledStartTime: 1410,
                scheduledWaitCost: 25800,
                blockReasons: new[]
                {
                    "inventory_item_protected_from_auto_sell",
                    "plantable_seed_requires_explicit_surplus_authorization",
                    "connector_active_festival_transit_closed"
                }));

        Assert.Null(StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true));
    }

    [Fact]
    public void CropHarvestRecoveryDoesNotUseAnArbitraryPriceCeiling()
    {
        var ranking = Ranking(
            ShippingCandidate(
                "ship:Farm:slot-6:herring",
                "(O)147",
                slotIndex: 6,
                estimatedTicks: 510,
                availableStack: 1,
                unitPrice: 60),
            ShippingCandidate(
                "ship:Farm:slot-11:rare",
                "(O)999",
                slotIndex: 11,
                estimatedTicks: 50,
                availableStack: 1,
                unitPrice: 500));

        var decision = StageOneInventoryCapacityRecovery.TrySelect(
            ranking,
            Snapshot(string.Empty),
            allowObjectiveSafeRelease: true,
            requireFishingAttemptBlocked: false);

        Assert.NotNull(decision);
        Assert.Equal(
            "ship:Farm:slot-6:herring",
            decision!.Candidate.CandidateId);
        Assert.Equal("(O)147", decision.ReleasedQualifiedItemId);
        Assert.Equal(
            "available_unprotected_singleton",
            decision.SelectionReason);
    }

    [Fact]
    public void RecoveryContextRequiresBothFullInventoryAndLatestCatch()
    {
        Assert.True(StageOneInventoryCapacityRecovery.HasRecoveryContext(
            Snapshot("(O)152")));
        Assert.False(StageOneInventoryCapacityRecovery.HasRecoveryContext(
            Snapshot(string.Empty)));
        Assert.False(StageOneInventoryCapacityRecovery.HasRecoveryContext(
            Snapshot("(O)152", hasEmptySlot: true)));
    }

    private static AvailabilityAwarePolicyPredictionEnvelope Ranking(
        params PolicyEventCandidatePrediction[] shippingCandidates) =>
        RankingWithFishingBlock(
            "master_angler_no_exact_runtime_source_attempt",
            shippingCandidates);

    private static AvailabilityAwarePolicyPredictionEnvelope
        RankingWithFishingBlock(
            string fishingBlockReason,
            params PolicyEventCandidatePrediction[] shippingCandidates) =>
        new()
        {
            Availability = new OptionAvailabilityEnvelope
            {
                Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "fishing.catch_fish",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "fishing:catch:blocked",
                            Available = false,
                            BlockReasons = new[]
                            {
                                fishingBlockReason
                            }
                        }
                    }
                }
            }
            },
            RankedEventCandidates = shippingCandidates
        };

    private static PolicyEventCandidatePrediction ShippingCandidate(
        string candidateId,
        string qualifiedItemId,
        int slotIndex,
        int estimatedTicks,
        int availableStack = 1,
        bool fullShipmentContributes = false,
        int unitPrice = 20,
        string kind = "ship_inventory_item_to_bin",
        bool available = true,
        bool? allowedNow = true,
        bool? allowedToday = true,
        string timelineStatus = "ready_now",
        int? scheduledStartTime = 600,
        int? scheduledWaitCost = 0,
        string[]? blockReasons = null) => new()
        {
            CandidateId = candidateId,
            OptionId = "economy.ship_items",
            Kind = kind,
            Available = available,
            AllowedNow = allowedNow,
            AllowedToday = allowedToday,
            TimelineStatus = timelineStatus,
            ScheduledStartTime = scheduledStartTime,
            ScheduledWaitCost = scheduledWaitCost,
            BlockReasons = blockReasons ?? Array.Empty<string>(),
            QualifiedItemId = qualifiedItemId,
            SlotIndex = slotIndex,
            Quantity = 1,
            UnitPrice = unitPrice,
            TotalValue = unitPrice,
            AvailableStack = availableStack,
            FullShipmentContributes = fullShipmentContributes,
            EstimatedTicks = estimatedTicks,
            Rank = 42,
            Score = 12.5,
            ModelScore = 3.25,
            PolicyModelSource = "learner",
            ExpectedReward = 7.5,
            ExpectedEffect =
                $"quantity=1;available_stack={availableStack};" +
                $"total_shipping_value={unitPrice}",
            Parameters = new[]
            {
                new SmallModelActionParameter
                {
                    Name = "quantity",
                    Value = "1"
                },
                new SmallModelActionParameter
                {
                    Name = "continuation.quantity",
                    Value = "1"
                },
                new SmallModelActionParameter
                {
                    Name = "continuation.option_id",
                    Value = "economy.ship_items"
                }
            }
        };

    private static JsonObject Snapshot(
        string caughtQualifiedItemId,
        bool hasEmptySlot = false) =>
        new()
        {
            ["state"] = new JsonObject
            {
                ["player"] = new JsonObject
                {
                    ["inventory_capacity"] = new JsonObject
                    {
                        ["value"] = new JsonObject
                        {
                            ["max_items"] = 12,
                            ["occupied_item_stacks"] =
                                hasEmptySlot ? 11 : 12,
                            ["has_empty_slot"] = hasEmptySlot
                        }
                    }
                },
                ["fishing"] = new JsonObject
                {
                    ["active_cast_state"] = new JsonObject
                    {
                        ["value"] = new JsonObject
                        {
                            ["caught_qualified_item_id"] =
                                caughtQualifiedItemId
                        }
                    }
                }
            }
        };

}
