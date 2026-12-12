using System.Reflection;
using Microsoft.Xna.Framework;
using StardewAI.RuntimePrimitives;
using StardewValley.Minigames;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static readonly FieldInfo KartCollectedFruitField =
        typeof(MineCart).GetField("_collectedFruit", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "_collectedFruit");

    private static int ReadKartFruitCount(MineCart game) =>
        ((HashSet<MineCart.CollectableFruits>)KartCollectedFruitField.GetValue(game)!).Count;

    private readonly record struct KartPickup(Rectangle Bounds, bool Fruit);

    private static KartPickup[] ReadKartPickups(MineCart game, float x) =>
        GetJunimoKartEntities(game).OfType<MineCart.Pickup>()
            .Where(p => p.IsActive() && (p is MineCart.Fruit || p is MineCart.Coin { collected: false }))
            .Select(p => new KartPickup(p.GetBounds(), p is MineCart.Fruit))
            .Where(p => p.Bounds.Right > (int)x - 4)
            .OrderBy(p => p.Bounds.Left)
            .Take(64)
            .ToArray();

    private static void SampleKartPickups(KartPickup[] items, ref JunimoKartPickupRoute route, float x, float y)
    {
        for (var i = 0; i < items.Length; i++)
        {
            var b = items[i].Bounds;
            if (b.Left >= (int)x + 4)
                break;
            route.Observe(i, items[i].Fruit, b.Left, b.Top, b.Right, b.Bottom, x, y);
        }
    }

    private readonly record struct KartCoastSample(float X, int Value);

    // Compare against staying on the rail up to the same X, not all the way to
    // the horizon. Stop the comparison at the first gap or collision.
    private static List<KartCoastSample> ForecastKartCoast(MineCart game, float speed,
        JunimoKartLaunch start, JunimoKartHazards hazards, KartPickup[] items, int collected)
    {
        var samples = new List<KartCoastSample>();
        var route = new JunimoKartPickupRoute();
        var state = start;
        var theme = (int)MineCartThemeField.GetValue(game)!;
        for (var tick = 1; tick <= 240; tick++)
        {
            if (!TryRollKart(game, speed, theme, ref state) ||
                hazards.Intersects(game, state.Tick, state.X, state.Y))
                break;
            SampleKartPickups(items, ref route, state.X, state.Y);
            samples.Add(new KartCoastSample(state.X, route.Value(collected)));
            if (state.X - start.X >= 320f || route.Coins + route.Fruits == items.Length)
                break;
        }
        return samples;
    }

    private static bool TryRollKart(MineCart game, float speed, int theme, ref JunimoKartLaunch state)
    {
        var (x, y, multiplier, tick) = state;
        if (!TryFindJunimoKartLandingTrack(game, x, y, out var rail) &&
            !TryFindJunimoKartLandingTrack(game, x, y + 2f, out rail))
            return false;
        y = rail.GetYAtPoint(x);
        multiplier = AdvanceJunimoKartGroundedSpeedMultiplier(multiplier, rail.trackType, theme, 1f / 60f);
        state = new JunimoKartLaunch(x + (1f / 60f) * speed * multiplier, y, multiplier, tick + 1);
        return true;
    }

    private static int CoastValueAt(List<KartCoastSample> samples, float x)
    {
        for (var i = samples.Count - 1; i >= 0; i--)
        {
            if (samples[i].X <= x)
                return samples[i].Value;
        }
        return 0;
    }

    // Read native flags only. A collected coin remains visible for several frames
    // and fruit disappears immediately, so neither sprite count nor score delta suffices.
    private sealed class KartPickupReceipt
    {
        private readonly HashSet<MineCart.Coin> coins = new();
        private int previousFruit;
        private int fruits;
        public int Detours { get; set; }
        public int SlopeJumps { get; set; }
        public int GraceJumps { get; set; }

        public void Observe(MineCart game)
        {
            if (game.gameState != MineCart.GameStates.Ingame)
            {
                previousFruit = 0;
                return;
            }
            foreach (var entity in GetJunimoKartEntities(game))
                if (entity is MineCart.Coin { collected: true } coin)
                    coins.Add(coin);
            var current = ReadKartFruitCount(game);
            fruits += Math.Max(0, current - previousFruit);
            previousFruit = current;
        }

        public string Trace => $",coins={coins.Count},fruits={fruits},pickup_jumps={Detours},grace_jumps={GraceJumps},slope_jumps={SlopeJumps}";
    }
}
