using HarmonyLib;
using Microsoft.Xna.Framework;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using StardewAI.Contracts.Training;
using StardewAI.RuntimePrimitives;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.GameData.Crops;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using XnaRectangle = Microsoft.Xna.Framework.Rectangle;
using TileLocation = xTile.Dimensions.Location;
using TileRectangle = xTile.Dimensions.Rectangle;

namespace StardewAI.RuntimeTestHarness;

public sealed partial class ModEntry : Mod
{
    private sealed class PendingExecution
    {
        public PendingExecution(TrainingExecutionRequest request)
        {
            Request = request;
            if (request.ActionOriginObservationScopeId is not null)
                OutputObservationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public TrainingExecutionRequest Request { get; }
        public TaskCompletionSource<TrainingExecutionResult> Completion { get; } = new();
        public ActionOriginOutputCapture? ActionOriginOutputCapture { get; set; }
        public NativeCollectionObservation? OutputObservation { get; set; }
        public string? OutputObservationFailure { get; set; }
        public TaskCompletionSource<bool>? OutputObservationCompleted { get; }
        public List<SimulatedFactChange> ChangedFacts { get; } = new();
        public int MovementClearanceActions { get; set; }
        public int MovementExtraTicks { get; set; }
        public int MovementIncidentalDialogues { get; set; }
    }

    private sealed class ActiveTileMove
    {
        public ActiveTileMove(PendingExecution pending, Point startTile, Point targetTile, List<Point> path, Point? connectorActionTile = null, int? connectorExitDirection = null)
        {
            Pending = pending;
            StartTile = startTile;
            TargetTile = targetTile;
            TileBudget = new NativeMovementTileBudget(pending.Request.MaxMovementTiles, startTile.X, startTile.Y);
            Path = path;
            ConnectorActionTile = connectorActionTile;
            ConnectorExitDirection = connectorExitDirection;
            NeedsPathStartCentering = path.Count > 0;
            LastPosition = Game1.player.Position;
            LocationId = Game1.currentLocation.NameOrUniqueName;
            MaxTicks = Math.Max(120, path.Count * 90);
            if (string.Equals(
                    pending.Request.ConnectorKind,
                    "native_bus_transport",
                    StringComparison.OrdinalIgnoreCase))
            {
                MaxTicks = Math.Max(MaxTicks, 2400);
                NativeBusFare = Game1.currentLocation is BusStop stop ? stop.TicketPrice : 0;
            }
            StartedAt = DateTimeOffset.UtcNow.ToString("O");
            StartMoney = Game1.player.Money;
            SewerOpenedAtStart = Game1.player.mailReceived.Contains("OpenedSewer");
        }

        public PendingExecution Pending { get; }
        public Point StartTile { get; }
        public Point TargetTile { get; }
        public Point? ConnectorActionTile { get; }
        public int? ConnectorExitDirection { get; }
        public List<Point> Path { get; set; }
        public string LocationId { get; }
        public bool AllowsLocationChange => Pending.Request.OptionId == "executor.traverse_connector";
        public bool ConnectorActionAttempted { get; set; }
        public Point? OpeningInteriorDoor { get; set; }
        public int InteriorDoorRequestedAt { get; set; }
        public int Tick { get; set; }
        public int PathIndex { get; set; }
        public int? CurrentDirection { get; set; }
        public NativeMovementTileBudget TileBudget { get; }
        public Point? OccupiedStartEgressTileToCenter { get; set; }
        public bool NeedsPathStartCentering { get; set; }
        public int StuckTicks { get; set; }
        public int SoftObstacleTicks { get; set; }
        public bool IncidentalDialogueButtonHeld { get; set; }
        public int IncidentalDialoguePressAttempts { get; set; }
        public DialogueBox? IncidentalDialogueMenu { get; set; }
        public DialogueAdvanceStage IncidentalDialogueStage { get; set; } =
            DialogueAdvanceStage.WaitTransition;
        public int IncidentalDialogueTicks { get; set; }
        public int IncidentalDialogueAdvanceWaitTicks { get; set; }
        public bool IncidentalDialogueFinishedBeforePress { get; set; }
        public bool IncidentalDialogueTypingBeforePress { get; set; }
        public bool IncidentalDialogueTransitioningBeforePress { get; set; }
        public int MaxTicks { get; set; }
        public Vector2 LastPosition { get; set; }
        public string StartedAt { get; }
        public int StartMoney { get; }
        public int NativeBusFare { get; }
        public DialogueBox? NativeBusQuestion { get; set; }
        public bool NativeBusResponseSelected { get; set; }
        public bool SewerOpenedAtStart { get; }
        public bool SewerUnlockObserved { get; set; }
    }

    private sealed class ActiveNativeTool
    {
        private ActiveNativeTool(PendingExecution pending, string primitiveKind, string locationId, Point target, List<Point> path, Tool tool, double staminaBefore, int? waterBefore, string startedAt, int estimatedTicks, string requestedEffect, bool? beforeWatered, bool? beforeHadHoeDirt, bool beforeGinger = false, int beforeGingerDebrisCount = 0, int beforeGingerInventoryCount = 0, int beforeForagingExperience = 0, int? beforeHoeDirtState = null, double expectedEnergyCost = 0d, HashSet<Debris>? debrisBefore = null, HashSet<Chunk>? chunksBefore = null)
        {
            Pending = pending;
            PrimitiveKind = primitiveKind;
            LocationId = locationId;
            Target = target;
            Path = path;
            Tool = tool;
            StaminaBefore = staminaBefore;
            WaterBefore = waterBefore;
            StartedAt = startedAt;
            EstimatedTicks = estimatedTicks;
            RequestedEffect = requestedEffect;
            BeforeWatered = beforeWatered;
            BeforeHadHoeDirt = beforeHadHoeDirt;
            BeforeGinger = beforeGinger;
            BeforeGingerDebrisCount = beforeGingerDebrisCount;
            BeforeGingerInventoryCount = beforeGingerInventoryCount;
            BeforeForagingExperience = beforeForagingExperience;
            BeforeHoeDirtState = beforeHoeDirtState;
            ExpectedEnergyCost = expectedEnergyCost;
            DebrisBefore = debrisBefore;
            ChunksBefore = chunksBefore;
            LastPosition = Game1.player.Position;
            ActionPathCursor = new ExecutorPathCursor();
            MaxMovementTicks = Math.Max(120, path.Count * 90);
            MaxTicks = MaxMovementTicks + 240;
            MaxMovementTiles = Math.Clamp(
                pending.Request.MaxMovementTiles ?? 512,
                1,
                512);
        }

        public static ActiveNativeTool Water(PendingExecution pending, string locationId, Point target, List<Point> path, WateringCan tool, double staminaBefore, int? waterBefore, string startedAt, int estimatedTicks, string requestedEffect, bool beforeWatered)
        {
            return new ActiveNativeTool(pending, "water_crop", locationId, target, path, tool, staminaBefore, waterBefore, startedAt, estimatedTicks, requestedEffect, beforeWatered, null);
        }

        public static ActiveNativeTool WaterAfterRefill(PendingExecution pending, string locationId, Point cropTarget, Point refillTarget, List<Point> refillPath, WateringCan tool, double staminaBefore, int? waterBefore, string startedAt, int estimatedTicks, string requestedEffect, bool beforeWatered)
        {
            var active = new ActiveNativeTool(pending, "water_crop", locationId, refillTarget, refillPath, tool, staminaBefore, waterBefore, startedAt, estimatedTicks, requestedEffect, beforeWatered, null)
            {
                CropTargetAfterRefill = cropTarget,
                RefillingWateringCan = true
            };
            active.MaxTicks += 240;
            return active;
        }

        public static ActiveNativeTool WaterPetBowl(PendingExecution pending, string locationId, Point target, List<Point> path, WateringCan tool, double staminaBefore, int? waterBefore, string startedAt, int estimatedTicks, string requestedEffect, bool beforeWatered, double expectedEnergyCost)
        {
            return new ActiveNativeTool(pending, "fill_pet_bowl", locationId, target, path, tool, staminaBefore, waterBefore, startedAt, estimatedTicks, requestedEffect, beforeWatered, null, expectedEnergyCost: expectedEnergyCost);
        }

        public static ActiveNativeTool Till(PendingExecution pending, string locationId, Point target, List<Point> path, Hoe tool, double staminaBefore, string startedAt, int estimatedTicks, string requestedEffect, bool beforeHadHoeDirt)
        {
            return new ActiveNativeTool(pending, "till_soil", locationId, target, path, tool, staminaBefore, null, startedAt, estimatedTicks, requestedEffect, null, beforeHadHoeDirt);
        }

        public static ActiveNativeTool Ginger(PendingExecution pending, string locationId, Point target, List<Point> path, Hoe tool, double staminaBefore, string startedAt, int estimatedTicks, string requestedEffect, int beforeGingerDebrisCount, int beforeGingerInventoryCount, int beforeForagingExperience, int beforeHoeDirtState, double expectedEnergyCost, HashSet<Debris> debrisBefore, HashSet<Chunk> chunksBefore)
        {
            return new ActiveNativeTool(pending, "harvest_ginger", locationId, target, path, tool, staminaBefore, null, startedAt, estimatedTicks, requestedEffect, null, true, true, beforeGingerDebrisCount, beforeGingerInventoryCount, beforeForagingExperience, beforeHoeDirtState, expectedEnergyCost, debrisBefore, chunksBefore);
        }

        public PendingExecution Pending { get; }
        public string PrimitiveKind { get; }
        public string LocationId { get; }
        public Point Target { get; set; }
        public List<Point> Path { get; set; }
        public Tool Tool { get; }
        public double StaminaBefore { get; }
        public int? WaterBefore { get; }
        public string StartedAt { get; }
        public int EstimatedTicks { get; private set; }
        public string RequestedEffect { get; }
        public bool? BeforeWatered { get; }
        public bool? BeforeHadHoeDirt { get; }
        public bool BeforeGinger { get; }
        public int BeforeGingerDebrisCount { get; }
        public int BeforeGingerInventoryCount { get; }
        public int BeforeForagingExperience { get; }
        public int? BeforeHoeDirtState { get; }
        public double ExpectedEnergyCost { get; }
        public HashSet<Debris>? DebrisBefore { get; }
        public HashSet<Chunk>? ChunksBefore { get; }
        public int ElapsedTicks { get; set; }
        public ExecutorPathCursor ActionPathCursor { get; }
        public bool NeedsActionCentering { get; set; } = true;
        public int PathIndex { get; set; }
        public int StuckTicks { get; set; }
        public int MaxMovementTicks { get; private set; }
        public int MaxTicks { get; private set; }
        public int MaxMovementTiles { get; }
        public int MovementTiles { get; set; }
        public Point LastObservedTile { get; set; } = Game1.player.TilePoint;
        public Point? PickupPathTarget { get; set; }
        public int PickupPathFailures { get; set; }
        public bool ToolCycleCompleted { get; set; }
        public Vector2 LastPosition { get; set; }
        public bool RefillingWateringCan { get; set; }
        public Point? CropTargetAfterRefill { get; set; }
        public NativeToolActionLifecycle Lifecycle { get; private set; } = new();

        public void ContinueAfterWateringCanRefill(Point cropTarget, List<Point> cropPath)
        {
            EstimatedTicks += EstimateWateringLegTicks(cropPath, cropTarget);
            Target = cropTarget;
            Path = cropPath;
            PathIndex = 0;
            StuckTicks = 0;
            LastPosition = Game1.player.Position;
            ResetExecutorPathCursor(ActionPathCursor);
            NeedsActionCentering = true;
            RefillingWateringCan = false;
            CropTargetAfterRefill = null;
            Lifecycle = new NativeToolActionLifecycle();
            var addedMovementTicks = Math.Max(120, cropPath.Count * 90);
            MaxMovementTicks += addedMovementTicks;
            MaxTicks += addedMovementTicks + 240;
        }
    }

    private sealed class ActiveAdjacentTileAction
    {
        public ActiveAdjacentTileAction(
            PendingExecution pending,
            string primitiveKind,
            string locationId,
            Point target,
            List<Point> path,
            Point? requiredStand = null)
        {
            Pending = pending;
            PrimitiveKind = primitiveKind;
            LocationId = locationId;
            Target = target;
            Path = path;
            RequiredStand = requiredStand;
            PathCursor = new ExecutorPathCursor();
            MaxTicks = Math.Max(180, path.Count * 90 + 180);
        }

        public PendingExecution Pending { get; }
        public string PrimitiveKind { get; }
        public string LocationId { get; }
        public Point Target { get; }
        public Point? RequiredStand { get; }
        public List<Point> Path { get; }
        public ExecutorPathCursor PathCursor { get; }
        public int ElapsedTicks { get; set; }
        public int MaxTicks { get; }
    }

    private sealed class ActiveCatchFish
    {
        public ActiveCatchFish(
            PendingExecution pending,
            Point standTile,
            Point bobberTile,
            FishingRod rod,
            float desiredCastingPower,
            bool maxCastRequested,
            string beforeInventory,
            float beforeStamina,
            int beforeExpectedCaughtCount,
            int beforeFishingExperience,
            int beforeLuckExperience)
        {
            Pending = pending;
            StandTile = standTile;
            BobberTile = bobberTile;
            Rod = rod;
            DesiredCastingPower = desiredCastingPower;
            MaxCastRequested = maxCastRequested;
            BeforeInventory = beforeInventory;
            BeforeStamina = beforeStamina;
            BeforeExpectedCaughtCount = beforeExpectedCaughtCount;
            BeforeFishingExperience = beforeFishingExperience;
            BeforeLuckExperience = beforeLuckExperience;
        }

        public PendingExecution Pending { get; }
        public Point StandTile { get; }
        public Point BobberTile { get; }
        public FishingRod Rod { get; }
        public float DesiredCastingPower { get; }
        public bool MaxCastRequested { get; }
        public string BeforeInventory { get; }
        public float BeforeStamina { get; }
        public int BeforeExpectedCaughtCount { get; }
        public int BeforeFishingExperience { get; }
        public int BeforeLuckExperience { get; }
        public string StartedAt { get; } = DateTimeOffset.UtcNow.ToString("O");
        public int ElapsedTicks { get; set; }
        public int MaxTicks { get; } = 9000;
        public bool SawNibble { get; set; }
        public bool HookIssuedForNibble { get; set; }
        public int HookAttemptCount { get; set; }
        public bool SawTimingCast { get; set; }
        public bool WasTimingCastLastTick { get; set; }
        public bool SawCasting { get; set; }
        public bool SawCastingAir { get; set; }
        public bool SawFishing { get; set; }
        public bool SawPullingOutOfWater { get; set; }
        public bool SawJunkOrSpecialPullWithoutBobberBar { get; set; }
        public Point? LastBobberTile { get; set; }
        public bool SawBobberBar { get; set; }
        public bool SawBobberBarSuccess { get; set; }
        public int BobberBarTicks { get; set; }
        public int BobberInBarTicks { get; set; }
        public int BobberControlTicks { get; set; }
        public int BobberControlPressedTicks { get; set; }
        public float BobberInBarRatio => BobberBarTicks == 0 ? 0f : BobberInBarTicks / (float)BobberBarTicks;
        public float MinDistanceFromCatching { get; set; } = 1f;
        public float LastDistanceFromCatching { get; set; }
        public float TerminalBobberBarProgress { get; set; } = -1f;
        public string TerminalCatchResult { get; set; } = "none";
        public float LastFishPosition { get; set; }
        public float LastFishSpeed { get; set; }
        public float LastBarPosition { get; set; }
        public float LastBarSpeed { get; set; }
        public int LastBarHeight { get; set; }
        public float ObservedPeakCastingPower { get; set; }
        public float ObservedReleaseCastingPower { get; set; } = -1f;
        public bool ObservedMaxCast { get; set; }
        public bool IdleCleanupComplete { get; set; }
        public bool SawFishCaughtHold { get; set; }
        public string ObservedQualifiedItemId { get; set; } = string.Empty;
    }

    private sealed class ActiveMineFishingSetup
    {
        public ActiveMineFishingSetup(PendingExecution pending, int mineLevel, string beforeLocation, MineFishingFixtureFacts prerequisiteFacts)
        {
            Pending = pending;
            MineLevel = mineLevel;
            BeforeLocation = beforeLocation;
            PrerequisiteFacts = prerequisiteFacts;
        }

        public PendingExecution Pending { get; }
        public int MineLevel { get; }
        public string BeforeLocation { get; }
        public MineFishingFixtureFacts PrerequisiteFacts { get; }
        public string StartedAt { get; } = DateTimeOffset.UtcNow.ToString("O");
        public int ElapsedTicks { get; set; }
        public int MaxTicks { get; } = 600;
    }

}
