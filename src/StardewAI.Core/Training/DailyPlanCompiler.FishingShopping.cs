using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.NativeRules;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training
{
    public sealed partial class DailyPlanCompiler
    {
        private static int PlannedCandidateEnergy(PolicyEventCandidatePrediction candidate) =>
            candidate.Kind == "catch_fish"
                ? Execution.FishingAttemptBudgetPolicy.PlannedEnergy(candidate.EnergyCost,
                    CandidateInt(candidate, "acquisition_retry_required_attempt_count"))
                : candidate.EnergyCost;

        private static IEnumerable<SmallModelPlanStep> CatchFishSteps(PolicyEventCandidatePrediction candidate)
        {
            var retryAttemptCountText = CandidateParameter(
                candidate,
                "acquisition_retry_required_attempt_count");
            var retryAttemptCount = string.IsNullOrWhiteSpace(
                    retryAttemptCountText)
                ? 1
                : CandidateInt(
                    candidate,
                    "acquisition_retry_required_attempt_count");
            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue ||
                !CandidateInt(candidate, "bobber_tile_x").HasValue ||
                !CandidateInt(candidate, "bobber_tile_y").HasValue ||
                !CandidateInt(candidate, "rod_slot_index").HasValue ||
                string.IsNullOrWhiteSpace(CandidateParameter(candidate, "rule_key")) ||
                !string.Equals(CandidateParameter(candidate, "outcome_distribution_complete"), "true", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(CandidateParameter(candidate, "outcome_distribution_json")) ||
                string.IsNullOrWhiteSpace(CandidateParameter(candidate, "possible_qualified_item_ids_json")) ||
                !string.IsNullOrWhiteSpace(CandidateParameter(candidate, "expected_qualified_item_id")) ||
                !retryAttemptCount.HasValue ||
                retryAttemptCount.Value <= 0 ||
                retryAttemptCount.Value >
                    StochasticRetryPolicy.MaximumIndependentAttemptCount)
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var routeDistance = CandidateInt(candidate, "route_distance_tiles") ?? 0;
            var steps = new List<SmallModelPlanStep>();
            if (routeDistance > 0)
            {
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_fishing_stand", 0),
                    Kind = "move_to_tile",
                    TargetLocation = candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = Execution.GameClockBudgetPolicy.MovementTilesToGameMinutes(routeDistance),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + candidate.TileX + "," + candidate.TileY },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler", "no_direct_coordinate_teleport" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = new[]
                    {
                        Parameter("max_movement_tiles", Math.Max(1, routeDistance).ToString(System.Globalization.CultureInfo.InvariantCulture))
                    }
                });
            }
            for (var attempt = 1; attempt <= retryAttemptCount.Value; attempt++)
            {
                var attemptParameters = retryAttemptCount.Value == 1
                    ? candidate.Parameters
                    : candidate.Parameters.Concat(new[]
                    {
                        Parameter(
                            "acquisition_retry_attempt_ordinal",
                            attempt.ToString(
                                System.Globalization.CultureInfo.InvariantCulture))
                    }).ToArray();
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "catch_fish", steps.Count),
                    Kind = "catch_fish",
                    TargetLocation = candidate.LocationId,
                    TargetTileX = candidate.TileX,
                    TargetTileY = candidate.TileY,
                    EstimatedMinutes = TicksToMinutes(Math.Max(1, candidate.EstimatedTicks - routeDistance * 12)),
                    Preconditions = new[]
                    {
                        "candidate_id:" + candidate.CandidateId,
                        "player_at_fishing_stand=true",
                        "fishing_context_revalidated=true"
                    },
                    ExpectedEffects = new[] { candidate.ExpectedEffect },
                    SafetyConstraints = new[]
                    {
                        "legal_player_equivalent_fishing_inputs_only",
                        "no_forced_catch_result",
                        "success_requires_observed_post_state"
                    },
                    FailurePolicy = new[] { "cancel_safely_refresh_snapshot_and_replan" },
                    Parameters = attemptParameters
                });
            }
            return steps;
        }

        private static IEnumerable<SmallModelPlanStep> InteractEndpointSteps(PolicyEventCandidatePrediction candidate)
        {
            var steps = new List<SmallModelPlanStep>();
            var continuation = ShopObjectiveContinuation(candidate);
            var standTile = ParseCoordinate(candidate.ExpectedEffect, "move_to_adjacent=");
            if (standTile.HasValue)
            {
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "move_to_adjacent", 0),
                    Kind = "move_to_tile",
                    TargetLocation = candidate.LocationId,
                    TargetTileX = standTile.Value.X,
                    TargetTileY = standTile.Value.Y,
                    EstimatedMinutes = TicksToMinutes(candidate.EstimatedTicks),
                    Preconditions = new[] { "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "player.tile=" + standTile.Value.X + "," + standTile.Value.Y },
                    SafetyConstraints = new[] { "collision_checked_by_action_queue_compiler" },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = continuation
                });
            }

            if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            {
                return steps;
            }

            var interactionKind = CandidateParameter(candidate, "interaction_kind");
            if (string.IsNullOrWhiteSpace(interactionKind))
            {
                interactionKind = "map_action";
            }
            var expectedActionType = CandidateParameter(candidate, "expected_action_type");
            if (string.IsNullOrWhiteSpace(expectedActionType))
            {
                expectedActionType = ParseValue(candidate.ExpectedEffect, "preview_interact=");
            }
            if (string.IsNullOrWhiteSpace(expectedActionType))
            {
                expectedActionType = "OpenShop";
            }

            var dialogueResponse = DialogueShopRules.ForAction(expectedActionType);
            steps.Add(new SmallModelPlanStep
            {
                StepId = StepId(candidate, "interact", 1),
                Kind = "interact",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = 1,
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "target_tile_adjacent=true" },
                ExpectedEffects = !string.Equals(interactionKind, "map_action", StringComparison.Ordinal)
                    ? new[] { candidate.ExpectedEffect }
                    : dialogueResponse != null
                    ? new[] { "menus.active_menu.is_open=true", "DialogueBox", "interact_map_action_" + expectedActionType }
                    : new[] { "menus.active_menu.is_open=true", "interact_map_action_" + expectedActionType },
                SafetyConstraints = new[] { "interaction_kind=" + interactionKind, "expected_action_type=" + expectedActionType },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = new[]
                    {
                        Parameter("interaction_kind", interactionKind),
                        Parameter("expected_action_type", expectedActionType)
                    }
                    .Concat(candidate.Parameters.Where(parameter =>
                        parameter.Name is not ("interaction_kind" or "expected_action_type") &&
                        !parameter.Name.StartsWith("continuation.", StringComparison.Ordinal)))
                    .Concat(continuation)
                    .ToArray()
            });
            var isAnimalPurchase = string.Equals(
                continuation.FirstOrDefault(parameter => string.Equals(parameter.Name, "continuation.option_id", StringComparison.Ordinal))?.Value,
                "animals.purchase",
                StringComparison.Ordinal);
            if (isAnimalPurchase)
            {
                return steps;
            }
            if (dialogueResponse != null)
            {
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "dialogue_shop_response", 2),
                    Kind = "choose_dialogue_response",
                    EstimatedMinutes = 1,
                    Preconditions = new[] { "active_menu.type=DialogueBox", "candidate_id:" + candidate.CandidateId },
                    ExpectedEffects = new[] { "menus.active_menu.is_open=true", "ShopMenu" },
                    SafetyConstraints = new[] { "dialogue_response_whitelisted", "expected_shop_id=" + dialogueResponse.ResolveTarget(candidate.ShopId) },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                    Parameters = new[]
                        {
                            Parameter("expected_dialogue_key", dialogueResponse.DialogueKey),
                            Parameter("dialogue_response_key", dialogueResponse.ResponseKey),
                            Parameter("expected_shop_id", dialogueResponse.ResolveTarget(candidate.ShopId))
                        }
                        .Concat(continuation)
                        .ToArray()
                });
            }
            return steps;
        }

        private static IEnumerable<SmallModelPlanStep> BuyShopItemSteps(PolicyEventCandidatePrediction candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate.QualifiedItemId))
            {
                return Array.Empty<SmallModelPlanStep>();
            }

            var steps = new List<SmallModelPlanStep>();
            var continuation = ShopObjectiveContinuation(candidate);
            var safetyWaitTicks = CandidateInt(
                candidate,
                "runtime.shop_menu_safety_wait_ticks");
            if (safetyWaitTicks is > 0)
            {
                var boundedWaitTicks = Math.Clamp(
                    safetyWaitTicks.Value,
                    1,
                    MaxWaitTicksPerStep);
                steps.Add(new SmallModelPlanStep
                {
                    StepId = StepId(candidate, "wait_for_shop_menu_ready", 0),
                    Kind = "wait_ticks",
                    WaitTicks = boundedWaitTicks,
                    EstimatedMinutes = TicksToMinutes(boundedWaitTicks),
                    Preconditions = new[]
                    {
                        "shop_menu_open=true",
                        "shop_menu_safety_timer_active=true",
                        "candidate_id:" + candidate.CandidateId
                    },
                    ExpectedEffects = new[]
                    {
                        "shop_menu_safety_timer_elapsed=true",
                        "fresh_snapshot_replan_required=true"
                    },
                    SafetyConstraints = new[]
                    {
                        "bounded_native_shop_menu_readiness_wait",
                        "purchase_continuation_identity_preserved"
                    },
                    FailurePolicy = new[] { "refresh_snapshot_and_replan_same_purchase" },
                    Parameters = continuation
                });
            }

            steps.Add(PurchaseStep(candidate, steps.Count));
            // A funded owner settles this one payment before selecting another
            // unit. Only its intermediate slice can end at the open counter.
            if (steps.Count == 1 && candidate.OptionId == "economy.buy_supplies" &&
                !string.IsNullOrEmpty(CandidateParameter(candidate, "continuation.seed_purchase_marker")) &&
                CandidateInt(candidate, "continuation.seed_counter_remaining") is > 1 &&
                CandidateInt(candidate, "continuation.output_stack_per_purchase") == 1)
                return steps;
            if (steps.Count == 1 && FirstUsePurchase(candidate) is { } supply)
                steps.Add(PurchaseStep(supply, steps.Count, firstUse: true));
            steps.Add(new SmallModelPlanStep
            {
                StepId = StepId(candidate, "close_shop_menu", steps.Count),
                Kind = "close_menu",
                EstimatedMinutes = 1,
                Preconditions = new[] { "shop_menu_open=true", "candidate_id:" + candidate.CandidateId, "purchase_attempt_completed=true" },
                ExpectedEffects = new[] { "menus.active_menu.is_open=false" },
                SafetyConstraints = new[] { "close_only_safe_whitelisted_menu", "post_purchase_menu_cleanup" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = continuation
            });
            return steps;
        }

        // Independent orders retain separate payments. Only share stock and
        // inventory constraints that can be proved from the current shop.
        private static string? ShopBatchBlock(SnapshotEnvelope snapshot,
            List<SmallModelPlanStep> accepted, SmallModelPlanStep[] work)
        {
            if (!accepted.Any(s => s.Kind == "buy_shop_item") ||
                !ReadableStatus(ReadStateFieldStatus(snapshot, "menus", "shop_stock")) ||
                ReadStateFieldValue(snapshot, "menus", "shop_stock") is not { ValueKind: JsonValueKind.Object } shop ||
                !shop.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return null;

            var shopId = ReadString(shop, "shop_id");
            var rows = entries.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object)
                .ToLookup(row => ReadString(row, "qualified_item_id"), StringComparer.Ordinal);
            var orders = accepted.Concat(work)
                .Where(s => s.Kind == "buy_shop_item" && ReadParameter(s.Parameters, "expected_shop_id") == shopId)
                .GroupBy(s => (Item: ReadParameter(s.Parameters, "qualified_item_id"),
                    Stock: ReadParameter(s.Parameters, "expected_stock_id")));
            var incoming = new Dictionary<(string Item, int Quality), long>();
            foreach (var order in orders)
            {
                var (item, stock) = order.Key;
                if (string.IsNullOrWhiteSpace(item)) continue;
                var matches = rows[item].Where(row => string.IsNullOrEmpty(stock) ||
                    ReadString(row, "synced_key") == stock).Take(2).ToArray();
                if (matches is not [var row] || !ReadBool(row, "executor_purchase_enabled")) continue;

                // Each native order buys once, even if it yields a stack or
                // its parent objective still requests several more purchases.
                if (!ReadBool(row, "infinite_stock", fallback: true) &&
                    ReadNullableInt(row, "stock") is int left && left >= 0 && order.Count() > left)
                    return "shop_batch_stock_exhausted";
                if (ReadNullableInt(row, "stack") is not int stack || stack <= 0 ||
                    ReadNullableInt(row, "quality") is not int grade || grade < 0 ||
                    ReadBool(row, "is_recipe") || ReadBool(row, "action_when_purchased_may_discard_or_mutate")) continue;
                var key = (item, grade);
                incoming[key] = incoming.GetValueOrDefault(key) + (long)stack * order.Count();
            }

            if (DailyPlanResourceBudget.KnownEmptySlots(snapshot) is not int slots) return null;
            long used = 0;
            foreach (var ((item, grade), quantity) in incoming)
            {
                if (new PickupStack(grade).ExistingRoom(snapshot, item) is not { } available || quantity <= available.Room)
                    continue;
                var (room, limit) = available;
                used += limit is > 0 ? 1 + (quantity - room - 1) / limit.Value : 1;
                if (used > slots) return "shop_batch_inventory_full";
            }
            return null;
        }

        private static PolicyEventCandidatePrediction? FirstUsePurchase(PolicyEventCandidatePrediction order)
        {
            var stock = CandidateParameter(order, "visit.first_use_stock");
            var product = CandidateParameter(order, "visit.first_use_item");
            if (!CrabPotSupplyIdentity.Matches(order) || order.QualifiedItemId != "(O)710" ||
                !CrabPotSupplyIdentity.Matches(order.OptionId, order.ShopId, product, "bait") ||
                string.IsNullOrWhiteSpace(stock) || stock == CandidateParameter(order, "continuation.stock_id") ||
                CandidateInt(order, "visit.first_use_price") is not int price || price is <= 0 or > 5 ||
                CandidateInt(order, "visit.total_price") != (long)order.UnitPrice + price)
                return null;

            // One selected goal, two exact native orders. Never inherit the pot's
            // stock identity, or let the dependent purchase start a new goal.
            var quote = new EconomicCandidate
            {
                ItemId = "685", QualifiedItemId = product, ShopId = order.ShopId, StockId = stock,
                Quantity = 1, UnitPrice = price, OutputStack = 1, OutputQuality = 0
            };
            return new PolicyEventCandidatePrediction
            {
                CandidateId = order.CandidateId, OptionId = order.OptionId, ShopId = order.ShopId,
                ItemId = quote.ItemId, QualifiedItemId = product, Quantity = 1, UnitPrice = price,
                Parameters = CandidateOptionAvailabilityEvaluator.PurchaseContinuationParameters(
                    quote, order.LocationId, new[] { Parameter("continuation.option_id", order.OptionId) })
                    .Append(Parameter(CrabPotSupplyIdentity.KindParameter, "bait")).ToArray()
            };
        }

        private static SmallModelPlanStep PurchaseStep(PolicyEventCandidatePrediction candidate, int index, bool firstUse = false)
        {
            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("qualified_item_id", candidate.QualifiedItemId),
                Parameter("quantity", "1")
            };
            if (candidate.Quantity > 1)
            {
                parameters.Add(Parameter("requested_quantity", candidate.Quantity.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(candidate.ItemId))
            {
                parameters.Add(Parameter("shop_item_id", candidate.ItemId));
            }
            if (candidate.UnitPrice > 0)
            {
                parameters.Add(Parameter("max_unit_price", candidate.UnitPrice.ToString()));
                parameters.Add(Parameter(
                    "expected_unit_price",
                    candidate.UnitPrice.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(candidate.ShopId))
            {
                parameters.Add(Parameter("expected_shop_id", candidate.ShopId));
            }
            var stockId = CandidateParameter(
                candidate,
                "continuation.stock_id");
            if (!string.IsNullOrWhiteSpace(stockId))
            {
                parameters.Add(Parameter("expected_stock_id", stockId));
            }
            var outputStack = CandidateInt(
                candidate,
                "continuation.output_stack_per_purchase");
            if (outputStack is > 0)
            {
                parameters.Add(Parameter(
                    "expected_output_stack",
                    outputStack.Value.ToString()));
            }
            var outputQuality = CandidateInt(
                candidate,
                "continuation.output_quality");
            if (outputQuality is >= 0)
            {
                parameters.Add(Parameter(
                    "expected_output_quality",
                    outputQuality.Value.ToString()));
            }
            parameters.AddRange(ShopObjectiveContinuation(candidate));
            if (firstUse)
                parameters.Add(Parameter("visit.dependency", "first_use"));
            return new SmallModelPlanStep
            {
                StepId = StepId(candidate, "buy_shop_item", index),
                Kind = "buy_shop_item",
                EstimatedMinutes = 1,
                Preconditions = new[] { "shop_menu_open=true", "candidate_id:" + candidate.CandidateId },
                ExpectedEffects = new[] { "player.inventory_count_increases", "player.money_decreases" },
                SafetyConstraints = new[] { "purchase_parameters_from_transparent_shop_stock", "quantity_one_safe_purchase_slice" },
                FailurePolicy = new[] { "close_menu_refresh_snapshot_and_replan" },
                Parameters = parameters.ToArray()
            };
        }

        private static SmallModelActionParameter[] ShopObjectiveContinuation(
            PolicyEventCandidatePrediction candidate)
        {
            return candidate.Parameters
                .Where(parameter => parameter.Name.StartsWith(
                    "continuation.",
                    StringComparison.Ordinal))
                .ToArray();
        }

    }
}
