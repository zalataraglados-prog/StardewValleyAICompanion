using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;
using StardewAI.Testing;
using static StardewAI.Backend.Tests.NativeServiceRouteFixture;

namespace StardewAI.Backend.Tests;

public sealed partial class NativeServiceVisitTests
{
    private const string Joja = "joja_development";

    [Theory]
    [InlineData(Joja, "Town", "JojaMart")]
    [InlineData("marriage_house", "Mountain", "ScienceHouse")]
    [InlineData("marriage_house", "SebastianRoom", "ScienceHouse")]
    [InlineData("museum", "Town", "ArchaeologyHouse")]
    [InlineData("community_center", "Town", "CommunityCenter")]
    [InlineData("island_gourmand", "IslandWest", "IslandFarmCave")]
    public void VisitChangesOnlyTheBoundServiceView(string field, string outside, string inside)
    {
        foreach (var entering in new[] { true, false })
        {
            var before = Frame(field, entering ? outside : inside, !entering, 100);
            var after = Frame(field, entering ? inside : outside, entering, 110);
            var raw = JsonSerializer.Serialize(new[] { before, after });
            Assert.True(Matches(before, after));
            Assert.Equal(raw, JsonSerializer.Serialize(new[] { before, after }));
        }
    }

    [Theory]
    [InlineData("membership")]
    [InlineData("project")]
    public void ServiceBecomesAvailableOnlyInsideTheMart(string kind)
    {
        var before = Frame(Joja, "Town", false, 100);
        var after = Frame(Joja, "JojaMart", true, 110);
        foreach (var frame in new[] { before, after })
        {
            Edit(frame, "player", p => p["money"]!["value"] = 50000);
            Edit(frame, "world_progress", p =>
            {
                var view = p[Joja]!["value"]!;
                view["money"] = 50000;
                view["actor_membership_event_seen"] = true;
                var status = frame == before ? "joja_mart_not_current_location" : "ready";
                if (kind == "membership") view["membership_action_status"] = status;
                else
                {
                    view["host_route_state"] = "joja_locked";
                    view["actor_membership_received"] = true;
                    view["membership_action_status"] = "irreversible_route_already_locked";
                    view["projects"]![0]!["action_status"] = status;
                }
            });
        }
        Assert.True(Matches(before, after));
        Edit(after, "world_progress", p => p[Joja]!["value"]!["project_order_pending"] = true);
        Assert.False(Matches(before, after));
    }

    [Theory]
    [InlineData("marriage_house", "Mountain", "ScienceHouse")]
    [InlineData("museum", "Town", "ArchaeologyHouse")]
    [InlineData("community_center", "Town", "CommunityCenter")]
    public void OnlyTheKnownAccessStatusMayChangeInNestedOffers(string field, string outside, string inside)
    {
        var before = Frame(field, inside, true, 100);
        var after = Frame(field, outside, false, 110);
        foreach (var frame in new[] { before, after })
        {
            Edit(frame, "world_progress", p =>
            {
                var view = p[field]!["value"]!;
                var local = frame == before;
                switch (field)
                {
                    case "marriage_house":
                        view["house_upgrade"] = new JsonObject
                        {
                            ["action_status"] = local ? "robin_not_present_at_counter" : "science_house_not_current_location"
                        };
                        view["home_renovations"] = new JsonObject
                        {
                            ["service_status"] = local ? "robin_not_present_at_service" : "route_to_carpenter_service_required"
                        };
                        break;
                    case "museum":
                        view["donation_candidates"] = new JsonArray(new JsonObject
                        {
                            ["reward_projection_status"] = "ready",
                            ["action_status"] = local ? "ready" : "museum_not_current_location"
                        });
                        break;
                    default:
                        JsonObject Offer(string state) => new()
                        {
                            ["action_status"] = local ? state : "community_center_not_current_location"
                        };
                        view["bundle_rows"] = new JsonArray(new JsonObject
                        {
                            ["reward"] = Offer("community_center_bundle_reward_not_available"),
                            ["money_payment"] = Offer("community_center_vault_payment_unaffordable"),
                            ["donation_candidates"] = new JsonArray(Offer("community_center_junimo_text_not_readable"))
                        });
                        break;
                }
            });
        }
        Assert.True(Matches(before, after));
        Edit(after, "world_progress", p =>
        {
            var v = p[field]!["value"]!;
            var offer = field switch
            {
                "marriage_house" => v["house_upgrade"],
                "museum" => v["donation_candidates"]![0],
                _ => v["bundle_rows"]![0]!["money_payment"]
            };
            offer!["action_status"] = "unknown";
        });
        Assert.False(Matches(before, after));
    }

    [Theory]
    [InlineData("price")]
    [InlineData("unreadable_project")]
    [InlineData("location")]
    public void InvalidJojaViewsStayBlockedEvenIfBothSidesAgree(string fault)
    {
        var before = Frame(Joja, "JojaMart", true, 100);
        var after = Frame(Joja, "Town", false, 110);
        foreach (var frame in new[] { before, after })
            Edit(frame, "world_progress", p =>
            {
                var view = p[Joja]!["value"]!;
                if (fault == "unreadable_project") view["projects"]![0] = null;
                else view["membership_action_status"] = fault == "price" && frame == before
                    ? "ready" : "joja_mart_not_current_location";
            });
        Assert.False(Matches(before, after));
    }

    [Theory]
    [InlineData("membership_price")]
    [InlineData("actor_membership_received")]
    [InlineData("actor_membership_pending")]
    [InlineData("membership_action_status")]
    [InlineData("host_route_state")]
    [InlineData("money")]
    [InlineData("pending_project_mail_ids")]
    [InlineData("join_action_raw")]
    [InlineData("is_current_location")]
    [InlineData("project.price")]
    [InlineData("project.complete_or_pending")]
    [InlineData("project.action_status")]
    [InlineData("project.future")]
    [InlineData("future")]
    [InlineData("unreadable")]
    [InlineData("missing")]
    [InlineData("other_progress")]
    [InlineData("inventory")]
    [InlineData("wallet")]
    [InlineData("day")]
    [InlineData("map")]
    [InlineData("wrong_action")]
    [InlineData("unverified")]
    [InlineData("wrong_source")]
    [InlineData("stale")]
    [InlineData("wrong_tick")]
    [InlineData("version")]
    public void AccessDoesNotExcuseAChangeOrAnInvalidReceipt(string fault)
    {
        var before = Frame(Joja, "JojaMart", true, 100);
        var after = Frame(Joja, "Town", false, 110);
        Edit(after, "world_progress", p =>
        {
            var view = p[Joja]!["value"]!;
            switch (fault)
            {
                case "missing": p.Remove(Joja); break;
                case "unreadable": p[Joja]!["status"] = "unavailable"; break;
                case "other_progress": p["other_progress"] = true; break;
                case "membership_price": case "money": view[fault] = 0; break;
                case "host_route_state": view[fault] = "joja_locked"; break;
                case "membership_action_status": view[fault] = "joja_mart_not_current_location"; break;
                case "pending_project_mail_ids": view[fault]!.AsArray().Add("jojaVault"); break;
                case "join_action_raw": view[fault] = "Shop"; break;
                case "project.price": view["projects"]![0]!["price"] = 1; break;
                case "project.action_status": view["projects"]![0]!["action_status"] = "ready"; break;
                case "project.complete_or_pending": case "project.future":
                    view["projects"]![0]![fault[8..]] = true; break;
                case "is_current_location": case "actor_membership_received":
                case "actor_membership_pending": case "future": view[fault] = true; break;
            }
        });
        switch (fault)
        {
            case "inventory": Edit(after, "player", p => p["inventory"]!["value"]!.AsArray().Add(1)); break;
            case "wallet": Edit(after, "player", p => p["money"]!["value"] = 21); break;
            case "day": Edit(after, "time", p => p["total_days"]!["value"] = 123); break;
            case "map": Edit(after, "player", p => p["location_id"]!["value"] = "Mountain"); break;
            case "version": after.GameVersion = "1.6.16"; break;
        }
        Assert.False(Matches(before, after, fault));
    }

    [Theory]
    [InlineData("marriage_house", "Mountain", "ScienceHouse", "farmhouse_upgrade_level")]
    [InlineData("museum", "Town", "ArchaeologyHouse", "donated_count")]
    [InlineData("community_center", "Town", "CommunityCenter", "complete_bundle_count")]
    [InlineData("island_gourmand", "IslandWest", "IslandFarmCave", "requests_fulfilled")]
    public void OtherVisitsPreserveActualProgress(string field, string outside, string inside, string key)
    {
        var before = Frame(field, outside, false, 100);
        var after = Frame(field, inside, true, 110);
        Edit(after, "world_progress", p => p[field]!["value"]![key] = 1);
        Assert.False(Matches(before, after));
    }

    private static SnapshotEnvelope Frame(string field, string map, bool inside, int tick)
    {
        var snapshot = MoneyCropTeacherFixture.CreateSnapshot("MoneyCropProductionSnapshot");
        CropTeacherNativeSupportFixture.CompleteResources(snapshot, 20);
        snapshot.GameVersion = "1.6.15";
        snapshot.GameTick = tick;
        Edit(snapshot, "player", p => p["location_id"] = new JsonObject { ["status"] = "available", ["value"] = map });
        Edit(snapshot, "world_progress", p =>
        {
            var view = JsonNode.Parse(field switch
            {
                Joja => """
                    {"join_action_raw":"JoinJoja","location_accessible":true,"host_route_state":"undecided","money":20,
                     "membership_price":5000,"actor_membership_received":false,"actor_membership_pending":false,
                     "membership_action_status":"joja_membership_event_611439_not_seen","project_order_pending":false,
                     "pending_project_mail_ids":[],"projects":[{"project_id":"vault","price":40000,
                     "complete_or_pending":false,"action_status":"joja_membership_not_irreversibly_locked"}]}
                    """,
                "marriage_house" => """{"carpenter_action_raw":"Carpenter","farmhouse_upgrade_level":0,"money":20}""",
                "museum" => """{"museum_location_id":"ArchaeologyHouse","gunther_action_raw":"Gunther","donated_count":0,"donation_candidates":[]}""",
                "community_center" => """{"lifecycle":{"schema_version":"community_center_lifecycle.v1"},"bundle_rows":[],"complete_bundle_count":0}""",
                _ => """{"location_id":"IslandFarmCave","schema_version":"island_gourmand_progress.v1","requests_fulfilled":0}"""
            })!.AsObject();
            var flag = field is "museum" or "community_center" ? field + "_is_current_location" : "is_current_location";
            view[flag] = inside;
            p[field] = new JsonObject { ["status"] = "available", ["value"] = view };
        });
        return snapshot;
    }

    private static void Edit(SnapshotEnvelope snapshot, string domain, Action<JsonObject> apply)
    {
        var node = snapshot.State.TryGetValue(domain, out var current)
            ? JsonNode.Parse(current.GetRawText())!.AsObject() : new JsonObject();
        apply(node);
        snapshot.State[domain] = JsonSerializer.SerializeToElement(node);
        snapshot.StateHash = SnapshotHash.ComputeStateHash(snapshot.State);
    }
}
