using System;

namespace StardewAI.RuntimeTestHarness;

// One movement request may replace its path several times. Count actual
// same-map tile crossings, including backtracking, independently of PathIndex.
internal sealed class NativeMovementTileBudget
{
    private int x;
    private int y;

    public NativeMovementTileBudget(int? requested, int startX, int startY)
    {
        Remaining = Math.Clamp(requested ?? 512, 1, 512);
        x = startX;
        y = startY;
    }

    public int Remaining { get; private set; }
    public bool Exceeded { get; private set; }

    public void Observe(int tileX, int tileY)
    {
        var crossed = Math.Abs((long)tileX - x) + Math.Abs((long)tileY - y);
        if (crossed > Remaining) Exceeded = true;
        Remaining = (int)Math.Max(0L, Remaining - crossed);
        x = tileX;
        y = tileY;
    }
}
