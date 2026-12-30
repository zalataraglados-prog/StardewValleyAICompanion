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

    // Only the current local head can be operated. A flexible visit can also
    // afford a plain notice that stands in front of a verified unlock.
    internal static PolicyEventCandidatePrediction? LocalQuestLetter(SnapshotEnvelope snapshot,
        PolicyEventCandidatePrediction[] rows, int clock, bool beforeVisit = false)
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
            ReadString(box, "pending_mail_id") is not { Length: > 0 } head ||
            head != CandidateParameter(mail, "target_runtime_identity") ||
            !AdvancesQuestMail(snapshot, box, head, clock, beforeVisit) ||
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

    private static bool AdvancesQuestMail(SnapshotEnvelope snapshot, JsonElement box, string head,
        int clock, bool beforeVisit)
    {
        var quest = ImmediateQuestId(box);
        if (quest is not null && VanillaBasicQuestEventRouteCatalog.TryGet(quest, "Quest", out var route))
            return route.RequiredMailId == head && clock <= route.EndTimeInclusive;

        if (!beforeVisit || !ReadBool(box, "mail_data_found") || !ReadBool(box, "mail_received_on_open") ||
            !TryReadDeliveredQueue(snapshot, box, head, out var ids))
            return false;

        // Data/Quests 1 is a Location quest. Leave the trip to the existing
        // GoSomewhereQuest route. Only the head exposes authoritative directives.
        const string invitation = "wizardJunimoNote";
        if (head == invitation) return quest == "1" && NeedsTowerInvitation(snapshot);
        return EmptyArray(box, "directives") && EmptyArray(box, "constructor_effect_classes") &&
            ids.Skip(1).Any(id => id == invitation ? NeedsTowerInvitation(snapshot)
                : VanillaBasicQuestEventRouteCatalog.CanStartFromMail(id, clock));
    }

    // Only mailbox_processing preserves delivery order. The bridge sorts quests.mailbox
    // for display, so use it to cross-check identities, never to choose the head.
    private static bool TryReadDeliveredQueue(SnapshotEnvelope snapshot, JsonElement box, string head,
        out List<string> ids)
    {
        ids = new();
        if (!box.TryGetProperty("queue_mail_ids_native_order", out var queue) || queue.ValueKind != JsonValueKind.Array ||
            queue.GetArrayLength() == 0 || ReadNullableInt(box, "queue_count") != queue.GetArrayLength() ||
            !TryReadStrictStateFieldValue(snapshot, "quests", "mailbox", out var mailbox) ||
            mailbox.ValueKind != JsonValueKind.Array || mailbox.GetArrayLength() != queue.GetArrayLength())
            return false;
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in mailbox.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } id ||
                string.IsNullOrWhiteSpace(id) || !remaining.Add(id)) return false;
        }
        foreach (var item in queue.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } id ||
                !remaining.Remove(id)) return false;
            ids.Add(id);
        }
        return ids[0] == head;
    }

    private static bool EmptyArray(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;

    private static bool NeedsTowerInvitation(SnapshotEnvelope snapshot) =>
        TryReadStrictStateFieldValue(snapshot, "world_progress", "community_center", out var center) &&
        center.ValueKind == JsonValueKind.Object && ReadNullableBool(center, "joja_membership_received") == false &&
        center.TryGetProperty("lifecycle", out var life) && life.ValueKind == JsonValueKind.Object &&
        ReadString(life, "projection_status") == "complete_locked_base_1.6.15" &&
        ReadBool(life, "door_unlock_received") && ReadBool(life, "first_junimo_note_seen") &&
        ReadNullableBool(life, "wizard_letter_received") == false &&
        ReadNullableBool(life, "all_area_completion_mails_received") == false &&
        ReadNullableBool(life, "can_read_junimo_text_received") == false &&
        life.TryGetProperty("junimo_text_event", out var entry) && entry.ValueKind == JsonValueKind.Object &&
        ReadString(entry, "event_id") == "112" && ReadBool(entry, "asset_locked") &&
        ReadNullableBool(entry, "event_seen") == false && ReadNullableBool(entry, "event_active") == false;

    private static string? ImmediateQuestId(JsonElement box)
    {
        if (!box.TryGetProperty("constructor_effect_classes", out var effects) || effects.ValueKind != JsonValueKind.Array ||
            effects.GetArrayLength() != 1 || effects[0].ValueKind != JsonValueKind.String || !effects[0].ValueEquals("quest_immediate") ||
            !box.TryGetProperty("directives", out var script) || script.ValueKind != JsonValueKind.Array ||
            script.GetArrayLength() != 1 || script[0].ValueKind != JsonValueKind.Object || ReadString(script[0], "command") != "quest" ||
            !script[0].TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.Array ||
            args.GetArrayLength() != 2 || args[0].ValueKind != JsonValueKind.String || args[1].ValueKind != JsonValueKind.String ||
            !args[1].ValueEquals("true"))
            return null;
        return args[0].GetString();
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
