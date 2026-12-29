using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class CandidateOptionAvailabilityEvaluatorTests
{
    [Theory]
    [InlineData("ItemDeliveryQuest", 3)]
    [InlineData("SlayMonsterQuest", 4)]
    [InlineData("FishingQuest", 7)]
    [InlineData("ResourceCollectionQuest", 10)]
    public void DailyQuestLogKeyIgnoresMutableProgressAndSeparatesObjectives(string runtime, int type)
    {
        var q = new QuestProgressRef
        {
            Accepted = true, DailyQuest = true, DayQuestAccepted = 1, DaysLeft = 2,
            RuntimeType = runtime, QuestType = type,
            PerTypeFields = new()
            {
                Available = true, TargetNpc = "Clint", TargetCount = 6,
                ItemId = "(O)378", MonsterName = "Green Slime",
                NumberRequired = 6, NumberToKill = 6, NumberToFish = 6
            }
        };
        QuestCandidateRef Build() => Assert.Single(QuestCandidateBuilder.BuildOrdinaryCandidates(new[] { q }));
        var first = Build();
        Assert.NotEmpty(first.QuestId);
        Assert.Null(q.Id);
        q.Id = "";
        q.DaysLeft--;
        q.CurrentObjective = "1/6";
        q.PerTypeFields.CurrentCount++;
        Assert.Equal(first.CandidateId, Build().CandidateId);
        var other = JsonSerializer.Deserialize<QuestProgressRef>(JsonSerializer.Serialize(q))!;
        Assert.Null(QuestLogIdentity.Find(new[] { q, other }, first.QuestId, runtime));
        q.DayQuestAccepted++;
        Assert.NotEqual(first.QuestId, Build().QuestId);
        Assert.Same(other, QuestLogIdentity.Find(new[] { q, other }, first.QuestId, runtime));
        Assert.Same(q, QuestLogIdentity.Find(new[] { other, q }, Build().QuestId, runtime));
        q.DayQuestAccepted--;
        q.PerTypeFields.TargetNpc = "Robin";
        Assert.NotEqual(first.QuestId, Build().QuestId);
        q.PerTypeFields.TargetNpc = "Clint";
        if (type == 4) q.PerTypeFields.MonsterName = "Bat";
        else q.PerTypeFields.ItemId = "(O)390";
        Assert.NotEqual(first.QuestId, Build().QuestId);
        q.PerTypeFields.TargetCount = 0;
        Assert.Null(QuestLogIdentity.For(q));
        q.PerTypeFields.TargetCount = 6;
        q.QuestType = 1;
        Assert.Null(QuestLogIdentity.For(q));
        q.QuestType = type;
        q.Id = "96";
        Assert.Equal("quest:96:" + runtime, Build().CandidateId);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("replaced")]
    [InlineData("destroyed")]
    [InlineData("progress")]
    [InlineData("unaccepted")]
    [InlineData("incomplete")]
    [InlineData("not_daily")]
    [InlineData("valid")]
    public void DailyQuestLogRechecksExactRowBeforePickup(string scenario)
    {
        var snapshot = ResourceCollectionSnapshot(FarmDebrisDomainState());
        var quests = JsonNode.Parse(snapshot.State["quests"].GetRawText())!;
        var rows = quests["active_quests"]!["value"]!.AsArray();
        var row = rows[0]!;
        row["id"] = null;
        row["daily_quest"] = true;
        row["day_quest_accepted"] = 1;
        row["days_left"] = 2;
        row["destroy"] = false;
        void Refresh() => snapshot.State["quests"] = JsonSerializer.SerializeToElement(quests);
        Refresh();
        var evaluator = new CandidateOptionAvailabilityEvaluator();
        var options = new[] { "quest.advance" };
        var availability = evaluator.Evaluate(snapshot, options, includeExecutorCalibrationOptions: true);
        var candidate = Assert.Single(Assert.Single(availability.Options).EventCandidates);
        Assert.Equal("pickup_debris_item", candidate.Kind);
        var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability);
        var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash);
        var fields = row["per_type_fields"]!;
        switch (scenario)
        {
            case "duplicate": rows.Add(JsonNode.Parse(row.ToJsonString())); break;
            case "replaced": row["day_quest_accepted"] = 2; break;
            case "destroyed": row["destroy"] = true; break;
            case "progress": fields["current_count"] = 3; fields["number_collected"] = 3; break;
            case "unaccepted": row["accepted"] = false; break;
            case "incomplete": fields["available"] = false; break;
            case "not_daily": row["daily_quest"] = false; break;
            case "valid": row["days_left"] = 1; break;
        }
        Refresh();
        var queue = new ActionQueueCompiler().Compile(plan, snapshot);
        var pickup = Assert.Single(queue.Items.Where(x => x.OptionId == "executor.pickup_debris"));
        if (scenario == "valid")
        {
            Assert.Empty(pickup.BlockingReasons);
            Assert.Equal("pending", queue.Status);
            return;
        }
        Assert.Contains(pickup.BlockingReasons, reason => reason.StartsWith("quest_", StringComparison.Ordinal));
        if (scenario == "progress") return;
        var refreshed = evaluator.Evaluate(snapshot, options, includeExecutorCalibrationOptions: true);
        if (scenario == "replaced")
            Assert.NotEqual(candidate.CandidateId, Assert.Single(Assert.Single(refreshed.Options).EventCandidates).CandidateId);
        else
            Assert.DoesNotContain(Assert.Single(refreshed.Options).EventCandidates, x => x.Available);
    }
}
