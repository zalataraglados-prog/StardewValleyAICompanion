using System;
using System.Collections.Generic;

namespace StardewAI.Core.Training;

// This identity is only for reserving or declining a greeting. Neither the
// selected objective nor its completion evidence is interchangeable.
public static class DailyGreeting
{
    public static string? Target(string option, string kind, string id, IEnumerable<(string Name, string Value)> parameters)
    {
        var introduction = option == "quest.advance";
        var remote = kind == "route_connector_tile";
        if (!introduction && option != "social.talk_npc" ||
            !remote && kind != (introduction ? "quest_npc_interaction" : "social_talk_current")) return null;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in parameters)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (fields.TryGetValue(name, out var previous) && previous != value) return null;
            fields[name] = value;
        }
        string Read(string key) => fields.TryGetValue(key, out var value) ? value : string.Empty;
        var npc = Read("npc_name");
        var location = Read("target_location");
        var quest = Read("quest_candidate_id");
        if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(location) ||
            Read("slot_index") != "" || Read("qualified_item_id") != "" || Read("partnership_action_kind") != "" ||
            Read("social_action_kind") is not ("" or "talk" or "report") ||
            Read("continuation.slot_index") != "" || Read("continuation.qualified_item_id") != "" ||
            Read("continuation.partnership_action_kind") != "") return null;

        var source = "social:talk:" + npc;
        if (introduction)
        {
            if (Read("quest_family") != "ordinary_quest" || Read("quest_runtime_type") != "SocializeQuest" ||
                Read("quest_next_action") != "greet_npcs" || Read("quest_interaction_kind") != "report" ||
                string.IsNullOrWhiteSpace(Read("quest_id")) || quest != "quest:" + Read("quest_id") + ":SocializeQuest")
                return null;
            source = quest + ":bound:" + source;
        }
        else if (quest != "" || Read("quest_interaction_kind") != "" || Read("social_action_kind") == "report")
            return null;

        if (remote)
        {
            if (!id.StartsWith(source + ":route:", StringComparison.Ordinal) ||
                Read("continuation.npc_name") != npc || Read("continuation.target_location") != location ||
                Read("continuation.option_id") != option || Read("continuation.quest_candidate_id") != quest)
                return null;
        }
        else if (id != source || Read("continuation.npc_name") != "" || Read("continuation.option_id") != "" ||
                 Read("continuation.quest_candidate_id") != "") return null;
        return npc;
    }
}
