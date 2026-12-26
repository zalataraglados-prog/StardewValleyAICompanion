using System;

namespace StardewAI.Contracts.Execution;

public static class SpringOnionHarvestPolicy
{
    public const int Botanist = 16;
    public const string QualifiedItemId = "(O)399";
    public const string Projection = "exact_from_decompiled_native_spring_onion_branch";

    // Crop.harvest rolls gold first, then silver. Never roll RNG during a capacity check.
    public static bool CanAccept(bool? botanist, int? foragingLevel, Func<int, bool> fits)
    {
        if (botanist != false && !fits(4)) return false;
        if (botanist == true) return true;
        if (foragingLevel is <= 0) return fits(0);
        if (!fits(2)) return false;
        if (foragingLevel is >= 30) return true;
        return fits(1) && (foragingLevel is >= 15 || fits(0));
    }
}
