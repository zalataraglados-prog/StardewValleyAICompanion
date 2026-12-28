using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public static partial class QueueReplanFilter
{
    public static bool ShouldYieldAfterTalk(
        JsonObject item, int selectedIndex, JsonObject next, JsonObject execution, JsonObject fresh)
    {
        if (ReadString(item, "option_id") != "executor.social_interact" ||
            ReadParameter(item, "social_action_kind") != "talk" ||
            ReadString(next, "option_id") is not ("executor.move_to_tile" or "executor.traverse_connector") ||
            selectedIndex < 0 || ReadAcceptedCandidateIndex(next) != selectedIndex + 1 ||
            ReadString(execution, "option_id") != "executor.social_interact" ||
            ReadString(execution, "status") != "applied" || !IsTrainingVerifiedExecution(execution) ||
            ReadString(execution, "social_action_kind") != "talk" ||
            execution["social_talked_to_today_before"]?.GetValue<bool>() != false ||
            execution["social_talked_to_today_after"]?.GetValue<bool>() != true ||
            execution["social_dialogue_open_after"]?.GetValue<bool>() != true ||
            fresh["state"]?["menus"] is not JsonObject menus)
            return false;

        var npc = ReadParameter(item, "npc_name");
        if (string.IsNullOrWhiteSpace(npc) || ReadString(execution, "social_npc_name") != npc ||
            ReadString(execution, "social_current_dialogue_speaker_name_after") != npc) return false;
        var frame = new SnapshotEnvelope();
        frame.State["menus"] = JsonSerializer.SerializeToElement(menus);
        return BoundContactDialogue.Speaker(frame) == npc;
    }
}
