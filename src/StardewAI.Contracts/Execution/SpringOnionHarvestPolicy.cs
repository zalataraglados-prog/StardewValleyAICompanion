using System;

namespace StardewAI.Contracts.Execution;

public static class SpringOnionHarvestPolicy
{
    public const int Botanist = 16;
    public const string QualifiedItemId = "(O)399";
    public const string Projection = "exact_from_decompiled_native_spring_onion_branch";

    public static int? CertainQuality(bool? botanist, int? foragingLevel) => botanist switch
    {
        true => 4,
        false when foragingLevel is <= 0 => 0,
        false when foragingLevel is >= 30 => 2,
        _ => null
    };

    // Crop.harvest rolls gold first, then silver. Never roll RNG during a capacity check.
    public static bool CanAccept(bool? botanist, int? foragingLevel, Func<int, bool> fits)
    {
        if (botanist != false && !fits(4)) return false;
        if (botanist == true) return true;
        if (CertainQuality(false, foragingLevel) is int grade) return fits(grade);
        return fits(2) && fits(1) && (foragingLevel is >= 15 || fits(0));
    }
}
