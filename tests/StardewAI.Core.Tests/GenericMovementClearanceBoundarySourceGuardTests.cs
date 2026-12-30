using StardewAI.RuntimeTestHarness;

namespace StardewAI.Core.Tests;

public sealed class GenericMovementClearanceBoundarySourceGuardTests
{
    [Theory]
    [InlineData(0, 1, 0f, -5.28f)]
    [InlineData(1, 0, 5.28f, 0f)]
    [InlineData(2, 3, 0f, 5.28f)]
    [InlineData(3, 2, -5.28f, 0f)]
    public void OccupiedCornerFinishesIncomingStepBeforeTurning(int incoming, int next, float dx, float dy)
    {
        Assert.Equal(incoming, NativeMovementStall.OccupiedStepDirection(incoming, next, dx, dy, false));
        Assert.Equal(next, NativeMovementStall.OccupiedStepDirection(incoming, next, dx, dy, true));
        Assert.Equal(next, NativeMovementStall.OccupiedStepDirection(incoming, next, 0, 0, false));
        Assert.Equal(next, NativeMovementStall.OccupiedStepDirection(incoming, next, -dx, -dy, false));
        Assert.Equal(next, NativeMovementStall.OccupiedStepDirection(incoming, next, dy, dx, false));
        var reverse = (incoming + 2) % 4;
        Assert.Equal(reverse, NativeMovementStall.OccupiedStepDirection(incoming, reverse, dx, dy, false));
    }

    [Theory]
    [InlineData(3, 5)]
    [InlineData(54, 58)]
    [InlineData(67, 127)]
    [InlineData(85, 157)]
    [InlineData(512, 513)]
    public void ReplanningCannotRefundPreviousSteps(int allowed, int observed)
    {
        var budget = new NativeMovementTileBudget(allowed, 0, 0);
        // Alternate two tiles. An identical centering update must cost nothing,
        // while walking back onto the previous tile costs another step.
        for (var i = 1; i <= observed; i++)
        {
            budget.Observe(i % 2, 0);
            budget.Observe(i % 2, 0);
            Assert.Equal(Math.Max(0, allowed - i), budget.Remaining);
            Assert.Equal(i > allowed, budget.Exceeded);
        }
    }

    [Theory]
    [InlineData(null, 512)]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(47, 47)]
    [InlineData(1024, 512)]
    public void AConnectorKeepsOnlyItsQuotedDetourAllowance(int? requested, int expected)
    {
        var budget = new NativeMovementTileBudget(requested, 13, 15);
        Assert.Equal(expected, budget.Remaining);
        budget.Observe(13, 16);
        Assert.Equal(expected - 1, budget.Remaining);
        Assert.False(budget.Exceeded);
        budget.Observe(int.MaxValue, int.MinValue);
        Assert.True(budget.Exceeded);
        Assert.Equal(0, budget.Remaining);
    }

    [Fact]
    public void MovementAndBothOccupiedStartAttemptsShareTheObservedAllowance()
    {
        string Read(string file) => File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", file));
        var movement = Read("ModEntry.MovementSleep.cs");
        var sample = movement.IndexOf("move.TileBudget.Observe(", StringComparison.Ordinal);
        Assert.InRange(sample, 0, movement.IndexOf("TryReleaseOccupiedPathStart(", StringComparison.Ordinal) - 1);
        Assert.Contains("observedTile != move.TargetTile", movement, StringComparison.Ordinal);
        Assert.Contains("movement_tile_budget_exhausted", movement, StringComparison.Ordinal);
        foreach (var source in new[] { Read("ModEntry.MovementSleep.ObstacleClearance.cs"),
                     Read("ModEntry.MovementSleep.SoftObstacles.cs") })
        {
            Assert.Contains("var remainingTiles = move.TileBudget.Remaining;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("512 - move.PathIndex", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GenericMovementDoesNotReuseCropBatchLimitAsRouteLimit()
    {
        var source = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.cs"));

        Assert.Contains(
            "pending.Request.MaxMovementTiles ?? 512",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "pending.Request.MaxMovementTiles ?? pending.Request.MaxCrops",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void GenericMovementNeverPlansThroughAnObstacleThatRequiresASeparatePrimitive()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.cs"));
        var clearance = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.ObstacleClearance.cs"));

        Assert.Contains("allowRemovableObstacles: false", movement, StringComparison.Ordinal);
        Assert.Contains("allowRemovableObstacles: false", clearance, StringComparison.Ordinal);
        Assert.Contains(
            "Route repair is compiled as an explicit clear_obstacle primitive.",
            clearance,
            StringComparison.Ordinal);
        Assert.Contains("return false;", clearance, StringComparison.Ordinal);
    }

    [Fact]
    public void DisplacedWalkRepairsTheStepBeforeStartingAnObstacleWait()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.cs"));
        var door = movement.IndexOf("if (TickInteriorDoor(move, currentTile, nextTile))", StringComparison.Ordinal);
        var occupied = movement.IndexOf("if (IsTileOccupiedByCharacter(Game1.currentLocation, nextTile))", StringComparison.Ordinal);
        Assert.True(door >= 0 && door < occupied);
        var beforeContact = movement[door..occupied];
        Assert.Contains("if (!AreAdjacent(currentTile, nextTile))", beforeContact, StringComparison.Ordinal);
        Assert.Contains("ReplanTileMove(move, avoidSoftObstacles: true)", beforeContact, StringComparison.Ordinal);
        Assert.Contains("CompleteBlockedMove(move, \"movement_path_desynchronized\")", beforeContact, StringComparison.Ordinal);
    }

    [Fact]
    public void FollowerDoesNotPushTowardANonNeighborOnAnOccupiedPath()
    {
        var follower = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.PathFollower.cs"));
        var step = follower.IndexOf("var next = path[cursor.PathIndex];", StringComparison.Ordinal);
        var push = follower.IndexOf("var obstacleDirection = DirectionTo(", StringComparison.Ordinal);
        Assert.True(step >= 0 && step < push);
        var beforePush = follower[step..push];
        Assert.Contains("!AreAdjacent(Game1.player.TilePoint, next)", beforePush, StringComparison.Ordinal);
        Assert.Contains("reason = \"path_desynchronized\"", beforePush, StringComparison.Ordinal);
        Assert.Contains("return false;", beforePush, StringComparison.Ordinal);
        var acquire = follower.IndexOf("StartMoving(obstacleDirection)", push, StringComparison.Ordinal);
        Assert.Contains("OccupiedStepDirection(", follower[push..acquire], StringComparison.Ordinal);
    }

    [Fact]
    public void GenericMovementRoutesAroundSoftObstaclesThenUsesNativePushThrough()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.cs"));
        var softObstacles = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.SoftObstacles.cs"));

        Assert.Contains(
            "TickTileMoveSoftObstacle(move, currentTile, nextTile)",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.SoftObstacleTicks == 1 || move.SoftObstacleTicks % 30 == 0",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "ReplanTileMove(move, avoidSoftObstacles: true)",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "StartMovingIfNeeded(move, direction)",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains("var direction = OccupiedStepDirection(", softObstacles, StringComparison.Ordinal);
        Assert.Contains("HasReachedTurnCenter(tile, previous)", softObstacles, StringComparison.Ordinal);
        Assert.Contains("MovePlayerForTick()", softObstacles, StringComparison.Ordinal);
        Assert.Contains(
            "movement_soft_obstacle_timeout",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryReleaseOccupiedPathStart(move, pathStartTile)",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (!IsTileOccupiedByCharacter(location, pathStartTile))",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "TryBuildOccupiedStartEgressPath(",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "OccupiedStartClearanceSquared(",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "candidatePath.AddRange(tail)",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "allowRemovableObstacles: false",
            softObstacles,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.NeedsPathStartCentering = false",
            softObstacles,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Game1.player.Position =",
            softObstacles,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".setTileLocation(",
            softObstacles,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "character.Position =",
            softObstacles,
            StringComparison.Ordinal);
    }

    [Fact]
    public void OccupiedPathStartCanRealignBeforeARequiredSoftObstacle()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.cs"));
        var softObstacles = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.SoftObstacles.cs"));
        var pathing = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.PathingInput.cs"));

        var strict = softObstacles.IndexOf("avoidSoftObstacles: true", StringComparison.Ordinal);
        var fallback = softObstacles.IndexOf("avoidSoftObstacles: false", StringComparison.Ordinal);
        Assert.InRange(strict, 0, fallback - 1);
        Assert.Contains("requireWalkableTerrain: !avoidSoftObstacles", softObstacles, StringComparison.Ordinal);
        Assert.Contains("? IsTileOnMap(location, next) && IsTileWalkable(location, next)", pathing, StringComparison.Ordinal);
        Assert.Contains("needsEgressCentering ? path[0] : null", softObstacles, StringComparison.Ordinal);
        Assert.Contains("move.OccupiedStartEgressTileToCenter == Game1.player.TilePoint", movement, StringComparison.Ordinal);
        Assert.Contains("move.NeedsPathStartCentering = true", movement, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeApproachThatClipsAPetOrVillagerKeepsThePushWithoutReplanningTheSameTile()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.cs"));
        var softObstacles = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.SoftObstacles.cs"));

        Assert.Contains("IsNextNativeStepBlockedByCharacter(Game1.currentLocation, direction)", movement, StringComparison.Ordinal);
        Assert.Contains("TickTileMoveSoftObstacle(move, currentTile, nextTile, allowReplan: false)", movement, StringComparison.Ordinal);
        Assert.Contains("farmer.nextPosition(direction)", softObstacles, StringComparison.Ordinal);
        Assert.Contains("next.Intersects(bounds) && !current.Intersects(bounds)", softObstacles, StringComparison.Ordinal);
        Assert.Contains("character is not Pet", softObstacles, StringComparison.Ordinal);
        Assert.Contains("character.GetType() != typeof(NPC)", softObstacles, StringComparison.Ordinal);
        Assert.Contains("character.IsMonster", softObstacles, StringComparison.Ordinal);
        Assert.Contains("farmer.isRidingHorse()", softObstacles, StringComparison.Ordinal);
        var follower = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.PathFollower.cs"));
        Assert.Contains("nativeContact = waitForSoftObstacle &&", follower, StringComparison.Ordinal);
        Assert.Contains("IsNextNativeStepBlockedByCharacter(location, direction)", follower, StringComparison.Ordinal);
        Assert.Contains("if (allowReplan &&", softObstacles, StringComparison.Ordinal);
    }

    [Fact]
    public void CenteringAllowsOneNativeUpdateAfterContactClearsWithoutResettingTheLimit()
    {
        Assert.False(NativeMovementStall.CenteringTimedOut(45, false, false));
        Assert.True(NativeMovementStall.CenteringTimedOut(46, false, false));
        Assert.False(NativeMovementStall.CenteringTimedOut(46, true, false));
        Assert.False(NativeMovementStall.CenteringTimedOut(94, true, true));
        Assert.False(NativeMovementStall.CenteringTimedOut(95, false, true));
        Assert.True(NativeMovementStall.CenteringTimedOut(96, false, false));
        Assert.False(NativeMovementStall.CenteringTimedOut(180, true, true));
        Assert.True(NativeMovementStall.CenteringTimedOut(181, true, true));
        Assert.True(NativeMovementStall.CenteringTimedOut(181, false, true));
    }

    [Fact]
    public void TileCenteringKeepsNativePressureWithoutCompletingAtTheTileEdge()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools", "StardewAI.RuntimeTestHarness", "ModEntry.MovementSleep.cs"));
        var start = movement.IndexOf("private void SettleFarmerOnTile(", StringComparison.Ordinal);
        var end = movement.IndexOf("private bool TryTriggerConnectorAction(", start, StringComparison.Ordinal);
        var settling = movement[start..end];

        Assert.Contains("IsNextNativeStepBlockedByCharacter(Game1.currentLocation, direction)", settling, StringComparison.Ordinal);
        Assert.Contains("NativeMovementStall.CenteringTimedOut(", settling, StringComparison.Ordinal);
        Assert.Contains("move.Tick > move.MaxTicks", settling, StringComparison.Ordinal);
        Assert.DoesNotContain("CompleteMove(", settling, StringComparison.Ordinal);
        Assert.DoesNotContain("StopAllMovement(", settling, StringComparison.Ordinal);
        Assert.Contains("if (!IsFarmerCenteredOnTile(move.TargetTile))", movement, StringComparison.Ordinal);
    }

    [Fact]
    public void IncidentalDialogueUsesBoundedStateChangePacing()
    {
        var movement = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.MovementSleep.cs"));
        var state = File.ReadAllText(FindRepositoryFile(
            "tools",
            "StardewAI.RuntimeTestHarness",
            "ModEntry.State.cs"));

        Assert.Contains(
            "DialogueAdvanceStage.WaitAdvanceEffect",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.IncidentalDialogueAdvanceWaitTicks > 30",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.IncidentalDialoguePressAttempts >= 60",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.IncidentalDialogueTicks > 600",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.Pending.MovementIncidentalDialogues >= 8",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "move.MaxTicks += 600",
            movement,
            StringComparison.Ordinal);
        Assert.Contains(
            "IncidentalDialogueMenu",
            state,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "move.IncidentalDialoguePressAttempts >= 16",
            movement,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DialogueSnapshotPublishesReadOnlyCurrentText()
    {
        var menu = File.ReadAllText(FindRepositoryFile(
            "src",
            "StardewAI.TransparentBridge",
            "Adapters",
            "MenuReadAdapter.cs"));

        Assert.Contains(
            "current_text = menu.getCurrentString()",
            menu,
            StringComparison.Ordinal);
        Assert.Contains(
            "DialogueBox public fields and read-only getCurrentString()",
            menu,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dialogue_current_text_requires_method_call_not_read_in_this_slice",
            menu,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveFestivalTransitUsesOneSharedNativeProjection()
    {
        var projection = File.ReadAllText(FindRepositoryFile(
            "src",
            "StardewAI.TransparentBridge",
            "Adapters",
            "ActiveFestivalTransitReader.cs"));
        var warpTotem = File.ReadAllText(FindRepositoryFile(
            "src",
            "StardewAI.TransparentBridge",
            "Adapters",
            "PlayerReadAdapter.WarpTotem.cs"));
        var routeGates = File.ReadAllText(FindRepositoryFile(
            "src",
            "StardewAI.TransparentBridge",
            "Adapters",
            "ShopAccessReadAdapter.GatesBlockers.cs"));

        Assert.Contains("Game1.weatherIcon == 1", projection, StringComparison.Ordinal);
        Assert.Contains("Game1.whereIsTodaysFest", projection, StringComparison.Ordinal);
        Assert.Contains("Game1.timeOfDay <= endTime", projection, StringComparison.Ordinal);
        Assert.Contains("Game1.timeOfDay < startTime", projection, StringComparison.Ordinal);
        Assert.Contains(
            "ActiveFestivalTransitReader.Read(destinationLocation)",
            warpTotem,
            StringComparison.Ordinal);
        Assert.Contains(
            "ActiveFestivalTransitReader.Read(",
            routeGates,
            StringComparison.Ordinal);
        Assert.Contains("warp.TargetName", routeGates, StringComparison.Ordinal);
        Assert.Contains(
            "ordinary_warp_active_festival",
            routeGates,
            StringComparison.Ordinal);
    }

    private static string FindRepositoryFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(segments).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate repository file.", Path.Combine(segments));
    }
}
