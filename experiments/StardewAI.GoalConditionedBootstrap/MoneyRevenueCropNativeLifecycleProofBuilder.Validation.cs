using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Core.Infrastructure;

namespace StardewAI.GoalConditionedBootstrap;

public static partial class MoneyRevenueCropNativeLifecycleProofBuilder
{
    private static readonly HashSet<string> SupportingRouteOptions = new(
        new[]
        {
            "executor.move_to_tile",
            "executor.traverse_connector",
            "executor.wait_ticks"
        },
        StringComparer.Ordinal);

    private static MoneyRevenueCropNativeLifecycleCheckpointResumeProof[]
        ValidateTransitionChain(
        LoadedTransition[] transitions,
        SnapshotEnvelope source,
        LifecycleCommitmentContext[] contexts,
        MoneyRevenueCropDailyCapacityProof capacity,
        MoneyRevenueCropNativeLifecycleCheckpointResumeRequest[]
            checkpointResumes)
        => ValidateTransitionChainCore(transitions, source, contexts, capacity, checkpointResumes, acceptedSavedReadbacks: false);

    private static MoneyRevenueCropNativeLifecycleCheckpointResumeProof[] ValidateTransitionChainCore(
        LoadedTransition[] transitions, SnapshotEnvelope source, LifecycleCommitmentContext[] contexts,
        MoneyRevenueCropDailyCapacityProof capacity, MoneyRevenueCropNativeLifecycleCheckpointResumeRequest[] checkpointResumes,
        bool acceptedSavedReadbacks)
    {
        Require(acceptedSavedReadbacks || checkpointResumes.All(value => value.AcceptedSavedReadbacks is null),
            "Accepted saved readbacks require the explicit lifecycle consumer.");
        var sourceCalendar = ReadCalendar(source);
        var firstDay = contexts.Min(value =>
            value.Commitment.PlantingTotalDay);
        var lastDay = contexts.Max(value => value.FinalHarvestDay);
        Require(transitions.Select(value => value.QueuePath)
                    .Distinct(PathComparer).Count() == transitions.Length &&
                transitions.Select(value => value.ReceiptPath)
                    .Distinct(PathComparer).Count() == transitions.Length,
            "Money Revenue crop lifecycle queue or receipt paths are duplicated.");
        Require(checkpointResumes
                    .Select(value => value.TransitionIndex)
                    .Distinct().Count() == checkpointResumes.Length &&
                checkpointResumes.All(value =>
                    value.TransitionIndex > 0 &&
                    value.TransitionIndex < transitions.Length),
            "Money Revenue crop lifecycle checkpoint-resume declarations are invalid or duplicated.");
        var resumesByIndex = checkpointResumes.ToDictionary(
            value => value.TransitionIndex);
        var resumeProofs = new List<
            MoneyRevenueCropNativeLifecycleCheckpointResumeProof>();

        for (var index = 0; index < transitions.Length; index++)
        {
            var transition = transitions[index];
            ValidateSnapshotIdentity(
                transition.Before,
                source,
                sourceCalendar);
            ValidateSnapshotIdentity(
                transition.After,
                source,
                sourceCalendar);
            if (index > 0)
            {
                var previous = transitions[index - 1];
                var exactChain = previous.After.StateHash ==
                        transition.Before.StateHash &&
                    previous.After.GameTick == transition.Before.GameTick;
                if (resumesByIndex.ContainsKey(index))
                {
                    Require(!exactChain,
                        "Money Revenue crop lifecycle checkpoint resume did not cross a runtime boundary at transition " +
                        index + ".");
                    var accepted = resumesByIndex[index].AcceptedSavedReadbacks;
                    if (accepted is null) resumeProofs.Add(ValidateCheckpointResume(index, previous, transition));
                    else resumeProofs.Add(ValidateAcceptedSavedReadbackResume(index, previous, transition, accepted));
                }
                else
                {
                    Require(exactChain,
                        "Money Revenue crop lifecycle state-hash chain is discontinuous at transition " +
                        index + ".");
                }
            }
            ValidateQueueReceipt(transition);
            if (transition.NativeSharedSource) ValidateSharedCropBoundary(transition, contexts);
        }

        var cursor = 0;
        for (var day = firstDay; day <= lastDay; day++)
        {
            Require(cursor < transitions.Length &&
                    transitions[cursor].Request.TotalDay == day,
                "Money Revenue crop lifecycle is missing day " + day + ".");
            var supportingRoutes = new List<LoadedTransition>();
            while (cursor < transitions.Length &&
                transitions[cursor].Request.TotalDay == day &&
                transitions[cursor].Request.TransitionKind ==
                    CropIngressRouteKind)
            {
                supportingRoutes.Add(transitions[cursor++]);
            }
            Require(cursor < transitions.Length &&
                    transitions[cursor].Request.TotalDay == day,
                "Money Revenue crop lifecycle supporting route has no same-day continuation on day " +
                day + ".");
            var dayStart = supportingRoutes.Count > 0
                ? supportingRoutes[^1].After
                : transitions[cursor].Before;
            ValidateSupportingRoutes(
                day,
                supportingRoutes,
                contexts[0].Layout.LocationId);
            Require(contexts.Where(value =>
                        value.Commitment.PlantingTotalDay == day)
                    .All(value => value.Layout.PlantingStateHash ==
                        dayStart.StateHash),
                "Money Revenue crop lifecycle day start drifted from a planting layout snapshot on day " +
                day + ".");
            var dayActions = new List<LoadedTransition>();
            while (cursor < transitions.Length &&
                transitions[cursor].Request.TotalDay == day &&
                (transitions[cursor].Request.TransitionKind == CropActionsKind ||
                    transitions[cursor].NativeNonProduction || transitions[cursor].NativeSharedSource ||
                    transitions[cursor].JointObserved && transitions[cursor].Request.TransitionKind == CropIngressRouteKind))
            {
                dayActions.Add(transitions[cursor++]);
            }
            Require(!dayActions.Any(value => !value.NativeNonProduction && !value.NativeSharedSource) ||
                    ReadPlayerLocation(dayStart) ==
                        contexts[0].Layout.LocationId,
                "Money Revenue crop lifecycle day actions did not start at the shared crop location on day " +
                day + ".");
            Require(dayActions.Count > 0 ||
                    supportingRoutes.Count == 0 ||
                    capacity.Days.Any(value => value.TotalDay == day),
                "Money Revenue crop lifecycle routed to crops without a crop action or an aggregate capacity boundary on day " +
                day + ".");
            ValidateDayActions(
                day,
                dayActions,
                dayStart,
                contexts);
            ValidateNativePreparationContinuations(dayActions, contexts);

            if (day < lastDay)
            {
                var sleepRoutes = new List<LoadedTransition>();
                while (cursor < transitions.Length &&
                    transitions[cursor].Request.TotalDay == day &&
                    transitions[cursor].Request.TransitionKind ==
                        SleepIngressRouteKind)
                {
                    sleepRoutes.Add(transitions[cursor++]);
                }
                Require(cursor < transitions.Length &&
                        transitions[cursor].Request.TotalDay == day,
                    "Money Revenue crop lifecycle sleep route has no same-day rollover on day " +
                    day + ".");
                var homeLocation = sleepRoutes.Count > 0
                    ? ReadHomeLocation(sleepRoutes[0].Before)
                    : ReadHomeLocation(transitions[cursor].Before);
                ValidateSupportingRoutes(day, sleepRoutes, homeLocation);
                Require(cursor < transitions.Length &&
                        transitions[cursor].Request.TotalDay == day &&
                        transitions[cursor].Request.TransitionKind ==
                            DayRolloverKind,
                    "Money Revenue crop lifecycle is missing the native day rollover on day " +
                    day + ".");
                Require(ReadPlayerLocation(transitions[cursor].Before) ==
                        homeLocation,
                    "Money Revenue crop lifecycle native sleep did not start at home on day " +
                    day + ".");
                ValidateDayRollover(
                    transitions[cursor++],
                    contexts);
            }
        }
        Require(cursor == transitions.Length,
            "Money Revenue crop lifecycle contains transitions outside the exact day denominator.");
        Require(resumeProofs.Count == checkpointResumes.Length,
            "Money Revenue crop lifecycle checkpoint resume was not consumed.");
        return resumeProofs.ToArray();
    }

    private static MoneyRevenueCropNativeLifecycleCheckpointResumeProof ValidateAcceptedSavedReadbackResume(
        int index, LoadedTransition previous, LoadedTransition resumed,
        MoneyRevenueCropAcceptedSavedReadbackReference[] accepted)
    {
        var home = ReadHomeLocation(previous.After);
        Require(previous.Request.TransitionKind == DayRolloverKind &&
                resumed.Request.TotalDay == previous.Request.TotalDay + 1 &&
                previous.Request.RunId == resumed.Request.RunId &&
                ReadCalendar(previous.After).TotalDay == resumed.Request.TotalDay &&
                ReadCalendar(resumed.Before).TotalDay == resumed.Request.TotalDay &&
                ReadHomeLocation(resumed.Before) == home && ReadPlayerLocation(previous.After) == home &&
                ReadPlayerLocation(resumed.Before) == home,
            "Accepted saved readback is not the original owner's same-day home continuation after native rollover.");
        var boundary = CropTeacherAcceptedSavedReadbackVerifier.Verify(previous.AfterPath, resumed.BeforePath,
            resumed.Request.RunId, accepted);
        return new(index, resumed.Request.TotalDay, previous.After.StateHash, resumed.Before.StateHash,
            boundary.PersistentStateSha256, previous.Request.RunId, resumed.Request.RunId, true)
        { BoundaryKind = "accepted_native_saved_content_readback", SavedReadbackAcceptanceSha256s = boundary.AcceptanceSha256s };
    }

    private static MoneyRevenueCropNativeLifecycleCheckpointResumeProof
        ValidateCheckpointResume(
            int transitionIndex,
            LoadedTransition previous,
            LoadedTransition resumed)
    {
        var previousCalendar = ReadCalendar(previous.After);
        var resumedCalendar = ReadCalendar(resumed.Before);
        var previousHome = ReadHomeLocation(previous.After);
        var resumedHome = ReadHomeLocation(resumed.Before);
        Require(previous.Request.TransitionKind == DayRolloverKind &&
                resumed.Request.TransitionKind == CropIngressRouteKind &&
                resumed.Request.TotalDay == previous.Request.TotalDay + 1 &&
                previousCalendar.TotalDay == resumed.Request.TotalDay &&
                resumedCalendar.TotalDay == resumed.Request.TotalDay &&
                previousHome == resumedHome &&
                ReadPlayerLocation(previous.After) == previousHome &&
                ReadPlayerLocation(resumed.Before) == resumedHome,
            "Money Revenue crop lifecycle checkpoint resume is not a same-day home boundary after native rollover.");
        Require(RuntimeSnapshotBoundaryNormalization.SameRuntimeIdentityBoundary(
                    previous.After,
                    resumed.Before,
                    out var normalizedStateSha256),
            "Money Revenue crop lifecycle checkpoint resume changed normalized save state.");
        return new MoneyRevenueCropNativeLifecycleCheckpointResumeProof(
            transitionIndex,
            resumedCalendar.TotalDay,
            previous.After.StateHash,
            resumed.Before.StateHash,
            normalizedStateSha256,
            previous.Request.RunId,
            resumed.Request.RunId,
            true);
    }

    private static void ValidateSupportingRoutes(
        int totalDay,
        List<LoadedTransition> transitions,
        string targetLocation) => ValidateSupportingRouteCore(totalDay, transitions, targetLocation, null);

    private static void ValidateSupportingRouteCore(
        int totalDay,
        List<LoadedTransition> transitions,
        string targetLocation,
        Action<StardewAI.Core.Infrastructure.VerifiedNativeActionFrame>? retainPickup)
    {
        foreach (var transition in transitions)
        {
            if (transition.NativeNonProduction) continue; // Already verified against its original native control kernel.
            var beforeCalendar = ReadCalendar(transition.Before);
            var afterCalendar = ReadCalendar(transition.After);
            var optionIds = (transition.Queue.Items ??
                    Array.Empty<ActionQueueItem>())
                .Select(value => value.OptionId)
                .ToArray();
            Require(beforeCalendar.TotalDay == totalDay &&
                    afterCalendar.TotalDay == totalDay,
                "Money Revenue crop supporting route crossed a day boundary.");
            var control = transition.Request.TransitionKind == SleepIngressRouteKind &&
                optionIds is ["executor.wait_ticks"] &&
                QueueExecutionReceiptValidator.IsExactNativeControlObservation(
                    transition.Queue, transition.Before, transition.Receipt, transition.After);
            Require(optionIds.Length > 0 &&
                    optionIds.All(SupportingRouteOptions.Contains) &&
                    (optionIds.Any(value => value is
                        "executor.move_to_tile" or
                        "executor.traverse_connector") || control),
                "Money Revenue crop supporting route contains a non-route action.");
            FullShipmentRecoverySettlementBoundary? afterBoundary = null;
            Require(FullShipmentRecoverySettlementBoundaryProjector.TryProject(
                        transition.Before,
                        out var beforeBoundary) &&
                    FullShipmentRecoverySettlementBoundaryProjector.TryProject(
                        transition.After,
                        out afterBoundary),
                "Money Revenue crop supporting route persistent boundary is unavailable.");
            Require(beforeBoundary == afterBoundary ||
                    control && FullShipmentRecoverySettlementBoundaryProjector.MatchesControlQuestStand(
                        transition.Before, transition.After, transition.Receipt.StepResults, beforeBoundary!, afterBoundary!) ||
                    FullShipmentRecoverySettlementBoundaryProjector.MatchesRouteServiceVisit(
                        transition.Before, transition.After, transition.Receipt.StepResults) ||
                    retainPickup is not null && optionIds is ["executor.traverse_connector"] &&
                        VerifyConnectorCollection(transition, targetLocation, retainPickup),
                "Money Revenue crop supporting route changed persistent resources on day " +
                totalDay + " for queue " + transition.QueuePath +
                " (receipt " + transition.ReceiptPath + "). " +
                "Changed components: total_day=" +
                (beforeBoundary!.TotalDay != afterBoundary!.TotalDay) +
                ", inventory=" +
                (beforeBoundary.InventorySha256 != afterBoundary.InventorySha256) +
                ", currency=" +
                (beforeBoundary.CurrencySha256 != afterBoundary.CurrencySha256) +
                ", persistent_state=" +
                (beforeBoundary.PersistentStateSha256 !=
                    afterBoundary.PersistentStateSha256) +
                ", persistent_fields=[" + string.Join(
                    ",",
                    FullShipmentRecoverySettlementBoundaryProjector
                        .ChangedPersistentFields(
                            transition.Before,
                            transition.After)) + "].");
        }
        if (transitions.Count > 0)
        {
            Require(ReadPlayerLocation(transitions[^1].After) == targetLocation,
                "Money Revenue crop supporting route did not reach the shared crop location.");
        }
    }

    private static void ValidateDayActions(
        int totalDay,
        List<LoadedTransition> transitions,
        SnapshotEnvelope dayStart,
        LifecycleCommitmentContext[] contexts)
    {
        var actual = new List<(
            string CommitmentId,
            string OptionId,
            int X,
            int Y)>();
        var previousRank = -1;
        var locationId = contexts[0].Layout.LocationId;
        var jointIngress = new List<LoadedTransition>();
        void CompleteJointIngress()
        {
            if (jointIngress.Count == 0) return;
            ValidateSupportingRoutes(totalDay, jointIngress, locationId);
            jointIngress.Clear();
        }
        foreach (var transition in transitions)
        {
            if (transition.NativeSharedSource)
            {
                CompleteJointIngress();
                continue;
            }
            if (transition.NativeNonProduction) continue;
            if (transition.JointObserved && transition.Request.TransitionKind == CropIngressRouteKind)
            {
                // Original ingress may span several connectors; only its final hop must reach the crop location.
                jointIngress.Add(transition);
                continue;
            }
            CompleteJointIngress();
            var beforeCalendar = ReadCalendar(transition.Before);
            var afterCalendar = ReadCalendar(transition.After);
            Require(beforeCalendar.TotalDay == totalDay &&
                    afterCalendar.TotalDay == totalDay,
                "Money Revenue crop action crossed a day boundary.");
            var originalItems = transition.Queue.Items ?? Array.Empty<ActionQueueItem>();
            var items = transition.NativeAppliedItemCount is { } applied
                ? originalItems.Take(applied).ToArray() : originalItems;
            var optionIds = items.Select(value => value.OptionId)
                .Distinct(StringComparer.Ordinal).ToArray();
            Require(optionIds.Length == 1 &&
                    optionIds[0] is PlantOption or WaterOption or HarvestOption,
                "Money Revenue crop action queue is not homogeneous.");
            var rank = ActionRank(optionIds[0]);
            Require(rank >= previousRank,
                "Money Revenue crop action queues are out of native lifecycle order.");
            previousRank = rank;
            var batchTiles = items.Select(item =>
                ReadTarget(item, locationId, transition.Before)).ToArray();
            Require(batchTiles.Length > 0 &&
                    batchTiles.Distinct().Count() == batchTiles.Length,
                "Money Revenue crop action queue contains no targets or duplicate tiles.");
            var context = ResolveActionContext(batchTiles, contexts);
            if (optionIds[0] == PlantOption)
            {
                Require(items.All(item => NormalizeObjectId(
                        UniqueParameter(
                            item.NormalizedCommand?.Parameters ??
                                Array.Empty<SmallModelActionParameter>(),
                            "seed_id")) ==
                        context.Commitment.SeedQualifiedItemId),
                    "Money Revenue crop planting queue seed identity drifted.");
                var beforeSeeds = SeedQuantity(
                    transition.Before,
                    context.Commitment.SeedQualifiedItemId);
                var afterSeeds = SeedQuantity(
                    transition.After,
                    context.Commitment.SeedQualifiedItemId);
                Require(beforeSeeds >= batchTiles.Length &&
                        afterSeeds == beforeSeeds - batchTiles.Length,
                    "Money Revenue native planting queue did not consume its exact seed count.");
            }
            foreach (var tile in batchTiles)
            {
                ValidateCropActionTransition(
                    optionIds[0],
                    tile,
                    transition.Before,
                    transition.After,
                    context.Layout,
                    context.Commitment,
                    context.Catalog);
                actual.Add((
                    context.Commitment.CommitmentId,
                    optionIds[0],
                    tile.X,
                    tile.Y));
            }
        }
        CompleteJointIngress();

        Require(actual.Distinct().Count() == actual.Count,
            "Money Revenue crop lifecycle repeats an action on the same tile and day.");
        Require(actual.Where(value => value.OptionId == WaterOption).All(value =>
                    contexts.Single(context =>
                            context.Commitment.CommitmentId ==
                                value.CommitmentId)
                        .Commitment.RequiredWateringTotalDays.Contains(
                            totalDay)),
            "Money Revenue crop lifecycle watered outside the obligation schedule.");
        var expected = new List<(
            string CommitmentId,
            string OptionId,
            int X,
            int Y)>();
        foreach (var context in contexts)
        {
            foreach (var tile in context.Tiles.OrderBy(value => value.Y)
                         .ThenBy(value => value.X))
            {
                if (totalDay == context.Commitment.PlantingTotalDay)
                    expected.Add((
                        context.Commitment.CommitmentId,
                        PlantOption,
                        tile.X,
                        tile.Y));
                if (context.Commitment.HarvestWaves.Any(value =>
                        value.HarvestTotalDay == totalDay))
                {
                    expected.Add((
                        context.Commitment.CommitmentId,
                        HarvestOption,
                        tile.X,
                        tile.Y));
                }
            }
        }
        Require(actual.Where(value => value.OptionId != WaterOption)
                    .OrderBy(value => value.CommitmentId, StringComparer.Ordinal)
                    .ThenBy(value => value.OptionId, StringComparer.Ordinal)
                    .ThenBy(value => value.Y).ThenBy(value => value.X)
                    .SequenceEqual(expected
                        .OrderBy(value => value.CommitmentId, StringComparer.Ordinal)
                        .ThenBy(value => value.OptionId, StringComparer.Ordinal)
                        .ThenBy(value => value.Y).ThenBy(value => value.X)),
            "Money Revenue crop lifecycle day " + totalDay +
            " does not exactly cover its scheduled tile actions.");

        var final = transitions.Count > 0
            ? transitions[^1].After
            : dayStart;
        foreach (var context in contexts.Where(value =>
                     totalDay >= value.Commitment.PlantingTotalDay &&
                     totalDay <= value.FinalHarvestDay))
        {
            foreach (var tile in context.Tiles)
            {
                var crop = ReadCrop(
                    final,
                    context.Layout.LocationId,
                    tile.X,
                    tile.Y);
                var harvested = context.Commitment.HarvestWaves.Any(value =>
                    value.HarvestTotalDay == totalDay);
                if (harvested && !context.Catalog.RegrowDays.HasValue)
                {
                    Require(crop is null,
                        "A one-shot crop remained after native harvest.");
                    continue;
                }
                Require(crop is not null &&
                        CropIdentityMatches(crop, context.Commitment) &&
                        !crop.Dead,
                    "Money Revenue crop lifecycle lost a committed crop tile.");
                var verifiedCrop = crop ?? throw new InvalidDataException(
                    "Money Revenue crop lifecycle lost a committed crop tile.");
                if (context.Commitment.RequiredWateringTotalDays.Contains(
                        totalDay))
                {
                    Require(verifiedCrop.Watered,
                        "Money Revenue crop lifecycle left a required crop tile unwatered.");
                }
                if (harvested)
                {
                    Require(!verifiedCrop.ReadyForHarvest &&
                            verifiedCrop.FullyGrown &&
                            verifiedCrop.DayOfCurrentPhase ==
                                context.Catalog.RegrowDays,
                        "Money Revenue regrow crop did not enter its exact post-harvest countdown.");
                }
            }
        }
    }

    private static LifecycleCommitmentContext ResolveActionContext(
        (int X, int Y)[] tiles,
        LifecycleCommitmentContext[] contexts)
    {
        var owners = contexts.Where(context =>
                tiles.Any(context.Tiles.Contains))
            .ToArray();
        Require(owners.Length == 1 &&
                tiles.All(owners[0].Tiles.Contains),
            "Money Revenue crop action queue mixes commitments or contains foreign tiles.");
        return owners[0];
    }

    private static void ValidateCropActionTransition(
        string optionId,
        (int X, int Y) tile,
        SnapshotEnvelope before,
        SnapshotEnvelope after,
        MoneyRevenueCropPlantingLayoutProof layout,
        MoneyRevenueCropProductionCommitmentPlan commitment,
        CropCatalogRow catalog)
    {
        var beforeCrop = ReadCrop(before, layout.LocationId, tile.X, tile.Y);
        var afterCrop = ReadCrop(after, layout.LocationId, tile.X, tile.Y);
        if (optionId == PlantOption)
        {
            ValidateInitialPlanting(beforeCrop, afterCrop, commitment.SeedQualifiedItemId,
                commitment.HarvestItemQualifiedId, commitment.BaseGrowDays);
            return;
        }
        Require(beforeCrop is not null &&
                CropIdentityMatches(beforeCrop, commitment) &&
                !beforeCrop.Dead,
            "Money Revenue crop action target identity drifted.");
        var verifiedBefore = beforeCrop ?? throw new InvalidDataException(
            "Money Revenue crop action target identity drifted.");
        if (optionId == HarvestOption && !catalog.RegrowDays.HasValue)
        {
            ValidateNativeHarvestTransition(verifiedBefore, afterCrop, catalog);
            return;
        }
        Require(afterCrop is not null &&
                CropIdentityMatches(afterCrop, commitment) &&
                !afterCrop.Dead,
            "Money Revenue crop action target identity drifted.");
        var verifiedAfter = afterCrop ?? throw new InvalidDataException(
            "Money Revenue crop action target identity drifted.");
        if (optionId == WaterOption)
        {
            ValidateNativeWatering(verifiedBefore, verifiedAfter);
            return;
        }
        ValidateNativeHarvestTransition(verifiedBefore, verifiedAfter, catalog);
    }

    private static void ValidateDayRollover(
        LoadedTransition transition,
        LifecycleCommitmentContext[] contexts)
    {
        var beforeCalendar = ReadCalendar(transition.Before);
        var afterCalendar = ReadCalendar(transition.After);
        Require(beforeCalendar.TotalDay == transition.Request.TotalDay &&
                afterCalendar.TotalDay == beforeCalendar.TotalDay + 1 &&
                beforeCalendar.WorldDateOffset == afterCalendar.WorldDateOffset &&
                NativeDaySettlementSupport.IsSingleNativeSleepQueue(
                    transition.Queue),
            "Money Revenue crop lifecycle day rollover is not one native sleep transition.");
        foreach (var context in contexts.Where(value =>
                     transition.Request.TotalDay >=
                        value.Commitment.PlantingTotalDay &&
                     transition.Request.TotalDay < value.FinalHarvestDay))
        {
            foreach (var tile in context.Layout.Tiles)
            {
                var before = ReadCrop(
                    transition.Before,
                    context.Layout.LocationId,
                    tile.TileX,
                    tile.TileY);
                var after = ReadCrop(
                    transition.After,
                    context.Layout.LocationId,
                    tile.TileX,
                    tile.TileY);
                ValidateNativeDayGrowth(before, after, tile,
                    context.Commitment.SeedQualifiedItemId,
                    context.Commitment.HarvestItemQualifiedId,
                    context.Catalog.NeedsWatering);
            }
        }
    }

    private static CropState ProjectNativeDay(
        CropState before,
        bool needsWatering)
    {
        var phase = before.CurrentPhase;
        var day = before.DayOfCurrentPhase;
        var shouldGrow = before.Watered || !needsWatering;
        if (shouldGrow)
        {
            if (!before.FullyGrown)
            {
                day = Math.Min(
                    day + 1,
                    before.PhaseDays[Math.Min(
                        before.PhaseDays.Length - 1,
                        phase)]);
            }
            else
            {
                day--;
            }
            if (day >= before.PhaseDays[Math.Min(
                    before.PhaseDays.Length - 1,
                    phase)] &&
                phase < before.PhaseDays.Length - 1)
            {
                phase++;
                day = 0;
            }
            while (phase < before.PhaseDays.Length - 1 &&
                before.PhaseDays[phase] <= 0)
            {
                phase++;
            }
        }
        var ready = !before.Dead &&
            (!before.FullyGrown || day <= 0) &&
            phase >= before.PhaseDays.Length - 1;
        var remaining = DaysUntilHarvest(
            before.PhaseDays,
            phase,
            day,
            before.FullyGrown,
            ready);
        return before with
        {
            CurrentPhase = phase,
            DayOfCurrentPhase = day,
            ReadyForHarvest = ready,
            DaysUntilNextHarvest = remaining
        };
    }

    private static int DaysUntilHarvest(
        int[] phaseDays,
        int phase,
        int day,
        bool fullyGrown,
        bool ready)
    {
        if (ready)
            return 0;
        if (fullyGrown)
            return Math.Max(0, day);
        var remaining = 0;
        for (var index = phase; index < phaseDays.Length - 1; index++)
        {
            var duration = phaseDays[index];
            if (duration <= 0 || duration >= 99999)
                continue;
            remaining += index == phase
                ? Math.Max(0, duration - day)
                : duration;
        }
        return remaining;
    }

    private static bool SameNativeDayState(CropState expected, CropState actual) =>
        expected.SeedId == actual.SeedId &&
        expected.HarvestQualifiedItemId == actual.HarvestQualifiedItemId &&
        expected.PhaseDays.SequenceEqual(actual.PhaseDays) &&
        expected.CurrentPhase == actual.CurrentPhase &&
        expected.PhaseCount == actual.PhaseCount &&
        expected.DayOfCurrentPhase == actual.DayOfCurrentPhase &&
        expected.Dead == actual.Dead &&
        expected.FullyGrown == actual.FullyGrown &&
        expected.ReadyForHarvest == actual.ReadyForHarvest &&
        expected.DaysUntilNextHarvest == actual.DaysUntilNextHarvest &&
        expected.RegrowDays == actual.RegrowDays;

    private static bool SameGrowthState(CropState left, CropState right) =>
        left.SeedId == right.SeedId &&
        left.PhaseDays.SequenceEqual(right.PhaseDays) &&
        left.CurrentPhase == right.CurrentPhase &&
        left.PhaseCount == right.PhaseCount &&
        left.DayOfCurrentPhase == right.DayOfCurrentPhase &&
        left.Dead == right.Dead &&
        left.FullyGrown == right.FullyGrown &&
        left.ReadyForHarvest == right.ReadyForHarvest &&
        left.DaysUntilNextHarvest == right.DaysUntilNextHarvest &&
        left.RegrowDays == right.RegrowDays;

    private static bool CropIdentityMatches(
        CropState crop,
        MoneyRevenueCropProductionCommitmentPlan commitment) =>
        CropIdentityMatches(crop, commitment.SeedQualifiedItemId, commitment.HarvestItemQualifiedId);

    private static bool CropIdentityMatches(CropState crop, string seedId, string harvestId) =>
        NormalizeObjectId(crop.SeedId) == seedId && crop.HarvestQualifiedItemId == harvestId;

    private static void ValidateNativeWatering(CropState before, CropState after) =>
        Require(after.Watered && SameGrowthState(before, after),
            "Money Revenue native watering transition is not exact.");

    private static int ActionRank(string optionId) => optionId switch
    {
        PlantOption => 0,
        WaterOption => 1,
        HarvestOption => 2,
        _ => int.MaxValue
    };
}
