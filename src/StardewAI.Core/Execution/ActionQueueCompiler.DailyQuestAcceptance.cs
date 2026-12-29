using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    private static string[] ValidateDailyQuestBoardOpen(
        SmallModelAction action, SnapshotEnvelope snapshot, int x, int y)
    {
        // Route training cannot open arbitrary map actions. Rebind this specific
        // request to the live offer and its distinct Help Wanted board.
        var map = ReadParameter(action, "target_location");
        var state = ReadStateFieldValue(snapshot, "quests", "daily_quest_offer");
        var coverage = ReadStateFieldValue(snapshot, "locations", "route_action_branch_coverage");
        if (map == "Town" && ReadStateFieldString(snapshot, "player", "location_id") == map &&
            state is { ValueKind: JsonValueKind.Object } offer &&
            ReadBool(offer, "available") == true && ReadBool(offer, "accepted_daily_quest") == false &&
            ReadString(offer, "board_action_raw") == "Billboard 3" &&
            coverage is { ValueKind: JsonValueKind.Object } grid && ReadString(grid, "location_id") == map &&
            grid.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array &&
            rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object &&
                ReadInt(r, "tile_x", int.MinValue) == x && ReadInt(r, "tile_y", int.MinValue) == y)
                .Take(2).ToArray() is [var row] &&
            ReadString(row, "source_property") == "Buildings.Action" &&
            ReadString(row, "branch") == "Billboard" && ReadString(row, "raw_action") == "Billboard 3" &&
            new CandidateOptionAvailabilityEvaluator().DailyQuestAcceptanceCandidates(snapshot) is
                [{ Available: true, Kind: "accept_daily_quest" } candidate] &&
            candidate.TileX == x && candidate.TileY == y && candidate.LocationId == map &&
            candidate.Parameters.Where(p => p.Name.StartsWith("quest_", StringComparison.Ordinal))
                .All(expected => action.Parameters.Where(p => p.Name == expected.Name)
                    .Select(p => p.Value).SequenceEqual(new[] { expected.Value })))
            return Array.Empty<string>();

        return new[] { "daily_quest_board_open_binding_mismatch" };
    }

    private static CompiledActionStep[] CompileAcceptDailyQuestStep(SmallModelAction action)
    {
        var fingerprint = ReadParameter(action, "quest_offer_fingerprint");
        var runtimeType = ReadParameter(action, "quest_runtime_type");
        if (string.IsNullOrWhiteSpace(fingerprint) || string.IsNullOrWhiteSpace(runtimeType))
        {
            return Array.Empty<CompiledActionStep>();
        }

        return new[]
        {
            Step(
                "accept_daily_quest",
                "Billboard:offer=" + fingerprint,
                "native_daily_quest_in_actor_quest_log_and_acceptedDailyQuest=true_and_daysLeft=2",
                60)
        };
    }

    private static string[] ValidateAcceptDailyQuestPlan(
        SmallModelAction action,
        SnapshotEnvelope snapshot)
    {
        if (action.OptionId != "executor.accept_daily_quest")
        {
            return Array.Empty<string>();
        }

        var reasons = new List<string>();
        var fingerprint = ReadParameter(action, "quest_offer_fingerprint");
        var runtimeType = ReadParameter(action, "quest_runtime_type");
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            reasons.Add("daily_quest_offer_fingerprint_required");
        }
        if (string.IsNullOrWhiteSpace(runtimeType))
        {
            reasons.Add("daily_quest_runtime_type_required");
        }
        if (!ActionSeesActiveMenuOpen(action, snapshot) ||
            !string.Equals(
                ReadParameter(action, "compiler_context.active_menu_type_before_step"),
                "Billboard",
                StringComparison.Ordinal))
        {
            reasons.Add("daily_quest_billboard_menu_not_open");
        }

        var state = ReadStateFieldValue(snapshot, "quests", "daily_quest_offer");
        if (!state.HasValue || state.Value.ValueKind != JsonValueKind.Object)
        {
            reasons.Add("daily_quest_offer_transparent_state_missing");
        }
        else
        {
            var offer = state.Value;
            if (ReadBool(offer, "can_accept") != true)
            {
                reasons.Add("daily_quest_native_can_accept_false");
            }
            if (!string.Equals(ReadString(offer, "offer_fingerprint"), fingerprint, StringComparison.Ordinal))
            {
                reasons.Add("daily_quest_offer_fingerprint_drifted");
            }
            if (!offer.TryGetProperty("quest", out var quest) || quest.ValueKind != JsonValueKind.Object ||
                !string.Equals(ReadString(quest, "runtime_type"), runtimeType, StringComparison.Ordinal))
            {
                reasons.Add("daily_quest_runtime_type_drifted");
            }
        }

        return reasons.Distinct(StringComparer.Ordinal).ToArray();
    }
}
