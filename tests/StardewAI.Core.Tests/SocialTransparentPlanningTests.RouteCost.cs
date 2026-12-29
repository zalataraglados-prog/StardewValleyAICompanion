using StardewAI.Contracts.Options;
using StardewAI.Core.Training;

namespace StardewAI.Core.Tests;

public sealed partial class SocialTransparentPlanningTests
{
    [Theory]
    [InlineData("social_route.projected_followup_minutes", "social.talk_npc")]
    [InlineData("route.projected_followup_minutes", "social.gift_npc")]
    [InlineData("route.projected_followup_minutes", "economy.ship_items")]
    public void ConnectorRankingCountsTheWholeQuotedTripWithoutChangingTheFirstWalk(string key, string option)
    {
        EventCandidate Trip(string id, int first, string suffix) => new()
        {
            CandidateId = id, Kind = "route_connector_tile", Available = true, EstimatedTicks = first,
            AllowedNow = true, AllowedToday = true, Parameters = [new() { Name = key, Value = suffix }]
        };
        var shortFirst = Trip("short-first", 1080, "221");
        var shortTrip = Trip("short-trip", 2940, "116");
        var availability = new OptionAvailabilityEnvelope
        {
            CurrentTime = 600, Options = [new() { OptionId = option, Available = true, EventCandidates = [shortFirst, shortTrip] }]
        };
        var ranked = new EventCandidateRanker().Rank(new(), availability, "goal.grandpa_max_score_year3");
        Assert.Equal("short-trip", ranked[0].CandidateId);
        Assert.Equal(2940, ranked[0].EstimatedTicks);
        Assert.Equal(1080, ranked[1].EstimatedTicks);
        Assert.Equal(0, ranked[0].ExpectedReward);
        Assert.Equal(ranked[0].ExpectedReward, ranked[1].ExpectedReward);
    }

    [Theory]
    [InlineData("route_connector_tile", "social.talk_npc", "1", "2", 42)]
    [InlineData("route_connector_tile", "social.talk_npc", "bad", "2", 84)]
    [InlineData("route_connector_tile", "social.talk_npc", "0", "2", 0)]
    [InlineData("route_connector_tile", "social.talk_npc", "-2", "-3", 0)]
    [InlineData("route_connector_tile", "recovery.stabilize_day", "4", "2", 0)]
    [InlineData("social_talk_current", "social.talk_npc", "4", "2", 0)]
    public void OnwardCostIsOnlyCountedOnceForAnUnpaidConnectorSuffix(
        string kind, string option, string current, string legacy, int ticks)
    {
        var row = new EventCandidate { CandidateId = "row", Kind = kind, Available = true,
            AllowedNow = true, AllowedToday = true, EstimatedTicks = 120 };
        var available = new OptionAvailabilityEnvelope
        {
            CurrentTime = 600, Options = [new() { OptionId = option, Available = true, EventCandidates = [row] }]
        };
        double Score() => Assert.Single(new EventCandidateRanker().Rank(new(), available)).Score;
        var first = Score();
        row.Parameters = [new() { Name = "route.projected_followup_minutes", Value = current },
                          new() { Name = "social_route.projected_followup_minutes", Value = legacy }];
        Assert.Equal(first - ticks * 0.0001, Score(), 5);
    }
}
