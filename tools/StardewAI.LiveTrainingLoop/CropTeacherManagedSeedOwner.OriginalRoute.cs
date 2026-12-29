using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Strategy;
using StardewAI.GoalConditionedBootstrap;

namespace StardewAI.LiveTrainingLoop;

public sealed record CropTeacherOriginalRouteCompilation(string Kind, string ModelPlanPath, string QueuePath,
    string ReceiptPath, string AfterSnapshotPath, string RuntimeDirectory, bool NativeControlObservation = false)
{
    public string SiteApproachObservationPath { get; init; } = string.Empty;
    public string SiteApproachCommitmentId { get; init; } = string.Empty;
    public bool SiteApproachNativeActionEffects { get; init; }
}

public sealed partial class CropTeacherManagedSeedOwner
{
    internal bool ReturningToSleep { get; private set; }

    private void UpdateReturnProgress(CropTeacherManagedSeedOperation accepted)
    {
        TrackReturnProducer(accepted);
        // A control observation uses the sleep route proof even on an outbound trip.
        // It neither starts a return nor interrupts a return already in progress.
        if (accepted.IsSupportingRoute && accepted.Record["route_native_control_observation"] is not null)
            return;

        // Local work admitted on the last leg does not release the return.
        // Rebuild this from accepted operations on reopen, just like the hops.
        if (ReturningToSleep && accepted.IsSharedSourceReturn) return;

        ReturningToSleep = accepted.IsSupportingRoute &&
            RouteTransition(accepted.Record).TransitionKind == "supporting_route_to_sleep";
    }

    internal void ValidateOriginalRouteExecutor(LiveTrainingOptions live) => ValidateOriginalSupportingExecutor(live, watering: false);

    public async Task<CropTeacherManagedSeedOperation> AdmitOriginalRouteAsync(string kind, string modelPlanPath, string queuePath,
        string receiptPath, string afterSnapshotPath, string runtimeDirectory)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await AdmitOriginalRouteCoreAsync(new(kind, modelPlanPath, queuePath, receiptPath, afterSnapshotPath, runtimeDirectory)).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task<CropTeacherManagedSeedOperation> CompileAndAdmitOriginalRouteAsync(
        Func<Task<CropTeacherOriginalRouteCompilation>> compileOriginal)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ValidateState();
            if (Pending is not null || HeadRecoveryRequired)
                throw new InvalidOperationException("Recover the existing crop phase before original route compilation.");
            return await AdmitOriginalRouteCoreAsync(await compileOriginal().ConfigureAwait(false)).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task<CropTeacherManagedSeedOperation> AdmitOriginalRouteCoreAsync(CropTeacherOriginalRouteCompilation value)
    {
        var record = CreateAdmissionRecord(headSnapshotPath, headLedgerPath, value.RuntimeDirectory);
        record["operation_kind"] = "supporting_route";
        record["route_execution_protocol"] = "original_loop.v1";
        if (value.NativeControlObservation) record["route_native_control_observation"] = true;
        AddSiteApproachAdmission(record, value);
        record["original_model_plan_path"] = Path.GetFullPath(value.ModelPlanPath);
        record["route_active_commitment_ids"] = JsonSerializer.SerializeToNode(ActiveCoveredCommitments(), JsonOptions);
        var transition = new MoneyRevenueCropNativeLifecycleTransitionRequest(value.Kind, 0, Path.GetFullPath(value.QueuePath), headSnapshotPath,
            Path.GetFullPath(value.ReceiptPath), Path.GetFullPath(value.AfterSnapshotPath), options.RunId, options.ExecutorVersion, "pending-original-candidate");
        record["route_transition"] = JsonSerializer.SerializeToNode(transition, JsonOptions);
        var start = OpenOriginalRouteStart(record, requireNativeIdentity: false);
        transition = transition with { TotalDay = start.TotalDay, SelectedCandidateId = start.CandidateId };
        record["route_transition"] = JsonSerializer.SerializeToNode(transition, JsonOptions);
        RequireNewSupportingOutputs(transition, watering: false);
        record["input_artifact_hashes"] = JsonSerializer.SerializeToNode(start.InputHashes, JsonOptions);
        record["original_intent_sha256"] = SupportingRouteIntentHash(record, null);
        return await PersistAdmissionAsync(record, new(this, record, RecordPath(Sequence(record), "intent"), null, routeStart: start)).ConfigureAwait(false);
    }

    public Task ExecuteOriginalRouteAsync(CropTeacherManagedSeedOperation operation, HttpClient http,
        Func<Task<JsonObject>> executeOriginal) => ExecuteOriginalSupportingAsync(operation, http, executeOriginal, CropTeacherSupportingOperationKind.Route);

    private CropTeacherSupportingRoute.Preparation OpenOriginalRouteStart(JsonObject record, bool requireNativeIdentity = true)
    {
        var transition = RouteTransition(record);
        if (new[] { transition.QueuePath, transition.BeforeSnapshotPath, transition.ExecutionReceiptPath, transition.AfterSnapshotPath }
            .Any(path => !Path.IsPathFullyQualified(path)))
            throw new InvalidDataException("Original route retained artifact paths must be absolute.");
        if (record["step"] is not null || record["prior_verified_snapshot_path"] is not null ||
            record["route_execution_protocol"]?.GetValue<string>() != "original_loop.v1" ||
            !SamePath(StoredPath(record, "before_ledger_path"), headLedgerPath) ||
            !SamePath(transition.BeforeSnapshotPath, StoredPath(record, "before_snapshot_path")) ||
            transition.RunId != options.RunId || transition.ExecutorVersion != options.ExecutorVersion)
            throw new InvalidDataException("Original route changed its owner/run/executor/source identity.");
        var active = record["route_active_commitment_ids"]?.Deserialize<string[]>(JsonOptions);
        if (active is null || !active.SequenceEqual(ActiveCoveredCommitments(), StringComparer.Ordinal))
            throw new InvalidDataException("Original route active coverage differs from its retained original ledger/plan.");
        var nativeControl = record["route_native_control_observation"];
        if (nativeControl is not null && nativeControl.GetValue<bool>() != true)
            throw new InvalidDataException("Original route control observation must be explicitly enabled or absent.");
        var start = OpenOriginalRoutePreparation(record, transition, active, nativeControl is not null);
        var expected = frontierHashes.TryGetValue(headSnapshotPath, out var hash) ? hash : fixedHashes[headSnapshotPath];
        if (start.InputHashes[start.SourcePath] != expected ||
            requireNativeIdentity && (transition.TotalDay != start.TotalDay || transition.SelectedCandidateId != start.CandidateId))
            throw new InvalidDataException("Original route does not continue its accepted source/candidate/day.");
        if (SamePath(transition.ExecutionReceiptPath, transition.AfterSnapshotPath) ||
            start.InputHashes.Keys.Any(path => SamePath(path, transition.ExecutionReceiptPath) || SamePath(path, transition.AfterSnapshotPath) ||
                Within(StoredPath(record, "runtime_directory"), path)))
            throw new IOException("Original route native output overlaps its retained inputs.");
        return start;
    }

    private static MoneyRevenueCropNativeLifecycleTransitionRequest RouteTransition(JsonObject record) =>
        record["route_transition"]?.Deserialize<MoneyRevenueCropNativeLifecycleTransitionRequest>(JsonOptions)
        ?? throw new InvalidDataException("Original route transition is missing.");

    private JsonObject CreateOriginalRouteIntent(JsonObject record)
    {
        var intent = new JsonObject
        {
            ["schema_version"] = "crop_teacher_owned_route_execution.v1", ["run_id"] = options.RunId,
            ["executor_version"] = options.ExecutorVersion, ["backend_url"] = options.BackendUrl,
            ["runtime_directory"] = StoredPath(record, "runtime_directory"), ["support_step_id"] = Text(record, "support_step_id"),
            ["original_model_plan_path"] = StoredPath(record, "original_model_plan_path"),
            ["route_active_commitment_ids"] = record["route_active_commitment_ids"]!.DeepClone(),
            ["route_transition"] = record["route_transition"]!.DeepClone(), ["input_artifact_hashes"] = record["input_artifact_hashes"]!.DeepClone(),
            ["native_crop_lifecycle_verified"] = false, ["teacher_preference_label_eligible"] = false,
            ["formal_product_training_authorized"] = false
        };
        if (record["route_native_control_observation"] is not null)
            intent["route_native_control_observation"] = record["route_native_control_observation"]!.DeepClone();
        CopySiteApproachIntentFields(record, intent);
        return intent;
    }

}
