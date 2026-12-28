using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class BackendEndpointTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("travel", true)]
    [InlineData("same", false)]
    [InlineData("missing", false)]
    [InlineData("gap", false)]
    [InlineData("close", false)]
    [InlineData("gift", false)]
    [InlineData("question", false)]
    [InlineData("callback", false)]
    [InlineData("unknown", false)]
    [InlineData("event", false)]
    [InlineData("responses", false)]
    [InlineData("closed", false)]
    [InlineData("speaker", false)]
    [InlineData("other", false)]
    [InlineData("failed", false)]
    [InlineData("unverified", false)]
    [InlineData("already", false)]
    public void VerifiedTalkYieldsBeforeAnotherTripOnlyWhileItsOwnPlainDialogueIsOpen(string scenario, bool yield)
    {
        var item = JsonSerializer.SerializeToNode(new
        {
            option_id = "executor.social_interact",
            normalized_command = new { parameters = new[]
            {
                new { name = "npc_name", value = "Lewis" },
                new { name = "social_action_kind", value = scenario == "gift" ? "gift" : "talk" }
            } }
        })!.AsObject();
        var next = new JsonObject
        {
            ["option_id"] = scenario switch
            {
                "travel" => "executor.traverse_connector", "close" => "executor.close_menu", _ => "executor.move_to_tile"
            },
            ["selected_queue_index"] = scenario switch { "same" => 0, "gap" => 2, "missing" => -1, _ => 1 }
        };
        var execution = new JsonObject
        {
            ["option_id"] = "executor.social_interact", ["social_action_kind"] = "talk",
            ["social_npc_name"] = scenario == "other" ? "Jodi" : "Lewis",
            ["status"] = scenario == "failed" ? "blocked" : "applied",
            ["primitive_verification_status"] = scenario == "unverified" ? "pending" : "verified",
            ["social_talked_to_today_before"] = scenario == "already", ["social_talked_to_today_after"] = true,
            ["social_current_dialogue_speaker_name_after"] = "Lewis", ["social_dialogue_open_after"] = true
        };
        var after = JsonSerializer.SerializeToNode(ContactDialogueFrame(scenario))!.AsObject();
        Assert.Equal(yield, QueueReplanFilter.ShouldYieldAfterTalk(item, 0, next, execution, after));
    }
}
