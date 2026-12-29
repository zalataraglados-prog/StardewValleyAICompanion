using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;

namespace StardewAI.Core.Infrastructure
{
    internal static class SnapshotValueReader
    {
        // Evidence requires the exact wire status and a present value, including explicit JSON null.
        public static bool TryReadStrictStateFieldValue(
            SnapshotEnvelope snapshot,
            string section,
            string field,
            out JsonElement value)
        {
            value = default;
            return snapshot.State.TryGetValue(section, out var sectionValue) &&
                sectionValue.ValueKind == JsonValueKind.Object &&
                sectionValue.TryGetProperty(field, out var envelope) &&
                envelope.ValueKind == JsonValueKind.Object &&
                envelope.TryGetProperty("status", out var status) &&
                status.ValueKind == JsonValueKind.String &&
                status.GetString() is FieldStatus.Available or FieldStatus.Derived &&
                envelope.TryGetProperty("value", out value);
        }

        public static JsonElement? ReadStateFieldValue(SnapshotEnvelope snapshot, string section, string field)
        {
            if (!snapshot.State.TryGetValue(section, out var sectionElement) ||
                sectionElement.ValueKind != JsonValueKind.Object ||
                !sectionElement.TryGetProperty(field, out var envelope) ||
                envelope.ValueKind != JsonValueKind.Object ||
                !envelope.TryGetProperty("value", out var value))
            {
                return null;
            }

            return value;
        }

        public static string ReadStateFieldStatus(SnapshotEnvelope snapshot, string section, string field)
        {
            if (!snapshot.State.TryGetValue(section, out var sectionElement) ||
                sectionElement.ValueKind != JsonValueKind.Object ||
                !sectionElement.TryGetProperty(field, out var envelope) ||
                envelope.ValueKind != JsonValueKind.Object ||
                !envelope.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String)
            {
                return string.Empty;
            }

            return status.GetString() ?? string.Empty;
        }

        public static string[] ReadNonBlankStringArray(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString() ?? string.Empty)
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .ToArray()
                : Array.Empty<string>();
        }

        public static JsonElement? ReadRouteActionBranchCandidateRow(SnapshotEnvelope snapshot, int targetX, int targetY)
        {
            var coverage = ReadStateFieldValue(snapshot, "locations", "route_action_branch_coverage");
            if (!coverage.HasValue ||
                coverage.Value.ValueKind != JsonValueKind.Object ||
                !coverage.Value.TryGetProperty("rows", out var rows) ||
                rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind == JsonValueKind.Object && ReadInt(row, "tile_x") == targetX && ReadInt(row, "tile_y") == targetY)
                {
                    return row;
                }
            }

            return null;
        }

        public static bool ActiveMenuOpenForCandidate(SnapshotEnvelope snapshot)
        {
            var activeMenu = ReadStateFieldValue(snapshot, "menus", "active_menu");
            if (!activeMenu.HasValue)
            {
                return false;
            }

            if (activeMenu.Value.ValueKind == JsonValueKind.String)
            {
                return !string.Equals(activeMenu.Value.GetString(), "none", StringComparison.OrdinalIgnoreCase);
            }

            return activeMenu.Value.ValueKind == JsonValueKind.Object && ReadBool(activeMenu.Value, "is_open") == true;
        }

        public static string ActiveMenuTypeForCandidate(SnapshotEnvelope snapshot)
        {
            var activeMenu = ReadStateFieldValue(snapshot, "menus", "active_menu");
            if (!activeMenu.HasValue)
            {
                return string.Empty;
            }

            if (activeMenu.Value.ValueKind == JsonValueKind.String)
            {
                var value = activeMenu.Value.GetString() ?? string.Empty;
                return string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) ? string.Empty : value;
            }

            return activeMenu.Value.ValueKind == JsonValueKind.Object ? ReadString(activeMenu.Value, "type") : string.Empty;
        }

        public static bool IsSafeMenuClose(SnapshotEnvelope snapshot, string type) =>
            NativeMenuClosePolicy.IsSafeCloseMenuType(type) ||
            (type == "Billboard" &&
             TryReadStrictStateFieldValue(snapshot, "menus", "menu_specific_state", out var details) &&
             ReadString(details, "kind") == "billboard" &&
             NativeMenuClosePolicy.IsAcceptedDailyBoard(
                 ReadBool(details, "daily_quest_board"),
                 ReadBool(details, "accepted_daily_quest")));

        public static bool ReadableStatus(string? status)
        {
            return string.Equals(status, "available", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "derived", StringComparison.OrdinalIgnoreCase);
        }

        public static string ReadOrdinalParameter(IEnumerable<SmallModelActionParameter> parameters, string name)
        {
            return parameters
                .FirstOrDefault(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal))
                ?.Value ?? string.Empty;
        }

        public static int? ReadOrdinalParameterInt(IEnumerable<SmallModelActionParameter> parameters, string name)
        {
            return int.TryParse(ReadOrdinalParameter(parameters, name), out var value) ? value : null;
        }

        public static string? ReadParameter(IEnumerable<SmallModelActionParameter> parameters, string name)
        {
            return parameters.FirstOrDefault(parameter =>
                string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
        }

        public static int? ReadIntParameter(IEnumerable<SmallModelActionParameter> parameters, string name)
        {
            return int.TryParse(ReadParameter(parameters, name), out var value) ? value : null;
        }

        public static int? ReadIntParameter(SmallModelAction action, string name)
        {
            return ReadIntParameter(action.Parameters, name);
        }

        public static double? ReadDoubleParameter(IEnumerable<SmallModelActionParameter> parameters, string name)
        {
            return double.TryParse(ReadParameter(parameters, name), out var value) ? value : null;
        }

        public static double? ReadDoubleParameter(SmallModelAction action, string name)
        {
            return ReadDoubleParameter(action.Parameters, name);
        }

        public static string? ReadParameter(SmallModelAction action, string name)
        {
            return ReadParameter(action.Parameters, name);
        }

        public static int ReadStateFieldInt(SnapshotEnvelope snapshot, string section, string field, int fallback = 0)
        {
            var value = ReadStateFieldValue(snapshot, section, field);
            return value.HasValue && value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetInt32(out var result)
                ? result
                : fallback;
        }

        public static int? ReadStateFieldIntOptional(SnapshotEnvelope snapshot, string section, string field)
        {
            var value = ReadStateFieldValue(snapshot, section, field);
            return value.HasValue && value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetInt32(out var result)
                ? result
                : null;
        }

        public static double? ReadStateFieldDoubleOptional(SnapshotEnvelope snapshot, string section, string field)
        {
            var value = ReadStateFieldValue(snapshot, section, field);
            return value.HasValue && value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDouble(out var result)
                ? result
                : null;
        }

        public static string ReadStateFieldString(SnapshotEnvelope snapshot, string section, string field, string fallback = "")
        {
            var value = ReadStateFieldValue(snapshot, section, field);
            return value.HasValue && value.Value.ValueKind == JsonValueKind.String
                ? value.Value.GetString() ?? fallback
                : fallback;
        }

        public static bool ReadStateFieldBool(SnapshotEnvelope snapshot, string section, string field, bool fallback = false)
        {
            var value = ReadStateFieldValue(snapshot, section, field);
            return value.HasValue
                ? value.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => fallback
                }
                : fallback;
        }

        public static int ReadInt(JsonElement element, string property, int fallback = 0)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var parsed)
                    ? parsed
                    : fallback;
        }

        public static int? ReadIntOptional(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var parsed)
                    ? parsed
                    : null;
        }

        public static int? NullableReadInt(JsonElement element, string property)
        {
            return ReadIntOptional(element, property);
        }

        public static int? ReadNullableInt(JsonElement element, string property)
        {
            return ReadIntOptional(element, property);
        }

        public static double? NullableReadDouble(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetDouble(out var parsed)
                    ? parsed
                    : null;
        }

        public static string ReadString(JsonElement element, string property, string fallback = "")
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? fallback
                    : fallback;
        }

        public static double ReadDouble(JsonElement element, string property, double fallback = 0d)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetDouble(out var parsed)
                    ? parsed
                    : fallback;
        }

        public static bool? ReadNullableBool(JsonElement element, string property) =>
            element.TryGetProperty(property, out var value) &&
            value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : null;

        public static bool ReadBool(JsonElement element, string property, bool fallback = false)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            {
                return fallback;
            }

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback
            };
        }

        public static SmallModelActionParameter Parameter(string name, string? value)
        {
            return new SmallModelActionParameter { Name = name, Value = value ?? string.Empty };
        }
    }
}
