using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class EventCandidateRankerTests
{
    [Fact]
    public void RankMakesAvailableMenuRecoveryExclusiveForCurrentPlan()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "recovery.stabilize_day",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "recovery:close_blocking_menu",
                            Kind = "recovery_close_menu",
                            Available = true,
                            EstimatedTicks = 10
                        }
                    }
                },
                new OptionAvailability
                {
                    OptionId = "economy.sell_items",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "ship:stone",
                            Kind = "ship_inventory_item_to_bin",
                            Available = true,
                            EstimatedTicks = 30
                        }
                    },
                    EconomicCandidates = new[]
                    {
                        new EconomicCandidate
                        {
                            CandidateId = "sell:stone",
                            Kind = "sell_shop_item",
                            Available = true,
                            TotalValue = 9999
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        var candidate = Assert.Single(ranked);
        Assert.Equal("recovery:close_blocking_menu", candidate.CandidateId);
        Assert.Equal("recovery_close_menu", candidate.Kind);
    }

    [Fact]
    public void RankMakesLateDayRecoveryExclusiveAcrossEventSocialAndEconomicCandidates()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 2230,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "recovery.stabilize_day",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "recovery:return_home",
                            Kind = "recovery_return_home",
                            Available = true,
                            EstimatedTicks = 600
                        }
                    }
                },
                new OptionAvailability
                {
                    OptionId = "economy.buy_supplies",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "purchase:Joja:(O)167:route:Mountain:14,41",
                            Kind = "route_to_purchase_shop",
                            Available = true,
                            EstimatedTicks = 1020
                        }
                    },
                    EconomicCandidates = new[]
                    {
                        new EconomicCandidate
                        {
                            CandidateId = "purchase:Joja:(O)167",
                            Kind = "buy_shop_item",
                            Available = true,
                            TotalValue = 75
                        }
                    }
                },
                new OptionAvailability
                {
                    OptionId = "social.talk_npc",
                    SocialCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "social:talk:Robin",
                            Kind = "talk_npc",
                            Available = true,
                            EstimatedTicks = 120
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        var candidate = Assert.Single(ranked);
        Assert.Equal("recovery:return_home", candidate.CandidateId);
        Assert.Equal("recovery_return_home", candidate.Kind);
    }

    [Fact]
    public void RankIncludesAvailableInteractEndpointCandidates()
    {
        var report = new BaselineTrainingReport
        {
            OptionScores = new[]
            {
                new BaselineOptionScore { OptionId = "executor.interact", AverageTotalReward = 0.05 }
            }
        };
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "executor.interact",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "interact:Town:11,10:OpenShop:SeedShop",
                            Kind = "interact_endpoint",
                            Available = true,
                            LocationId = "Town",
                            TileX = 11,
                            TileY = 10,
                            ExpectedEffect = "move_to_adjacent=10,10;preview_interact=OpenShop",
                            EstimatedTicks = 30
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(report, availability);

        var candidate = Assert.Single(ranked);
        Assert.Equal("interact:Town:11,10:OpenShop:SeedShop", candidate.CandidateId);
        Assert.Equal("interact_endpoint", candidate.Kind);
        Assert.Equal("Town", candidate.LocationId);
        Assert.Equal(11, candidate.TileX);
        Assert.Equal(10, candidate.TileY);
        Assert.Equal("move_to_adjacent=10,10;preview_interact=OpenShop", candidate.ExpectedEffect);
        Assert.Equal(30, candidate.EstimatedTicks);
    }

    [Fact]
    public void RankDefersInteractEndpointWhenShopOpensLaterToday()
    {
        var report = new BaselineTrainingReport
        {
            OptionScores = new[]
            {
                new BaselineOptionScore { OptionId = "executor.interact", AverageTotalReward = 0.05 }
            }
        };
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 800,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "executor.interact",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "interact:Town:11,10:OpenShop:SeedShop",
                            Kind = "interact_endpoint",
                            Available = false,
                            LocationId = "Town",
                            TileX = 11,
                            TileY = 10,
                            ExpectedEffect = "move_to_adjacent=10,10;preview_interact=OpenShop",
                            EstimatedTicks = 30,
                            AvailabilityClass = "windowed_available",
                            AllowedNow = false,
                            AllowedToday = true,
                            NextOpenTime = 900,
                            EffectiveOpenTime = 900,
                            ClosesAt = 1700,
                            WaitCost = 3600,
                            GateReasons = new[] { "shop_not_open_yet" },
                            BlockReasons = new[] { "interact_shop_service_time_blocked" }
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(report, availability);

        var candidate = Assert.Single(ranked);
        Assert.Equal("deferred", candidate.TimelineStatus);
        Assert.Equal(900, candidate.ScheduledStartTime);
        Assert.Equal(3600, candidate.ScheduledWaitCost);
        Assert.Equal("windowed_available", candidate.AvailabilityClass);
        Assert.False(candidate.AllowedNow);
        Assert.True(candidate.AllowedToday);
        Assert.Equal(900, candidate.NextOpenTime);
        Assert.Equal(1700, candidate.ClosesAt);
        Assert.Contains("candidate_deferred_until_open", candidate.TimelineReasons);
        Assert.Contains("shop_not_open_yet", candidate.TimelineReasons);
        Assert.Contains("interact_shop_service_time_blocked", candidate.TimelineReasons);
    }

    [Fact]
    public void RankSkipsInteractEndpointWhenShopCannotOpenToday()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 1800,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "executor.interact",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "interact:Town:11,10:OpenShop:SeedShop",
                            Kind = "interact_endpoint",
                            Available = false,
                            AllowedNow = false,
                            AllowedToday = false,
                            EffectiveOpenTime = 900,
                            ClosesAt = 1700,
                            GateReasons = new[] { "shop_closed_for_day" }
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        Assert.Empty(ranked);
    }

    [Fact]
    public void RankSkipsUnavailableCandidateWhoseClockGateIsOpenButRuntimePreconditionsBlock()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 1850,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "economy.buy_supplies",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "purchase:Carpenter:(O)390:interact:ScienceHouse:8,19",
                            Kind = "interact_endpoint",
                            Available = false,
                            AllowedNow = true,
                            AllowedToday = true,
                            EffectiveOpenTime = 900,
                            ClosesAt = 2000,
                            BlockReasons = new[]
                            {
                                "interact_menu_must_be_clear",
                                "interact_shop_owner_npc_not_at_service_counter"
                            }
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(
            new BaselineTrainingReport(),
            availability);

        Assert.Empty(ranked);
    }

    [Fact]
    public void RankSkipsInteractEndpointWhenItWouldFinishAfterClose()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 1659,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "executor.interact",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "interact:Town:11,10:OpenShop:SeedShop",
                            Kind = "interact_endpoint",
                            Available = true,
                            AllowedNow = true,
                            AllowedToday = true,
                            ClosesAt = 1700,
                            EstimatedTicks = 120
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        Assert.Empty(ranked);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("connector_gate_closed", true)]
    [InlineData("connector_active_festival_transit_closed", true)]
    [InlineData("route_gate_not_open_yet", true)]
    [InlineData("insufficient_currency_for_purchase", false)]
    [InlineData("inventory_item_protected_from_auto_sell", false)]
    [InlineData("item_not_accepted_by_shop_preview", false)]
    [InlineData("non_plain_object_purchase_side_effects_unmodeled", false)]
    [InlineData("non_positive_sell_price", false)]
    [InlineData("plantable_seed_requires_explicit_surplus_authorization", false)]
    [InlineData("recipe_purchase_discards_item_and_learns_recipe", false)]
    [InlineData("shop_has_no_salable_item_tags", false)]
    [InlineData("shop_sale_preview_not_enabled", false)]
    [InlineData("synchronized_or_limited_stock_requires_post_state_audit", false)]
    [InlineData("social_talk_no_positive_friendship_delta", false)]
    [InlineData("unknown_non_clock_precondition", false)]
    public void OpeningLaterDoesNotEraseIndependentCandidateBlockers(string reason, bool admitted)
    {
        var candidate = new EventCandidate
        {
            CandidateId = "windowed-with-original-blockers", Kind = "route_connector_tile", Available = false,
            AllowedNow = false, AllowedToday = true, NextOpenTime = 900, ClosesAt = 1700,
            EstimatedTicks = 30, WaitCost = 3600,
            GateReasons = new[] { "shop_not_open_yet" },
            BlockReasons = string.IsNullOrEmpty(reason)
                ? new[] { "interact_shop_service_time_blocked" }
                : new[] { "interact_shop_service_time_blocked", reason }
        };
        var social = reason.StartsWith("social_", StringComparison.Ordinal);
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 800,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = social ? "social.talk_npc" : "economy.buy_supplies",
                    EventCandidates = new[] { new EventCandidate
                    {
                        CandidateId = "independent-ready-work", Kind = "interact_endpoint", Available = true,
                        EstimatedTicks = 30
                    } }.Concat(social ? Array.Empty<EventCandidate>() : new[] { candidate }).ToArray(),
                    SocialCandidates = social ? new[] { candidate } : Array.Empty<EventCandidate>()
                }
            }
        };
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        Assert.Contains(ranked, row => row.CandidateId == "independent-ready-work");
        var deferred = ranked.Where(row => row.CandidateId == candidate.CandidateId).ToArray();
        if (admitted) Assert.Equal("deferred", Assert.Single(deferred).TimelineStatus);
        else Assert.Empty(deferred);
        Assert.Contains("interact_shop_service_time_blocked", candidate.BlockReasons);
        if (!string.IsNullOrEmpty(reason)) Assert.Contains(reason, candidate.BlockReasons);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void DeferredEligibilityPreservesExplicitAvailabilityAndEmptyBlockers(
        bool available, bool knownEmptyBlockers, bool admitted)
    {
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 800,
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "executor.interact",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "windowed", Kind = "interact_endpoint", Available = available,
                            AllowedNow = false, AllowedToday = true, NextOpenTime = 900, ClosesAt = 1700,
                            EstimatedTicks = 30, WaitCost = 3600,
                            BlockReasons = knownEmptyBlockers ? Array.Empty<string>() : null!
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        if (admitted) Assert.Equal("deferred", Assert.Single(ranked).TimelineStatus);
        else Assert.Empty(ranked);
    }

    [Fact]
    public void RankIncludesAvailableRecoveryRefreshCandidates()
    {
        var report = new BaselineTrainingReport
        {
            OptionScores = new[]
            {
                new BaselineOptionScore { OptionId = "recovery.stabilize_day", AverageTotalReward = 0.02 }
            }
        };
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "recovery.stabilize_day",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "recovery:refresh_plan_after_stabilization",
                            Kind = "recovery_refresh_plan",
                            Available = true,
                            ExpectedEffect = "executor.wait_ticks=30;urgent_risks_rechecked",
                            EstimatedTicks = 30
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(report, availability);

        var candidate = Assert.Single(ranked);
        Assert.Equal("recovery:refresh_plan_after_stabilization", candidate.CandidateId);
        Assert.Equal("recovery_refresh_plan", candidate.Kind);
        Assert.Equal("executor.wait_ticks=30;urgent_risks_rechecked", candidate.ExpectedEffect);
        Assert.Equal(30, candidate.EstimatedTicks);
    }

    [Fact]
    public void RankUsesTransparentMachineValueSignals()
    {
        var report = new BaselineTrainingReport
        {
            OptionScores = new[]
            {
                new BaselineOptionScore { OptionId = "farm.process_machines", AverageTotalReward = 0.03 }
            }
        };
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "farm.process_machines",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "machine-input:Farm:64,15:slot0:(O)262",
                            Kind = "load_machine_input_tile",
                            Available = true,
                            ExpectedEffect = "machine_input_opportunity_cost=15;machine_input_value_basis=transparent_input_sale_price_output_unknown",
                            EstimatedTicks = 90
                        },
                        new EventCandidate
                        {
                            CandidateId = "machine-output:Farm:65,15:(O)348",
                            Kind = "collect_machine_output_tile",
                            Available = true,
                            ExpectedEffect = "output_stack=1;output_sale_price=120;output_total_value=120;machine_value_basis=held_item_sale_price_times_stack",
                            EstimatedTicks = 90
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(report, availability);

        Assert.Equal(2, ranked.Length);
        Assert.Equal("machine-output:Farm:65,15:(O)348", ranked[0].CandidateId);
        Assert.Equal("collect_machine_output_tile", ranked[0].Kind);
        Assert.True(ranked[0].Score > ranked[1].Score);
    }

    [Fact]
    public void RankUsesPredictedMachineInputNetValueWhenAvailable()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "farm.process_machines",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "machine-input:Farm:64,15:slot0:(O)262",
                            Kind = "load_machine_input_tile",
                            Available = true,
                            ExpectedEffect = "machine_input_opportunity_cost=15;predicted_output_total_value=200;machine_additional_consumed_total_value=50;predicted_output_net_value=135;machine_input_value_basis=predicted_output_total_value_minus_transparent_input_and_additional_consumed_sale_price",
                            EstimatedTicks = 90
                        },
                        new EventCandidate
                        {
                            CandidateId = "machine-input:Farm:65,15:slot1:(O)262",
                            Kind = "load_machine_input_tile",
                            Available = true,
                            ExpectedEffect = "machine_input_opportunity_cost=15;machine_input_value_basis=transparent_input_sale_price_output_unknown",
                            EstimatedTicks = 90
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        Assert.Equal(2, ranked.Length);
        Assert.Equal("machine-input:Farm:64,15:slot0:(O)262", ranked[0].CandidateId);
        Assert.True(ranked[0].Score > ranked[1].Score);
    }

    [Fact]
    public void RankPrioritizesProfitableMachineInputOverLowerValueReadyOutput()
    {
        var availability = new OptionAvailabilityEnvelope
        {
            Options = new[]
            {
                new OptionAvailability
                {
                    OptionId = "farm.process_machines",
                    EventCandidates = new[]
                    {
                        new EventCandidate
                        {
                            CandidateId = "machine-output:Farm:65,15:(O)348",
                            Kind = "collect_machine_output_tile",
                            Available = true,
                            ExpectedEffect = "output_stack=1;output_sale_price=120;output_total_value=120;machine_value_basis=held_item_sale_price_times_stack",
                            EstimatedTicks = 90
                        },
                        new EventCandidate
                        {
                            CandidateId = "machine-input:Farm:64,15:slot0:(O)262",
                            Kind = "load_machine_input_tile",
                            Available = true,
                            ExpectedEffect = "machine_input_opportunity_cost=15;predicted_output_total_value=200;predicted_output_net_value=185;machine_input_value_basis=predicted_output_total_value_minus_transparent_input_sale_price",
                            EstimatedTicks = 90
                        }
                    }
                }
            }
        };

        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);

        Assert.Equal(2, ranked.Length);
        Assert.Equal("machine-input:Farm:64,15:slot0:(O)262", ranked[0].CandidateId);
        Assert.Equal("load_machine_input_tile", ranked[0].Kind);
        Assert.True(ranked[0].Score > ranked[1].Score);
    }

}
