using System;

namespace StardewAI.Contracts.NativeRules;

/// <summary>Vanilla 1.6.15 ordinary mine checkpoints. Access and menu state are live facts.</summary>
public static class OrdinaryMineElevator
{
    public const int Interval = 5;
    public const int LastFloor = 120;

    public static bool IsCheckpoint(int floor) =>
        floor >= 0 && floor <= LastFloor && floor % Interval == 0;

    public static int CheckpointAtOrBelow(int depth) =>
        Math.Max(0, Math.Min(depth, LastFloor)) / Interval * Interval;
}
