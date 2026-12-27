using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.NativeRules;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Options;
using StardewAI.Core.OptionRegistry;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    internal static string[] ValidateMineElevatorBinding(SmallModelAction action, SnapshotEnvelope snapshot)
    {
        // Re-select from live evidence so a changed landing, menu or retreat decision
        // cannot inherit an earlier command's authorization.
        var expectedKind = action.OptionId switch
        {
            "executor.interact" => "open_mine_elevator",
            "executor.move_to_tile" => "mine_elevator_approach",
            "executor.close_menu" => "select_mine_elevator_floor",
            _ => string.Empty
        };
        var resume = ReadParameter(action, "continuation.option_id") == "mining.reach_depth";
        var request = new OptionAvailabilityCandidate
        {
            OptionId = resume ? "mining.reach_depth" : "mining.use_elevator",
            Parameters = resume
                ? action.Parameters.Where(p => p.Name.StartsWith("continuation.", StringComparison.Ordinal) &&
                    p.Name != "continuation.option_id")
                    .Select(p => new SmallModelActionParameter { Name = p.Name.Substring("continuation.".Length), Value = p.Value })
                    .ToArray()
                : action.Parameters.Where(p => p.Name is "target_depth" or "target_location_family").ToArray()
        };
        var options = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { request }, true);
        if (!options.Options.Where(o => o.Available).SelectMany(o => o.EventCandidates).Any(c =>
            c.Available && c.Kind == expectedKind && c.LocationId == ReadParameter(action, "target_location") &&
            c.Parameters.All(p => ReadParameter(action, p.Name) == p.Value)))
            return new[] { "mine_elevator_binding_drifted" };
        return Array.Empty<string>();
    }

    private static string[] ValidateMineElevatorMenuPlan(SmallModelAction action, SnapshotEnvelope snapshot)
    {
        var state = ReadStateFieldValue(snapshot, "menus", "menu_specific_state");
        if (!state.HasValue || state.Value.ValueKind != JsonValueKind.Object ||
            !string.Equals(ReadString(state.Value, "kind"), "mine_elevator", StringComparison.Ordinal))
            return new[] { "mine_elevator_transparent_menu_state_missing" };

        var menu = state.Value;
        var reasons = new List<string>();
        var target = ReadIntParameter(action, "expected_mine_level_after") ?? ReadIntParameter(action, "target_depth");
        if (!target.HasValue)
            reasons.Add("mine_elevator_target_depth_required");
        else if (!OrdinaryMineElevator.IsCheckpoint(target.Value))
            reasons.Add("mine_elevator_target_checkpoint_invalid");
        if (target == 0 && ReadBool(menu, "is_current_location_mineshaft") != true)
            reasons.Add("mine_elevator_floor_zero_requires_loaded_mineshaft");
        if (target == ReadInt(menu, "current_mine_level", -1))
            reasons.Add("mine_elevator_target_is_current_level");

        var identity = ReadString(menu, "menu_identity_sha256");
        if (string.IsNullOrWhiteSpace(identity) ||
            !string.Equals(ReadParameter(action, "mine_elevator_menu_identity_sha256"), identity, StringComparison.Ordinal) ||
            !string.Equals(ReadParameter(action, "target_runtime_identity"), identity, StringComparison.Ordinal))
            reasons.Add("mine_elevator_menu_identity_mismatch");
        if (!string.Equals(ReadParameter(action, "target_runtime_type"), "MineElevatorMenu", StringComparison.Ordinal))
            reasons.Add("mine_elevator_runtime_type_mismatch");
        if (!string.Equals(ReadParameter(action, "target_location_family"), "ordinary_mines", StringComparison.Ordinal))
            reasons.Add("mine_elevator_requires_ordinary_mines_family");

        var selectable = target.HasValue && menu.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array &&
            entries.EnumerateArray().Any(entry => ReadInt(entry, "floor", -1) == target.Value && ReadBool(entry, "selectable") == true);
        if (!selectable)
            reasons.Add("mine_elevator_target_not_selectable_in_live_menu");
        return reasons.Distinct(StringComparer.Ordinal).ToArray();
    }
}
