using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    [Theory]
    [InlineData("notice", true)]
    [InlineData("open_notice", true)]
    [InlineData("invitation", true)]
    [InlineData("open_invitation", true)]
    [InlineData("other_notice", true)]
    [InlineData("fishing", true)]
    [InlineData("stale_invitation", false)]
    [InlineData("duplicate", false)]
    [InlineData("unrelated", false)]
    [InlineData("sorted_tail", true)]
    [InlineData("sorted_head", true)]
    [InlineData("projection_duplicate", false)]
    [InlineData("projection_changed", false)]
    [InlineData("native_head_changed", false)]
    [InlineData("stale_count", false)]
    [InlineData("wrong_head", false)]
    [InlineData("attachment", false)]
    [InlineData("choice", false)]
    [InlineData("unknown_directive", false)]
    [InlineData("dynamic", false)]
    [InlineData("wrong_quest", false)]
    [InlineData("already_read", false)]
    [InlineData("no_note", false)]
    [InlineData("completed", false)]
    [InlineData("unlocked_asset", false)]
    [InlineData("joja", false)]
    [InlineData("missing_state", false)]
    [InlineData("time_window", false)]
    [InlineData("explicit_goal", false)]
    [InlineData("changed_letter", false)]
    public void VerifyEachMailboxHeadBeforeTakingTheSameVisit(string scenario, bool expected)
    {
        const string invitation = "wizardJunimoNote";
        var atInvitation = scenario is "invitation" or "open_invitation" or "wrong_quest";
        var head = atInvitation ? invitation : scenario == "other_notice" ? "notice" : "landslideDone";
        var (world, mail) = QuestMailFixture(scenario is "open_notice" or "open_invitation" ? "open" : scenario);
        mail.CandidateId = mail.CandidateId.Replace("spring_2_1", head);
        mail.Parameters.Single(p => p.Name == "target_runtime_identity").Value = head;
        string[] queue = scenario switch
        {
            "duplicate" => [head, invitation, invitation],
            "sorted_tail" => [head, invitation, "spring_2_1"],
            "sorted_head" => [head, "anotherNotice", invitation],
            "native_head_changed" => [invitation, head],
            "fishing" => [head, "spring_2_1"],
            "unrelated" => [head, "other"],
            "stale_invitation" => [head],
            _ => atInvitation ? [head] : [head, invitation]
        };
        var quests = JsonSerializer.SerializeToNode(world.State["quests"])!;
        var box = quests["mailbox_processing"]!["value"]!;
        box["pending_mail_id"] = scenario == "wrong_head" ? "another" : head;
        box["queue_count"] = scenario == "stale_count" ? 0 : queue.Length;
        box["queue_mail_ids_native_order"] = JsonSerializer.SerializeToNode(queue);
        box["mail_received_on_open"] = scenario != "dynamic";
        box["mail_data_found"] = true;
        if (atInvitation)
            box["directives"]![0]!["arguments"]![0] = scenario == "wrong_quest" ? "13" : "1";
        else
        {
            box["constructor_effect_classes"] = scenario == "choice" ? new JsonArray("quest_optional") : new JsonArray();
            if (scenario != "unknown_directive") box["directives"] = new JsonArray();
        }
        // ProgressReadAdapter sorts this summary. Only the processing queue gives the next letter.
        var summary = queue.OrderBy(id => id).ToArray();
        if (scenario == "projection_duplicate") summary[1] = summary[0];
        if (scenario == "projection_changed") summary[1] = "unrelated";
        quests["mailbox"] = JsonSerializer.SerializeToNode(new { status = "available", value = summary });
        world.State["quests"] = JsonSerializer.SerializeToElement(quests);
        world.State["world_progress"] = JsonSerializer.SerializeToElement(new
        {
            community_center = new { status = scenario == "missing_state" ? "unavailable" : "available", value = new
            {
                joja_membership_received = scenario == "joja",
                lifecycle = new
                {
                    projection_status = "complete_locked_base_1.6.15", door_unlock_received = true,
                    first_junimo_note_seen = scenario != "no_note", wizard_letter_pending = false,
                    wizard_letter_received = scenario == "already_read", all_area_completion_mails_received = false,
                    can_read_junimo_text_received = scenario == "completed",
                    junimo_text_event = new { event_id = "112", asset_locked = scenario != "unlocked_asset",
                        event_seen = false, event_active = false }
                }
            } }
        });
        CheckMailBeforeVisit(world, mail, expected, scenario == "time_window", scenario != "explicit_goal");
        // A notice cannot preempt a separate shipping goal.
        Assert.Null(DailyPlanCompiler.LocalQuestLetter(world, [mail], 600));
    }
}
