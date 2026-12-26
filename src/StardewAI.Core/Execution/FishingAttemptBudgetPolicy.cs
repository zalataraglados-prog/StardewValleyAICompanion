using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.State;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution;

public static class FishingAttemptBudgetPolicy
{
    public const int NativeMaximumBiteMilliseconds = 30_000;
    public const int MaximumCastChargeMilliseconds = 1_000;
    public const int CastChosenCountdownMilliseconds = 350;
    public const int HookToMinigameMilliseconds = 1_500;
    public const int NativeUpdatesPerSecond = 60;
    public const int OrdinaryPerfectLockUpdates = 351;
    public const int ChallengeBaitPerfectLockUpdates = 451;
    public const int PullAnimationUpperBoundMilliseconds = 1_200;

    public static int ConservativeAttemptMilliseconds(
        bool challengeBait)
    {
        var perfectLockUpdates = challengeBait
            ? ChallengeBaitPerfectLockUpdates
            : OrdinaryPerfectLockUpdates;
        var perfectLockMilliseconds = (int)Math.Ceiling(
            perfectLockUpdates * 1_000d / NativeUpdatesPerSecond);
        var successSettlementMilliseconds = (int)Math.Ceiling(
            1_500d + 20d * 1_000d / NativeUpdatesPerSecond);

        return MaximumCastChargeMilliseconds +
               CastChosenCountdownMilliseconds +
               CastFlightUpperBoundMilliseconds() +
               FirstCastBiteUpperBoundMilliseconds() +
               OneNativeUpdateMilliseconds() +
               HookToMinigameMilliseconds +
               perfectLockMilliseconds +
               successSettlementMilliseconds +
               PullAnimationUpperBoundMilliseconds +
               OneNativeUpdateMilliseconds();
    }

    public static int ConservativeGameMinutesForAttempts(
        int attemptCount,
        bool challengeBait)
    {
        if (attemptCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attemptCount));
        }
        if (attemptCount == 0)
        {
            return 0;
        }

        return (int)Math.Ceiling(
            attemptCount * (double)ConservativeAttemptMilliseconds(
                challengeBait) /
            GameClockBudgetPolicy.RealMillisecondsPerGameMinute);
    }

    internal static int PlannedEnergy(int perAttempt, int? attempts) =>
        perAttempt <= 0 || attempts is null or <= 1
            ? perAttempt : (int)Math.Min(int.MaxValue, (long)perAttempt * attempts.Value);

    // A cast can be free only when both fishing projections refer to the
    // actual inventory slot. Legacy snapshots keep their normal cast charge.
    internal static bool? ReadEfficiency(SnapshotEnvelope snapshot, int slot, string qualifiedId)
    {
        if (slot < 0 || string.IsNullOrWhiteSpace(qualifiedId)) return null;
        JsonElement? Row(string section, string field, string key)
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, section, field)) ||
                ReadStateFieldValue(snapshot, section, field) is not { ValueKind: JsonValueKind.Array } rows)
                return null;
            var matches = rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object &&
                NullableReadInt(row, key) == slot).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        if (Row("player", "inventory", "slot_index") is not { } held ||
            ReadString(held, "qualified_item_id") != qualifiedId || ReadBool(held, "is_empty") ||
            Row("fishing", "rod_inventory", "slot_index") is not { } rod ||
            ReadString(rod, "qualified_item_id") != qualifiedId ||
            Row("fishing", "rod_contexts", "rod_slot_index") is not { } context ||
            ReadString(context, "rod_qualified_item_id") != qualifiedId || !ReadBool(context, "complete") ||
            !rod.TryGetProperty("rod_is_efficient", out var flag) ||
            flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !context.TryGetProperty("rod_is_efficient", out var repeated) || repeated.ValueKind != flag.ValueKind)
            return null;
        return flag.GetBoolean();
    }

    // A location forecast is a separate read. Keep only identities verified
    // in the base snapshot, not a reference to its disposable JSON document.
    public static HashSet<(int Slot, string Id)> ReadEfficientRods(JsonElement state)
    {
        var result = new HashSet<(int, string)>();
        if (state.ValueKind != JsonValueKind.Object ||
            !state.TryGetProperty("player", out var player) || player.ValueKind != JsonValueKind.Object ||
            !state.TryGetProperty("fishing", out var fishing) || fishing.ValueKind != JsonValueKind.Object)
            return result;
        var snapshot = new SnapshotEnvelope { State = { ["player"] = player, ["fishing"] = fishing } };
        if (ReadStateFieldValue(snapshot, "fishing", "rod_inventory") is not { ValueKind: JsonValueKind.Array } rods)
            return result;
        foreach (var row in rods.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || NullableReadInt(row, "slot_index") is not int slot)
                continue;
            var id = ReadString(row, "qualified_item_id");
            if (!string.IsNullOrWhiteSpace(id) && ReadEfficiency(snapshot, slot, id) == true)
                result.Add((slot, id));
        }
        return result;
    }

    public static double EnergyPerAttempt(
        int effectiveFishingLevel,
        bool efficientEnchantment)
    {
        if (effectiveFishingLevel < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(effectiveFishingLevel));
        }

        return efficientEnchantment
            ? 0d
            : Math.Max(0d, 8d - effectiveFishingLevel * 0.1d);
    }

    public static double EnergyForAttempts(
        int attemptCount,
        int effectiveFishingLevel,
        bool efficientEnchantment)
    {
        if (attemptCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attemptCount));
        }

        return attemptCount * EnergyPerAttempt(
            effectiveFishingLevel,
            efficientEnchantment);
    }

    private static int FirstCastBiteUpperBoundMilliseconds() =>
        (int)Math.Ceiling(NativeMaximumBiteMilliseconds * 0.75d);

    private static int OneNativeUpdateMilliseconds() =>
        (int)Math.Ceiling(1_000d / NativeUpdatesPerSecond);

    private static int CastFlightUpperBoundMilliseconds()
    {
        const double acceleration = 0.005d;
        const double maximumAddedDistance = 4d;
        var verticalDistance = (maximumAddedDistance + 3d) * 64d;
        var signedDistance = -Math.Max(128d, verticalDistance);
        var trajectoryHeight = Math.Abs(signedDistance - 64d);
        var initialVelocity = Math.Sqrt(
            2d * acceleration * trajectoryHeight);
        var duration = Math.Sqrt(
                           2d * (trajectoryHeight - signedDistance) /
                           acceleration) +
                       initialVelocity / acceleration;
        return (int)Math.Ceiling(duration * 1.05d);
    }
}
