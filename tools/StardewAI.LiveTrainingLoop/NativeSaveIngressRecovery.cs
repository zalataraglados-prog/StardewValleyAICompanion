using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;

namespace StardewAI.LiveTrainingLoop;

public sealed class NativeSaveIngressRecovery
{
    private string day = string.Empty;

    public NativeSaveIngressDetour? Detour { get; private set; }

    public void Refresh(string currentDay, string location)
    {
        if (currentDay != day || string.Equals(location, Detour?.Waypoint, StringComparison.OrdinalIgnoreCase))
        {
            day = currentDay;
            Detour = null;
        }
    }

    public void Observe(string currentDay, JsonObject ranking, JsonObject queue)
    {
        if (string.IsNullOrWhiteSpace(currentDay) || (string?)queue["status"] != "pending" ||
            queue["items"] is not JsonArray { Count: 1 } items ||
            items[0] is not JsonObject item || (string?)item["option_id"] != "executor.traverse_connector" ||
            ranking["ranked_event_candidates"] is not JsonArray { Count: 1 } candidates ||
            candidates[0] is not JsonObject candidate ||
            (string?)candidate["option_id"] != "recovery.stabilize_day" ||
            (string?)candidate["candidate_id"] != "recovery:native_save_boundary" ||
            candidate["parameters"] is not JsonArray parameters)
            return;

        string? Value(string name) => parameters.OfType<JsonObject>()
            .Where(row => (string?)row["name"] == name)
            .Select(row => (string?)row["value"])
            .FirstOrDefault();

        var origin = Value(NativeSaveIngressDetour.OriginParameter);
        var waypoint = Value(NativeSaveIngressDetour.WaypointParameter);
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(waypoint) ||
            string.Equals(origin, waypoint, StringComparison.OrdinalIgnoreCase))
            return;

        day = currentDay;
        Detour = new NativeSaveIngressDetour(origin, waypoint);
    }
}
