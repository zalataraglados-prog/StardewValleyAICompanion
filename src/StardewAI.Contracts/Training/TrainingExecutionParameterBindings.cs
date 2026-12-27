using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

namespace StardewAI.Contracts.Training;

public static class TrainingExecutionParameterBindings
{
    public const string RouteWaitUntilTime = "route_wait_until_time";
    public const string RouteWaitMaxSlices = "route_wait_max_slices";
    public const string WaitUntilTime = "wait_until_time";
    public const string WaitMaxSlices = "wait_max_slices";

    public static class Dialogue
    {
        public const string ExpectedDialogueKey = "expected_dialogue_key";
        public const string DialogueResponseKey = "dialogue_response_key";
        public const string ExpectedShopId = "expected_shop_id";
    }

    public static class Mining
    {
        public const string ExpectedMineLevelDelta = "expected_mine_level_delta";
        public const string ExpectedMineLevelAfter = "expected_mine_level_after";
        public const string BombSlotIndex = "bomb_slot_index";
        public const string BombQualifiedItemId = "bomb_qualified_item_id";
        public const string BombRadiusTiles = "bomb_radius_tiles";
        public const string EscapeTileX = "escape_tile_x";
        public const string EscapeTileY = "escape_tile_y";
        public const string ExpectedBombObjectHits = "expected_bomb_object_hits";
        public const string ExpectedBombMonsterHits = "expected_bomb_monster_hits";
    }

    public static string WireFieldForQueueParameter(string name) => name switch
    {
        RouteWaitUntilTime => WaitUntilTime,
        RouteWaitMaxSlices => WaitMaxSlices,
        _ => name
    };

    // Reuse the declared JSON names and original nullable types, including legacy fields.
    // The nested index is only built for consumers that inspect the request contract.
    public static WireField? Resolve(string queueParameter) =>
        RequestSchema.Fields.TryGetValue(WireFieldForQueueParameter(queueParameter), out var field)
            ? field : null;

    public sealed class WireField
    {
        internal WireField(string name, Type type)
        {
            Name = name;
            Type = type;
        }

        public string Name { get; }
        public Type Type { get; }
        public bool AllowsEmptyPlaceholder => Nullable.GetUnderlyingType(Type) is not null;
    }

    private static class RequestSchema
    {
        internal static readonly IReadOnlyDictionary<string, WireField> Fields = typeof(TrainingExecutionRequest)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => (Name: property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name, property.PropertyType))
            .Where(field => field.Name is not null)
            .ToDictionary(field => field.Name!, field => new WireField(field.Name!, field.PropertyType), StringComparer.Ordinal);
    }
}
