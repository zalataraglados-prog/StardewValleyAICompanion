using System;
using System.Collections.Generic;
using System.Linq;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Execution;

namespace StardewAI.Core.Training
{
    public sealed class EventCandidateRanker
    {
        private readonly EventCandidateTimelineScheduler timelineScheduler;

        public EventCandidateRanker()
            : this(new EventCandidateTimelineScheduler())
        {
        }

        public EventCandidateRanker(EventCandidateTimelineScheduler timelineScheduler)
        {
            this.timelineScheduler = timelineScheduler;
        }

        public PolicyEventCandidatePrediction[] Rank(BaselineTrainingReport report, OptionAvailabilityEnvelope availability)
        {
            return Rank(report, availability, string.Empty);
        }

        public PolicyEventCandidatePrediction[] Rank(
            BaselineTrainingReport report,
            OptionAvailabilityEnvelope availability,
            string goalId)
        {
            var optionScores = report.OptionScores.ToDictionary(score => score.OptionId, StringComparer.Ordinal);
            var ranked = new List<PolicyEventCandidatePrediction>();
            var professionChoiceActive = availability.Options
                .SelectMany(option => option.EventCandidates)
                .Any(candidate => candidate.Available && candidate.Kind == "choose_profession");
            var mailProcessingActive = availability.Options
                .SelectMany(option => option.EventCandidates)
                .Any(candidate => candidate.Available && candidate.Kind == "process_open_letter");
            var mandatoryMenuRecovery = !professionChoiceActive && !mailProcessingActive && availability.Options
                .SelectMany(option => option.EventCandidates)
                .Any(candidate => candidate.Available && IsMandatoryMenuRecovery(candidate.Kind));
            var mandatoryDayRecovery = !professionChoiceActive &&
                !mailProcessingActive &&
                !mandatoryMenuRecovery &&
                availability.Options
                    .SelectMany(option => option.EventCandidates)
                    .Any(candidate => candidate.Available && IsMandatoryDayRecovery(candidate.Kind));
            foreach (var option in availability.Options)
            {
                var seenCandidateIds = new HashSet<string>(StringComparer.Ordinal);
                var legalEventCandidates = option.EventCandidates
                    .Where(CanEnterTimeline)
                    .Where(candidate => !professionChoiceActive || candidate.Kind == "choose_profession")
                    .Where(candidate => !mailProcessingActive || candidate.Kind == "process_open_letter")
                    .Where(candidate => !mandatoryMenuRecovery || IsMandatoryMenuRecovery(candidate.Kind))
                    .Where(candidate => !mandatoryDayRecovery || IsMandatoryDayRecovery(candidate.Kind))
                    .ToArray();
                foreach (var ec in legalEventCandidates)
                {
                    if (!string.IsNullOrEmpty(ec.CandidateId))
                    {
                        seenCandidateIds.Add(ec.CandidateId);
                    }
                }

                var legalSocialCandidates = option.SocialCandidates
                    .Where(CanEnterTimeline)
                    .Where(_ => !professionChoiceActive &&
                        !mailProcessingActive &&
                        !mandatoryMenuRecovery &&
                        !mandatoryDayRecovery)
                    .Where(sc => string.IsNullOrEmpty(sc.CandidateId) || seenCandidateIds.Add(sc.CandidateId));

                var combined = legalEventCandidates.Concat(legalSocialCandidates);

                foreach (var candidate in combined)
                {
                    var anvilDemand = candidate.Kind ==
                        "load_machine_input_tile"
                            ? AnvilReforgeStrategicDemandProjection
                                .Read(
                                    candidate.ExpectedEffect,
                                    goalId)
                            : AnvilReforgeStrategicDemand.Blocked;
                    var goalSupport = candidate.Kind ==
                            "craft_machine_item" ||
                        candidate.Kind == "place_machine_item" &&
                        (candidate.ExpectedEffect.Contains(
                             "machine_demand_class=priority_task_requirement",
                             StringComparison.Ordinal) ||
                         candidate.ExpectedEffect.Contains(
                             "machine_acquisition_route_support_json=",
                             StringComparison.Ordinal))
                            ? ExplicitGoalSupportProjection.Read(
                                candidate.Kind,
                                candidate.ExpectedEffect,
                                goalId)
                            : null;
                    var directedEconomicLoad = option.OptionId == "farm.load_supported_machine_input" &&
                        !string.IsNullOrWhiteSpace(goalId) && goalId != "grandpa.maximum_21" &&
                        ParseValue(candidate.ExpectedEffect, "machine_support_demand_class=") == "production_capacity_requirement";
                    if ((option.OptionId == "farm.establish_supported_machine_capacity" || directedEconomicLoad) &&
                        !SupportedMachineCapacityMatchesGoal(
                            candidate,
                            goalSupport,
                            goalId))
                    {
                        continue;
                    }
                    var machineSupportIntentId =
                        ExplicitGoalSupportProjection.IsSupported(
                            goalSupport)
                            ? string.Equals(
                                  goalSupport?.Status,
                                  ExplicitGoalSupportProjection
                                      .AcquisitionRouteSupportStatus,
                                  StringComparison.Ordinal)
                                ? candidate.Parameters.FirstOrDefault(parameter =>
                                      string.Equals(
                                          parameter.Name,
                                          "machine_capacity_support_intent_id",
                                          StringComparison.Ordinal))?.Value ??
                                  string.Empty
                                : "machine-support:" +
                                  goalId + ":" +
                                  candidate.CandidateId +
                                  ":fleet=" +
                                  ParseValue(
                                      candidate.ExpectedEffect,
                                      "placed_same_machine_count=") +
                                  ":required=" +
                                  ParseValue(
                                      candidate.ExpectedEffect,
                                      "required_additional_machine_count=")
                            : string.Empty;
                    var expectedEffect =
                        candidate.ExpectedEffect +
                        AnvilReforgeStrategicDemandProjection
                            .ExpectedEffectSuffix(
                                anvilDemand) +
                        (goalSupport is null
                            ? string.Empty
                            : ExplicitGoalSupportProjection
                                .ExpectedEffectSuffix(
                                    goalSupport));
                    var parameters = candidate.Parameters
                        .Concat(
                            AnvilReforgeStrategicDemandProjection
                                .Parameters(anvilDemand))
                        .Concat(
                            goalSupport is null
                                ? Array.Empty<
                                    StardewAI.Contracts.Execution
                                        .SmallModelActionParameter>()
                                : ExplicitGoalSupportProjection
                                    .Parameters(goalSupport))
                        .Where(parameter =>
                            string.IsNullOrWhiteSpace(
                                machineSupportIntentId) ||
                            !string.Equals(
                                parameter.Name,
                                "machine_support_intent_id",
                                StringComparison.Ordinal))
                        .Concat(string.IsNullOrWhiteSpace(
                            machineSupportIntentId)
                                ? Array.Empty<
                                    StardewAI.Contracts.Execution
                                        .SmallModelActionParameter>()
                                :
                                [
                                    new StardewAI.Contracts.Execution
                                        .SmallModelActionParameter
                                    {
                                        Name = "machine_support_intent_id",
                                        Value = machineSupportIntentId
                                    }
                                ])
                        .ToArray();
                    var baseReward = optionScores.TryGetValue(option.OptionId, out var optionScore)
                        ? optionScore.AverageTotalReward
                        : 0;
                    var urgencySignal = candidate.Kind == "water_crop_tile" ? 0.05 : 0;
                    if (candidate.Kind == "route_connector_tile")
                    {
                        urgencySignal = 0.02;
                    }

                    if (candidate.Kind == "interact_endpoint")
                    {
                        urgencySignal = 0.03;
                    }

                    if (candidate.Kind == "recovery_refresh_plan" ||
                        candidate.Kind == NativeControlSettleRecovery.CandidateKind)
                    {
                        urgencySignal = 0.04;
                    }
                    if (candidate.Kind == "recovery_close_menu" ||
                        candidate.Kind == Infrastructure.NativeNpcQuestionRecovery.CandidateKind)
                    {
                        urgencySignal = 0.25;
                    }
                    if (candidate.Kind == "recovery_claim_fishing_item_grab_reward")
                    {
                        urgencySignal = 0.3;
                    }
                    if (candidate.Kind ==
                        StageOneMandatoryMenuRecovery
                            .ProfessionInputSettleKind)
                    {
                        urgencySignal = 0.29;
                    }
                    if (candidate.Kind == "choose_profession")
                    {
                        var preferenceRank = ParseInt(candidate.ExpectedEffect, "baseline_preference_rank=") ?? 99;
                        urgencySignal = 0.30 + Math.Max(0, 10 - preferenceRank) * 0.001;
                    }
                    if (candidate.Kind == "recovery_return_home")
                    {
                        urgencySignal = 0.5;
                    }
                    if (candidate.Kind == "recovery_sleep_immediately")
                    {
                        urgencySignal = 0.75;
                    }
                    if (candidate.Kind == "recovery_resume_sleep_prompt")
                    {
                        urgencySignal = 1.0;
                    }
                    if (candidate.Kind == "plant_seed_tile")
                    {
                        urgencySignal = PlantingTimingSignal(candidate.ExpectedEffect) + PlantingValueSignal(candidate.ExpectedEffect);
                    }
                    if (candidate.Kind == "harvest_crop_tile")
                    {
                        urgencySignal = 0.06;
                    }
                    if (candidate.Kind == "harvest_giant_crop_tile")
                    {
                        urgencySignal = 0.065;
                    }
                    if (candidate.Kind == "clear_obstacle_tile" ||
                        candidate.Kind == "clear_farm_resource_clump" ||
                        candidate.Kind == "clear_green_rain_resource_clump")
                    {
                        urgencySignal = 0.025;
                    }
                    if (candidate.Kind == "collect_machine_output_tile")
                    {
                        urgencySignal = 0.04 + MachineOutputValueSignal(candidate.ExpectedEffect, goalId);
                    }
                    if (candidate.Kind == "load_machine_input_tile")
                    {
                        urgencySignal = 0.035 +
                            MachineInputOpportunityCostSignal(
                                candidate.ExpectedEffect, goalId) +
                            MachineSupportContinuationSignal(
                                candidate.ExpectedEffect) +
                            anvilDemand.EffectiveDemandScore *
                            0.05;
                    }
                    if (candidate.Kind == "craft_machine_item")
                    {
                        urgencySignal =
                            MachineInfrastructureDemandSignal(
                                candidate.ExpectedEffect) +
                            (goalSupport?.Score ?? 0);
                    }
                    if (candidate.Kind == "relocate_machine_item")
                    {
                        urgencySignal = MachineLayoutBenefitSignal(
                            candidate.ExpectedEffect);
                    }
                    if (candidate.Kind == "place_machine_item")
                    {
                        urgencySignal =
                            MachineSupportContinuationSignal(
                                candidate.ExpectedEffect);
                    }
                    if (candidate.Kind == "craft_storage_item")
                    {
                        urgencySignal = candidate.ExpectedEffect.Contains(
                            "storage_demand_class=bootstrap_ordinary_storage",
                            StringComparison.Ordinal)
                                ? 0.12
                                : 0.08;
                    }
                    if (candidate.Kind == "catch_fish")
                    {
                        urgencySignal = 0.03;
                    }
                    if (candidate.Kind == "collect_spawned_object")
                    {
                        urgencySignal = 0.035;
                    }
                    if (candidate.Kind == "harvest_ginger")
                    {
                        urgencySignal = 0.04;
                    }
                    if (candidate.Kind == "harvest_bush")
                    {
                        urgencySignal = candidate.QualifiedItemId == "(O)73" ? 0.07 : 0.04;
                    }
                    if (candidate.Kind == "claim_mine_reward_chest")
                    {
                        urgencySignal = candidate.QualifiedItemId == "(O)434" ? 0.09 : 0.05;
                    }
                    if (candidate.Kind == "collect_crab_pot")
                    {
                        urgencySignal = 0.04;
                    }
                    if (candidate.Kind == "collect_fish_pond_output")
                    {
                        urgencySignal = 0.045;
                    }
                    if (candidate.Kind == "complete_fish_pond_request")
                    {
                        urgencySignal = 0.055;
                    }
                    if (candidate.Kind == "pan_ore_spot")
                    {
                        urgencySignal = 0.04;
                    }
                    if (candidate.Kind == "ship_inventory_item_to_bin")
                    {
                        urgencySignal = 0.025 + ShippingValueSignal(candidate);
                    }
                    // Compare the trip, but leave EstimatedTicks as the price of
                    // the first walk. Calendar admission reserves later legs once.
                    long costTicks = Math.Max(0, candidate.EstimatedTicks);
                    if (candidate.Kind == "route_connector_tile" && option.OptionId != "recovery.stabilize_day")
                        costTicks += (long)ConnectorRouteExecutionBudgetPolicy.UnpaidMinutes(candidate.Parameters) *
                            GameClockBudgetPolicy.RuntimeUpdatesPerSecond * GameClockBudgetPolicy.RealMillisecondsPerGameMinute / 1000;
                    var costSignal = Math.Max(0, candidate.EnergyCost) * -0.001 + costTicks * -0.0001;
                    ranked.Add(new PolicyEventCandidatePrediction
                    {
                        CandidateId = candidate.CandidateId,
                        OptionId = option.OptionId,
                        Kind = candidate.Kind,
                        Score = Math.Round(baseReward + urgencySignal + costSignal, 4),
                        ExpectedReward = Math.Round(baseReward, 4),
                        Available = candidate.Available,
                        LocationId = candidate.LocationId,
                        TileX = candidate.TileX,
                        TileY = candidate.TileY,
                        ExpectedEffect = expectedEffect,
                        ItemId = candidate.ItemId,
                        QualifiedItemId = candidate.QualifiedItemId,
                        DisplayName = candidate.DisplayName,
                        SlotIndex = candidate.SlotIndex,
                        Quantity = candidate.Quantity,
                        ShopId = candidate.ShopId,
                        UnitPrice = candidate.UnitPrice,
                        TotalValue = candidate.TotalValue,
                        EstimatedTicks = candidate.EstimatedTicks,
                        EnergyCost = candidate.EnergyCost,
                        AvailabilityClass = candidate.AvailabilityClass,
                        AllowedNow = candidate.AllowedNow,
                        AllowedToday = candidate.AllowedToday,
                        NextOpenTime = candidate.NextOpenTime,
                        EffectiveOpenTime = candidate.EffectiveOpenTime,
                        ClosesAt = candidate.ClosesAt,
                        WaitCost = candidate.WaitCost,
                        GateReasons = candidate.GateReasons,
                        BlockReasons = candidate.BlockReasons,
                        Parameters = parameters,
                        CanShip = candidate.CanShip,
                        FullShipmentKnown = candidate.FullShipmentKnown,
                        FullShipmentEligible = candidate.FullShipmentEligible,
                        FullShipmentCurrentShippedCount = candidate.FullShipmentCurrentShippedCount,
                        FullShipmentAlreadyShipped = candidate.FullShipmentAlreadyShipped,
                        FullShipmentContributes = candidate.FullShipmentContributes,
                        AvailableStack = candidate.AvailableStack
                    });
                }

                foreach (var candidate in option.EconomicCandidates.Where(candidate =>
                    candidate.Available &&
                    !professionChoiceActive &&
                    !mailProcessingActive &&
                    !mandatoryMenuRecovery &&
                    !mandatoryDayRecovery))
                {
                    var baseReward = optionScores.TryGetValue(option.OptionId, out var optionScore)
                        ? optionScore.AverageTotalReward
                        : 0;
                    var valueSignal = candidate.Kind == "sell_shop_item"
                        ? candidate.TotalValue * 0.001
                        : -candidate.TotalValue * 0.0005;
                    ranked.Add(new PolicyEventCandidatePrediction
                    {
                        CandidateId = candidate.CandidateId,
                        OptionId = option.OptionId,
                        Kind = candidate.Kind,
                        Score = Math.Round(baseReward + valueSignal, 4),
                        ExpectedReward = Math.Round(baseReward, 4),
                        Available = candidate.Available,
                        ItemId = candidate.ItemId,
                        QualifiedItemId = candidate.QualifiedItemId,
                        DisplayName = candidate.DisplayName,
                        ShopId = candidate.ShopId,
                        SlotIndex = candidate.SlotIndex,
                        Quantity = candidate.Quantity,
                        UnitPrice = candidate.UnitPrice,
                        TotalValue = candidate.TotalValue,
                        CanShip = candidate.CanShip,
                        CanShopSell = candidate.CanShopSell,
                        FullShipmentKnown = candidate.FullShipmentKnown,
                        FullShipmentEligible = candidate.FullShipmentEligible,
                        FullShipmentCurrentShippedCount = candidate.FullShipmentCurrentShippedCount,
                        FullShipmentAlreadyShipped = candidate.FullShipmentAlreadyShipped,
                        FullShipmentContributes = candidate.FullShipmentContributes,
                        AvailabilityClass =
                            "current_economic_context",
                        AllowedNow = true,
                        AllowedToday = true,
                        BlockReasons = candidate.BlockReasons,
                        Parameters = candidate.Parameters
                    });
                }
            }

            var currentTime = ReadCurrentTime(availability);
            var scheduled = timelineScheduler.Schedule(
                ranked
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.OptionId, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal),
                currentTime);
            if (availability.TeacherTradeReplacementGold is { } costs &&
                goalId is "grandpa.maximum_21" or "goal.economy.earn_money")
                TeacherTradeComparison.Order(scheduled, costs);
            return scheduled;
        }

        private static bool IsMandatoryMenuRecovery(string kind) =>
            (kind is Infrastructure.NativeNpcQuestionRecovery.CandidateKind or "recovery_close_menu" or
                "recovery_claim_fishing_item_grab_reward") ||
            string.Equals(
                kind,
                StageOneMandatoryMenuRecovery.ProfessionInputSettleKind,
                StringComparison.Ordinal);

        private static bool CanEnterTimeline(EventCandidate candidate)
        {
            return candidate.Available ||
                candidate.AllowedNow == false &&
                candidate.AllowedToday == true &&
                candidate.BlockReasons is not null &&
                // Opening later resolves clock gates, not independent preconditions.
                candidate.BlockReasons.All(reason => reason is
                    "interact_shop_service_time_blocked" or
                    "connector_gate_closed" or
                    "connector_active_festival_transit_closed" or
                    "route_gate_not_open_yet");
        }

        private static bool IsMandatoryDayRecovery(string kind)
        {
            return kind is "recovery_return_home" or
                "recovery_sleep_immediately" or
                "recovery_resume_sleep_prompt" or
                NativeControlSettleRecovery.CandidateKind;
        }

        private static int ReadCurrentTime(OptionAvailabilityEnvelope availability)
        {
            return availability.CurrentTime > 0 ? availability.CurrentTime : 600;
        }

        private static double PlantingTimingSignal(string expectedEffect)
        {
            var adjustedGrowDays = ParseInt(expectedEffect, "adjusted_grow_days=");
            var daysRemaining = ParseInt(expectedEffect, "days_remaining_in_season=");
            if (!adjustedGrowDays.HasValue || !daysRemaining.HasValue)
            {
                return 0.03;
            }

            var maturitySlack = daysRemaining.Value - adjustedGrowDays.Value;
            if (maturitySlack < 0)
            {
                return -0.2;
            }

            var urgency = Math.Max(0, 14 - maturitySlack) * 0.003;
            var quickCrop = Math.Max(0, 12 - adjustedGrowDays.Value) * 0.001;
            return Math.Round(0.02 + urgency + quickCrop, 4);
        }

        private static double PlantingValueSignal(string expectedEffect)
        {
            var estimatedValue = ParseDouble(expectedEffect, "estimated_season_harvest_net_value=") ??
                ParseDouble(expectedEffect, "estimated_first_harvest_net_value=") ??
                ParseDouble(expectedEffect, "estimated_season_harvest_value=") ??
                ParseDouble(expectedEffect, "estimated_first_harvest_value=");
            var conservativeValue = ParseDouble(expectedEffect, "expected_season_harvest_net_value=") ??
                ParseDouble(expectedEffect, "expected_first_harvest_net_value=") ??
                ParseDouble(expectedEffect, "expected_season_harvest_value=") ??
                ParseDouble(expectedEffect, "expected_first_harvest_value=");
            var value = estimatedValue ?? conservativeValue;
            if (!value.HasValue)
            {
                return 0;
            }

            return Math.Round(Math.Clamp(value.Value * 0.0005, -0.05, 0.08), 4);
        }

        private static bool UseStoreQuotes(string goalId) =>
            goalId is "goal.economy.earn_money" or "grandpa.maximum_21";

        private static double MachineOutputValueSignal(string expectedEffect, string goalId)
        {
            var moneyGoal = UseStoreQuotes(goalId);
            var totalValue = moneyGoal ? null : ParseDouble(expectedEffect, "output_total_value=");
            if (!totalValue.HasValue)
            {
                var unitPrice = ParseDouble(expectedEffect, moneyGoal ? "output_store_price=" : "output_sale_price=");
                var stack = ParseDouble(expectedEffect, "output_stack=");
                if (unitPrice.HasValue && stack.HasValue)
                {
                    totalValue = unitPrice.Value * stack.Value;
                }
            }

            return totalValue.HasValue
                ? Math.Round(Math.Clamp(totalValue.Value * 0.0004, 0, 0.08), 4)
                : 0;
        }

        private static double MachineInputOpportunityCostSignal(string expectedEffect, string goalId)
        {
            if (expectedEffect.Contains("machine_input_batch_unknown=true", StringComparison.Ordinal)) return 0;
            var utilityDelta = ParseDouble(
                expectedEffect,
                "anvil_reforge_expected_utility_delta=");
            var improvementProbability = ParseDouble(
                expectedEffect,
                "anvil_reforge_improvement_probability=");
            var utilitySignal =
                utilityDelta.HasValue
                    ? Math.Clamp(
                        utilityDelta.Value * 0.10 +
                        ((improvementProbability ?? 0.5) -
                         0.5) * 0.02,
                        -0.04,
                        0.08)
                    : 0;
            var moneyGoal = UseStoreQuotes(goalId);
            var predictedNetValue = ParseDouble(expectedEffect,
                moneyGoal ? "machine_input_store_net_value=" : "predicted_output_net_value=");
            if (moneyGoal && !predictedNetValue.HasValue) return utilitySignal;
            if (predictedNetValue.HasValue)
            {
                return Math.Round(
                    Math.Clamp(
                        predictedNetValue.Value * 0.0003,
                        -0.04,
                        0.08) +
                    utilitySignal,
                    4);
            }

            var predictedOutputValue = ParseDouble(expectedEffect, "predicted_output_total_value=");
            var opportunityCost = ParseDouble(expectedEffect, "machine_input_opportunity_cost=") ??
                ParseDouble(expectedEffect, "input_sale_price=") * (ParseInt(expectedEffect, "machine_input_required_count=") ?? 1);
            if (predictedOutputValue.HasValue)
            {
                var netValue = predictedOutputValue.Value - (opportunityCost ?? 0) -
                    (ParseDouble(expectedEffect, "machine_additional_consumed_total_value=") ?? 0);
                return Math.Round(
                    Math.Clamp(
                        netValue * 0.0003,
                        -0.04,
                        0.08) +
                    utilitySignal,
                    4);
            }

            return opportunityCost.HasValue
                ? Math.Round(
                    Math.Clamp(
                        opportunityCost.Value * -0.0002,
                        -0.04,
                        0) +
                    utilitySignal,
                    4)
                : Math.Round(utilitySignal, 4);
        }

        private static double MachineInfrastructureDemandSignal(string expectedEffect)
        {
            return ParseInt(expectedEffect, "machine_demand_priority=") switch
            {
                300 => 0.18,
                200 => 0.10,
                100 => 0.05,
                _ => -0.20
            };
        }

        private static double MachineSupportContinuationSignal(
            string expectedEffect)
        {
            if (!string.Equals(
                    ParseValue(
                        expectedEffect,
                        "machine_support_continuation_status="),
                    "active",
                    StringComparison.Ordinal))
            {
                return 0;
            }

            return Math.Clamp(
                ParseDouble(
                    expectedEffect,
                    "machine_support_continuation_score=") ?? 0,
                0,
                0.12);
        }

        private static double MachineLayoutBenefitSignal(
            string expectedEffect)
        {
            var netBenefitTicks = ParseDouble(
                expectedEffect,
                "layout_net_benefit_ticks=");
            return netBenefitTicks.HasValue
                ? Math.Round(
                    Math.Clamp(
                        netBenefitTicks.Value * 0.00001,
                        0.01,
                        0.08),
                    4)
                : 0;
        }

        private static double ShippingValueSignal(EventCandidate candidate)
        {
            var totalValue = ParseDouble(candidate.ExpectedEffect, "total_shipping_value=");
            if (!totalValue.HasValue)
            {
                var salePrice = ParameterDouble(candidate, "sale_price");
                var quantity = ParameterDouble(candidate, "quantity");
                if (salePrice.HasValue && quantity.HasValue)
                {
                    totalValue = salePrice.Value * quantity.Value;
                }
            }

            var contributes = candidate.ExpectedEffect.Contains("full_shipment_contributes=true");
            var baseSignal = totalValue.HasValue
                ? Math.Round(Math.Clamp(totalValue.Value * 0.001, 0, 0.1), 4)
                : 0.01;
            var fullShipmentBonus = contributes ? 0.015 : 0;

            return baseSignal + fullShipmentBonus;
        }

        private static int? ParseInt(string source, string prefix)
        {
            var value = ParseValue(source, prefix);
            return int.TryParse(value, out var result) ? result : null;
        }

        private static double? ParseDouble(string source, string prefix)
        {
            var value = ParseValue(source, prefix);
            return double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var result)
                ? result
                : null;
        }

        private static double? ParameterDouble(EventCandidate candidate, string name)
        {
            var raw = candidate.Parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal))?.Value;
            return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var result)
                ? result
                : null;
        }

        private static bool SupportedMachineCapacityMatchesGoal(
            EventCandidate candidate,
            ExplicitGoalSupportDemand? goalSupport,
            string goalId)
        {
            if (string.Equals(
                    goalSupport?.Status,
                    ExplicitGoalSupportProjection.TaskSupportStatus,
                    StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(
                    goalSupport?.Status,
                    ExplicitGoalSupportProjection
                        .AcquisitionRouteSupportStatus,
                    StringComparison.Ordinal))
            {
                return true;
            }

            var continuationDemandClass = ParseValue(
                candidate.ExpectedEffect,
                "machine_support_demand_class=");
            if (string.Equals(
                    continuationDemandClass,
                    "priority_task_requirement",
                    StringComparison.Ordinal))
            {
                return string.Equals(
                    ParseValue(
                        candidate.ExpectedEffect,
                        "machine_support_continuation_status="),
                    "active",
                    StringComparison.Ordinal);
            }

            if (string.Equals(
                    continuationDemandClass,
                    "acquisition_route_requirement",
                    StringComparison.Ordinal))
            {
                return string.Equals(
                           ParseValue(
                               candidate.ExpectedEffect,
                               "machine_support_continuation_status="),
                           "active",
                           StringComparison.Ordinal) &&
                       string.Equals(
                           ParseValue(
                               candidate.ExpectedEffect,
                               "machine_support_goal_id="),
                           goalId,
                           StringComparison.Ordinal);
            }

            if (!string.Equals(
                    goalId,
                    "goal.economy.earn_money",
                    StringComparison.Ordinal))
            {
                return false;
            }

            if (string.Equals(
                    candidate.Kind,
                    "craft_machine_item",
                    StringComparison.Ordinal))
            {
                return string.Equals(
                    goalSupport?.Status,
                    ExplicitGoalSupportProjection.EconomicSupportStatus,
                    StringComparison.Ordinal);
            }

            return (string.Equals(
                        candidate.Kind,
                        "place_machine_item",
                        StringComparison.Ordinal) ||
                    string.Equals(
                        candidate.Kind,
                        "load_machine_input_tile",
                        StringComparison.Ordinal)) &&
                string.Equals(
                    ParseValue(
                        candidate.ExpectedEffect,
                        "machine_support_continuation_status="),
                    "active",
                    StringComparison.Ordinal) &&
                string.Equals(
                    ParseValue(
                        candidate.ExpectedEffect,
                        "machine_support_goal_id="),
                    goalId,
                    StringComparison.Ordinal);
        }

        private static string ParseValue(string source, string prefix)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return string.Empty;
            }

            foreach (var segment in source.Split(';'))
            {
                if (segment.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return segment.Substring(prefix.Length);
                }
            }

            return string.Empty;
        }
    }
}
