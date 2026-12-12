using System.Reflection;
using Microsoft.Xna.Framework;
using StardewAI.RuntimePrimitives;
using StardewValley.Minigames;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static readonly FieldInfo FallingBoulderCurrentSpeedField =
        typeof(MineCart.FallingBoulder).GetField(
            "_currentFallSpeed",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.FallingBoulder).FullName, "_currentFallSpeed");
    private static readonly FieldInfo FallingBoulderFallSpeedField =
        typeof(MineCart.FallingBoulder).GetField(
            "_fallSpeed",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.FallingBoulder).FullName, "_fallSpeed");
    private static readonly FieldInfo FallingBoulderTracksField =
        typeof(MineCart.FallingBoulder).GetField(
            "_tracks",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.FallingBoulder).FullName, "_tracks");

    private static IReadOnlyList<MineCart.FallingBoulder> GetJunimoKartFallingBoulders(
        MineCart game) =>
        GetJunimoKartEntities(game)
            .Where(entity => entity.GetType() == typeof(MineCart.FallingBoulder))
            .Cast<MineCart.FallingBoulder>()
            .Where(boulder => boulder.enabled)
            .ToArray();

    private static IReadOnlyList<JunimoKartFallingBoulderProjection>
        GetJunimoKartFallingBoulderProjections(MineCart game)
    {
        var projections = new List<JunimoKartFallingBoulderProjection>();
        foreach (var boulder in GetJunimoKartFallingBoulders(game))
        {
            var bounds = boulder.GetBounds();
            var tracks = FallingBoulderTracksField.GetValue(boulder) as IEnumerable<MineCart.Track>;
            projections.Add(new JunimoKartFallingBoulderProjection(
                ActivationSeconds: 0f,
                X: boulder.position.X,
                Y: boulder.position.Y,
                CurrentFallSpeed: (float)FallingBoulderCurrentSpeedField.GetValue(boulder)!,
                FallSpeed: (float)FallingBoulderFallSpeedField.GetValue(boulder)!,
                LocalBoundsX: bounds.X - (int)boulder.position.X,
                LocalBoundsY: bounds.Y - (int)boulder.position.Y,
                Width: bounds.Width,
                Height: bounds.Height,
                RemainingTrackY: tracks?
                    .Where(track => track is not null)
                    .Select(track => (float)track.GetYAtPoint(boulder.position.X))
                    .ToArray() ?? Array.Empty<float>()));
        }

        foreach (var spawner in GetJunimoKartEntities(game)
                     .OfType<MineCart.FallingBoulderSpawner>()
                     .Where(candidate => candidate.enabled))
        {
            var tracks = game.GetTracksForXPosition(spawner.position.X);
            projections.Add(new JunimoKartFallingBoulderProjection(
                ActivationSeconds: Math.Max(0f, spawner.period - spawner.currentTime),
                X: spawner.position.X,
                Y: spawner.position.Y,
                CurrentFallSpeed: 0f,
                FallSpeed: 96f,
                LocalBoundsX: -4,
                LocalBoundsY: -12,
                Width: 8,
                Height: 12,
                RemainingTrackY: tracks?
                    .Where(track => track is not null)
                    .Select(track => (float)track.GetYAtPoint(spawner.position.X))
                    .ToArray() ?? Array.Empty<float>()));
        }

        return projections;
    }

    private static IEnumerable<MineCart.Entity> GetJunimoKartEntities(MineCart game) =>
        (IEnumerable<MineCart.Entity>)MineCartEntitiesField.GetValue(game)!;

    private static float FindJunimoKartFallingBoulderHazardDistance(
        MineCart game,
        MineCart.PlayerMineCartCharacter player,
        float lookahead,
        IReadOnlyList<JunimoKartFallingBoulderProjection> boulders)
    {
        var firstHazard = float.MaxValue;
        var speed = JunimoKartHazardApproachSpeed(game, player);
        foreach (var boulder in boulders)
        {
            var distance = JunimoKartHazardWindow.FirstOverlapDistance(
                player.position.X, speed, Math.Min(lookahead, firstHazard),
                boulder.X, 0f, boulder.LocalBoundsX, boulder.Width,
                (seconds, x) => TryProjectJunimoKartFallingBoulder(boulder, seconds, out var bounds) &&
                    JunimoKartGroundedVerticalOverlap(game, player, x, bounds.Top, bounds.Height));
            firstHazard = Math.Min(firstHazard, distance);
        }

        return firstHazard;
    }

    private static readonly FieldInfo BubbleAgeField = typeof(MineCart.Bubble).GetField(
        "_age", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.Bubble).FullName, "_age");
    private static readonly FieldInfo BubbleLifetimeField = typeof(MineCart.Bubble).GetField(
        "_lifeTime", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.Bubble).FullName, "_lifeTime");

    private static JunimoKartBubbleProjection[] GetJunimoKartBubbleProjections(MineCart game) =>
        GetJunimoKartBubbles(game)
            .Select(bubble =>
            {
                var bounds = bubble.GetBounds();
                return new JunimoKartBubbleProjection(
                    bubble.position.X,
                    bubble.position.Y,
                    bubble._normalizedVelocity.X * bubble.moveSpeed,
                    bubble._normalizedVelocity.Y * bubble.moveSpeed,
                    (float)BubbleLifetimeField.GetValue(bubble)! - (float)BubbleAgeField.GetValue(bubble)!,
                    bounds.X - (int)bubble.position.X,
                    bounds.Y - (int)bubble.position.Y,
                    bounds.Width,
                    bounds.Height);
            })
            .ToArray();

    private static float FindJunimoKartBubbleWindowDistance(
        MineCart game,
        MineCart.PlayerMineCartCharacter player,
        float lookahead,
        IReadOnlyList<JunimoKartBubbleProjection> bubbles)
    {
        var firstHazard = float.MaxValue;
        var speed = JunimoKartHazardApproachSpeed(game, player);
        foreach (var bubble in bubbles)
        {
            var distance = JunimoKartHazardWindow.FirstOverlapDistance(
                player.position.X, speed, Math.Min(lookahead, firstHazard),
                bubble.X, bubble.VelocityX, bubble.LocalBoundsX, bubble.Width,
                (seconds, x) => seconds < bubble.RemainingSeconds &&
                    JunimoKartGroundedVerticalOverlap(game, player, x,
                        (int)(bubble.Y + bubble.VelocityY * seconds) + bubble.LocalBoundsY, bubble.Height));
            firstHazard = Math.Min(firstHazard, distance);
        }

        return firstHazard;
    }

    private static float JunimoKartHazardApproachSpeed(MineCart game, MineCart.PlayerMineCartCharacter player) =>
        Math.Abs(player.velocity.X) * ((int)MineCartThemeField.GetValue(game)! == 5
            ? 1f
            : (float)MineCartSpeedMultiplierField.GetValue(player)!);

    private static bool JunimoKartGroundedVerticalOverlap(
        MineCart game, MineCart.PlayerMineCartCharacter player, float x, int top, int height)
    {
        var tracks = game.GetTracksForXPosition(x);
        if (tracks is null || tracks.Count == 0)
        {
            return false;
        }

        var groundY = tracks
            .OrderBy(track => Math.Abs(track.GetYAtPoint(x) - player.position.Y))
            .First()
            .GetYAtPoint(x);
        return groundY > top && groundY - 12 < top + height;
    }

    private static bool JunimoKartSimulatedFallingBoulderCollision(
        IReadOnlyList<JunimoKartFallingBoulderProjection> boulders,
        float elapsedSeconds,
        float playerX,
        float playerY)
    {
        var playerBounds = new Rectangle((int)playerX - 4, (int)playerY - 12, 8, 12);
        foreach (var boulder in boulders)
        {
            // A falling rock never moves sideways. Avoid integrating its fall
            // for the many candidate frames that cannot overlap horizontally.
            var left = (int)boulder.X + boulder.LocalBoundsX;
            if (left < playerBounds.Right && left + boulder.Width > playerBounds.Left &&
                TryProjectJunimoKartFallingBoulder(boulder, elapsedSeconds, out var bounds) &&
                playerBounds.Intersects(bounds))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryProjectJunimoKartFallingBoulder(
        JunimoKartFallingBoulderProjection projection,
        float elapsedSeconds,
        out Rectangle bounds)
    {
        bounds = default;
        var simulatedSeconds = elapsedSeconds - projection.ActivationSeconds;
        if (simulatedSeconds < 0f)
        {
            return false;
        }

        const float tickSeconds = 1f / 60f;
        var y = projection.Y;
        var speed = projection.CurrentFallSpeed;
        var trackIndex = 0;
        for (var elapsed = 0f; elapsed < simulatedSeconds; elapsed += tickSeconds)
        {
            var stepSeconds = Math.Min(tickSeconds, simulatedSeconds - elapsed);
            if (trackIndex < projection.RemainingTrackY.Count &&
                y >= projection.RemainingTrackY[trackIndex])
            {
                speed = -30f;
                trackIndex++;
            }
            if (speed < projection.FallSpeed)
            {
                speed = Math.Min(projection.FallSpeed, speed + 210f * stepSeconds);
            }
            y += speed * stepSeconds;
        }

        bounds = new Rectangle(
            (int)projection.X + projection.LocalBoundsX,
            (int)y + projection.LocalBoundsY,
            projection.Width,
            projection.Height);
        return true;
    }

    private readonly record struct JunimoKartFallingBoulderProjection(
        float ActivationSeconds,
        float X,
        float Y,
        float CurrentFallSpeed,
        float FallSpeed,
        int LocalBoundsX,
        int LocalBoundsY,
        int Width,
        int Height,
        IReadOnlyList<float> RemainingTrackY);
}
