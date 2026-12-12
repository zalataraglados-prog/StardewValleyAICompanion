using System.Globalization;
using System.Reflection;
using StardewAI.Contracts.Training;
using StardewAI.RuntimePrimitives;
using StardewValley;
using StardewValley.Minigames;
using StardewValley.SpecialOrders.Objectives;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry
{
    private static readonly FieldInfo MineCartScoreField =
        typeof(MineCart).GetField("score", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "score");
    private static readonly FieldInfo MineCartLevelsBeatField =
        typeof(MineCart).GetField("levelsBeat", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "levelsBeat");
    private static readonly FieldInfo MineCartModeField =
        typeof(MineCart).GetField("gameMode", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "gameMode");
    private static readonly FieldInfo MineCartPlayerField =
        typeof(MineCart).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "player");
    private static readonly FieldInfo MineCartThemeField =
        typeof(MineCart).GetField("currentTheme", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "currentTheme");
    private static readonly FieldInfo MineCartEntitiesField =
        typeof(MineCart).GetField("_entities", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(MineCart).FullName, "_entities");

    private sealed class ActiveJunimoKart
    {
        public ActiveJunimoKart(
            PendingExecution pending,
            MineCart game,
            JKScoreObjective objective,
            string executionStrategy,
            int equivalentDurationTicks,
            int equivalentAcceleration)
        {
            Pending = pending;
            Game = game;
            Objective = objective;
            ProgressBefore = objective.GetCount();
            TargetScore = pending.Request.MinigameTargetScore!.Value;
            MaxAttempts = pending.Request.MinigameMaxAttempts!.Value;
            ExecutionStrategy = executionStrategy;
            EquivalentDurationTicks = equivalentDurationTicks;
            EquivalentAcceleration = equivalentAcceleration;
        }

        public PendingExecution Pending { get; }
        public MineCart Game { get; }
        public JKScoreObjective Objective { get; }
        public int ProgressBefore { get; }
        public int TargetScore { get; }
        public int MaxAttempts { get; }
        public string ExecutionStrategy { get; }
        public int EquivalentDurationTicks { get; }
        public int EquivalentAcceleration { get; }
        public bool UsesTimedEquivalentSimulation =>
            string.Equals(ExecutionStrategy, "timed_equivalent", StringComparison.Ordinal);
        public int EquivalentElapsedTicks { get; set; }
        public int Attempts { get; set; } = 1;
        public int LastScore { get; set; }
        public int PeakScore { get; set; }
        public int ElapsedTicks { get; set; }
        public int InputTransitions { get; set; }
        public int JumpPresses { get; set; }
        public KartPickupReceipt Pickups { get; set; } = new();
        public int PlannerFallbacks { get; set; }
        public string LastFallback { get; set; } = "none";
        public int DeathSubmissions { get; set; }
        public int JumpHoldTicksRemaining { get; set; }
        public bool DeathObserved { get; set; }
        public bool InputPressed { get; set; }
        public bool PlayUntilDeath { get; } =
            Environment.GetEnvironmentVariable("STARDEWAI_JUNIMO_KART_SURVIVAL") == "1";
        public int LevelsBeat { get; set; }
        public string LastSlime { get; set; } = "none";
        public bool AwaitingSubmissionDeath { get; set; }
        public bool SawIngame { get; set; }
        public float LastLiveX { get; set; }
        public float LastLiveY { get; set; }
        public float LastLiveVelocityY { get; set; }
        public int LastLiveBubbleCount { get; set; }
        public int LastLiveFallingBoulderCount { get; set; }
        public bool LastObservedGrounded { get; set; } = true;
        public bool AwaitingPlannedLanding { get; set; }
        public JunimoKartJumpPlan LastJumpPlan { get; set; }
        public List<string> AttemptTrace { get; } = new();
        public List<string> LandingTrace { get; } = new();
        public string StartedAt { get; } = DateTimeOffset.UtcNow.ToString("O");
        public int MaxTicks { get; } = 180000;
    }

    private void StartJunimoKart(PendingExecution pending)
    {
        var request = pending.Request;
        var reasons = ValidateExecutionRequest(request);
        if (!string.Equals(request.MinigameId, "MineCart", StringComparison.Ordinal))
        {
            reasons.Add("junimo_kart_minigame_id_mismatch");
        }
        if (request.MinigameMode != MineCart.infiniteMode)
        {
            reasons.Add("junimo_kart_endless_mode_required");
        }
        if (!request.MinigameTargetScore.HasValue || request.MinigameTargetScore.Value <= 0)
        {
            reasons.Add("junimo_kart_positive_target_score_required");
        }
        if (!request.MinigameMaxAttempts.HasValue || request.MinigameMaxAttempts.Value <= 0)
        {
            reasons.Add("junimo_kart_positive_max_attempts_required");
        }
        if (!Game1.player.hasSkullKey)
        {
            reasons.Add("junimo_kart_skull_key_required");
        }
        var strategy = config.JunimoKartExecutionStrategy.Trim().ToLowerInvariant();
        if (strategy is not "timed_equivalent" and not "native_perfect")
        {
            reasons.Add("junimo_kart_execution_strategy_unsupported:" + strategy);
        }
        if (strategy == "timed_equivalent" && config.JunimoKartEquivalentDurationTicks <= 0)
        {
            reasons.Add("junimo_kart_equivalent_duration_ticks_invalid");
        }
        if (strategy == "timed_equivalent" && config.JunimoKartEquivalentAcceleration <= 0)
        {
            reasons.Add("junimo_kart_equivalent_acceleration_invalid");
        }
        if (strategy == "timed_equivalent" && !IsAiExecutionMode(request.ExecutionMode))
        {
            reasons.Add("junimo_kart_timed_equivalent_ai_actor_only");
        }
        if (Game1.currentMinigame is not MineCart game)
        {
            reasons.Add("junimo_kart_native_minigame_not_active");
            pending.Completion.SetResult(BlockedWithPrimitive(
                request,
                "play_junimo_kart",
                JunimoKartRequestedEffect(request),
                JunimoKartObservedEffect(null),
                reasons.ToArray()));
            return;
        }
        if ((int)MineCartModeField.GetValue(game)! != MineCart.infiniteMode)
        {
            reasons.Add("junimo_kart_live_mode_not_endless");
        }

        var objective = ResolveJunimoKartObjective(request);
        if (objective is null)
        {
            reasons.Add("junimo_kart_exact_objective_not_found");
        }
        else if (objective.GetCount() != request.QuestExpectedCurrentCount ||
                 objective.GetMaxCount() != request.QuestExpectedTargetCount ||
                 objective.GetMaxCount() != request.MinigameTargetScore)
        {
            reasons.Add("junimo_kart_objective_projection_drifted");
        }

        if (reasons.Count > 0 || objective is null)
        {
            pending.Completion.SetResult(BlockedWithPrimitive(
                request,
                "play_junimo_kart",
                JunimoKartRequestedEffect(request),
                JunimoKartObservedEffect(game),
                reasons.ToArray()));
            return;
        }

        activeJunimoKart = new ActiveJunimoKart(
            pending,
            game,
            objective,
            strategy,
            config.JunimoKartEquivalentDurationTicks,
            config.JunimoKartEquivalentAcceleration);
    }

    private static bool IsAiExecutionMode(string executionMode) =>
        executionMode is "training_singleplayer" or "coop_companion" or "dedicated_host_ai";

    private static JKScoreObjective? ResolveJunimoKartObjective(
        TrainingExecutionRequest request)
    {
        if (!string.Equals(request.QuestFamily, "special_order", StringComparison.Ordinal) ||
            !string.Equals(request.QuestRuntimeType, "SpecialOrder", StringComparison.Ordinal) ||
            !request.QuestObjectiveIndex.HasValue)
        {
            return null;
        }

        var order = Game1.player.team.specialOrders.SingleOrDefault(candidate =>
            string.Equals(candidate.questKey.Value, request.QuestKey, StringComparison.Ordinal));
        var index = request.QuestObjectiveIndex.Value;
        return order is not null && index >= 0 && index < order.objectives.Count
            ? order.objectives[index] as JKScoreObjective
            : null;
    }

    private bool ApplyJunimoKartInput(
        ActiveJunimoKart active,
        out string reason)
    {
        reason = string.Empty;
        if (active.UsesTimedEquivalentSimulation)
        {
            return TryApplySmapiLeftButtonOverride(pressed: false, out reason);
        }
        if (!ReferenceEquals(Game1.currentMinigame, active.Game))
        {
            return true;
        }

        var pressed = ShouldPressJunimoKartInput(active);
        if (pressed != active.InputPressed)
        {
            active.InputTransitions++;
            if (pressed)
            {
                active.JumpPresses++;
            }
        }
        active.InputPressed = pressed;
        return TryApplySmapiLeftButtonOverride(pressed, out reason);
    }

    private static bool ShouldPressJunimoKartInput(ActiveJunimoKart active)
    {
        if (active.AwaitingSubmissionDeath)
        {
            return false;
        }

        if (active.Game.gameState != MineCart.GameStates.Ingame)
        {
            return active.ElapsedTicks % 30 == 1;
        }

        active.SawIngame = true;
        var player = MineCartPlayerField.GetValue(active.Game) as MineCart.PlayerMineCartCharacter;
        if (player is null || !player.enabled)
        {
            return false;
        }
        var grace = !player.IsGrounded() && !active.InputPressed && player.velocity.Y >= 0 &&
            player.jumpGracePeriod > 1f / 60f;
        if (!player.IsGrounded() && !grace)
        {
            if (active.JumpHoldTicksRemaining > 0 && player.velocity.Y < 0f)
            {
                active.JumpHoldTicksRemaining--;
                return true;
            }
            return false;
        }

        active.JumpHoldTicksRemaining = 0;
        var playerX = player.position.X;
        var playerY = player.position.Y;
        var speed = Math.Max(80f, Math.Abs(player.velocity.X));
        var triggerDistance = Math.Clamp(speed * 0.34f, 30f, 52f);
        var lookahead = Math.Clamp(speed * 0.75f, 64f, 112f);
        var firstGap = grace ? 0f : float.MaxValue;
        var firstObstacle = float.MaxValue;
        var slimeCourse = (int)MineCartThemeField.GetValue(active.Game)! == 5;
        var slowRail = float.MaxValue;
        var obstacleExitX = 0f;
        var bubbles = GetJunimoKartBubbleProjections(active.Game);
        var firstBubble = FindJunimoKartBubbleWindowDistance(active.Game, player, lookahead, bubbles);
        var wisps = GetJunimoKartWisps(active.Game);
        var firstWisp = FindJunimoKartWispHazardDistance(active.Game, player, lookahead, wisps);
        var fallingBoulders = GetJunimoKartFallingBoulderProjections(active.Game);
        var firstFallingBoulder = FindJunimoKartFallingBoulderHazardDistance(
            active.Game,
            player,
            lookahead,
            fallingBoulders);
        var pathY = playerY;

        for (var offset = 4f; offset <= lookahead; offset += 4f)
        {
            var tracks = active.Game.GetTracksForXPosition(playerX + offset);
            if (tracks is null || tracks.Count == 0)
            {
                firstGap = Math.Min(firstGap, offset);
                break;
            }
            var nearest = tracks
                .OrderBy(track => Math.Abs(track.GetYAtPoint(playerX + offset) - pathY))
                .First();
            var trackY = nearest.GetYAtPoint(playerX + offset);
            if (Math.Abs(trackY - pathY) > 8f)
            {
                firstGap = Math.Min(firstGap, offset);
                break;
            }
            pathY = trackY;
            if (slimeCourse && nearest.trackType == MineCart.Track.TrackType.SlimeUpSlope)
                slowRail = Math.Min(slowRail, offset);

            if (nearest.obstacle is not null and not MineCart.WillOWisp && nearest.obstacle.IsActive())
            {
                var obstacleDistance = nearest.obstacle.GetBounds().Left - player.GetBounds().Right;
                if (obstacleDistance >= -2f && obstacleDistance < firstObstacle)
                {
                    firstObstacle = obstacleDistance;
                    obstacleExitX = nearest.obstacle.GetBounds().Right + 4;
                }
            }
        }

        var approach = new JunimoKartApproach(firstGap, firstObstacle, obstacleExitX,
            Math.Min(firstWisp, Math.Min(firstBubble, firstFallingBoulder)),
            JunimoKartHazardApproachSpeed(active.Game, player) / 60f, playerX);
        // If a moving hazard may cut across the jump, preserve earlier launch windows.
        var movingNearby = bubbles.Any(b => Math.Abs(b.X - playerX) < lookahead * 2) ||
            wisps.Length > 0 || fallingBoulders.Any(b => Math.Abs(b.X - playerX) < lookahead * 2);
        var optional = !approach.ShouldPlan(triggerDistance, movingNearby);
        // Do not spend an extra jump around a moving hazard, or while approaching
        // a known break. The mandatory planner also accounts for pickups.
        // The pursuer advances at full speed on sticky climbs. Bypass the
        // slow rail only on a proven landing, without forcing an emergency jump.
        var bypass = optional && slowRail <= 16f;
        var detour = optional && !bypass;
        if (detour && (movingNearby || firstGap <= triggerDistance || active.ElapsedTicks % 4 != 0))
            return false;
        var items = ReadKartPickups(active.Game, playerX);
        if (detour && !items.Any(item => item.Bounds.Left < playerX + lookahead &&
                item.Bounds.Bottom <= (int)playerY - 12))
            return false;

        var hazards = new JunimoKartHazards(bubbles, fallingBoulders, wisps);
        var minimumX = bypass
            ? playerX + slowRail + active.Game.tileSize - 4f
            : optional ? playerX : approach.MinimumLandingX;
        if (!TryPlanJunimoKartJump(active.Game, player, minimumX,
                hazards, items, detour, bypass, out var jumpPlan))
        {
            // A failed pickup search must not force a jump. At a bare edge
            // the native input buffer still accepts a jump just after takeoff.
            var contact = Math.Min(firstObstacle, Math.Min(firstBubble, Math.Min(firstWisp, firstFallingBoulder)));
            if (optional || approach.CanRetry ||
                JunimoKartPickupRoute.CanRetryEdge(firstGap, contact, player.IsGrounded(),
                    player.jumpGracePeriod, JunimoKartHazardApproachSpeed(active.Game, player)))
            {
                return false;
            }
            active.PlannerFallbacks++;
            active.LastFallback = FormattableString.Invariant(
                $"x:{playerX:F1}/y:{playerY:F1}/minimum:{approach.MinimumLandingX:F1}/gap:{Math.Min(999, firstGap)}");
            active.AwaitingPlannedLanding = false;
            active.JumpHoldTicksRemaining = 89;
            return true;
        }
        if (detour)
            active.Pickups.Detours++;
        if (bypass)
            active.Pickups.SlopeJumps++;
        if (grace)
            active.Pickups.GraceJumps++;
        active.LastJumpPlan = jumpPlan;
        active.AwaitingPlannedLanding = true;
        active.JumpHoldTicksRemaining = Math.Max(0, jumpPlan.HoldTicks - 1);
        return true;
    }

    private static IEnumerable<MineCart.Bubble> GetJunimoKartBubbles(MineCart game) =>
        ((IEnumerable<MineCart.Entity>)MineCartEntitiesField.GetValue(game)!)
            .OfType<MineCart.Bubble>()
            .Where(bubble => bubble.IsActive());

    private static bool JunimoKartSimulatedBubbleCollision(
        IReadOnlyList<JunimoKartBubbleProjection> bubbles,
        float elapsedSeconds,
        float playerX,
        float playerY)
    {
        var playerBounds = new Microsoft.Xna.Framework.Rectangle(
            (int)playerX - 4,
            (int)playerY - 12,
            8,
            12);
        return bubbles.Any(bubble => elapsedSeconds < bubble.RemainingSeconds && playerBounds.Intersects(new Microsoft.Xna.Framework.Rectangle(
            (int)(bubble.X + bubble.VelocityX * elapsedSeconds) + bubble.LocalBoundsX,
            (int)(bubble.Y + bubble.VelocityY * elapsedSeconds) + bubble.LocalBoundsY,
            bubble.Width,
            bubble.Height)));
    }

    private readonly record struct JunimoKartBubbleProjection(
        float X,
        float Y,
        float VelocityX,
        float VelocityY,
        float RemainingSeconds,
        int LocalBoundsX,
        int LocalBoundsY,
        int Width,
        int Height);

    private static bool JunimoKartSimulatedObstacleCollision(
        MineCart game,
        float x,
        float y)
    {
        var playerBounds = new Microsoft.Xna.Framework.Rectangle(
            (int)x - 4,
            (int)y - 12,
            8,
            12);
        // Check both ends. A cart can clip an obstacle on the neighboring rail.
        return IntersectsTrack(playerBounds.Left) || IntersectsTrack(playerBounds.Right - 1);

        bool IntersectsTrack(int sampleX)
        {
            var tracks = game.GetTracksForXPosition(sampleX);
            if (tracks is null)
            {
                return false;
            }
            foreach (var track in tracks)
            {
                if (track.obstacle is { } obstacle && obstacle is not MineCart.WillOWisp &&
                    obstacle.IsActive() && playerBounds.Intersects(obstacle.GetBounds()))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private void TickJunimoKart()
    {
        var active = activeJunimoKart;
        if (active is null)
        {
            return;
        }

        if (active.UsesTimedEquivalentSimulation)
        {
            TickEquivalentJunimoKart(active);
            return;
        }

        active.ElapsedTicks++;
        if (active.ElapsedTicks > active.MaxTicks)
        {
            CompleteBlockedJunimoKart(active, "junimo_kart_timeout");
            return;
        }
        if (!ReferenceEquals(Game1.currentMinigame, active.Game))
        {
            CompleteBlockedJunimoKart(active, "junimo_kart_minigame_closed_before_verified_submission");
            return;
        }

        var score = (int)MineCartScoreField.GetValue(active.Game)!;
        active.PeakScore = Math.Max(active.PeakScore, score);
        if (score < active.LastScore)
            active.Pickups = new KartPickupReceipt();
        active.Pickups.Observe(active.Game);
        var levelsBeat = (int)MineCartLevelsBeatField.GetValue(active.Game)!;
        var theme = (int)MineCartThemeField.GetValue(active.Game)!;
        if (levelsBeat > active.LevelsBeat)
        {
            Monitor.Log($"Junimo Kart attempt {active.Attempts} cleared={levelsBeat},next_theme={theme},score={score},{active.Pickups.Trace.TrimStart(',')}", StardewModdingAPI.LogLevel.Debug);
        }
        active.LevelsBeat = levelsBeat;
        var player = MineCartPlayerField.GetValue(active.Game) as MineCart.PlayerMineCartCharacter;
        if (player is not null &&
            active.Game.gameState == MineCart.GameStates.Ingame &&
            !player.enabled &&
            player.position.X > 0f &&
            score > 0 &&
            !active.DeathObserved)
        {
            active.DeathObserved = true;
            active.AwaitingPlannedLanding = false;
            active.LastObservedGrounded = true;
            active.AttemptTrace.Add(
                "attempt=" + active.Attempts +
                ",score=" + score +
                ",theme=" + theme +
                ",cleared=" + levelsBeat +
                ",survival=" + active.PlayUntilDeath +
                ",slime=" + active.LastSlime +
                ",x=" + Math.Round(active.LastLiveX, 1).ToString(CultureInfo.InvariantCulture) +
                ",y=" + Math.Round(active.LastLiveY, 1).ToString(CultureInfo.InvariantCulture) +
                ",vy=" + Math.Round(active.LastLiveVelocityY, 1).ToString(CultureInfo.InvariantCulture) +
                ",bubbles=" + active.LastLiveBubbleCount +
                ",falling_boulders=" + active.LastLiveFallingBoulderCount +
                active.Pickups.Trace +
                ",last_fallback=" + active.LastFallback);
            Monitor.Log("Junimo Kart " + active.AttemptTrace[^1], StardewModdingAPI.LogLevel.Debug);
            active.LastFallback = "none";
            active.LastSlime = "none";
        }
        else if (player is not null && player.enabled)
        {
            var grounded = player.IsGrounded();
            if (player.position.X < active.LastLiveX)
                active.AwaitingPlannedLanding = false;
            if (grounded && !active.LastObservedGrounded && active.AwaitingPlannedLanding)
            {
                active.LandingTrace.Add(
                    "attempt=" + active.Attempts +
                    ",predicted_x=" + Math.Round(active.LastJumpPlan.LandingX, 1).ToString(CultureInfo.InvariantCulture) +
                    ",actual_x=" + Math.Round(player.position.X, 1).ToString(CultureInfo.InvariantCulture) +
                    ",error=" + Math.Round(player.position.X - active.LastJumpPlan.LandingX, 1).ToString(CultureInfo.InvariantCulture) +
                    ",runway=" + Math.Round(active.LastJumpPlan.ForwardRunway, 1).ToString(CultureInfo.InvariantCulture) +
                    ",hold=" + active.LastJumpPlan.HoldTicks +
                    ",predicted_gain=" + active.LastJumpPlan.PickupGain);
                active.AwaitingPlannedLanding = false;
            }
            active.LastObservedGrounded = grounded;
            active.DeathObserved = false;
            if (theme == 5 && active.PlayUntilDeath)
            {
                var slime = GetJunimoKartEntities(active.Game).OfType<MineCart.HugeSlime>().FirstOrDefault();
                if (slime != null)
                    active.LastSlime = FormattableString.Invariant($"clearance:{player.position.X - 4 - slime.GetBounds().Right:F1}/lead:{player.position.X - active.Game.slimeBossPosition:F1}");
            }
            active.LastLiveX = player.position.X;
            active.LastLiveY = player.position.Y;
            active.LastLiveVelocityY = player.velocity.Y;
            active.LastLiveBubbleCount = GetJunimoKartBubbles(active.Game).Count();
            active.LastLiveFallingBoulderCount = GetJunimoKartFallingBoulders(active.Game).Count();
        }
        if (score < active.LastScore)
        {
            active.Attempts++;
            active.DeathSubmissions++;
        }
        active.LastScore = score;
        if (!active.PlayUntilDeath && score >= active.TargetScore)
        {
            active.AwaitingSubmissionDeath = true;
        }

        var progress = active.Objective.GetCount();
        if (progress >= active.TargetScore)
        {
            active.Game.QuitGame();
            CompleteJunimoKart(active, progress);
            return;
        }
        if (active.Attempts > active.MaxAttempts)
        {
            CompleteBlockedJunimoKart(active, "junimo_kart_attempt_limit_exhausted");
        }
    }

    private void CompleteJunimoKart(ActiveJunimoKart active, int progressAfter)
    {
        activeJunimoKart = null;
        ReleaseSmapiLeftButtonOverride();
        var request = active.Pending.Request;
        active.Pending.Completion.SetResult(new TrainingExecutionResult
        {
            RunId = request.RunId,
            QueueId = request.QueueId,
            QueueItemId = request.QueueItemId,
            BeforeStateHash = request.BeforeStateHash,
            OptionId = request.OptionId,
            Status = "applied",
            FeedbackAvailable = true,
            StartedAt = active.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow.ToString("O"),
            PrimitiveKind = "play_junimo_kart",
            PrimitiveVerificationStatus = "verified",
            PrimitiveVerificationReasons = new[]
            {
                "native_MineCart_endless_mode_observed",
                "native_score_submission_callback_observed",
                "matching_JKScoreObjective_progress_reached_target",
                "no_score_track_collision_or_objective_mutation"
            },
            RequestedEffect = JunimoKartRequestedEffect(request),
            ObservedEffect = JunimoKartObservedEffect(active.Game),
            QuestProgressBefore = active.ProgressBefore,
            QuestProgressAfter = progressAfter,
            QuestTargetCount = active.TargetScore,
            ChangedFacts = new[]
            {
                new SimulatedFactChange { Path = "quests.special_orders.jk_score.current_count", Before = active.ProgressBefore.ToString(CultureInfo.InvariantCulture), After = progressAfter.ToString(CultureInfo.InvariantCulture) },
                new SimulatedFactChange { Path = "minigame.junimo_kart.peak_score", Before = "0", After = active.PeakScore.ToString(CultureInfo.InvariantCulture) },
                new SimulatedFactChange { Path = "minigame.junimo_kart.attempts", Before = "0", After = active.Attempts.ToString(CultureInfo.InvariantCulture) },
                new SimulatedFactChange { Path = "minigame.junimo_kart.input_transitions", Before = "0", After = active.InputTransitions.ToString(CultureInfo.InvariantCulture) },
                new SimulatedFactChange { Path = "minigame.junimo_kart.attempt_trace", Before = "", After = string.Join(";", active.AttemptTrace) },
                new SimulatedFactChange { Path = "minigame.junimo_kart.landing_trace", Before = "", After = string.Join(";", active.LandingTrace) }
            }
        });
    }

    private void CompleteBlockedJunimoKart(
        ActiveJunimoKart active,
        params string[] reasons)
    {
        activeJunimoKart = null;
        ReleaseSmapiLeftButtonOverride();
        if (ReferenceEquals(Game1.currentMinigame, active.Game))
        {
            active.Game.QuitGame();
        }
        var result = BlockedWithPrimitive(
            active.Pending.Request,
            "play_junimo_kart",
            JunimoKartRequestedEffect(active.Pending.Request),
            JunimoKartObservedEffect(active.Game) +
                ";peak_score=" + active.PeakScore +
                ";attempts=" + active.Attempts +
                ";jump_presses=" + active.JumpPresses +
                ";planner_fallbacks=" + active.PlannerFallbacks +
                ";input_transitions=" + active.InputTransitions +
                ";death_submissions=" + active.DeathSubmissions +
                ";attempt_trace=" + string.Join("|", active.AttemptTrace) +
                ";landing_trace=" + string.Join("|", active.LandingTrace),
            reasons);
        result.QuestProgressBefore = active.ProgressBefore;
        result.QuestProgressAfter = active.Objective.GetCount();
        result.QuestTargetCount = active.TargetScore;
        active.Pending.Completion.SetResult(result);
    }

    private static string JunimoKartRequestedEffect(TrainingExecutionRequest request) =>
        "minigame=MineCart;mode=2;target_score=" + request.MinigameTargetScore +
        ";quest_key=" + request.QuestKey +
        ";objective_index=" + request.QuestObjectiveIndex;

    private static string JunimoKartObservedEffect(MineCart? game) =>
        "current_minigame=" + (Game1.currentMinigame?.minigameId() ?? "none") +
        ";game_state=" + (game?.gameState.ToString() ?? "none") +
        ";mode=" + (game is null ? "none" : MineCartModeField.GetValue(game)?.ToString() ?? "none") +
        ";score=" + (game is null ? "none" : MineCartScoreField.GetValue(game)?.ToString() ?? "none");
}
