using System.Reflection;
using Microsoft.Xna.Framework;
using StardewAI.RuntimePrimitives;
using StardewValley.Minigames;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static readonly FieldInfo MineCartSpeedMultiplierField =
        typeof(MineCart.MineCartCharacter).GetField(
            "_speedMultiplier",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.MineCartCharacter).FullName, "_speedMultiplier");
    private static readonly FieldInfo MineCartJumpMomentumThresholdField =
        typeof(MineCart.MineCartCharacter).GetField(
            "_jumpMomentumThreshhold",
            BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart.MineCartCharacter).FullName, "_jumpMomentumThreshhold");

    private readonly record struct JunimoKartHazards(
        IReadOnlyList<JunimoKartBubbleProjection> Bubbles,
        IReadOnlyList<JunimoKartFallingBoulderProjection> Boulders,
        IReadOnlyList<JunimoKartWispProjection> Wisps)
    {
        public bool Intersects(MineCart game, int tick, float x, float y)
        {
            // Player moves before the hazard entities update on this tick.
            var age = (tick - 1) / 60f;
            return JunimoKartSimulatedObstacleCollision(game, x, y) ||
                (Bubbles.Count > 0 && JunimoKartSimulatedBubbleCollision(Bubbles, age, x, y)) ||
                (Boulders.Count > 0 && JunimoKartSimulatedFallingBoulderCollision(Boulders, age, x, y)) ||
                (Wisps.Count > 0 && JunimoKartSimulatedWispCollision(Wisps, tick / 60f, x, y));
        }
    }

    private static bool TryPlanJunimoKartJump(
        MineCart game,
        MineCart.PlayerMineCartCharacter player,
        float minimumLandingX,
        JunimoKartHazards hazards,
        KartPickup[] items,
        bool detour,
        bool bypass,
        out JunimoKartJumpPlan plan)
    {
        var slimeCourse = (int)MineCartThemeField.GetValue(game)! == 5;
        var speedMultiplier = (float)MineCartSpeedMultiplierField.GetValue(player)!;
        var momentumThreshold = (float)MineCartJumpMomentumThresholdField.GetValue(player)!;
        var start = new JunimoKartLaunch(player.position.X, player.position.Y, speedMultiplier, 0);
        var candidates = new List<JunimoKartJumpPlan>();
        var collected = ReadKartFruitCount(game);
        var coast = ForecastKartCoast(game, player.velocity.X, start, hazards, items, collected);

        for (var candidateHoldTicks = 1; candidateHoldTicks <= 90; candidateHoldTicks++)
        {
            if (!TrySimulateJunimoKartJump(
                    game,
                    player,
                    minimumLandingX,
                    candidateHoldTicks,
                    start,
                    momentumThreshold,
                    hazards,
                    items,
                    out var candidate))
            {
                continue;
            }

            var gain = candidate.Pickups.Value(collected) - CoastValueAt(coast, candidate.LandingX);
            if (bypass && (candidate.NextLaunch.SpeedMultiplier < 1f || candidate.ForwardRunway < 16f))
                continue;
            if (detour && !JunimoKartPickupRoute.MayPrefer(candidate.ForwardRunway, 0, true, gain))
                continue;
            candidates.Add(candidate with { PickupGain = gain });
        }

        if (candidates.Count == 0)
        {
            plan = default;
            return false;
        }

        // On short shelves, compare distinct landings by whether another jump
        // is possible. Execute only the first input and re-observe on landing.
        var safest = candidates.Max(c => c.ForwardRunway);
        var ranked = candidates
            .OrderByDescending(c => JunimoKartPickupRoute.MayPrefer(
                c.ForwardRunway, safest, detour, c.PickupGain))
            .ThenByDescending(c => !slimeCourse || c.NextLaunch.SpeedMultiplier >= 1f)
            .ThenByDescending(c => c.PickupGain)
            .ThenByDescending(c => c.SafetyScore)
            .DistinctBy(candidate => candidate.NextLaunch).Take(4).ToArray();
        plan = ranked[0];
        foreach (var choice in ranked)
        {
            if (choice.ForwardRunway > 12f ||
                HasJunimoKartExit(game, player, choice, momentumThreshold, hazards))
            {
                plan = choice;
                break;
            }
        }
        return true;
    }

    private static bool HasJunimoKartExit(
        MineCart game, MineCart.PlayerMineCartCharacter player, JunimoKartJumpPlan landing,
        float momentumThreshold, JunimoKartHazards hazards)
    {
        var next = landing.NextLaunch;
        var beyond = next.X + landing.ForwardRunway + 4f;
        foreach (var hold in new[] { 90, 4, 8, 12, 16, 20, 24, 28 })
        {
            if (TrySimulateJunimoKartJump(game, player, beyond, hold, next,
                    momentumThreshold, hazards, Array.Empty<KartPickup>(), out _))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TrySimulateJunimoKartJump(
        MineCart game,
        MineCart.PlayerMineCartCharacter player,
        float minimumLandingX,
        int holdTicks,
        JunimoKartLaunch start,
        float momentumThreshold,
        JunimoKartHazards hazards,
        KartPickup[] items,
        out JunimoKartJumpPlan plan)
    {
        const float tickSeconds = 1f / 60f;
        var x = start.X;
        var y = start.Y;
        var speedMultiplier = (int)MineCartThemeField.GetValue(game)! == 5 ? 1f : start.SpeedMultiplier;
        var velocityY = -player.jumpStrength;
        var gravity = 0f;
        var jumpFloatAge = 0f;
        var jumping = true;
        var pickups = new JunimoKartPickupRoute();

        for (var tick = 1; tick <= 240; tick++)
        {
            if (velocityY >= 0f &&
                TryFindJunimoKartLandingTrack(game, x, y, out var landingTrack))
            {
                y = landingTrack.GetYAtPoint(x);
                if (x < minimumLandingX)
                {
                    plan = default;
                    return false;
                }

                var landingSpeedMultiplier = AdvanceJunimoKartGroundedSpeedMultiplier(
                    speedMultiplier,
                    landingTrack.trackType,
                    (int)MineCartThemeField.GetValue(game)!,
                    tickSeconds);
                var observedLandingX = x +
                    tickSeconds * player.velocity.X * landingSpeedMultiplier;
                if (hazards.Intersects(game, start.Tick + tick, observedLandingX, y))
                {
                    break;
                }
                SampleKartPickups(items, ref pickups, observedLandingX, y);
                var forwardRunway = MeasureJunimoKartForwardRunway(
                    game,
                    observedLandingX,
                    landingTrack.GetYAtPoint(observedLandingX));
                var next = new JunimoKartLaunch(observedLandingX, y, landingSpeedMultiplier, start.Tick + tick);
                if (hazards.Bubbles.Count + hazards.Wisps.Count + hazards.Boulders.Count > 0)
                    forwardRunway = LimitRunwayAtKartContact(game, player.velocity.X, hazards, next, forwardRunway);
                var tileCenter = landingTrack.position.X + game.tileSize / 2f;
                var centerMargin = Math.Max(
                    0f,
                    game.tileSize / 2f - Math.Abs(observedLandingX - tileCenter));
                var safetyScore = forwardRunway * 100f +
                    centerMargin * 10f -
                    Math.Abs(velocityY) * 0.05f -
                    holdTicks * 0.001f;
                plan = new JunimoKartJumpPlan(
                    holdTicks,
                    observedLandingX,
                    y,
                    forwardRunway,
                    centerMargin,
                    safetyScore,
                    pickups,
                    0,
                    next);
                return true;
            }

            if (jumping && tick > holdTicks)
            {
                jumping = false;
                gravity = 0f;
                if (velocityY < momentumThreshold)
                {
                    velocityY = momentumThreshold;
                }
            }

            if (jumping)
            {
                jumpFloatAge += tickSeconds;
                if (jumpFloatAge < player.jumpFloatDuration)
                {
                    gravity = 0f;
                    velocityY = -player.jumpStrength *
                        (jumpFloatAge / player.jumpFloatDuration);
                }
                else if (velocityY <= momentumThreshold * 2f)
                {
                    gravity += tickSeconds * player.jumpGravity;
                }
                else
                {
                    velocityY = momentumThreshold;
                    gravity = 0f;
                    jumping = false;
                }
            }
            else
            {
                gravity += tickSeconds * player.fallGravity;
            }

            velocityY += tickSeconds * gravity;
            x += tickSeconds * player.velocity.X * speedMultiplier;
            y += tickSeconds * velocityY;
            if (velocityY > 0f)
            {
                jumping = false;
            }
            velocityY = Math.Min(velocityY, player.GetMaxFallSpeed());

            SampleKartPickups(items, ref pickups, x, y);
            if (hazards.Intersects(game, start.Tick + tick, x, y))
            {
                break;
            }
        }

        plan = default;
        return false;
    }

    private static bool TryFindJunimoKartLandingTrack(
        MineCart game,
        float x,
        float y,
        out MineCart.Track track)
    {
        foreach (var offset in new[] { 0f, 4f, -4f })
        {
            var testPosition = new Vector2(x + offset, y);
            var tracks = game.GetTracksForXPosition(testPosition.X);
            if (tracks is null)
            {
                continue;
            }
            foreach (var candidate in tracks)
            {
                if (candidate.CanLandHere(testPosition))
                {
                    track = candidate;
                    return true;
                }
            }
        }

        track = null!;
        return false;
    }

    private static float AdvanceJunimoKartGroundedSpeedMultiplier(
        float current,
        MineCart.Track.TrackType trackType,
        int theme,
        float elapsedSeconds)
    {
        if (theme == 5)
        {
            current = 1f;
        }

        return trackType switch
        {
            MineCart.Track.TrackType.SlimeUpSlope => 0.5f,
            MineCart.Track.TrackType.IceDownSlope => MoveTowards(
                current,
                3f,
                elapsedSeconds * 2f),
            _ => MoveTowards(current, 1f, elapsedSeconds * 6f)
        };
    }

    private static float MoveTowards(float current, float target, float maximumDelta)
    {
        if (Math.Abs(target - current) <= maximumDelta)
        {
            return target;
        }
        return current + Math.Sign(target - current) * maximumDelta;
    }

    // Rail length alone misses hazards that close on the cart immediately
    // after landing. Keep the original runway ranking beyond the reaction window.
    private static float LimitRunwayAtKartContact(MineCart game, float speed,
        JunimoKartHazards hazards, JunimoKartLaunch landing, float runway)
    {
        var state = landing;
        var theme = (int)MineCartThemeField.GetValue(game)!;
        for (var i = 0; i < 12 && state.X - landing.X < runway; i++)
        {
            var safeDistance = state.X - landing.X;
            if (!TryRollKart(game, speed, theme, ref state) ||
                hazards.Intersects(game, state.Tick, state.X, state.Y))
                return safeDistance;
        }
        return runway;
    }

    private static float MeasureJunimoKartForwardRunway(
        MineCart game,
        float landingX,
        float landingY)
    {
        const float maximumRunway = 96f;
        var pathY = landingY;
        for (var offset = 4f; offset <= maximumRunway; offset += 4f)
        {
            var x = landingX + offset;
            var tracks = game.GetTracksForXPosition(x);
            if (tracks is null || tracks.Count == 0)
            {
                return offset - 4f;
            }

            var nearest = tracks
                .OrderBy(track => Math.Abs(track.GetYAtPoint(x) - pathY))
                .First();
            var nextY = nearest.GetYAtPoint(x);
            if (Math.Abs(nextY - pathY) > 8f)
            {
                return offset - 4f;
            }

            if (JunimoKartSimulatedObstacleCollision(game, x, nextY))
            {
                return offset - 4f;
            }
            pathY = nextY;
        }

        return maximumRunway;
    }

    private readonly record struct JunimoKartLaunch(float X, float Y, float SpeedMultiplier, int Tick);

    private readonly record struct JunimoKartJumpPlan(
        int HoldTicks,
        float LandingX,
        float LandingY,
        float ForwardRunway,
        float CenterMargin,
        float SafetyScore,
        JunimoKartPickupRoute Pickups,
        int PickupGain,
        JunimoKartLaunch NextLaunch);
}
