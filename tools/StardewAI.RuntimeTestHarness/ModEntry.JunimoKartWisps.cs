using System.Reflection;
using Microsoft.Xna.Framework;
using StardewAI.RuntimePrimitives;
using StardewValley.Minigames;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static readonly FieldInfo JunimoKartWispAgeField =
        typeof(MineCart.WillOWisp).GetField("_age", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.WillOWisp).FullName, "_age");

    private static JunimoKartWispProjection[] GetJunimoKartWisps(MineCart game) =>
        GetJunimoKartEntities(game)
            .OfType<MineCart.WillOWisp>()
            .Where(wisp => wisp.IsActive())
            .Select(wisp =>
            {
                var current = wisp.GetBounds();
                var local = wisp.GetLocalBounds();
                var path = new JunimoKartWispPath(
                    (float)JunimoKartWispAgeField.GetValue(wisp)!,
                    (int)wisp.position.X + local.X, (int)wisp.position.Y + local.Y,
                    current.X, current.Y);
                return new JunimoKartWispProjection(path, current.Width, current.Height);
            })
            .ToArray();

    private static float FindJunimoKartWispHazardDistance(
        MineCart game, MineCart.PlayerMineCartCharacter player, float lookahead,
        IReadOnlyList<JunimoKartWispProjection> wisps)
    {
        if (wisps.Count == 0)
            return float.MaxValue;

        var speed = JunimoKartHazardApproachSpeed(game, player);
        for (var tick = 1; tick <= 120; tick++)
        {
            var distance = speed * (tick / 60f);
            if (distance > lookahead)
                break;
            var x = player.position.X + distance;
            for (var i = 0; i < wisps.Count; i++)
            {
                var bounds = wisps[i].BoundsAt(tick);
                if ((int)x + 4 > bounds.Left && (int)x - 4 < bounds.Right &&
                    JunimoKartGroundedVerticalOverlap(game, player, x, bounds.Top, bounds.Height))
                    return distance;
            }
        }
        return float.MaxValue;
    }

    private static bool JunimoKartSimulatedWispCollision(
        IReadOnlyList<JunimoKartWispProjection> wisps, float elapsedSeconds, float x, float y)
    {
        if (wisps.Count == 0)
            return false;

        var tick = Math.Max(1, (int)MathF.Round(elapsedSeconds * 60f));
        var player = new Rectangle((int)x - 4, (int)y - 12, 8, 12);
        for (var i = 0; i < wisps.Count; i++)
        {
            if (player.Intersects(wisps[i].BoundsAt(tick)))
                return true;
        }
        return false;
    }

    private readonly record struct JunimoKartWispProjection(JunimoKartWispPath Path, int Width, int Height)
    {
        public Rectangle BoundsAt(int tick)
        {
            var (left, top) = Path.TopLeftAtPlayerTick(tick);
            return new Rectangle(left, top, Width, Height);
        }
    }
}
