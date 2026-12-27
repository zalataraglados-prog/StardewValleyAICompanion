using System.Text.Json;
using FrameEvidence = StardewAI.Core.Infrastructure.NativeExecutionSourceSupport;
using StardewAI.Contracts.State;

namespace StardewAI.GoalConditionedBootstrap;

internal static class NativeExecutionSourceSupport
{
    // Keep Bootstrap artifact IO local. Recorded identity and field semantics belong to Core.
    internal static void ValidateRecordedBoundary(JsonElement result, SnapshotEnvelope before, SnapshotEnvelope after) =>
        FrameEvidence.ValidateRecordedBoundary(result, before, after);

    internal static void ValidateSnapshot(SnapshotEnvelope snapshot) => FrameEvidence.ValidateSnapshot(snapshot);

    internal static int TotalDay(SnapshotEnvelope snapshot) => FrameEvidence.TotalDay(snapshot);

    internal static JsonElement Value(SnapshotEnvelope snapshot, string section, string name) =>
        FrameEvidence.Value(snapshot, section, name);

    internal static string Identity(FieldEnvelope<string?>? field) => FrameEvidence.Identity(field);

    internal static T ReadTyped<T>(string path, string schema)
    {
        var raw = CurrentTeacherFrontierSupport.Read<JsonElement>(path, "Native execution source");
        Require(raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("schema_version", out var version) &&
            version.ValueKind == JsonValueKind.String && version.GetString() == schema, "source_schema_invalid:" + path);
        if (schema == "snapshot.v1")
            Require(raw.TryGetProperty("game_tick", out var tick) && tick.ValueKind == JsonValueKind.Number && tick.TryGetInt64(out _),
                "observed_game_tick_missing_or_mistyped");
        return raw.Deserialize<T>(JsonDefaults.Options) ?? throw new InvalidDataException("Native execution source is null.");
    }

    internal static string RequiredFile(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path), "source_path_missing");
        var full = Path.GetFullPath(path);
        Require(File.Exists(full), "source_file_missing:" + full);
        return full;
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException("Native execution source: " + reason);
    }
}
