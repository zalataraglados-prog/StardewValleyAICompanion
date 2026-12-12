using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private static SmallModelAction PlanStepToAction(
            SmallModelPlanStep step,
            int stepIndex,
            int stepCount,
            bool precededByBoundedShopMenuReadinessWait,
            bool activeMenuOpenBeforeStep,
            string activeMenuTypeBeforeStep,
            string playerLocationBeforeStep,
            int? playerTileXBeforeStep,
            int? playerTileYBeforeStep)
        {
            var parameters = new List<SmallModelActionParameter>
            {
                Parameter("plan_step_kind", step.Kind),
                Parameter("target_location", step.TargetLocation),
                Parameter("compiler_context.plan_step_index", stepIndex.ToString()),
                Parameter("compiler_context.plan_step_count", stepCount.ToString()),
                Parameter("compiler_context.is_terminal_step", (stepIndex == stepCount - 1).ToString().ToLowerInvariant()),
                Parameter("compiler_context.active_menu_open_before_step", activeMenuOpenBeforeStep.ToString().ToLowerInvariant()),
                Parameter("compiler_context.active_menu_type_before_step", activeMenuTypeBeforeStep),
                Parameter("compiler_context.player_location_before_step", playerLocationBeforeStep)
            };

            if (precededByBoundedShopMenuReadinessWait)
            {
                parameters.Add(Parameter(
                    "compiler_context.preceded_by_bounded_shop_menu_readiness_wait",
                    "true"));
            }

            if (playerTileXBeforeStep.HasValue)
            {
                parameters.Add(Parameter(
                    "compiler_context.player_tile_x_before_step",
                    playerTileXBeforeStep.Value.ToString()));
            }
            if (playerTileYBeforeStep.HasValue)
            {
                parameters.Add(Parameter(
                    "compiler_context.player_tile_y_before_step",
                    playerTileYBeforeStep.Value.ToString()));
            }

            if (step.TargetTileX.HasValue)
            {
                parameters.Add(Parameter("target_tile_x", step.TargetTileX.Value.ToString()));
            }
            if (step.TargetTileY.HasValue)
            {
                parameters.Add(Parameter("target_tile_y", step.TargetTileY.Value.ToString()));
            }
            if (step.Direction.HasValue)
            {
                parameters.Add(Parameter("direction", step.Direction.Value.ToString()));
            }
            if (step.WaitTicks.HasValue)
            {
                parameters.Add(Parameter("wait_ticks", step.WaitTicks.Value.ToString()));
            }
            if (step.EstimatedMinutes.HasValue)
            {
                parameters.Add(Parameter("estimated_minutes", step.EstimatedMinutes.Value.ToString()));
            }
            parameters.AddRange(step.Preconditions.Select(value => Parameter("precondition", value)));
            parameters.AddRange(step.ExpectedEffects.Select(value => Parameter("expected_effect", value)));
            parameters.AddRange(step.SafetyConstraints.Select(value => Parameter("safety_constraint", value)));
            parameters.AddRange(step.FailurePolicy.Select(value => Parameter("failure_policy", value)));
            parameters.AddRange(step.Parameters);

            return new SmallModelAction
            {
                ActionId = string.IsNullOrWhiteSpace(step.StepId) ? "plan_step." + Guid.NewGuid().ToString("N") : step.StepId,
                OptionId = PlanStepOptionId(step.Kind),
                Rationale = "compiled from small_model_plan step",
                Parameters = parameters.ToArray()
            };
        }

        private static bool ShopMenuReadinessWaitMatchesPurchase(
            SmallModelPlanStep wait,
            SmallModelPlanStep purchase)
        {
            if (!string.Equals(wait.Kind, "wait_ticks", StringComparison.Ordinal) ||
                wait.WaitTicks is < 1 or > 60 ||
                !string.Equals(purchase.Kind, "buy_shop_item", StringComparison.Ordinal) ||
                !wait.Preconditions.Contains(
                    "shop_menu_open=true",
                    StringComparer.Ordinal) ||
                !wait.Preconditions.Contains(
                    "shop_menu_safety_timer_active=true",
                    StringComparer.Ordinal) ||
                !wait.SafetyConstraints.Contains(
                    "bounded_native_shop_menu_readiness_wait",
                    StringComparer.Ordinal) ||
                !wait.SafetyConstraints.Contains(
                    "purchase_continuation_identity_preserved",
                    StringComparer.Ordinal))
            {
                return false;
            }

            var identityNames = new[]
            {
                "continuation.option_id",
                "continuation.shop_id",
                "continuation.qualified_item_id",
                "continuation.stock_id",
                "continuation.output_stack_per_purchase",
                "continuation.output_quality",
                "continuation.max_unit_price",
                "continuation.quantity"
            };
            foreach (var name in identityNames)
            {
                var waitValue = UniquePlanStepParameter(wait, name);
                var purchaseValue = UniquePlanStepParameter(purchase, name);
                if (string.IsNullOrWhiteSpace(waitValue) ||
                    !string.Equals(waitValue, purchaseValue, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            var option = UniquePlanStepParameter(wait, "continuation.option_id");
            var supplyKind = UniquePlanStepParameter(wait, CrabPotSupplyIdentity.KindParameter);
            return (option == "economy.buy_supplies" ||
                    (CrabPotSupplyIdentity.Matches(option,
                        UniquePlanStepParameter(wait, "continuation.shop_id"),
                        UniquePlanStepParameter(wait, "continuation.qualified_item_id"), supplyKind) &&
                     supplyKind == UniquePlanStepParameter(purchase, CrabPotSupplyIdentity.KindParameter))) &&
                int.TryParse(
                    UniquePlanStepParameter(wait, "continuation.output_stack_per_purchase"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var outputStack) &&
                outputStack > 0 &&
                int.TryParse(
                    UniquePlanStepParameter(wait, "continuation.output_quality"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var outputQuality) &&
                outputQuality >= 0 &&
                int.TryParse(
                    UniquePlanStepParameter(wait, "continuation.max_unit_price"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var maxUnitPrice) &&
                maxUnitPrice >= 0 &&
                string.Equals(
                    UniquePlanStepParameter(wait, "continuation.quantity"),
                    "1",
                    StringComparison.Ordinal);
        }

        private static string UniquePlanStepParameter(
            SmallModelPlanStep step,
            string name)
        {
            var values = step.Parameters
                .Where(parameter => string.Equals(
                    parameter.Name,
                    name,
                    StringComparison.Ordinal))
                .Select(parameter => parameter.Value)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return values.Length == 1 ? values[0] : string.Empty;
        }

        private static string PlanStepOptionId(string kind)
        {
            return kind switch
            {
                "move_to_tile" => "executor.move_to_tile",
                "traverse_connector" => "executor.traverse_connector",
                "face_direction" => "executor.face_direction",
                "interact" => "executor.interact",
                "accept_daily_quest" => "executor.accept_daily_quest",
                "accept_special_order" => "executor.accept_special_order",
                "claim_quest_reward" => "executor.claim_quest_reward",
                "cancel_quest" => "executor.cancel_quest",
                "claim_adventure_guild_reward" => "executor.claim_adventure_guild_reward",
                "claim_prize_ticket" => "executor.claim_prize_ticket",
                "claim_mastery" => "executor.claim_mastery",
                "perform_emote" => "executor.perform_emote",
                "watch_movie" => "executor.watch_movie",
                "advance_story_event" => "executor.advance_story_event",
                "advance_story_event_minigame" => "executor.advance_story_event_minigame",
                "sleep" => "executor.sleep",
                "sleep_in_tent" => "recovery.sleep_in_tent",
                "escape_object_trap" => "recovery.escape_object_trap",
                "wait_ticks" => "executor.wait_ticks",
                "close_menu" => "executor.close_menu",
                "claim_fishing_item_grab_reward" =>
                    "executor.claim_fishing_item_grab_reward",
                "buy_shop_item" => "executor.buy_shop_item",
                "submit_tool_upgrade" => "executor.submit_tool_upgrade",
                "claim_tool_upgrade" => "executor.claim_tool_upgrade",
                "sell_shop_item" => "executor.sell_shop_item",
                "choose_dialogue_response" => "executor.choose_dialogue_response",
                "choose_animal_purchase_response" => "executor.choose_animal_purchase_response",
                "purchase_animal" => "executor.purchase_animal",
                "manage_animal" => "executor.manage_animal",
                "cook_recipe" => "executor.cook_recipe",
                "forge_item" => "executor.forge_item",
                "tailor_item" => "executor.tailor_item",
                "water_crop" => "executor.water_crop",
                "apply_fertilizer" => "executor.apply_fertilizer",
                "clear_obstacle" => "executor.clear_obstacle",
                "break_farm_resource_clump" => "executor.break_farm_resource_clump",
                "break_current_location_resource_clump" => "executor.break_current_location_resource_clump",
                "till_soil" => "executor.till_soil",
                "plant_seed" => "executor.plant_seed",
                "harvest_crop" => "executor.harvest_crop",
                "harvest_giant_crop" => "executor.harvest_giant_crop",
                "pickup_debris" => "executor.pickup_debris",
                "collect_spawned_object" => "executor.collect_spawned_object",
                "harvest_ginger" => "executor.harvest_ginger",
                "harvest_bush" => "executor.harvest_bush",
                "harvest_fruit_tree" => "executor.harvest_fruit_tree",
                "harvest_tree_product" => "executor.harvest_tree_product",
                "rummage_garbage" => "executor.rummage_garbage",
                "claim_mine_reward_chest" => "executor.claim_mine_reward_chest",
                "activate_calico_statue" => "executor.activate_calico_statue",
                "manage_multiplayer_wallet" => "executor.manage_multiplayer_wallet",
                "send_multiplayer_chat" => "executor.send_multiplayer_chat",
                "choose_bobber_style" => "executor.choose_bobber_style",
                "choose_jukebox_track" => "executor.choose_jukebox_track",
                "customize_player" => "executor.customize_player",
                "crack_geode" => "executor.crack_geode",
                "claim_pot_of_gold" => "rewards.claim_pot_of_gold",
                "claim_starter_gift" => "rewards.claim_starter_gift",
                "choose_dwarf_statue_power" => "mining.choose_dwarf_statue_power",
                "claim_statue_blessing" => "rewards.claim_statue_blessing",
                "rotate_house_plant" => "world.rotate_house_plant",
                "play_singing_stone" => "world.play_singing_stone",
                "collect_slime_ball" => "farming.collect_slime_ball",
                "withdraw_feed_hopper_hay" => "animals.withdraw_feed_hopper_hay",
                "collect_auto_grabber_contents" => "animals.collect_auto_grabber_contents",
                "use_mini_obelisk" => "movement.use_mini_obelisk",
                "collect_crab_pot" => "executor.collect_crab_pot",
                "load_crab_pot_bait" => "executor.load_crab_pot_bait",
                "place_crab_pot" => "executor.place_crab_pot",
                "collect_fish_pond_output" => "executor.collect_fish_pond_output",
                "complete_fish_pond_request" => "executor.complete_fish_pond_request",
                "manage_fish_pond" => "fishing.manage_fish_pond",
                "collect_animal_product" => "executor.collect_animal_product",
                "pet_interact" => "executor.pet_interact",
                "fill_pet_bowl" => "executor.fill_pet_bowl",
                "donate_museum_item" => "executor.donate_museum_item",
                "donate_field_office_piece" => "executor.donate_field_office_piece",
                "answer_field_office_survey" => "executor.answer_field_office_survey",
                "advance_gourmand_request" => "executor.advance_gourmand_request",
                "play_calico_jack" => "executor.play_calico_jack",
                "play_slots" => "executor.play_slots",
                "play_crane_game" => "executor.play_crane_game",
                "play_darts" => "executor.play_darts",
                "play_prairie_king" => "executor.play_prairie_king",
                "manage_grange_display" => "executor.manage_grange_display",
                "play_fair_fishing_game" => "executor.play_fair_fishing_game",
                "play_fair_slingshot_game" => "executor.play_fair_slingshot_game",
                "play_fair_strength_game" => "executor.play_fair_strength_game",
                "spin_fair_wheel" => "executor.spin_fair_wheel",
                "donate_community_center_item" => "executor.donate_community_center_item",
                "claim_community_center_bundle_reward" => "executor.claim_community_center_bundle_reward",
                "pay_community_center_vault_bundle" => "executor.pay_community_center_vault_bundle",
                "purchase_joja_membership" => "executor.purchase_joja_membership",
                "purchase_joja_project" => "executor.purchase_joja_project",
                "purchase_farmhouse_upgrade" => "executor.purchase_farmhouse_upgrade",
                "purchase_farmhouse_expansion" => "executor.purchase_farmhouse_upgrade",
                "renovate_home" => "executor.renovate_home",
                "select_safe_item_slot" => "executor.select_safe_item_slot",
                "pan_ore_spot" => "executor.pan_ore_spot",
                "collect_machine_output" => "executor.collect_machine_output",
                "load_machine_input" => "executor.load_machine_input",
                "name_hatched_animal" => "executor.name_hatched_animal",
                "craft_machine_item" => "executor.craft_machine_item",
                "craft_storage_item" => "executor.craft_storage_item",
                "craft_quest_item" => "executor.craft_quest_item",
                "craft_crab_pot" => "executor.craft_crab_pot",
                "craft_rain_totem" => "executor.craft_rain_totem",
                "use_rain_totem" => "executor.use_rain_totem",
                "construct_quest_building" => "executor.construct_building",
                "construct_building" => "executor.construct_building",
                "upgrade_building" => "executor.construct_building",
                "change_building_skin" => "executor.change_building_skin",
                "paint_building_region" => "executor.change_building_skin",
                "place_machine_item" => "executor.place_machine",
                "remove_machine_item" => "executor.remove_machine",
                "place_storage_item" => "executor.place_storage",
                "read_book" => "executor.read_book",
                "catch_fish" => "executor.catch_fish",
                "mine_stone" => "executor.mine_stone",
                "break_container" => "executor.break_container",
                "break_resource_clump" => "executor.break_resource_clump",
                "combat_monster" => "executor.combat_monster",
                "shoot_monster" => "executor.shoot_monster",
                "place_bomb" => "executor.place_bomb",
                "place_staircase" => "executor.place_staircase",
                "consume_food" => "executor.consume_food",
                "descend_ladder" => "executor.descend_ladder",
                "descend_shaft" => "executor.descend_shaft",
                "exit_mine" => "executor.exit_mine",
                "cool_volcano_lava" => "executor.cool_volcano_lava",
                "break_volcano_stone" => "executor.break_volcano_stone",
                "break_volcano_container" => "executor.break_volcano_container",
                "combat_volcano_monster" => "executor.combat_volcano_monster",
                "social_interact" => "executor.social_interact",
                "quest_npc_interact" => "executor.quest_npc_interact",
                "quest_drop_box_donate" => "executor.quest_drop_box_donate",
                "play_junimo_kart" => "executor.play_junimo_kart",
                "ship_inventory_item_to_bin" => "executor.ship_inventory_item_to_bin",
                "transfer_material" => "executor.transfer_material",
                _ => "unknown.plan_step"
            };
        }

        private static bool StepOpensMenu(SmallModelPlanStep step)
        {
            return step.ExpectedEffects.Any(effect =>
                effect.Contains("menus.active_menu.is_open=true", StringComparison.OrdinalIgnoreCase) ||
                effect.Contains("menus.sleep_prompt_context.prompt_open=true", StringComparison.OrdinalIgnoreCase) ||
                effect.Contains("menu_open", StringComparison.OrdinalIgnoreCase));
        }

        private static bool StepClosesMenu(SmallModelPlanStep step)
        {
            return step.ExpectedEffects.Any(effect =>
                effect.Contains("menus.active_menu.is_open=false", StringComparison.OrdinalIgnoreCase));
        }

        private static string InferredOpenedMenuType(SmallModelPlanStep step)
        {
            if (step.ExpectedEffects.Any(effect =>
                    effect.Contains("SpecialOrdersBoard", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("special_order_board", StringComparison.OrdinalIgnoreCase)))
            {
                return "SpecialOrdersBoard";
            }

            if (step.ExpectedEffects.Any(effect =>
                    effect.Contains("Billboard", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("daily_quest_board", StringComparison.OrdinalIgnoreCase)))
            {
                return "Billboard";
            }

            if (step.ExpectedEffects.Any(effect =>
                    effect.Contains("DialogueBox", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("dialogue", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_Blacksmith", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_Carpenter", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_Marnie", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_AdventureGuild", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_adventureGuild", StringComparison.OrdinalIgnoreCase)))
            {
                return "DialogueBox";
            }

            if (step.ExpectedEffects.Any(effect =>
                    effect.Contains("ShopMenu", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_OpenShop", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_Buy", StringComparison.OrdinalIgnoreCase) ||
                    effect.Contains("interact_map_action_JojaShop", StringComparison.OrdinalIgnoreCase)))
            {
                return "ShopMenu";
            }

            return string.Empty;
        }

    }
}
