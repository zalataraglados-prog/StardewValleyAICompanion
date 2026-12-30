using System.Text.Json;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class DailyPlanRouteOriginTests
{
    [Theory]
    [InlineData("approach", true)]
    [InlineData("open", true)]
    [InlineData("changed_letter", false)]
    [InlineData("attachment", false)]
    [InlineData("unmapped_quest", false)]
    [InlineData("explicit_goal", false)]
    [InlineData("time_window", false)]
    [InlineData("another_priority", false)]
    [InlineData("off_map", false)]
    [InlineData("not_at_stand", false)]
    [InlineData("same_position", false)]
    [InlineData("unreadable", false)]
    public void ReadImmediateEventQuestBeforeAnAffordableFlexibleVisit(string scenario, bool expected)
    {
        var (world, mail) = QuestMailFixture(scenario);
        CheckMailBeforeVisit(world, mail, expected, scenario == "time_window", scenario != "explicit_goal");
    }

    private static void CheckMailBeforeVisit(SnapshotEnvelope world, PolicyEventCandidatePrediction mail,
        bool expected, bool timeWindow = false, bool automatic = true)
    {
        var open = mail.Kind == "open_mailbox_letter";
        var visit = DailyPlanPrimaryGoalTests.Connector("social:talk:Alex:route:Farm:23,1", "social.talk_npc", 2);
        visit.LocationId = "Farm";
        visit.TileX = 23;
        visit.TileY = 1;
        visit.Parameters.Single(p => p.Name == "expected_target_location").Value = "Town";
        visit.Parameters = [..visit.Parameters, new() { Name = "npc_name", Value = "Alex" },
            new() { Name = "continuation.npc_name", Value = "Alex" }, new() { Name = "target_location", Value = "Town" }];
        if (timeWindow)
            visit.Parameters = [..visit.Parameters, new() { Name = "route.latest_first_finish_minute", Value = "395" }];
        var request = new DailyPlanCompileRequest
        {
            GoalId = "goal.social.raise_friendships", StateHash = world.StateHash,
            ExecutionMode = "training_singleplayer", UseJointCalendar = true, PlanDayClose = true,
            CompareOptionalLocalWork = automatic,
            RankedEventCandidates = [mail, visit], PrimaryCandidateIds = [visit.CandidateId]
        };
        var result = new DailyPlanCompiler().CompileJointRequest(request, world, 600, 820, 100);
        var chosen = Assert.Single(result.CandidateAudit.Where(a => a.Decision == "accepted"));
        Assert.Equal(expected ? mail.CandidateId : visit.CandidateId, chosen.CandidateId);
        Assert.Equal(expected ? open ? "interact" : "move_to_tile" : "traverse_connector", Assert.Single(result.Steps).Kind);
        Assert.Equal(visit.CandidateId, Assert.Single(result.PrimaryCandidateIds!));
    }

    internal static (SnapshotEnvelope World, PolicyEventCandidatePrediction Mail) QuestMailFixture(string scenario)
    {
        var open = scenario is "open" or "not_at_stand";
        var world = World(startX: scenario is "open" or "same_position" ? 8 : scenario == "time_window" ? 20 : 10);
        const string id = "spring_2_1";
        var hash = new string('c', 64);
        world.State["quests"] = JsonSerializer.SerializeToElement(new
        {
            mailbox_processing = new { status = scenario == "unreadable" ? "unavailable" : "available", value = new
            {
                status = "ready", pending_mail_id = id, mailbox_location_id = "Farm",
                mail_data_sha256 = scenario == "changed_letter" ? new string('a', 64) : hash,
                attachment_slot_upper_bound = scenario == "attachment" ? 1 : 0,
                stand_tile_x = 8, stand_tile_y = 1, mailbox_action_tile_x = 8, mailbox_action_tile_y = 0,
                constructor_effect_classes = new[] { "quest_immediate" },
                directives = new[] { new { command = "quest",
                    arguments = new[] { scenario == "unmapped_quest" ? "999" : "13", "true" } } }
            } }
        });
        var mail = new PolicyEventCandidatePrediction
        {
            OptionId = "mail.process_letter", CandidateId = "mail.process_letter:" + (open ? "open:" : "approach:") + id,
            Kind = open ? "open_mailbox_letter" : "mailbox_approach", Available = true, TimelineStatus = "ready_now",
            Rank = scenario == "another_priority" ? 3 : 1, LocationId = scenario == "off_map" ? "Town" : "Farm",
            TileX = 8, TileY = open ? 0 : 1, EstimatedTicks = open ? 60 : 180,
            Parameters =
            [
                new() { Name = "target_runtime_identity", Value = id },
                new() { Name = "mail_data_sha256", Value = hash },
                new() { Name = "stand_tile_x", Value = "8" }, new() { Name = "stand_tile_y", Value = "1" },
                new() { Name = "max_movement_tiles", Value = "128" }
            ]
        };
        if (open)
            mail.Parameters = [..mail.Parameters, new() { Name = "expected_action_type", Value = "Mailbox" },
                new() { Name = "interaction_kind", Value = "map_action" }];
        return (world, mail);
    }
}
