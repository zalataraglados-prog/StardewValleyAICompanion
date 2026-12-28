using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.LiveTrainingLoop;

namespace StardewAI.Backend.Tests;

public sealed partial class CropTeacherSeedPurchaseSettlementTests
{
    [Theory]
    [InlineData("social", "npc_approach_unverified")]
    [InlineData("quest", "npc_approach_changed_again")]
    public void FailedApproachCanBeReconsideredOnlyOnANewDecisionAtASettledNewLocation(string kind, string reason)
    {
        var (original, suppressed, evidence) = MissedContact(kind, reason);
        Assert.Equal("Town", (string?)original["target_location"]);
        Assert.False(original.ContainsKey("failed_contact_map"));
        Assert.False((bool)evidence["selected_candidate_completed"]!);
        Assert.False((bool)evidence["native_dispatch_performed"]!);
        Assert.Equal("Town", (string?)Assert.Single(suppressed)["failed_contact_map"]);
        Assert.Empty(RefreshContacts(ContactFrame(), suppressed));
        Assert.Single(suppressed);
        // A normal completion has priority over a failed approach for the same person.
        Assert.Same(original, Assert.Single(RefreshContacts(ContactFrame(), [.. suppressed, original])));
    }

    [Theory]
    [InlineData("same_map")]
    [InlineData("missing_map")]
    [InlineData("moving")]
    [InlineData("busy")]
    [InlineData("duplicate")]
    [InlineData("other_actor")]
    [InlineData("unloaded")]
    [InlineData("missing_busy")]
    [InlineData("missing_tile")]
    [InlineData("missing_field")]
    [InlineData("unreadable")]
    [InlineData("invisible")]
    [InlineData("sleeping")]
    [InlineData("incomplete")]
    [InlineData("not_social")]
    [InlineData("greeted")]
    public void MissingOrStaleContactEvidenceDoesNotUndoTheStop(string fault)
    {
        var (_, suppressed, _) = MissedContact("social", "npc_approach_unverified");
        Assert.Single(RefreshContacts(ContactFrame(fault), suppressed));
    }

    [Theory]
    [InlineData("social", "npc_approach_item_drifted")]
    [InlineData("social", "npc_approach_objective_drifted")]
    [InlineData("social", "contact_no_longer_matches_approach")]
    [InlineData("social", "ordinary_unavailable")]
    [InlineData("gift", "npc_approach_unverified")]
    [InlineData("other_quest", "npc_approach_unverified")]
    public void ReconsideringTalkNeverReleasesOtherFailures(string kind, string reason)
    {
        var (_, suppressed, _) = MissedContact(kind, reason);
        Assert.False(Assert.Single(suppressed).ContainsKey("failed_contact_map"));
        Assert.Single(RefreshContacts(ContactFrame(), suppressed));
    }

    private static (JsonObject Original, IReadOnlyCollection<JsonObject> Suppressed, JsonObject Evidence)
        MissedContact(string kind, string reason)
    {
        var f = UnavailableChoice(kind is "quest" or "other_quest" ? "quest" : "social");
        var candidate = f.Candidate;
        var objective = candidate.ObjectiveContinuation!;
        objective["target_location"] = "Town";
        if (kind == "gift")
        {
            objective["option_id"] = "social.gift_npc";
            candidate = candidate with { OptionId = "social.gift_npc" };
        }
        if (kind == "quest")
        {
            objective["quest_candidate_id"] = "quest:9:SocializeQuest";
            var parameters = candidate.RankedCandidate["parameters"]!.AsArray();
            foreach (var (key, value) in new[] { ("quest_runtime_type", "SocializeQuest"), ("quest_next_action", "greet_npcs") })
                parameters.Add(new JsonObject { ["name"] = key, ["value"] = value });
        }
        var filter = f.Evidence["selected_candidate_filter"]!.DeepClone().AsObject();
        filter["reason"] = reason;
        if (reason != "ordinary_unavailable") f.Evidence["contact_arrival_filter"] = filter;
        var released = InvokeLive<object?>("SuppressUnavailableSelection", f.Selection, candidate, f.Evidence, filter)!;
        Assert.NotNull(released);
        return (objective, SelectionProperty<IReadOnlyCollection<JsonObject>>(released, "SuppressedForeignContinuations")!, f.Evidence);
    }

    private static IReadOnlyCollection<JsonObject> RefreshContacts(SnapshotEnvelope snapshot, IReadOnlyCollection<JsonObject> prior)
        => InvokeLive<IReadOnlyCollection<JsonObject>>("FreshManagedSuppressions", snapshot, prior);

    private static SnapshotEnvelope ContactFrame(string fault = "")
    {
        var result = new SnapshotEnvelope();
        if (fault == "missing_field") return result;
        var npc = new JsonObject
        {
            ["name"] = fault == "other_actor" ? "SomeoneElse" : "Abigail",
            ["location_id"] = fault switch { "same_map" => "Town", "missing_map" => "", _ => "Saloon" },
            ["tile_x"] = 7, ["tile_y"] = 18, ["current_instance_loaded"] = fault != "unloaded",
            ["has_controller"] = fault == "moving", ["is_busy"] = fault == "busy",
            ["is_invisible"] = fault == "invisible", ["is_sleeping"] = fault == "sleeping",
            ["talked_to_today"] = fault == "greeted", ["can_socialize"] = fault != "not_social",
            ["can_socialize_complete"] = fault != "incomplete"
        };
        if (fault == "missing_busy") npc.Remove("is_busy");
        if (fault == "missing_tile") npc.Remove("tile_x");
        var rows = new JsonArray(npc);
        if (fault == "duplicate") rows.Add(npc.DeepClone());
        result.State["npcs"] = JsonSerializer.SerializeToElement(new
        {
            social_interaction = new { status = fault == "unreadable" ? "unavailable" : "available", value = rows }
        });
        return result;
    }
}
