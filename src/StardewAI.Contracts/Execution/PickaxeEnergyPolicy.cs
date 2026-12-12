using System;

namespace StardewAI.Contracts.Execution;

public static class PickaxeEnergyPolicy
{
    public const string RecoveryReason = "pickaxe_energy_recovery_required";

    // Vanilla Pickaxe.DoFunction, uncharged. Use tenths to round the entire job once.
    public static int WholeEnergy(int miningLevel, bool efficient, int swings)
    {
        if (efficient) return 0;
        var tenths = Math.Max(0, 20 - Math.Max(0, miningLevel));
        return (int)Math.Ceiling(Math.Max(1, swings) * (double)tenths / 10);
    }
}
