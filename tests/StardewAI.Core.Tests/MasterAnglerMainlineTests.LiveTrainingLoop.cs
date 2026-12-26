using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Training;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Core.Tests;

public sealed partial class MasterAnglerMainlineTests
{
    [Fact]
    public void AuthoritativeCurrentLocationIntentReusesExactRuntimeCatchAndNativeTerminal()
    {
        var fixture = CreateFixture("Beach:0");
        try
        {
            var availability = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    fixture.Before,
                    new[]
                    {
                        new OptionAvailabilityCandidate
                        {
                            OptionId = "fishing.catch_fish",
                            Parameters = fixture.Parameters
                        }
                    });

            var source = Assert.Single(Assert.Single(availability.Options).EventCandidates);
            Assert.True(source.Available, string.Join(";", source.BlockReasons));
            Assert.Equal("catch_fish", source.Kind);
            Assert.Contains(source.Parameters, parameter =>
                parameter.Name == "continuation.master_angler_target_qualified_item_id" &&
                parameter.Value == "(O)145");

            var ranked = new EventCandidateRanker().Rank(
                new BaselineTrainingReport(),
                availability,
                "goal.fishing.complete_master_angler");
            var plan = new DailyPlanCompiler().Compile(
                ranked,
                fixture.Before.StateHash);
            var catchStep = Assert.Single(plan.Steps);
            Assert.Equal("catch_fish", catchStep.Kind);

            var queue = new ActionQueueCompiler().Compile(plan, fixture.Before);
            var catchItem = Assert.Single(queue.Items);
            Assert.Equal("executor.catch_fish", catchItem.OptionId);
            Assert.Empty(catchItem.BlockingReasons);
            var queueItem = JsonSerializer.SerializeToNode(
                catchItem,
                JsonOptions)!.AsObject();
            var continuation = QueueReplanFilter.ReadObjectiveContinuation(
                queueItem);
            Assert.NotNull(continuation);
            Assert.Equal(
                "master_angler",
                continuation!["kind"]!.GetValue<string>());

            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
                queueItem,
                continuation,
                "applied",
                SnapshotNode(fixture.Before),
                afterSnapshotFresh: true));
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
                queueItem,
                continuation,
                "applied",
                SnapshotNode(fixture.After),
                afterSnapshotFresh: false));
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
                queueItem,
                continuation,
                "applied",
                SnapshotNode(fixture.After),
                afterSnapshotFresh: true));
        }
        finally
        {
            fixture.Dispose();
        }
    }

    [Fact]
    public void StochasticNonTargetCatchRetainsCompleteIntentAcrossFreshTimeRebind()
    {
        var fixture = CreateFixture("Beach:0", currentTime: 900);
        try
        {
            var initialAvailability = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    fixture.Before,
                    new[]
                    {
                        new OptionAvailabilityCandidate
                        {
                            OptionId = "fishing.catch_fish",
                            Parameters = fixture.Parameters
                        }
                    });
            var initialCandidate = Assert.Single(
                Assert.Single(initialAvailability.Options).EventCandidates);
            var initialRanking = new EventCandidateRanker().Rank(
                new BaselineTrainingReport(),
                initialAvailability,
                "goal.fishing.complete_master_angler");
            var initialPlan = new DailyPlanCompiler().Compile(
                initialRanking,
                fixture.Before.StateHash);
            var initialQueue = new ActionQueueCompiler().Compile(
                initialPlan,
                fixture.Before);
            var queueItem = JsonSerializer.SerializeToNode(
                Assert.Single(initialQueue.Items),
                JsonOptions)!.AsObject();
            var continuation = Assert.IsType<JsonObject>(
                QueueReplanFilter.ReadObjectiveContinuation(queueItem));

            Assert.Equal(
                fixture.TimingCalibrationPath,
                continuation[
                    MasterAnglerRouteTimingValidator.CalibrationPathParameter]!
                    .GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(
                continuation[
                    MasterAnglerRouteTimingValidator.CalibrationSha256Parameter]!
                    .GetValue<string>()));
            Assert.Equal(
                "true",
                continuation[
                    MasterAnglerRouteTimingValidator.ValidationRequiredParameter]!
                    .GetValue<string>());

            var reboundParameters = continuation
                .Where(property =>
                    !string.Equals(
                        property.Key,
                        "kind",
                        StringComparison.Ordinal) &&
                    property.Value is JsonValue)
                .Select(property => Parameter(
                    "continuation." + property.Key,
                    property.Value!.GetValue<string>()))
                .ToArray();
            var freshSnapshot = BuildSnapshot(
                targetCaught: false,
                currentTime: 1000);
            var reboundAvailability = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    freshSnapshot,
                    new[]
                    {
                        new OptionAvailabilityCandidate
                        {
                            OptionId = "fishing.catch_fish",
                            Parameters = reboundParameters
                        }
                    });
            var reboundCandidate = Assert.Single(
                Assert.Single(reboundAvailability.Options).EventCandidates);
            Assert.True(
                reboundCandidate.Available,
                string.Join(";", reboundCandidate.BlockReasons));
            Assert.NotEqual(
                initialCandidate.CandidateId,
                reboundCandidate.CandidateId);

            var materialized = JsonSerializer.SerializeToNode(
                new EventCandidateRanker().Rank(
                    new BaselineTrainingReport(),
                    reboundAvailability,
                    "goal.fishing.complete_master_angler"),
                JsonOptions)!.AsArray();
            var selected = new SelectedQueueCandidateLock(
                0,
                initialCandidate.CandidateId,
                "fishing.catch_fish",
                JsonSerializer.SerializeToNode(
                    initialCandidate,
                    JsonOptions)!.AsObject(),
                continuation);
            var rebound = SelectedQueueCandidateMatcher
                .FilterMaterializedCandidates(materialized, selected);

            var matched = Assert.Single(rebound);
            Assert.Equal(
                reboundCandidate.CandidateId,
                matched!["candidate_id"]!.GetValue<string>());
        }
        finally
        {
            fixture.Dispose();
        }
    }

    [Fact]
    public void AuthoritativeReadyCrabPotIntentReusesCollectAndNativeTerminal()
    {
        var fixture = CreateCrabPotFixture();
        try
        {
            var availability = new CandidateOptionAvailabilityEvaluator()
                .Evaluate(
                    fixture.Before,
                    new[]
                    {
                        new OptionAvailabilityCandidate
                        {
                            OptionId = "fishing.collect_crab_pots",
                            Parameters = fixture.Parameters
                        }
                    });

            var source = Assert.Single(
                Assert.Single(availability.Options).EventCandidates);
            Assert.True(source.Available, string.Join(";", source.BlockReasons));
            Assert.Equal("collect_crab_pot", source.Kind);
            Assert.Equal("(O)372", source.QualifiedItemId);
            Assert.Contains(source.Parameters, parameter =>
                parameter.Name ==
                    "continuation.master_angler_target_qualified_item_id" &&
                parameter.Value == "(O)372");

            var plan = new DailyPlanCompiler().Compile(
                new EventCandidateRanker().Rank(
                    new BaselineTrainingReport(),
                    availability,
                    "goal.fishing.complete_master_angler"),
                fixture.Before.StateHash);
            Assert.Equal("collect_crab_pot", Assert.Single(plan.Steps).Kind);

            var queue = new ActionQueueCompiler().Compile(plan, fixture.Before);
            var item = Assert.Single(queue.Items);
            Assert.Equal("executor.collect_crab_pot", item.OptionId);
            Assert.Empty(item.BlockingReasons);
            var queueItem = JsonSerializer.SerializeToNode(item, JsonOptions)!
                .AsObject();
            var continuation = QueueReplanFilter.ReadObjectiveContinuation(
                queueItem);
            Assert.NotNull(continuation);
            Assert.Equal(
                "fishing.collect_crab_pots",
                continuation!["option_id"]!.GetValue<string>());
            Assert.False(QueueReplanFilter.CompletesObjectiveContinuation(
                queueItem,
                continuation,
                "applied",
                SnapshotNode(fixture.Before),
                afterSnapshotFresh: true));
            Assert.True(QueueReplanFilter.CompletesObjectiveContinuation(
                queueItem,
                continuation,
                "applied",
                SnapshotNode(fixture.After),
                afterSnapshotFresh: true));
        }
        finally
        {
            fixture.Dispose();
        }
    }
}
