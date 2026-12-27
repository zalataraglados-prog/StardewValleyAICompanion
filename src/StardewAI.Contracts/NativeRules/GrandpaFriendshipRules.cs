using System;
using System.Globalization;

namespace StardewAI.Contracts.NativeRules;

/// <summary>Vanilla 1.6.15 Utility.getGrandpaScore and getNumberOfFriendsWithinThisRange.</summary>
public static class GrandpaFriendshipRules
{
    public const string GameVersion = "1.6.15";
    public const int MinimumPoints = 1975;
    public const int MaximumPoints = 999999;
    public const int FirstTarget = 5;
    public const int FinalTarget = 10;

    public static bool Qualifies(int? points) => points >= MinimumPoints && points <= MaximumPoints;

    // Only positive transitions toward the native range are comparable by the teacher.
    public static bool IsProgress(int before, int after) =>
        before >= 0 && before < MinimumPoints && after > before && after <= MaximumPoints;

    public static int UsefulGain(int before, int after) => Math.Min(MinimumPoints, after) - before;

    public static string CountOperation => "count_points_gte_" + MinimumPoints.ToString(CultureInfo.InvariantCulture);

    public static string CountSource(int target) =>
        FormattableString.Invariant($"Utility.getNumberOfFriendsWithinThisRange(Game1.player, {MinimumPoints}, {MaximumPoints}) >= {target}");
}
