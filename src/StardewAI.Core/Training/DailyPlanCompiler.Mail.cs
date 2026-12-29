using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Training;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training;

public sealed partial class DailyPlanCompiler
{
    private const int MailboxOpenMinutes = 1;

    // Look only at the owned, local head of the queue. Opening must unlock a
    // known location event without an inventory attachment or a player choice.
    internal static PolicyEventCandidatePrediction? LocalQuestLetter(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, int clock)
    {
        if (rows.Where(r => r.Rank == 1).Take(2).ToArray() is not
            [{ OptionId: "mail.process_letter", Available: true, TimelineStatus: "ready_now",
               Kind: "mailbox_approach" or "open_mailbox_letter", EnergyCost: 0 } mail] ||
            mail.LocationId != ReadStateFieldString(snapshot, "player", "location_id") ||
            !ReadableStatus(ReadStateFieldStatus(snapshot, "quests", "mailbox_processing")) ||
            ReadStateFieldValue(snapshot, "quests", "mailbox_processing") is not { ValueKind: JsonValueKind.Object } box ||
            ReadString(box, "status") != "ready" || ReadString(box, "mailbox_location_id") != mail.LocationId ||
            ReadNullableInt(box, "attachment_slot_upper_bound") != 0 ||
            ReadString(box, "mail_data_sha256") is not { Length: 64 } digest ||
            digest != CandidateParameter(mail, "mail_data_sha256") ||
            !EventQuestLetter(box, clock, CandidateParameter(mail, "target_runtime_identity")) ||
            rows.Count(r => r.CandidateId == mail.CandidateId) != 1 ||
            ReadNullableInt(box, "stand_tile_x") is not int x || ReadNullableInt(box, "stand_tile_y") is not int y)
            return null;

        var atStand = ReadStateFieldIntOptional(snapshot, "player", "tile_x") == x &&
            ReadStateFieldIntOptional(snapshot, "player", "tile_y") == y;
        if (mail.Kind == "mailbox_approach")
            return !atStand && mail.TileX == x && mail.TileY == y ? mail : null;
        return atStand && CandidateInt(mail, "stand_tile_x") == x && CandidateInt(mail, "stand_tile_y") == y &&
            mail.TileX.HasValue && mail.TileY.HasValue && mail.TileX == ReadNullableInt(box, "mailbox_action_tile_x") &&
            mail.TileY == ReadNullableInt(box, "mailbox_action_tile_y") ? mail : null;
    }

    private static bool EventQuestLetter(JsonElement box, int clock, string? mailId)
    {
        if (!box.TryGetProperty("constructor_effect_classes", out var effects) || effects.ValueKind != JsonValueKind.Array ||
            effects.GetArrayLength() != 1 || effects[0].ValueKind != JsonValueKind.String || !effects[0].ValueEquals("quest_immediate") ||
            !box.TryGetProperty("directives", out var script) || script.ValueKind != JsonValueKind.Array ||
            script.GetArrayLength() != 1 || script[0].ValueKind != JsonValueKind.Object || ReadString(script[0], "command") != "quest" ||
            !script[0].TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.Array ||
            args.GetArrayLength() != 2 || args[0].ValueKind != JsonValueKind.String || args[1].ValueKind != JsonValueKind.String ||
            !args[1].ValueEquals("true") || !VanillaBasicQuestEventRouteCatalog.TryGet(args[0].GetString()!, "Quest", out var route))
            return false;
        return route.RequiredMailId == ReadString(box, "pending_mail_id") && mailId == route.RequiredMailId &&
            clock <= route.EndTimeInclusive;
    }

    private static IEnumerable<SmallModelPlanStep> MailboxApproachSteps(PolicyEventCandidatePrediction candidate)
    {
        if (!candidate.TileX.HasValue || !candidate.TileY.HasValue)
            return Array.Empty<SmallModelPlanStep>();
        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "mailbox_approach", 0),
                Kind = "move_to_tile",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = 1,
                Preconditions = new[] { "candidate_id:" + candidate.CandidateId, "mailbox_first_identity_matches=true" },
                ExpectedEffects = new[] { "player_at_owned_mailbox_stand_tile=true", "fresh_snapshot_replan_required=true" },
                SafetyConstraints = new[] { "native_collision_path_only", "do_not_warp", "owned_mailbox_only" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> OpenMailboxLetterSteps(PolicyEventCandidatePrediction candidate)
    {
        if (!candidate.TileX.HasValue || !candidate.TileY.HasValue ||
            !int.TryParse(CandidateParameter(candidate, "stand_tile_x"), NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
            !int.TryParse(CandidateParameter(candidate, "stand_tile_y"), NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
            string.IsNullOrWhiteSpace(CandidateParameter(candidate, "target_runtime_identity")))
        {
            return Array.Empty<SmallModelPlanStep>();
        }
        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "open_mailbox_letter", 0),
                Kind = "interact",
                TargetLocation = candidate.LocationId,
                TargetTileX = candidate.TileX,
                TargetTileY = candidate.TileY,
                EstimatedMinutes = MailboxOpenMinutes,
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "player_at_owned_mailbox_stand_tile=true",
                    "mailbox_first_identity_matches=true",
                    "attachment_capacity_sufficient=true"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect, "fresh_snapshot_replan_required=true" },
                SafetyConstraints = new[] { "interaction_kind=map_action", "expected_action_type=Mailbox", "GameLocation.mailbox_only", "do_not_mutate_mail_state_directly" },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> ProcessOpenLetterSteps(PolicyEventCandidatePrediction candidate)
    {
        if (string.IsNullOrWhiteSpace(CandidateParameter(candidate, "target_runtime_identity")) ||
            string.IsNullOrWhiteSpace(CandidateParameter(candidate, "mail_menu_identity_sha256")))
        {
            return Array.Empty<SmallModelPlanStep>();
        }
        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "process_open_letter", 0),
                Kind = "close_menu",
                TargetLocation = candidate.LocationId,
                EstimatedMinutes = 1,
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "menus.active_menu.type=LetterViewerMenu",
                    "mail_menu_identity_matches=true",
                    "attachment_capacity_sufficient=true"
                },
                ExpectedEffects = new[] { candidate.ExpectedEffect, "fresh_snapshot_replan_required=true" },
                SafetyConstraints = new[] { "native_LetterViewerMenu_receiveLeftClick_only", "reuse_executor.close_menu", "do_not_mutate_mail_inventory_recipe_money_quest_or_special_order_state_directly" },
                FailurePolicy = new[] { "stop_refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }

    private static IEnumerable<SmallModelPlanStep> MailInputWaitSteps(
        PolicyEventCandidatePrediction candidate)
    {
        var waitTicks = Math.Clamp(
            CandidateInt(candidate, "retry_wait_ticks") ?? 30,
            1,
            MaxWaitTicksPerStep);
        return new[]
        {
            new SmallModelPlanStep
            {
                StepId = StepId(candidate, "mail_input_wait", 0),
                Kind = "wait_ticks",
                WaitTicks = waitTicks,
                EstimatedMinutes = TicksToMinutes(waitTicks),
                Preconditions = new[]
                {
                    "candidate_id:" + candidate.CandidateId,
                    "menus.active_menu.type=LetterViewerMenu",
                    "same_mail_menu_identity=true"
                },
                ExpectedEffects = new[]
                {
                    "letter_viewer.can_receive_input=true",
                    "fresh_snapshot_replan_required=true"
                },
                SafetyConstraints = new[]
                {
                    "native_menu_timer_only",
                    "do_not_mutate_mail_or_menu_state"
                },
                FailurePolicy = new[] { "refresh_snapshot_and_replan" },
                Parameters = candidate.Parameters
            }
        };
    }
}
