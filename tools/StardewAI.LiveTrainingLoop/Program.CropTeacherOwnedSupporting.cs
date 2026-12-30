using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Core.Infrastructure;
using StardewAI.GoalConditionedBootstrap;
using StardewAI.LiveTrainingLoop;

static partial class Program
{
    private static async Task ExecuteCropTeacherOwnedSupportingAsync(HttpClient http, HttpClient executorHttp,
        LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner, CropTeacherManagedSeedOperation operation, bool watering)
        => await ExecuteCropTeacherOwnedSupportingCoreAsync(http, executorHttp, options, iteration, owner, operation,
            watering ? CropTeacherSupportingOperationKind.Watering : CropTeacherSupportingOperationKind.Route).ConfigureAwait(false);

    private static async Task ExecuteCropTeacherOwnedSupportingCoreAsync(HttpClient http, HttpClient executorHttp,
        LiveTrainingOptions options, int iteration, CropTeacherManagedSeedOwner owner, CropTeacherManagedSeedOperation operation, CropTeacherSupportingOperationKind kind)
    {
        var watering = kind == CropTeacherSupportingOperationKind.Watering;
        var harvest = kind == CropTeacherSupportingOperationKind.Harvest;
        var overnight = kind == CropTeacherSupportingOperationKind.Overnight;
        var control = kind == CropTeacherSupportingOperationKind.Control;
        var terminal = kind == CropTeacherSupportingOperationKind.Terminal;
        var tilling = kind == CropTeacherSupportingOperationKind.Tilling;
        var clearance = kind == CropTeacherSupportingOperationKind.Clearance;
        owner.ValidateOriginalSupportingExecutor(options, watering);
        if (overnight) owner.ValidateOriginalOvernightSaveBinding(options);
        if (clearance ? operation.ClearanceStart is null : tilling ? operation.TillingStart is null : terminal ? operation.TerminalStart is null : control ? operation.ControlStart is null : overnight ? operation.OvernightStart is null : harvest ? operation.HarvestStart is null : watering ? operation.WateringStart is null : operation.RouteStart is null)
            throw new InvalidOperationException(watering ? "Owned watering has no original compilation." : "Owned crop route has no original compilation.");
        var start = operation.OriginalStart!;
        var transition = CropTeacherManagedSeedOwner.OriginalSupportingTransition(operation);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetFullPath(transition.ExecutionReceiptPath), Path.GetFullPath(Path.Combine(options.SnapshotDir, "execution-" + iteration.ToString("D4") + ".json")), comparison) ||
            !string.Equals(Path.GetFullPath(transition.AfterSnapshotPath), Path.GetFullPath(Path.Combine(options.SnapshotDir, "after-snapshot-" + iteration.ToString("D4") + ".json")), comparison))
            throw new InvalidDataException(watering ? "Owned watering executor output slot changed before dispatch." : "Owned crop route executor output slot changed before dispatch.");
        var before = JsonNode.Parse(ContentAddressedJsonArtifactReader.ReadAllText(start.SourcePath))!.AsObject();
        var queue = JsonNode.Parse(ContentAddressedJsonArtifactReader.ReadAllText(start.QueuePath))!.AsObject();
        RequireSelectedRefillToolObservation(options, operation.Record, queue);
        // Compiler-internal candidates do not end this owner's frozen root queue.
        var observePickups = kind == CropTeacherSupportingOperationKind.Route &&
            NativeConnectorExecutionObservation.CanObserve(options, before, queue);
        var executionOptions = options.WithOwnedSupportingQueueBoundary(observePickups);
        if (tilling) executionOptions = executionOptions.WithSelectedTillingResources();
        if (watering && operation.WateringStart!.UsesObservedWateringResources)
            executionOptions = executionOptions.WithSelectedWateringResources();
        Task<JsonObject> Execute() => ExecuteRuntimeTestHarnessCoreAsync(http, executorHttp,
            executionOptions, iteration, start.SourcePath, before, queue, ReadString(before, "state_hash"), ReadString(queue, "queue_id"),
            operation.Record[clearance || tilling || terminal || watering || harvest ? "original_model_action_path" : "original_model_plan_path"]!.GetValue<string>(), string.Empty, start.QueuePath, start.SourcePath,
            ReadString(before, "state_hash"), start.CandidateId, -1, start.QueuePath, null, new List<JsonObject>(),
            useDailyPlanDecisionLease: false,
            executionSnapshotUrlOverride: SnapshotUrlForProfile(options.BridgeSnapshotUrl, "full", forceRefresh: true),
            executionSnapshotProfileOverride: "full");
        if (clearance) await owner.ExecuteOriginalClearanceAsync(operation, http, Execute).ConfigureAwait(false);
        else if (tilling) await owner.ExecuteOriginalTillingAsync(operation, http, Execute).ConfigureAwait(false);
        else if (terminal) await owner.ExecuteOriginalTerminalAsync(operation, http, Execute).ConfigureAwait(false);
        else if (control) await owner.ExecuteOriginalControlAsync(operation, http, Execute).ConfigureAwait(false);
        else if (overnight) await owner.ExecuteOriginalOvernightAsync(operation, http, Execute).ConfigureAwait(false);
        else if (harvest) await owner.ExecuteOriginalHarvestSettlingPickupAsync(operation, http, Execute,
            batch => SettleCropTeacherHarvestPickupAsync(http, executorHttp, executionOptions, operation, batch)).ConfigureAwait(false);
        else if (watering) await owner.ExecuteOriginalWateringAsync(operation, http, Execute).ConfigureAwait(false);
        else await owner.ExecuteOriginalRouteAsync(operation, http, Execute).ConfigureAwait(false);
        // Native polling may evict the accepted head from the bounded backend cache.
        var retained = new CropSeedRuntimeArtifacts(operation.SupportingTransition!.InputHashes);
        await IngestCropTeacherManagedSnapshotAsync(http, options, start.SourcePath, retained).ConfigureAwait(false);
        await IngestCropTeacherManagedSnapshotAsync(http, options,
            harvest ? operation.SupportingTransition!.AfterSnapshotPath : transition.AfterSnapshotPath, retained).ConfigureAwait(false);
        if (clearance) await owner.RunClearanceAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (tilling) await owner.RunTillingAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (terminal) await owner.RunTerminalShippingAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (control) await owner.RunControlRecoveryAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (overnight) await owner.RunOvernightAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (harvest) await owner.RunHarvestAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else if (watering) await owner.RunWateringMaintenanceAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        else await owner.RunSupportingRouteAsync(operation, http,
            (diagnostic, request) => PostJournaledPortfolioCommitAsync(http, options, diagnostic, request),
            (endpoint, raw) => PostJsonStringAsync(http, endpoint, raw, CancellationToken.None)).ConfigureAwait(false);
        if (overnight && options.StopAfterManagedCropSavedDay.HasValue)
        {
            var archive = owner.RetainAcceptedOriginalOvernightSave(operation);
            AppendProgress(options, "crop_teacher_managed_native_checkpoint_retained", iteration,
                ReadString(before, "state_hash"), ReadString(queue, "queue_id"), "archive=" + archive);
        }
    }

    private static void RequireSelectedRefillToolObservation(LiveTrainingOptions options, JsonObject record, JsonObject queue)
    {
        if (record["maintenance_control_kind"]?.GetValue<string>() != "refill_approach_resources") return;
        RequireSelectedRefillToolInputs(options, queue);
        NativeOutputObservationMode.Validate(options);
    }

    private static void RequireSelectedRefillToolInputs(LiveTrainingOptions options, JsonObject queue)
    {
        var items = queue["items"]?.AsArray() ?? throw new InvalidDataException("Selected refill has no original queue items.");
        if (items.Any(item => item?["option_id"]?.GetValue<string>() == "executor.clear_obstacle") &&
            (!options.ObserveNativeOutputs || !options.ObserveNativeClearanceToolInputs))
            throw new InvalidDataException("Selected refill clearance requires its original tool-input observation before dispatch.");
    }
}
