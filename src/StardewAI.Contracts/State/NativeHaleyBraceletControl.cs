using System.Text.Json;

namespace StardewAI.Contracts.State;

public static class NativeHaleyBraceletControl
{
    public static string? Boundary(string eventId, string location, string asset, string command,
        string sequence, int x, int y)
    {
        if (eventId != "13" || location != "Beach" || asset != @"Data\Events\Beach" ||
            command != "playerControl haleyBeach")
            return null;

        return (sequence, x, y) switch
        {
            ("haleyBeach", 53, 8) => "player_control:haleyBeach",
            ("haleyBeach2", 35, 11) => "player_control:haleyBeach2",
            _ => null
        };
    }

    public static string? Boundary(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object ||
            !row.TryGetProperty("player_control_sequence", out var control) || control.ValueKind != JsonValueKind.True ||
            Text(row, "boundary_kind") != "player_control")
            return null;

        return Boundary(Text(row, "event_id"), Text(row, "location_id"), Text(row, "from_asset_name"),
            Text(row, "current_command_raw"), Text(row, "player_control_sequence_id"),
            Tile(row, "player_control_target_tile_x"), Tile(row, "player_control_target_tile_y"));
    }

    private static string Text(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static int Tile(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var tile) ? tile : -1;
}
