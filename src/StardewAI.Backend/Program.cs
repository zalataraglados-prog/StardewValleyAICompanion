using System.Text.Json;
using System.Text.Json.Serialization;
using StardewAI.Contracts.Audit;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Events;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Previews;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Goals;
using StardewAI.Core.MockModel;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.PreviewCompiler;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.WorldModel;
using StardewAI.GoalConditionedBootstrap;

const long MaxTransparentSnapshotRequestBodyBytes =
    128L * 1024 * 1024;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize =
        MaxTransparentSnapshotRequestBodyBytes;
});
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddSingleton<StateStore>();
builder.Services.AddSingleton<ExperimentalStudents>();
builder.Services.AddSingleton<PlanningPreviewCompiler>();
builder.Services.AddSingleton<ActionQueueCompiler>();
builder.Services.AddSingleton<TimeBudgetValidator>();
builder.Services.AddSingleton<IExecutorPort, DryRunExecutorPort>();
builder.Services.AddSingleton<TrainingSandboxExecutorPort>();
builder.Services.AddSingleton<TrainingStateTransitionSimulator>();
builder.Services.AddSingleton<MockSmallModelPolicy>();
builder.Services.AddSingleton<WorldModelProjector>();
builder.Services.AddSingleton<GrandpaEvaluationGoalEvaluator>();
builder.Services.AddSingleton<GrandpaTrainingSampleAdapter>();
builder.Services.AddSingleton<GrandpaStrategyFeatureRowBuilder>();
builder.Services.AddSingleton<TrainingEpisodeRewardCalculator>();
builder.Services.AddSingleton<TrainingEpisodeAdapter>();
builder.Services.AddSingleton<TrainingFeatureRowExporter>();
builder.Services.AddSingleton<JsonlTrainingDatasetWriter>();
builder.Services.AddSingleton<PolicyTrainingAdmissionFilter>();
builder.Services.AddSingleton<PolicyStateFeatureProjector>();
builder.Services.AddSingleton<StructuredPolicyCheckpointStore>();
builder.Services.AddSingleton<IPolicyTeacherSupervisionReplayVerifier>(_ => KnownTeacherSupervisionReplayVerifiers.Create());
builder.Services.AddSingleton(services => new StructuredPolicyTrainer(
    services.GetRequiredService<StructuredPolicyCheckpointStore>(),
    services.GetRequiredService<IPolicyTeacherSupervisionReplayVerifier>()));
builder.Services.AddSingleton<StructuredPolicyRanker>();
builder.Services.AddSingleton<BaselineFeatureRowTrainer>();
builder.Services.AddSingleton<BaselinePolicyPredictor>();
builder.Services.AddSingleton<BaselineOptionRanker>();
builder.Services.AddSingleton<EventCandidateRanker>();
builder.Services.AddSingleton<DailyPlanCompiler>();
builder.Services.AddSingleton<StardewTrainingSessionLauncher>();
builder.Services.AddSingleton<TrainingReadyProbe>();
builder.Services.AddSingleton<CandidateOptionAvailabilityEvaluator>();
builder.Services.AddSingleton<GrandpaDirectionDailyCandidateBinding>();
builder.Services.AddSingleton<GrandpaDailySubgoalResolver>();
builder.Services.AddSingleton<IStrategyCommitmentRepository, FileStrategyCommitmentRepository>();
builder.Services.AddSingleton<ActionQueueDispatchReadinessService>();
builder.Services.AddSingleton(new HttpClient
{
    Timeout = TimeSpan.FromSeconds(2)
});

var app = builder.Build();

app.MapGet("/health", () => new
{
    status = "ok",
    service = "stardewai-backend",
    phase = "Phase 1A",
    transport = "aspnet-minimal-api"
});

app.MapPost("/api/v1/snapshots", async (HttpRequest request, StateStore store) =>
{
    store.PrepareForSnapshotIngest();
    var profile = request.Query["profile"].ToString();
    var (errors, snapshot) = await SnapshotValidator.ValidateAsync(
        request.Body,
        request.HttpContext.RequestAborted,
        profile);
    if (errors.Count > 0)
    {
        return Results.UnprocessableEntity(new { message = "snapshot validation failed", errors });
    }

    var acceptedSnapshot = snapshot!;
    store.StoreSnapshot(acceptedSnapshot);
    store.AppendAudit("SnapshotIngested", acceptedSnapshot.GameTick, acceptedSnapshot.StateHash);
    return Results.Ok(new { accepted = true, state_hash = acceptedSnapshot.StateHash });
});

app.MapGet("/api/v1/snapshots/latest", (StateStore store) =>
{
    var latest = store.LatestSnapshot();
    return latest is null ? Results.NotFound(new { detail = "no snapshots ingested" }) : Results.Ok(latest);
});

app.MapGet("/api/v1/strategy/commitments/latest", (string? stateHash, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (!string.IsNullOrWhiteSpace(stateHash) && !store.Snapshots.TryGetValue(stateHash, out _))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }
    var snapshot = !string.IsNullOrWhiteSpace(stateHash)
        ? store.Snapshots[stateHash]
        : store.LatestSnapshot();
    return snapshot is null
        ? Results.NotFound(new { detail = "no matching snapshot available" })
        : Results.Ok(repository.Get(snapshot));
});

app.MapPost("/api/v1/strategy/commitments/crops/upsert", (CropPlantingCommitmentUpsertRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.Upsert(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("CropStrategyCommitmentUpserted", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/crops/{commitmentId}/cancel", (string commitmentId, StrategyCommitmentCancelRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.Cancel(snapshot, commitmentId, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("CropStrategyCommitmentCancelled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/materials/upsert", (MaterialReservationUpsertRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.UpsertMaterial(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("MaterialStrategyReservationUpserted", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/materials/{reservationId}/cancel", (string reservationId, StrategyCommitmentCancelRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.CancelMaterial(snapshot, reservationId, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("MaterialStrategyReservationCancelled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/currencies/upsert", (CurrencyReservationUpsertRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.UpsertCurrency(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("CurrencyStrategyReservationUpserted", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/currencies/{reservationId}/cancel", (string reservationId, StrategyCommitmentCancelRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.CancelCurrency(snapshot, reservationId, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("CurrencyStrategyReservationCancelled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPortfolioMutationReplyLookup();

app.MapPost("/api/v1/strategy/commitments/reservation-portfolios/commit", (ReservationPortfolioCommitRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.CommitReservationPortfolio(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("ReservationPortfolioCommitted", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/reservation-portfolios/settle-completed-route", (ReservationPortfolioRouteSettlementRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.SettleReservationPortfolioRoute(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("ReservationPortfolioRouteSettled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/strategy/commitments/reservation-portfolios/settle-supporting-transition", (ReservationPortfolioSupportingTransitionSettlementRequest request, StateStore store, IStrategyCommitmentRepository repository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash) || !store.Snapshots.TryGetValue(request.StateHash, out var snapshot))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }
    var result = repository.SettleReservationPortfolioSupportingTransition(snapshot, request);
    if (!result.Accepted)
    {
        return result.Errors.Contains("ledger_revision_conflict", StringComparer.Ordinal)
            ? Results.Conflict(result)
            : Results.UnprocessableEntity(result);
    }
    store.AppendAudit("ReservationPortfolioSupportingTransitionSettled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/events", async (HttpRequest request, StateStore store) =>
{
    using var reader = new StreamReader(request.Body);
    var rawPayload = await reader.ReadToEndAsync();
    var errors = EventValidator.ValidateRaw(rawPayload, store, out var gameEvent);
    if (errors.Count > 0)
    {
        return Results.UnprocessableEntity(new { message = "event validation failed", errors });
    }

    var acceptedEvent = gameEvent!;
    store.Events.Add(acceptedEvent);
    store.RawPayloads[acceptedEvent.EventId] = new RawIngestRecord("event", acceptedEvent.EventId, DateTimeOffset.UtcNow.ToString("O"), rawPayload);
    store.AppendAudit(
        "EventIngested",
        acceptedEvent.GameTick,
        acceptedEvent.PublishedSnapshotHash ?? acceptedEvent.ObservedSnapshotHash);
    return Results.Ok(new { accepted = true, count = store.Events.Count });
});

app.MapGet("/api/v1/events", (long? afterTick, int? limit, StateStore store) =>
{
    var selected = store.Events.AsEnumerable();
    if (afterTick.HasValue)
    {
        selected = selected.Where(item => item.GameTick > afterTick.Value);
    }

    return Results.Ok(selected.TakeLast(limit.GetValueOrDefault(100)).ToArray());
});

app.MapPost("/api/v1/capabilities", (CapabilityManifest manifest, StateStore store) =>
{
    var errors = CapabilityValidator.Validate(manifest);
    if (errors.Count > 0)
    {
        return Results.UnprocessableEntity(new { message = "capability validation failed", errors });
    }

    store.CapabilityManifest = manifest;
    foreach (var capability in manifest.Capabilities)
    {
        store.Capabilities[capability.CapabilityId] = capability;
    }

    store.AppendAudit("CapabilityIngested", store.LatestSnapshot()?.GameTick ?? 0, store.LatestSnapshot()?.StateHash ?? string.Empty);
    return Results.Ok(new
    {
        accepted = true,
        count = manifest.Capabilities.Length,
        capability_ids = manifest.Capabilities.Select(item => item.CapabilityId).ToArray()
    });
});

app.MapGet("/api/v1/capabilities", (StateStore store) => Results.Ok(store.CapabilityManifest));

app.MapGet("/api/v1/audit", (int? limit, StateStore store) =>
    Results.Ok(store.Audit.TakeLast(limit.GetValueOrDefault(100)).ToArray()));

app.MapGet("/api/v1/sync", (long? afterTick, StateStore store) =>
{
    var events = store.Events.AsEnumerable();
    if (afterTick.HasValue)
    {
        events = events.Where(item => item.GameTick > afterTick.Value);
    }

    return Results.Ok(new
    {
        latest_snapshot = store.LatestSnapshot(),
        snapshot_count = store.Snapshots.Count,
        event_count = store.Events.Count,
        capability_count = store.Capabilities.Count,
        events = events.ToArray(),
        capabilities = store.CapabilityManifest,
        audit_head = store.Audit.TakeLast(10).ToArray()
    });
});

app.MapGet("/api/v1/stardew/input/latest", (string? goal, string? mode, StateStore store, WorldModelProjector projector) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.NotFound(new { detail = "no snapshots ingested" });
    }

    return Results.Ok(projector.Project(latest, goal ?? string.Empty, mode ?? "relaxed"));
});

app.MapGet("/api/v1/goals/grandpa-evaluation/latest", (StateStore store, WorldModelProjector projector, GrandpaEvaluationGoalEvaluator evaluator) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.NotFound(new { detail = "no snapshots ingested" });
    }

    var model = projector.Project(latest, GrandpaEvaluationGoalDefinition.StrategicGoal, "strategic");
    return Results.Ok(evaluator.Evaluate(model));
});

app.MapGet("/api/v1/training/grandpa-evaluation/latest", (StateStore store, WorldModelProjector projector, GrandpaEvaluationGoalEvaluator evaluator, GrandpaTrainingSampleAdapter adapter) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.NotFound(new { detail = "no snapshots ingested" });
    }

    var model = projector.Project(latest, GrandpaEvaluationGoalDefinition.StrategicGoal, "strategic");
    var report = evaluator.Evaluate(model);
    return Results.Ok(adapter.Build(model, report));
});

app.MapGet("/api/v1/training/grandpa-evaluation/latest/feature-rows", (int? maxRows, StateStore store, WorldModelProjector projector, GrandpaEvaluationGoalEvaluator evaluator, GrandpaTrainingSampleAdapter adapter, GrandpaStrategyFeatureRowBuilder builder) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.NotFound(new { detail = "no snapshots ingested" });
    }

    var model = projector.Project(latest, GrandpaEvaluationGoalDefinition.StrategicGoal, "strategic");
    var report = evaluator.Evaluate(model);
    var sample = adapter.Build(model, report);
    return Results.Ok(builder.Build(model, sample, maxRows.GetValueOrDefault(5)));
});

app.MapPost("/api/v1/training/grandpa-evaluation/latest/feature-rows/append", (TrainingDatasetRequest? request, int? maxRows, StateStore store, WorldModelProjector projector, GrandpaEvaluationGoalEvaluator evaluator, GrandpaTrainingSampleAdapter adapter, GrandpaStrategyFeatureRowBuilder builder, JsonlTrainingDatasetWriter writer) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.NotFound(new { detail = "no snapshots ingested" });
    }

    var model = projector.Project(latest, GrandpaEvaluationGoalDefinition.StrategicGoal, "strategic");
    var report = evaluator.Evaluate(model);
    var sample = adapter.Build(model, report);
    var rows = builder.Build(model, sample, maxRows.GetValueOrDefault(5));
    var datasetPath = DatasetPathResolver.Resolve(request?.DatasetPath);
    return Results.Ok(writer.AppendMany(datasetPath, rows));
});

app.MapPost("/api/v1/action-compiler/compile", (CompileRequest request, StateStore store, PlanningPreviewCompiler compiler) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    CommandPreview preview = compiler.Compile(snapshot, request.Goal ?? string.Empty, request.Mode ?? "relaxed");
    store.AppendAudit("CommandPreviewGenerated", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(preview);
});

app.MapPost("/api/v1/small-model/action-queue/compile", (SmallModelActionEnvelope request, StateStore store, ActionQueueCompiler compiler, IStrategyCommitmentRepository commitmentRepository) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var read = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
    var queue = compiler.Compile(request, snapshot, read.Ledger, read);
    store.ActionQueues[queue.QueueId] = queue;
    store.AppendAudit("ActionQueueCompiled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(queue);
});

app.MapPost("/api/v1/small-model/plan/action-queue/compile", (SmallModelPlanEnvelope request, StateStore store, ActionQueueCompiler compiler, IStrategyCommitmentRepository commitmentRepository) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var read = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
    var queue = compiler.Compile(request, snapshot, read.Ledger, read);
    store.ActionQueues[queue.QueueId] = queue;
    store.AppendAudit("PlanActionQueueCompiled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(queue);
});

app.MapPost("/api/v1/mock-model/small-model-action", (MockModelActionRequest request, StateStore store, MockSmallModelPolicy policy) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var output = policy.Generate(snapshot, request.Goal ?? string.Empty, request.ExecutionMode ?? "training_singleplayer");
    store.AppendAudit("MockSmallModelActionGenerated", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(output);
});

app.MapPost("/api/v1/planner/options/availability", (OptionAvailabilityRequest request, StateStore store, CandidateOptionAvailabilityEvaluator evaluator, IStrategyCommitmentRepository commitmentRepository) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    if (request.RefreshTeacherTrade)
    {
        if (request.RefreshTeacherGift || request.StateHash != snapshot.StateHash || request.CandidateOptionIds.Length != 0 ||
            request.Candidates is not [{ OptionId: "economy.ship_items" or "economy.sell_items" }])
            return Results.UnprocessableEntity(new { detail = "teacher trade refresh requires one locked option and matching snapshot" });
        var read = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
        var refreshed = evaluator.RefreshTeacherTrade(snapshot, request.Candidates[0], read);
        store.AppendAudit("OptionAvailabilityEvaluated", snapshot.GameTick, snapshot.StateHash);
        return Results.Ok(refreshed);
    }
    if (request.RefreshTeacherGift)
    {
        if (request.StateHash != snapshot.StateHash || request.CandidateOptionIds.Length != 0 ||
            request.Candidates is not [{ OptionId: "social.gift_npc" or "quest.advance" }])
            return Results.UnprocessableEntity(new { detail = "teacher gift refresh requires one locked option and matching snapshot" });
        var read = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
        var refreshed = evaluator.RefreshTeacherGift(snapshot, request.Candidates[0], read);
        store.AppendAudit("OptionAvailabilityEvaluated", snapshot.GameTick, snapshot.StateHash);
        return Results.Ok(refreshed);
    }
    var current = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
    var availability = request.Candidates.Length > 0
        ? evaluator.Evaluate(snapshot, request.Candidates, request.IncludeExecutorCalibrationOptions, current.Ledger, current)
        : evaluator.Evaluate(snapshot, request.CandidateOptionIds, request.IncludeExecutorCalibrationOptions, current.Ledger, current);
    store.AppendAudit("OptionAvailabilityEvaluated", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(availability);
});

app.MapGet("/api/v1/action-queues/{queueId}", (string queueId, StateStore store) =>
    store.ActionQueues.TryGetValue(queueId, out var queue)
        ? Results.Ok(queue)
        : Results.NotFound(new { detail = "queue not found" }));

app.MapActionQueueDispatchReadinessEndpoints();

app.MapPost("/api/v1/action-queues/{queueId}/execute", (string queueId, StateStore store, IExecutorPort executor) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    var result = executor.Execute(queue);
    store.ExecutionResults[result.QueueId] = result;
    store.AppendAudit("ActionQueueExecutionAttempted", store.LatestSnapshot()?.GameTick ?? 0, queue.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/action-queues/{queueId}/execute-training-sandbox", (string queueId, StateStore store, TrainingSandboxExecutorPort executor) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    var result = executor.Execute(queue);
    store.ExecutionResults[result.QueueId] = result;
    store.AppendAudit("TrainingSandboxExecutionAttempted", store.LatestSnapshot()?.GameTick ?? 0, queue.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/action-queues/{queueId}/simulate-training-transition", (string queueId, StateStore store, WorldModelProjector projector, TrainingStateTransitionSimulator simulator) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    if (!store.Snapshots.TryGetValue(queue.StateHash, out var snapshot))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var model = projector.Project(snapshot, queue.GoalId, "training");
    var result = simulator.Simulate(model, queue);
    store.AppendAudit("TrainingTransitionSimulated", snapshot.GameTick, queue.StateHash);
    return Results.Ok(result);
});

app.MapGet("/api/v1/action-queues/{queueId}/time-budget", (string queueId, StateStore store, WorldModelProjector projector, TimeBudgetValidator validator) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    if (!store.Snapshots.TryGetValue(queue.StateHash, out var snapshot))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var model = projector.Project(snapshot, queue.GoalId, "training");
    return Results.Ok(validator.Validate(model, queue));
});

app.MapGet("/api/v1/action-queues/{queueId}/training-episode", (string queueId, StateStore store, WorldModelProjector projector, TimeBudgetValidator timeBudgetValidator, TrainingStateTransitionSimulator simulator, TrainingEpisodeAdapter adapter) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    if (!store.Snapshots.TryGetValue(queue.StateHash, out var snapshot))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var model = projector.Project(snapshot, queue.GoalId, "training");
    var timeBudget = timeBudgetValidator.Validate(model, queue);
    var transition = simulator.Simulate(model, queue);
    return Results.Ok(adapter.Build(queue, timeBudget, transition));
});

app.MapGet("/api/v1/action-queues/{queueId}/training-feature-row", (string queueId, StateStore store, WorldModelProjector projector, TimeBudgetValidator timeBudgetValidator, TrainingStateTransitionSimulator simulator, TrainingEpisodeAdapter adapter, TrainingFeatureRowExporter exporter) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    if (!store.Snapshots.TryGetValue(queue.StateHash, out var snapshot))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var model = projector.Project(snapshot, queue.GoalId, "training");
    var timeBudget = timeBudgetValidator.Validate(model, queue);
    var transition = simulator.Simulate(model, queue);
    var episode = adapter.Build(queue, timeBudget, transition);
    return Results.Ok(exporter.Build(model, episode));
});

app.MapPost("/api/v1/action-queues/{queueId}/training-feature-row/append", (string queueId, TrainingDatasetRequest? request, StateStore store, WorldModelProjector projector, TimeBudgetValidator timeBudgetValidator, TrainingStateTransitionSimulator simulator, TrainingEpisodeAdapter adapter, TrainingFeatureRowExporter exporter, JsonlTrainingDatasetWriter writer) =>
{
    if (!store.ActionQueues.TryGetValue(queueId, out var queue))
    {
        return Results.NotFound(new { detail = "queue not found" });
    }

    if (!store.Snapshots.TryGetValue(queue.StateHash, out var snapshot))
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var model = projector.Project(snapshot, queue.GoalId, "training");
    var timeBudget = timeBudgetValidator.Validate(model, queue);
    var transition = simulator.Simulate(model, queue);
    var episode = adapter.Build(queue, timeBudget, transition);
    var row = exporter.Build(model, episode);
    var datasetPath = DatasetPathResolver.Resolve(request?.DatasetPath);
    var result = writer.Append(datasetPath, row);
    store.AppendAudit("TrainingFeatureRowAppended", snapshot.GameTick, queue.StateHash);
    return Results.Ok(result);
});

app.MapPost("/api/v1/training/baseline/train", (TrainingDatasetRequest? request, BaselineFeatureRowTrainer trainer) =>
{
    var datasetPath = DatasetPathResolver.Resolve(request?.DatasetPath);
    return Results.Ok(trainer.Train(datasetPath));
});

app.MapPost("/api/v1/training/structured/train", (
    StructuredPolicyTrainingRequest request,
    StructuredPolicyTrainer trainer) =>
{
    try
    {
        return Results.Ok(trainer.Train(
            request.DatasetManifestPath,
            request.CheckpointPath,
            request.Hyperparameters,
            request.InitializationCheckpointPath));
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
    {
        return Results.BadRequest(new { detail = ex.Message });
    }
});

app.MapPost("/api/v1/training/session/prepare", (TrainingLaunchRequest request, StardewTrainingSessionLauncher launcher) =>
    Results.Ok(launcher.Prepare(request)));

app.MapPost("/api/v1/training/session/launch", (TrainingLaunchRequest request, StardewTrainingSessionLauncher launcher) =>
    Results.Ok(launcher.Launch(request)));

app.MapGet("/api/v1/training/session/ready-probe", async (
    HttpRequest request,
    StateStore store,
    TrainingReadyProbe probe,
    HttpClient healthClient,
    CancellationToken cancellationToken) =>
{
    var manifestPath = request.Query.TryGetValue("manifest_path", out var value) ? value.ToString() : null;
    var productExecutorReachable = await ProbeProductExecutorAsync(
        manifestPath,
        healthClient,
        cancellationToken);
    var snapshot = store.LatestSnapshot();
    return Results.Ok(probe.Check(
        snapshot,
        snapshot is not null,
        manifestPath,
        productExecutorReachable));
});

app.MapPost("/api/v1/training/baseline/predict", (BaselinePredictionRequest request, BaselineFeatureRowTrainer trainer, BaselineOptionRanker ranker) =>
{
    var report = request.TrainingReport;
    if (report is null)
    {
        var datasetPath = DatasetPathResolver.Resolve(request.DatasetPath);
        report = trainer.Train(datasetPath);
    }

    return Results.Ok(ranker.Rank(report, request.CandidateOptionIds));
});

app.MapGet("/api/v1/planner/students", (ExperimentalStudents students) => Results.Ok(students.Catalog()));
app.MapPost("/api/v1/planner/students/release", async (ExperimentalStudents students, CancellationToken cancellation) =>
{
    await students.ReleaseAsync(cancellation);
    return Results.NoContent();
});

app.MapPost("/api/v1/planner/baseline/rank-options", async (BaselinePredictionRequest request, StateStore store, BaselineFeatureRowTrainer trainer, BaselineOptionRanker ranker, EventCandidateRanker eventCandidateRanker, CandidateOptionAvailabilityEvaluator availabilityEvaluator, PolicyTrainingAdmissionFilter policyTrainingAdmissionFilter, GrandpaDailySubgoalResolver goalResolver, IStrategyCommitmentRepository commitmentRepository, WorldModelProjector worldModelProjector, PolicyStateFeatureProjector stateFeatureProjector, StructuredPolicyCheckpointStore checkpointStore, StructuredPolicyRanker structuredRanker, ExperimentalStudents students, CancellationToken cancellation) =>
{
    var excludedDirections = request.ExcludedDirectionIds ?? Array.Empty<string>();
    if (excludedDirections.Distinct(StringComparer.Ordinal).Count() != excludedDirections.Length ||
        excludedDirections.Any(id => !GrandpaDirectionCatalog.Entries.Any(entry => entry.DirectionId == id)) ||
        excludedDirections.Length > 0 && (!GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(request.GoalId) ||
            string.IsNullOrWhiteSpace(request.StateHash)))
        return Results.BadRequest(new { detail = "excluded_direction_ids requires distinct registered directions and a Grandpa maximum-score goal." });
    var useStructuredPolicy = !string.IsNullOrWhiteSpace(request.PolicyCheckpointPath);
    if (request.RequireStructuredPolicy && !useStructuredPolicy)
        return Results.BadRequest(new { detail = "A structured policy checkpoint is required but policy_checkpoint_path is missing." });

    var studentId = request.ExperimentalStudentId;
    var experimental = studentId is not null && studentId != "default";
    if (experimental && useStructuredPolicy)
        return Results.BadRequest(new { detail = "Select either a checkpoint or an experimental student." });
    var studentSource = experimental ? students.Source(studentId!) : null;
    if (experimental && studentSource is null)
        return Results.BadRequest(new { detail = "Experimental student is disabled or unknown." });
    if (studentId == "default")
        await students.ReleaseAsync(cancellation);
    useStructuredPolicy |= experimental;

    var report = request.TrainingReport;
    if (report is null)
    {
        if (useStructuredPolicy)
            report = new BaselineTrainingReport();
        else
        {
            var datasetPath = DatasetPathResolver.Resolve(request.DatasetPath);
            report = trainer.Train(datasetPath);
        }
    }

    if (string.IsNullOrWhiteSpace(request.StateHash))
    {
        if (request.PriorityStoryEventInterrupt)
            return Results.UnprocessableEntity(new { detail = "native story interrupt requires a matching singleplayer snapshot" });
        if (useStructuredPolicy)
            return Results.BadRequest(new { detail = "Structured policy ranking requires state_hash." });
        return Results.Ok(ranker.Rank(report, request.CandidateOptionIds));
    }

    var snapshot = experimental ? store.LatestSnapshot() : store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();
    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }
    if (excludedDirections.Length > 0 && snapshot.StateHash != request.StateHash)
        return Results.UnprocessableEntity(new { detail = "direction reselection requires the original matching snapshot" });

    if (experimental && snapshot.StateHash != request.StateHash)
        return Results.Conflict(new { detail = "Experimental ranking requires the latest snapshot." });
    // Forced control actions must never wait for a model.
    if (experimental && (request.PriorityStoryEventInterrupt || CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot)))
    {
        useStructuredPolicy = false;
        studentSource = null;
    }

    var commitmentRead = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
    var commitmentLedger = commitmentRead.Ledger;
    if (request.Candidates.Length > 0 &&
        request.AdditionalCandidates.Length > 0)
    {
        return Results.BadRequest(new
        {
            detail = "candidates and additional_candidates are mutually exclusive"
        });
    }
    var autonomousCandidateOptionIds = useStructuredPolicy &&
        request.CandidateOptionIds.Length == 0
            ? policyTrainingAdmissionFilter.ForSnapshot(snapshot).FilterOptionIds(
                    availabilityEvaluator.DefaultAutonomousRuntimeOptionIds())
                .Append("recovery.stabilize_day")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(optionId => optionId, StringComparer.Ordinal)
                .ToArray()
            : request.CandidateOptionIds;
    if (request.PriorityStoryEventInterrupt && (snapshot.StateHash != request.StateHash ||
        request.ExecutionMode != ExecutionTargetProfiles.TrainingSingleplayer ||
        request.CandidateOptionIds is not ["story.advance_event"] ||
        request.Candidates.Length != 0 || request.AdditionalCandidates.Length != 0))
        return Results.UnprocessableEntity(new { detail = "native story interrupt requires a matching singleplayer snapshot and only story.advance_event" });
    var baselineTeacher = !useStructuredPolicy &&
        request.StateHash == snapshot.StateHash &&
        request.ExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer &&
        GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(request.GoalId);
    var prepareTeacherSupport = request.PrepareGrandpaPrerequisites && baselineTeacher;
    if (request.LocalWorkSuppressions is { Length: > 0 } day &&
        (!baselineTeacher || !(prepareTeacherSupport || request.ProtectProductionStock) ||
         request.PriorityStoryEventInterrupt || request.CandidateOptionIds.Length != 0 ||
         request.Candidates.Length != 0 || request.AdditionalCandidates.Length != 0 ||
         day.Any(row => !DailyObjectiveFilter.ValidSuppression(row))))
        return Results.BadRequest(new { detail = "local work suppressions require current autonomous Teacher decisions" });
    var plannedTeacher = request.PlanDayClose && !useStructuredPolicy && !request.PriorityStoryEventInterrupt &&
        request.ExecutionMode == ExecutionTargetProfiles.TrainingSingleplayer &&
        request.StateHash == snapshot.StateHash && GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(request.GoalId);
    var planDayClose = plannedTeacher &&
        (request.CandidateOptionIds.Length == 0 ||
            request.CandidateOptionIds is ["farm.maintain_crops"] or ["rewards.claim_starter_gift"]) &&
        request.Candidates.Length == 0 && request.AdditionalCandidates.Length == 0;
    var availability = request.PriorityStoryEventInterrupt
        ? availabilityEvaluator.Evaluate(snapshot, request.CandidateOptionIds, commitmentLedger: commitmentLedger)
        : plannedTeacher && request.Candidates is [{ OptionId: "recovery.stabilize_day" } save] &&
            save.Parameters.Any(p => p.Name == "control_plane.native_save_boundary" && p.Value == "true")
        ? availabilityEvaluator.Evaluate(snapshot, request.Candidates, commitmentLedger: commitmentLedger)
        : CandidateOptionAvailabilityEvaluator.RequiresExclusiveRecovery(snapshot, planDayClose)
        ? availabilityEvaluator.Evaluate(
            snapshot,
            new[] { "recovery.stabilize_day" },
            commitmentLedger: commitmentLedger)
        : request.Candidates.Length > 0
            ? availabilityEvaluator.Evaluate(snapshot, request.Candidates, commitmentLedger: commitmentLedger, commitmentRead: commitmentRead)
            : request.AdditionalCandidates.Length > 0
                ? availabilityEvaluator.Evaluate(
                    snapshot,
                    (autonomousCandidateOptionIds.Length > 0
                        ? autonomousCandidateOptionIds
                        : availabilityEvaluator.DefaultAutonomousRuntimeOptionIds())
                    .Where(optionId => !request.AdditionalCandidates.Any(
                        candidate => string.Equals(
                            candidate.OptionId,
                            optionId,
                            StringComparison.Ordinal)))
                    .Select(optionId => new OptionAvailabilityCandidate
                    {
                        OptionId = optionId
                    })
                    .Concat(request.AdditionalCandidates)
                    .ToArray(),
                    commitmentLedger: commitmentLedger, commitmentRead: commitmentRead)
            : availabilityEvaluator.EvaluateForAutonomousRuntimePlanning(
                snapshot,
                autonomousCandidateOptionIds,
                commitmentLedger,
                prepareSkullKey: prepareTeacherSupport && !excludedDirections.Contains("obtain_skull_key"),
                prepareStorage: prepareTeacherSupport,
                protectProductionStock: prepareTeacherSupport || baselineTeacher && request.ProtectProductionStock,
                commitmentRead: commitmentRead,
                prepareLocalPlanting: prepareTeacherSupport, planDayClose: planDayClose,
                prepareCurrentContacts: prepareTeacherSupport && planDayClose,
                prepareLocalHarvest: prepareTeacherSupport && planDayClose);
    var rankedCandidates = request.IncludeBlockedOptions
        ? availability.Options.Select(option => option.OptionId).ToArray()
        : availability.Options.Where(option => option.Available)
            .Select(option => option.OptionId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    var broadRankedEventCandidates = eventCandidateRanker.Rank(
        report,
        availability,
        request.GoalId);
    FriendshipPolicyInputProjector? friendshipInputs = null;
    string? friendshipInputError = null;
    if (useStructuredPolicy && request.GoalId is (FriendshipPolicyInputProjector.GoalId or "grandpa.maximum_21") &&
        !string.IsNullOrWhiteSpace(request.RouteTimingCalibrationJson))
    {
        try
        {
            friendshipInputs = new FriendshipPolicyInputProjector(snapshot, request.RouteTimingCalibrationJson);
            broadRankedEventCandidates = friendshipInputs.CertifyCurrentCandidates(broadRankedEventCandidates);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or JsonException)
        {
            if (request.GoalId == FriendshipPolicyInputProjector.GoalId)
                return Results.BadRequest(new { detail = exception.Message });
            friendshipInputError = exception.Message;
        }
    }
    var detailedGoalResolution = goalResolver.ResolveWithBinding(
        snapshot,
        request.GoalId,
        broadRankedEventCandidates,
        excludedDirections,
        commitmentLedger,
        compareInitialProduction: prepareTeacherSupport && request.CandidateOptionIds.Length == 0 &&
            request.Candidates.Length == 0 && request.AdditionalCandidates.Length == 0, planDayClose: planDayClose,
        currentRead: commitmentRead, localWorkSuppressions: request.LocalWorkSuppressions,
        reviewSuppressedIncome: request.ReviewSuppressedIncome);
    var goalResolution = detailedGoalResolution.GoalResolution;
    var effectiveGoalId = string.IsNullOrWhiteSpace(
        goalResolution.EffectiveGoalId)
            ? request.GoalId
            : goalResolution.EffectiveGoalId;
    var rankedEventCandidates = string.Equals(
        effectiveGoalId,
        request.GoalId,
        StringComparison.Ordinal)
            ? broadRankedEventCandidates
            : eventCandidateRanker.Rank(
                report,
                availability,
                effectiveGoalId);
    if (effectiveGoalId == FriendshipPolicyInputProjector.GoalId && friendshipInputs is not null &&
        effectiveGoalId != request.GoalId)
        rankedEventCandidates = friendshipInputs.CertifyCurrentCandidates(rankedEventCandidates);
    rankedEventCandidates = goalResolver.ApplyBindingProvenance(
        rankedEventCandidates,
        detailedGoalResolution);

    StructuredPolicyCheckpointEnvelope? checkpoint = null;
    if (useStructuredPolicy)
    {
        try
        {
            if (!experimental)
                checkpoint = checkpointStore.Load(request.PolicyCheckpointPath!);
            var worldModel = worldModelProjector.Project(
                snapshot,
                effectiveGoalId,
                string.IsNullOrWhiteSpace(request.ExecutionMode)
                    ? "training_singleplayer"
                    : request.ExecutionMode);
            if (effectiveGoalId == FriendshipPolicyInputProjector.GoalId)
            {
                if (friendshipInputError is not null)
                    throw new InvalidOperationException(friendshipInputError);
                if (string.IsNullOrWhiteSpace(request.RouteTimingCalibrationJson))
                    throw new InvalidOperationException("Friendship structured policy requires an explicit compatible route timing calibration.");
                friendshipInputs ??= new FriendshipPolicyInputProjector(snapshot, request.RouteTimingCalibrationJson);
                rankedEventCandidates = friendshipInputs.ProjectCandidates(rankedEventCandidates);
            }
            if (effectiveGoalId == MarriagePolicyInputProjector.GoalId)
                rankedEventCandidates = new MarriagePolicyInputProjector(snapshot, request.RouteTimingCalibrationJson)
                    .ProjectCandidates(rankedEventCandidates);
            var museumInputs = effectiveGoalId == MuseumPolicyInputProjector.GoalId ? new MuseumPolicyInputProjector(snapshot) : null;
            if (museumInputs is not null)
                rankedEventCandidates = museumInputs.ProjectCandidates(rankedEventCandidates);
            var features = museumInputs?.ProjectState(stateFeatureProjector.Project(worldModel))
                ?? stateFeatureProjector.Project(worldModel, snapshot);
            rankedEventCandidates = studentSource is null
                ? structuredRanker.Rank(checkpoint!, features, rankedEventCandidates, snapshot)
                : await structuredRanker.RankExperimentalAsync(studentSource, features, rankedEventCandidates, snapshot,
                    actions => students.ScoreAsync(studentId!, effectiveGoalId, actions, cancellation));
            if (experimental && !ReferenceEquals(snapshot, store.LatestSnapshot()))
                return Results.Conflict(new { detail = "Snapshot changed during student inference." });
        }
        catch (OperationCanceledException) when (experimental && !cancellation.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
        }
        catch (NotSupportedException) when (experimental)
        {
            return Results.UnprocessableEntity(new { detail = "Student does not cover this goal or candidate set." });
        }
        catch (Exception ex) when (experimental && ex is IOException or JsonException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            return Results.Problem(statusCode: 502, detail: "Experimental student transport or reply failed.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or JsonException)
        {
            return Results.BadRequest(new { detail = ex.Message });
        }
    }

    return Results.Ok(new AvailabilityAwarePolicyPredictionEnvelope
    {
        Prediction = studentSource is not null
            ? structuredRanker.Summarize(studentSource, rankedEventCandidates, "experimental_student")
            : checkpoint is not null
                ? structuredRanker.Summarize(checkpoint, rankedEventCandidates)
                : rankedCandidates.Length == 0
                    ? new PolicyPredictionEnvelope()
                    : ranker.Rank(report, rankedCandidates, snapshot),
        Availability = availability,
        RankedEventCandidates = rankedEventCandidates,
        GoalResolution = goalResolution
    });
});

app.MapPost("/api/v1/planner/daily-plan/compile", (DailyPlanCompileRequest request, StateStore store, DailyPlanCompiler dailyPlanCompiler, ActionQueueCompiler actionQueueCompiler, IStrategyCommitmentRepository commitmentRepository) =>
{
    var snapshot = !string.IsNullOrWhiteSpace(request.StateHash) && store.Snapshots.TryGetValue(request.StateHash, out var selected)
        ? selected
        : store.LatestSnapshot();
    var jointTime = request.UseJointCalendar && snapshot is not null
        ? StardewAI.Core.Infrastructure.SnapshotGameClockBudgetReader.CurrentTime(snapshot) : null;
    if (request.UseJointCalendar && (snapshot is null || snapshot.StateHash != request.StateHash || !jointTime.HasValue))
        return Results.UnprocessableEntity(new { detail = "joint calendar requires a matching snapshot with a readable native game clock" });
    if (request.RequiredCandidateIds is { Length: > 0 } && !request.UseJointCalendar)
        return Results.UnprocessableEntity(new { detail = "required candidates require explicit joint calendar mode" });
    if (request.PrimaryCandidateIds is not null && !request.UseJointCalendar)
        return Results.UnprocessableEntity(new { detail = "primary candidates require explicit joint calendar mode" });
    if (request.PriorityStoryEventInterrupt && (snapshot is null || snapshot.StateHash != request.StateHash ||
        request.ExecutionMode != ExecutionTargetProfiles.TrainingSingleplayer || !request.CompileActionQueue ||
        request.RequiredCandidateIds is not null || request.PrimaryCandidateIds is not null))
        return Results.UnprocessableEntity(new { detail = "native story interrupt requires a matching singleplayer snapshot, an action queue, and no scheduled work" });
    if (request.PlanDayClose && (!request.UseJointCalendar || request.PriorityStoryEventInterrupt ||
        request.ExecutionMode != ExecutionTargetProfiles.TrainingSingleplayer))
        return Results.UnprocessableEntity(new { detail = "planned close requires a single-player joint day" });
    var availableMinutes = request.PlanDayClose && jointTime.HasValue
        ? PlannedDayClose.AvailableMinutes(jointTime.Value, request.RankedEventCandidates)
        : jointTime.HasValue
        ? DailyPlanBudgetReader.AvailablePlanMinutes(jointTime.Value, request.RankedEventCandidates)
        : DailyPlanBudgetReader.AvailablePlanMinutes(snapshot, request.RankedEventCandidates);
    var energyBudget = request.UseJointCalendar ? DailyPlanBudgetReader.JointEnergyBudget(snapshot)
        : DailyPlanBudgetReader.ReadSnapshotInt(snapshot, "player", "energy");
    if (request.UseJointCalendar && !energyBudget.HasValue)
        return Results.UnprocessableEntity(new { detail = "joint calendar requires readable native energy" });
    SmallModelPlanEnvelope plan;
    try
    {
        if (request.PriorityStoryEventInterrupt)
            plan = dailyPlanCompiler.CompileNativeStoryInterrupt(request.RankedEventCandidates, request.StateHash,
                request.GoalId, availableMinutes, energyBudget);
        else if (request.UseJointCalendar)
        {
            var currentRead = request.PlanDayClose || request.RankedEventCandidates.Any(c =>
                c.Kind == "load_machine_input_tile" || c.Parameters?.Any(p => p.Name == TeacherBundleTrade.Marker) == true)
                ? new StrategyCommitmentRead(snapshot!, commitmentRepository.Get) : null;
            plan = dailyPlanCompiler.CompileJointRequest(request, snapshot!, jointTime!.Value, availableMinutes, energyBudget,
                currentRead?.Ledger, currentRead);
        }
        else plan = dailyPlanCompiler.Compile(
            request.RankedEventCandidates,
            request.StateHash,
            string.IsNullOrWhiteSpace(request.GoalId) ? "daily.closed_loop" : request.GoalId,
            string.IsNullOrWhiteSpace(request.ExecutionMode) ? "training_singleplayer" : request.ExecutionMode,
            request.MaxCandidates <= 0 ? 4 : request.MaxCandidates,
            availableMinutes,
            energyBudget);
    }
    catch (ArgumentException error) when (request.UseJointCalendar || request.PriorityStoryEventInterrupt)
    {
        return Results.UnprocessableEntity(new { detail = error.Message });
    }

    if (!request.CompileActionQueue)
    {
        return Results.Ok(new
        {
            schema_version = "daily_plan_compile_response.v1",
            plan,
            action_queue = (ActionQueueEnvelope?)null
        });
    }

    if (snapshot is null)
    {
        return Results.NotFound(new { detail = "no matching snapshot available" });
    }

    var relocationBinding =
        MachineRelocationIntentPlanBinder.Bind(
            plan,
            snapshot,
            commitmentRepository);
    if (relocationBinding is not null &&
        (!relocationBinding.Accepted ||
         relocationBinding.Ledger is null))
    {
        return Results.UnprocessableEntity(new
        {
            detail = "machine relocation intent binding rejected",
            errors = relocationBinding.Errors
        });
    }
    var queueRead = relocationBinding?.Ledger is null
        ? new StrategyCommitmentRead(snapshot, commitmentRepository.Get) : null;
    var commitmentLedger = relocationBinding?.Ledger ?? queueRead!.Ledger;
    var supportBinding =
        MachineSupportIntentPlanBinder.Bind(
            plan,
            snapshot,
            commitmentRepository);
    if (supportBinding is not null &&
        (!supportBinding.Accepted ||
         supportBinding.Ledger is null))
    {
        return Results.UnprocessableEntity(new
        {
            detail = "machine support intent binding rejected",
            errors = supportBinding.Errors
        });
    }
    commitmentLedger = supportBinding?.Ledger ??
        commitmentLedger;
    var rainTotemMaterialBinding =
        RainTotemMaterialReservationPlanBinder.Bind(
            plan,
            snapshot,
            commitmentRepository);
    if (rainTotemMaterialBinding is not null &&
        (!rainTotemMaterialBinding.Accepted ||
         rainTotemMaterialBinding.Ledger is null))
    {
        return Results.UnprocessableEntity(new
        {
            detail = "rain totem material reservation binding rejected",
            errors = rainTotemMaterialBinding.Errors
        });
    }
    commitmentLedger = rainTotemMaterialBinding?.Ledger ??
        commitmentLedger;
    var actionQueue = actionQueueCompiler.Compile(
        plan,
        snapshot,
        commitmentLedger,
        supportBinding?.Ledger is null && rainTotemMaterialBinding?.Ledger is null ? queueRead : null);
    store.ActionQueues[actionQueue.QueueId] = actionQueue;
    store.AppendAudit("DailyPlanActionQueueCompiled", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(new
    {
        schema_version = "daily_plan_compile_response.v1",
        plan,
        action_queue = actionQueue
    });
});

app.MapPost("/api/v1/planner/grandpa-direction-binding/bind", (GrandpaDirectionBindingRequest request, StateStore store, GrandpaDirectionDailyCandidateBinding binding, IStrategyCommitmentRepository commitmentRepository) =>
{
    if (string.IsNullOrWhiteSpace(request.StateHash))
    {
        return Results.UnprocessableEntity(new { detail = "state_hash is required" });
    }

    if (string.IsNullOrWhiteSpace(request.DirectionId))
    {
        return Results.UnprocessableEntity(new { detail = "direction_id is required" });
    }

    if (!store.Snapshots.TryGetValue(request.StateHash, out var snapshot) || snapshot is null)
    {
        return Results.UnprocessableEntity(new { detail = "state_hash does not match an ingested snapshot" });
    }

    var read = new StrategyCommitmentRead(snapshot, commitmentRepository.Get);
    var result = binding.Bind(request, snapshot, read.Ledger, read);
    store.AppendAudit("GrandpaDirectionBound", snapshot.GameTick, snapshot.StateHash);
    return Results.Ok(result);
});

app.MapGet("/api/v1/action-compiler/check", (StateStore store, PlanningPreviewCompiler compiler) =>
{
    var latest = store.LatestSnapshot();
    if (latest is null)
    {
        return Results.Ok(new { status = "blocked", reason = "no_snapshots_ingested", compiler_loaded = true });
    }

    var preview = compiler.Compile(latest, "stabilize current day", "recovery");
    return Results.Ok(new
    {
        status = "ok",
        compiler_loaded = true,
        feasibility = preview.Feasibility,
        execution_permission = preview.ExecutionPermission,
        preview_only = preview.PreviewOnly,
        state_hash = latest.StateHash
    });
});

app.Run();

static async Task<bool> ProbeProductExecutorAsync(
    string? manifestPath,
    HttpClient client,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        return false;
    try
    {
        var manifest = JsonSerializer.Deserialize<TrainingRunManifest>(
            await File.ReadAllTextAsync(manifestPath, cancellationToken),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (manifest is null ||
            !string.Equals(
                manifest.Mode,
                TrainingSessionMode.FormalProductTraining,
                StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Uri.TryCreate(manifest.ProductExecutorUrl, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            !baseUri.IsLoopback)
            return false;
        using var response = await client.GetAsync(
            new Uri(baseUri.ToString().TrimEnd('/') + "/health"),
            cancellationToken);
        return response.IsSuccessStatusCode;
    }
    catch (Exception ex) when (ex is IOException or JsonException or HttpRequestException or TaskCanceledException)
    {
        return false;
    }
}

public sealed class CompileRequest
{
    [JsonPropertyName("goal")]
    public string? Goal { get; set; }

    [JsonPropertyName("mode")]
    public string? Mode { get; set; }

    [JsonPropertyName("state_hash")]
    public string? StateHash { get; set; }
}

public sealed class MockModelActionRequest
{
    [JsonPropertyName("goal")]
    public string? Goal { get; set; }

    [JsonPropertyName("state_hash")]
    public string? StateHash { get; set; }

    [JsonPropertyName("execution_mode")]
    public string? ExecutionMode { get; set; }
}

public sealed class TrainingDatasetRequest
{
    [JsonPropertyName("dataset_path")]
    public string? DatasetPath { get; set; }
}

public static class DatasetPathResolver
{
    private const string DefaultIsolatedDatasetPath = @"E:\StardewAITraining\datasets\training-feature-rows.jsonl";

    public static string Resolve(string? requestedPath)
    {
        if (!string.IsNullOrWhiteSpace(requestedPath))
        {
            return Path.GetFullPath(requestedPath);
        }

        if (Directory.Exists(Path.GetPathRoot(DefaultIsolatedDatasetPath)))
        {
            return DefaultIsolatedDatasetPath;
        }

        return Path.Combine(AppContext.BaseDirectory, "datasets", "training-feature-rows.jsonl");
    }
}

public sealed class StateStore
{
    private const int MaxRetainedSnapshots = 2;
    private readonly object snapshotGate = new();
    private readonly Queue<string> snapshotOrder = new();

    public Dictionary<string, SnapshotEnvelope> Snapshots { get; } = new Dictionary<string, SnapshotEnvelope>();
    public List<GameEvent> Events { get; } = new List<GameEvent>();
    public Dictionary<string, Capability> Capabilities { get; } = new Dictionary<string, Capability>();
    public CapabilityManifest? CapabilityManifest { get; set; }
    public Dictionary<string, RawIngestRecord> RawPayloads { get; } = new Dictionary<string, RawIngestRecord>();
    public List<AuditRecord> Audit { get; } = new List<AuditRecord>();
    public Dictionary<string, ActionQueueEnvelope> ActionQueues { get; } = new Dictionary<string, ActionQueueEnvelope>();
    public Dictionary<string, ExecutionBatchResult> ExecutionResults { get; } = new Dictionary<string, ExecutionBatchResult>();

    public SnapshotEnvelope? LatestSnapshot()
    {
        lock (snapshotGate)
        {
            return Snapshots.Values.OrderByDescending(item => item.GameTick).FirstOrDefault();
        }
    }

    public void PrepareForSnapshotIngest()
    {
        lock (snapshotGate)
        {
            while (snapshotOrder.Count >= MaxRetainedSnapshots)
            {
                RemoveOldestSnapshot();
            }
        }
    }

    public void StoreSnapshot(SnapshotEnvelope snapshot)
    {
        lock (snapshotGate)
        {
            if (!Snapshots.ContainsKey(snapshot.StateHash))
            {
                snapshotOrder.Enqueue(snapshot.StateHash);
            }

            Snapshots[snapshot.StateHash] = snapshot;
            while (snapshotOrder.Count > MaxRetainedSnapshots)
            {
                RemoveOldestSnapshot();
            }
        }
    }

    private void RemoveOldestSnapshot()
    {
        if (!snapshotOrder.TryDequeue(out var stateHash))
        {
            return;
        }

        Snapshots.Remove(stateHash);
        RawPayloads.Remove(stateHash);
    }

    public void AppendAudit(string eventType, long gameTick, string stateHash)
    {
        Audit.Add(new AuditRecord
        {
            EventId = Guid.NewGuid().ToString("N"),
            EventType = eventType,
            GameTick = gameTick,
            StateHash = stateHash
        });
    }
}

public sealed record RawIngestRecord(string PayloadType, string Id, string ReceivedAt, string RawPayload);

public static class SnapshotValidator
{
    private static readonly string[] RequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "mods",
        "farm",
        "current_location",
        "npcs",
        "quests",
        "world_progress",
        "menus",
        "modded_state"
    };

    private static readonly string[] MiningRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "mining"
    };

    private static readonly string[] VolcanoRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "volcano"
    };

    private static readonly string[] FishingRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "farm",
        "current_location",
        "locations",
        "fishing",
        "npcs",
        "quests",
        "world_progress",
        "mods",
        "modded_state"
    };

    private static readonly string[] FishingForecastRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "fishing"
    };

    private static readonly string[] TrainingMachineRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "farm",
        "current_location",
        "locations",
        "npcs",
        "quests",
        "world_progress",
        "mods",
        "modded_state"
    };

    private static readonly string[] TrainingMiningRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "farm",
        "current_location",
        "locations",
        "mining",
        "world_progress"
    };

    private static readonly string[] DailyRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "farm",
        "current_location",
        "locations",
        "npcs",
        "quests",
        "world_progress",
        "mods",
        "modded_state"
    };

    private static readonly string[] RecoveryRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "current_location",
        "locations"
    };

    private static readonly string[] FishingRewardRecoveryRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport"
    };

    private static readonly string[] FarmLayoutRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "farm",
        "current_location",
        "locations"
    };

    private static readonly string[] SocialRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "current_location",
        "locations",
        "npcs",
        "quests",
        "world_progress"
    };

    private static readonly string[] RouteAndShopRequiredDomains =
    {
        "environment",
        "identity",
        "time",
        "player",
        "options",
        "menus",
        "transport",
        "current_location",
        "locations",
        "npcs"
    };

    public static async Task<(List<string> Errors, SnapshotEnvelope? Snapshot)> ValidateAsync(
        Stream rawPayload,
        CancellationToken cancellationToken = default,
        string? profile = null)
    {
        try
        {
            var snapshot = await JsonSerializer.DeserializeAsync<SnapshotEnvelope>(rawPayload, JsonOptions, cancellationToken);
            return (ValidateDeserialized(snapshot, profile), snapshot);
        }
        catch (JsonException ex)
        {
            return (new List<string> { "invalid json: " + ex.Message }, null);
        }
    }

    public static List<string> ValidateRaw(
        string rawPayload,
        out SnapshotEnvelope? snapshot,
        string? profile = null)
    {
        try
        {
            snapshot = JsonSerializer.Deserialize<SnapshotEnvelope>(rawPayload, JsonOptions);
            return ValidateDeserialized(snapshot, profile);
        }
        catch (JsonException ex)
        {
            snapshot = null;
            return new List<string> { "invalid json: " + ex.Message };
        }
    }

    private static List<string> ValidateDeserialized(
        SnapshotEnvelope? snapshot,
        string? profile)
    {
        if (snapshot is null)
        {
            return new List<string> { "snapshot deserialization failed" };
        }

        var errors = Validate(snapshot, profile);
        if (!SnapshotHash.MatchesStateHash(snapshot.State, snapshot.StateHash))
        {
            errors.Add("state_hash mismatch");
        }
        return errors;
    }

    public static List<string> Validate(
        SnapshotEnvelope snapshot,
        string? profile = null)
    {
        var errors = new List<string>();
        if (snapshot.SchemaVersion != "snapshot.v1")
        {
            errors.Add("schema_version must be snapshot.v1");
        }

        if (string.IsNullOrWhiteSpace(snapshot.BridgeVersion))
        {
            errors.Add("bridge_version is required");
        }

        if (string.IsNullOrWhiteSpace(snapshot.RealTimestamp))
        {
            errors.Add("real_timestamp is required");
        }

        if (string.IsNullOrWhiteSpace(snapshot.StateHash))
        {
            errors.Add("state_hash is required");
        }

        var requiredDomains = RequiredDomainsForProfile(profile, errors);
        foreach (var domain in requiredDomains)
        {
            if (!snapshot.State.ContainsKey(domain))
            {
                errors.Add("missing state domain: " + domain);
            }
        }

        foreach (var entry in snapshot.State)
        {
            ValidateTransparentFields(entry.Value, "state." + entry.Key, errors);
        }

        return errors;
    }

    private static string[] RequiredDomainsForProfile(
        string? profile,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(profile) ||
            string.Equals(profile, "full", StringComparison.OrdinalIgnoreCase))
        {
            return RequiredDomains;
        }

        if (string.Equals(profile, "mining", StringComparison.OrdinalIgnoreCase))
        {
            return MiningRequiredDomains;
        }

        if (string.Equals(profile, "volcano", StringComparison.OrdinalIgnoreCase))
        {
            return VolcanoRequiredDomains;
        }

        if (string.Equals(profile, "fishing", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(profile, "collection_teacher", StringComparison.OrdinalIgnoreCase))
        {
            return FishingRequiredDomains;
        }

        if (string.Equals(
                profile,
                "fishing_forecast",
                StringComparison.OrdinalIgnoreCase))
        {
            return FishingForecastRequiredDomains;
        }

        if (string.Equals(
                profile,
                "training_machine",
                StringComparison.OrdinalIgnoreCase))
        {
            return TrainingMachineRequiredDomains;
        }

        if (string.Equals(
                profile,
                "training_mining",
                StringComparison.OrdinalIgnoreCase))
        {
            return TrainingMiningRequiredDomains;
        }

        if (string.Equals(profile, "daily", StringComparison.OrdinalIgnoreCase))
        {
            return DailyRequiredDomains;
        }

        if (string.Equals(
                profile,
                "recovery",
                StringComparison.OrdinalIgnoreCase))
        {
            return RecoveryRequiredDomains;
        }

        if (string.Equals(
                profile,
                "fishing_reward_recovery",
                StringComparison.OrdinalIgnoreCase))
        {
            return FishingRewardRecoveryRequiredDomains;
        }

        if (string.Equals(
                profile,
                "farm_layout",
                StringComparison.OrdinalIgnoreCase))
        {
            return FarmLayoutRequiredDomains;
        }

        if (string.Equals(profile, "route", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(profile, "shop", StringComparison.OrdinalIgnoreCase))
        {
            return RouteAndShopRequiredDomains;
        }

        if (string.Equals(profile, "marriage_teacher", StringComparison.OrdinalIgnoreCase))
        {
            return SocialRequiredDomains.Concat(new[] { "farm" }).ToArray();
        }

        if (string.Equals(profile, "social", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                profile,
                "social_future",
                StringComparison.OrdinalIgnoreCase))
        {
            return SocialRequiredDomains;
        }

        errors.Add("unsupported snapshot profile: " + profile);
        return Array.Empty<string>();
    }

    private static void ValidateTransparentFields(JsonElement element, string path, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(path + " must be an object");
            return;
        }

        if (element.TryGetProperty("status", out _))
        {
            foreach (var required in new[] { "value", "status", "source", "adapter", "read_at_tick", "confidence" })
            {
                if (!element.TryGetProperty(required, out _))
                {
                    errors.Add(path + " missing field envelope key: " + required);
                }
            }

            var status = element.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
            if (!FieldStatus.IsKnown(status))
            {
                errors.Add(path + " has invalid status: " + status);
            }

            var hasValue = element.TryGetProperty("value", out var valueElement) && valueElement.ValueKind != JsonValueKind.Null;
            if (FieldEnvelopeValidator.IsReadableStatus(status) && !hasValue)
            {
                errors.Add(path + " readable status requires non-null value");
            }

            if (!FieldEnvelopeValidator.IsReadableStatus(status) && hasValue)
            {
                errors.Add(path + " non-readable status must not carry a default value");
            }

            if (element.TryGetProperty("confidence", out var confidence) &&
                (!confidence.TryGetDouble(out var confidenceValue) || confidenceValue < 0 || confidenceValue > 1))
            {
                errors.Add(path + " confidence must be between 0 and 1");
            }

            if (status == FieldStatus.Derived && !element.TryGetProperty("derivation", out _))
            {
                errors.Add(path + " derived status requires derivation");
            }

            if ((status == FieldStatus.Unavailable || status == FieldStatus.Stale || status == FieldStatus.Error) &&
                !element.TryGetProperty("reason", out _))
            {
                errors.Add(path + " non-readable status requires reason");
            }

            return;
        }

        foreach (var child in element.EnumerateObject())
        {
            ValidateTransparentFields(child.Value, path + "." + child.Name, errors);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public static class EventValidator
{
    public static List<string> ValidateRaw(string rawPayload, StateStore store, out GameEvent? gameEvent)
    {
        gameEvent = null;
        var errors = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawPayload);
        }
        catch (JsonException ex)
        {
            errors.Add("invalid json: " + ex.Message);
            return errors;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("schema_version", out var schema) || schema.GetString() != "event.v2")
            {
                errors.Add("schema_version must be event.v2");
                return errors;
            }
        }

        gameEvent = JsonSerializer.Deserialize<GameEvent>(rawPayload, JsonOptions);
        if (gameEvent is null)
        {
            errors.Add("event deserialization failed");
            return errors;
        }

        if (string.IsNullOrWhiteSpace(gameEvent.EventId) || string.IsNullOrWhiteSpace(gameEvent.EventType))
        {
            errors.Add("event_id and event_type are required");
        }

        if (gameEvent.ChangedFields.Length == 0 && gameEvent.EventType != "SnapshotPublished")
        {
            errors.Add("changed_fields is required for change events");
        }

        if (string.IsNullOrWhiteSpace(gameEvent.ObservedSnapshotHash))
        {
            errors.Add("observed_snapshot_hash is required");
        }
        else if (gameEvent.ObservedSnapshotHash != "unavailable" &&
            !store.Snapshots.ContainsKey(gameEvent.ObservedSnapshotHash))
        {
            errors.Add("observed_snapshot_hash does not match an ingested snapshot");
        }

        if (gameEvent.EventType == "SnapshotPublished")
        {
            if (gameEvent.SnapshotRelation != "snapshot_published")
            {
                errors.Add("SnapshotPublished requires snapshot_relation=snapshot_published");
            }

            if (string.IsNullOrWhiteSpace(gameEvent.PublishedSnapshotHash) ||
                !store.Snapshots.ContainsKey(gameEvent.PublishedSnapshotHash))
            {
                errors.Add("published_snapshot_hash does not match an ingested snapshot");
            }
        }
        else
        {
            if (gameEvent.SnapshotRelation != "observed_after_snapshot")
            {
                errors.Add("change events require snapshot_relation=observed_after_snapshot");
            }

            if (!string.IsNullOrWhiteSpace(gameEvent.PublishedSnapshotHash))
            {
                errors.Add("change events cannot claim a published_snapshot_hash");
            }
        }

        return errors;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public static class CapabilityValidator
{
    public static List<string> Validate(CapabilityManifest manifest)
    {
        var errors = new List<string>();
        if (manifest.SchemaVersion != "capabilities.v1")
        {
            errors.Add("schema_version must be capabilities.v1");
        }

        if (manifest.PermissionMode != "observer")
        {
            errors.Add("permission_mode must be observer");
        }

        if (manifest.CanExecuteCommands || manifest.CanWriteGameState)
        {
            errors.Add("Phase 1A-2 capabilities must not declare write or execute permission");
        }

        if (manifest.CompatibilityStatus is not ("identity_observed_unverified" or "identity_incomplete"))
        {
            errors.Add("compatibility_status must not claim verification without indexed evidence");
        }

        ValidateBinaryIdentity("game_binary_identity", manifest.GameBinaryIdentity, errors);
        ValidateBinaryIdentity("smapi_binary_identity", manifest.SmapiBinaryIdentity, errors);

        var capabilityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capability in manifest.Capabilities)
        {
            if (string.IsNullOrWhiteSpace(capability.CapabilityId))
            {
                errors.Add("capability_id is required");
            }

            else if (!capabilityIds.Add(capability.CapabilityId))
            {
                errors.Add("duplicate capability_id: " + capability.CapabilityId);
            }

            if (capability.AccessMode == "execute" &&
                capability.Status is not ("disabled" or "blocked"))
            {
                errors.Add(capability.CapabilityId + " execute capability must be blocked");
            }
        }

        return errors;
    }

    private static void ValidateBinaryIdentity(
        string field,
        BinaryIdentity identity,
        ICollection<string> errors)
    {
        if (identity.IdentityStatus == "hash_observed" &&
            (string.IsNullOrWhiteSpace(identity.AssemblyName) ||
             string.IsNullOrWhiteSpace(identity.AssemblyVersion) ||
             !Guid.TryParse(identity.Mvid, out var mvid) ||
             mvid == Guid.Empty ||
             identity.ByteLength is null or <= 0 ||
             identity.Sha256.Length != 64 ||
             identity.Sha256.Any(value => !Uri.IsHexDigit(value))))
        {
            errors.Add(field + " hash_observed identity is incomplete");
        }
    }
}

public static class DailyPlanBudgetReader
{
    public static int? JointEnergyBudget(SnapshotEnvelope? snapshot) => DailyPlanResourceBudget.JointEnergyBudget(snapshot);
    public static int? AvailablePlanMinutes(SnapshotEnvelope? snapshot, IEnumerable<PolicyEventCandidatePrediction> candidates) =>
        DailyPlanResourceBudget.AvailablePlanMinutes(snapshot, candidates);
    public static int AvailablePlanMinutes(int time, IEnumerable<PolicyEventCandidatePrediction> candidates) =>
        DailyPlanResourceBudget.AvailablePlanMinutes(time, candidates);
    public static int? ReadSnapshotInt(SnapshotEnvelope? snapshot, string section, string field) =>
        DailyPlanResourceBudget.ReadSnapshotInt(snapshot, section, field);
}
public partial class Program
{
}
