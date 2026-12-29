using System;
using System.Globalization;
using System.Linq;
using StardewAI.Contracts.State;
using StardewAI.Core.OptionRegistry;
using StardewAI.Contracts.Execution;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public sealed partial class ActionQueueCompiler
{
    // Only a reconstructed quest entry may open this cabinet and choose Endless.
    // Neither the generic map-action list nor the shop dialogue list is extended.
    private static bool IsKartEntry(SmallModelAction[] actions, int index, SnapshotEnvelope snapshot)
    {
        var start = actions[index].OptionId switch
        {
            "executor.interact" => index,
            "executor.choose_dialogue_response" => index - 1,
            _ => -1
        };
        if (start < 0 || start + 2 >= actions.Length ||
            actions[start].OptionId != "executor.interact" ||
            actions[start + 1].OptionId != "executor.choose_dialogue_response" ||
            actions[start + 2].OptionId != "executor.play_junimo_kart") return false;
        var open = actions[start];
        var reply = actions[start + 1];
        var play = actions[start + 2];
        static bool Has(SmallModelAction action, string name, string value) =>
            action.Parameters.Where(p => p.Name == name).Select(p => p.Value).SequenceEqual(new[] { value });
        if (!Has(open, "interaction_kind", "map_action") || !Has(open, "target_location", "Saloon") ||
            !Has(open, "expected_action_type", "Arcade_Minecart") ||
            !Has(reply, "expected_dialogue_key", "MinecartGame") || !Has(reply, "dialogue_response_key", "Endless") ||
            !Has(reply, "minigame_id", "MineCart") || !Has(reply, "minigame_mode", "2") ||
            !string.IsNullOrEmpty(ReadParameter(reply, "expected_shop_id"))) return false;

        var candidates = new CandidateOptionAvailabilityEvaluator().Evaluate(snapshot, new[] { "quest.advance" },
            includeExecutorCalibrationOptions: true).Options.SelectMany(o => o.EventCandidates);
        return candidates.Any(c => c is { Available: true, Kind: "play_junimo_kart", LocationId: "Saloon",
                TileX: int x, TileY: int y } &&
            MatchesTypedMapAction(open, snapshot, "Saloon", x, y, "Arcade_Minecart", "Arcade_Minecart") &&
            c.Parameters.All(p => Has(play, p.Name, p.Value) && (p.Name switch
            {
                "stand_tile_x" => Has(open, "compiler_context.player_tile_x_before_step", p.Value),
                "stand_tile_y" => Has(open, "compiler_context.player_tile_y_before_step", p.Value),
                _ when p.Name.StartsWith("quest_", StringComparison.Ordinal) =>
                    Has(open, p.Name, p.Value) && Has(reply, p.Name, p.Value),
                _ => true
            })));
    }

    private static CompiledActionStep[] CompilePlayJunimoKartStep(
        SmallModelAction action)
    {
        var target = ReadParameter(action, "minigame_target_score");
        var attempts = ReadParameter(action, "minigame_max_attempts");
        if (!int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetScore) || targetScore <= 0 ||
            !int.TryParse(attempts, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxAttempts) || maxAttempts <= 0)
        {
            return Array.Empty<CompiledActionStep>();
        }

        return new[]
        {
            Step(
                "play_junimo_kart",
                "MineCart:endless:target_score=" + targetScore + ":max_attempts=" + maxAttempts,
                "native_score_submitted_and_matching_JKScoreObjective_progress_verified",
                54000)
        };
    }
}
