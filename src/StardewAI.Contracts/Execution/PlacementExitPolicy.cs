using System;

namespace StardewAI.Contracts.Execution;

public static class PlacementExitPolicy
{
    // Only newly occupied neighbors can remove an exit. The stand is not
    // necessarily where the approach started, nor adjacent to the click tile.
    public static bool WouldSeal(int standX, int standY, int anchorX, int anchorY,
        int width, int height, Func<int, int, bool> blocked)
    {
        bool Covers(int x, int y) => x >= anchorX && (long)x - anchorX < width &&
            y >= anchorY && (long)y - anchorY < height;
        bool Closed(int x, int y) => Covers(x, y) || blocked(x, y);

        if (!Covers(standX, standY - 1) && !Covers(standX, standY + 1) &&
            !Covers(standX - 1, standY) && !Covers(standX + 1, standY))
            return false;

        return Closed(standX, standY - 1) && Closed(standX, standY + 1) &&
            Closed(standX - 1, standY) && Closed(standX + 1, standY);
    }
}
