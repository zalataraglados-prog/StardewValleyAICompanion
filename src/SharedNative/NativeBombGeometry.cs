using Microsoft.Xna.Framework;
using StardewValley;

namespace StardewAI.SharedNative;

internal static class NativeBombGeometry
{
    internal static IEnumerable<Point> AffectedTiles(Point center, int radius)
    {
        var outline = Game1.getCircleOutlineGrid(radius);
        var fill = 0;
        for (var x = 0; x < radius * 2 + 1; x++)
        {
            for (var y = 0; y < radius * 2 + 1; y++)
            {
                var include = false;
                if (x == 0 || y == 0 || x == radius * 2 || y == radius * 2)
                {
                    fill = outline[x, y] ? 1 : 0;
                }
                else if (outline[x, y])
                {
                    fill += y <= radius ? 1 : -1;
                    include = fill <= 0;
                }
                if (fill >= 1)
                {
                    include = true;
                }
                if (include)
                {
                    yield return new Point(center.X + x - radius, center.Y + y - radius);
                }
            }
        }
    }
}
