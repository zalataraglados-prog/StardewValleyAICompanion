using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Training;
using StardewAI.LiveTrainingLoop;

public sealed class LiveTrainingLoopReport
{
    [JsonPropertyName("continue_global_daily_plan_after_crop_teacher_run"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContinueGlobalDailyPlanAfterCropTeacherRun { get; set; }

    [JsonPropertyName("managed_crop_source_provenance_path"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ManagedCropSourceProvenancePath { get; set; }

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "live_training_loop_report.v1";

    [JsonPropertyName("run_id")]
    public string RunId { get; set; } = string.Empty;

    [JsonPropertyName("manifest_path")]
    public string ManifestPath { get; set; } = string.Empty;

    [JsonPropertyName("backend_url")]
    public string BackendUrl { get; set; } = string.Empty;

    [JsonPropertyName("bridge_snapshot_url")]
    public string BridgeSnapshotUrl { get; set; } = string.Empty;

    [JsonPropertyName("execution_snapshot_profile")]
    public string ExecutionSnapshotProfile { get; set; } = string.Empty;

    [JsonPropertyName("snapshot_file")]
    public string SnapshotFile { get; set; } = string.Empty;

    [JsonPropertyName("snapshot_file_profile")]
    public string SnapshotFileProfile { get; set; } = string.Empty;

    [JsonPropertyName("snapshot_artifact_mode")]
    public string SnapshotArtifactMode { get; set; } =
        ContentAddressedJsonArtifactStore.ContentAddressedGzipMode;

    [JsonPropertyName("artifact_retention_mode")]
    public string ArtifactRetentionMode { get; set; } = "rolling";

    [JsonPropertyName("max_persisted_iterations")]
    public int MaxPersistedIterations { get; set; } = 64;

    [JsonPropertyName("dataset_path")]
    public string DatasetPath { get; set; } = string.Empty;

    [JsonPropertyName("progress_log_path")]
    public string ProgressLogPath { get; set; } = string.Empty;

    [JsonPropertyName("snapshot_dir")]
    public string SnapshotDir { get; set; } = string.Empty;

    [JsonPropertyName("golden_walnut_fresh_save_evidence_capture_enabled")]
    public bool GoldenWalnutFreshSaveEvidenceCaptureEnabled { get; set; }

    [JsonPropertyName("golden_walnut_fresh_save_episode_manifest_path")]
    public string GoldenWalnutFreshSaveEpisodeManifestPath { get; set; } = string.Empty;

    [JsonPropertyName("golden_walnut_fresh_save_episode_count")]
    public int GoldenWalnutFreshSaveEpisodeCount { get; set; }

    [JsonPropertyName("golden_walnut_source_schedule_required")]
    public bool GoldenWalnutSourceScheduleRequired { get; set; }

    [JsonPropertyName("golden_walnut_source_milestone_ready")]
    public bool GoldenWalnutSourceMilestoneReady { get; set; }

    [JsonPropertyName("golden_walnut_source_current_total_day")]
    public int GoldenWalnutSourceCurrentTotalDay { get; set; } = -1;

    [JsonPropertyName("golden_walnut_deadline_total_day_exclusive")]
    public int GoldenWalnutDeadlineTotalDayExclusive { get; set; }

    [JsonPropertyName("golden_walnut_source_milestone_blocking_reasons")]
    public string[] GoldenWalnutSourceMilestoneBlockingReasons { get; set; } =
        Array.Empty<string>();

    [JsonPropertyName("golden_walnut_source_schedule_verified")]
    public bool GoldenWalnutSourceScheduleVerified { get; set; }

    [JsonPropertyName("golden_walnut_source_schedule_path")]
    public string GoldenWalnutSourceSchedulePath { get; set; } = string.Empty;

    [JsonPropertyName("golden_walnut_gourmand_continuation_required")]
    public bool GoldenWalnutGourmandContinuationRequired { get; set; }

    [JsonPropertyName("golden_walnut_gourmand_continuation_ready")]
    public bool GoldenWalnutGourmandContinuationReady { get; set; }

    [JsonPropertyName("golden_walnut_gourmand_requests_fulfilled")]
    public int GoldenWalnutGourmandRequestsFulfilled { get; set; } = -1;

    [JsonPropertyName("golden_walnut_gourmand_collected_quantity")]
    public int GoldenWalnutGourmandCollectedQuantity { get; set; }

    [JsonPropertyName("golden_walnut_gourmand_blocking_reasons")]
    public string[] GoldenWalnutGourmandBlockingReasons { get; set; } =
        Array.Empty<string>();

    [JsonPropertyName("golden_walnut_gourmand_continuity_verified")]
    public bool GoldenWalnutGourmandContinuityVerified { get; set; }

    [JsonPropertyName("golden_walnut_gourmand_verified_transition_count")]
    public int GoldenWalnutGourmandVerifiedTransitionCount { get; set; }

    [JsonPropertyName("golden_walnut_gourmand_continuity_receipt_path")]
    public string GoldenWalnutGourmandContinuityReceiptPath { get; set; } =
        string.Empty;

    [JsonPropertyName("golden_walnut_gourmand_continuity_blocking_reasons")]
    public string[] GoldenWalnutGourmandContinuityBlockingReasons { get; set; } =
        Array.Empty<string>();

    [JsonPropertyName("planning_handoff_capture_manifest_path")]
    public string PlanningHandoffCaptureManifestPath { get; set; } =
        string.Empty;

    [JsonPropertyName("planning_handoff_teacher_dispatch_manifest_path")]
    public string PlanningHandoffTeacherDispatchManifestPath { get; set; } =
        string.Empty;

    [JsonPropertyName("planning_handoff_native_run_plan_path")]
    public string PlanningHandoffNativeRunPlanPath { get; set; } =
        string.Empty;

    [JsonPropertyName("crop_teacher_first_day_completed")]
    public bool CropTeacherFirstDayCompleted { get; set; }

    [JsonPropertyName("crop_teacher_first_day_save_verified")]
    public bool CropTeacherFirstDaySaveVerified { get; set; }

    [JsonPropertyName("crop_teacher_run_completed")]
    public bool CropTeacherRunCompleted { get; set; }

    [JsonPropertyName("crop_teacher_replan_required")]
    public bool CropTeacherReplanRequired { get; set; }

    [JsonPropertyName("crop_teacher_replan_reason")]
    public string CropTeacherReplanReason { get; set; } = string.Empty;

    [JsonPropertyName("crop_teacher_replan_count")]
    public int CropTeacherReplanCount { get; set; }

    [JsonPropertyName("crop_teacher_transition_ledger_path")]
    public string CropTeacherTransitionLedgerPath { get; set; } = string.Empty;

    [JsonPropertyName("crop_teacher_harvest_receipt_count")]
    public int CropTeacherHarvestReceiptCount { get; set; }

    [JsonPropertyName("crop_teacher_day_boundary_receipt_count")]
    public int CropTeacherDayBoundaryReceiptCount { get; set; }

    [JsonPropertyName("stage_one_collection_teacher_queue_count")]
    public int StageOneCollectionTeacherQueueCount { get; set; }

    [JsonPropertyName("stage_one_collection_control_queue_count")]
    public int StageOneCollectionControlQueueCount { get; set; }

    [JsonPropertyName("crop_teacher_control_attempts_started")]
    public int CropTeacherControlAttemptsStarted { get; set; }

    [JsonPropertyName("iterations")]
    public int Iterations { get; set; }

    [JsonPropertyName("max_attempts")]
    public int MaxAttempts { get; set; }

    [JsonPropertyName("attempts_started")]
    public int AttemptsStarted { get; set; }

    [JsonPropertyName("rows_appended")]
    public int RowsAppended { get; set; }

    [JsonPropertyName("verified_actions")]
    public int VerifiedActions { get; set; }

    [JsonPropertyName("required_verified_actions")]
    public int RequiredVerifiedActions { get; set; }

    [JsonPropertyName("primary_attempts_started")]
    public int PrimaryAttemptsStarted { get; set; }

    [JsonPropertyName("native_save_boundary_required")]
    public bool NativeSaveBoundaryRequired { get; set; }

    [JsonPropertyName("native_save_boundary_attempts_started")]
    public int NativeSaveBoundaryAttemptsStarted { get; set; }

    [JsonPropertyName("native_save_boundary_verified")]
    public bool NativeSaveBoundaryVerified { get; set; }

    [JsonPropertyName("training_data_transaction_status")]
    public string TrainingDataTransactionStatus { get; set; } = "not_required";

    [JsonPropertyName("training_data_transaction_path")]
    public string TrainingDataTransactionPath { get; set; } = string.Empty;

    [JsonPropertyName("canonical_training_artifacts_updated")]
    public bool CanonicalTrainingArtifactsUpdated { get; set; }

    [JsonPropertyName("native_save_boundary_initial_day_key")]
    public string NativeSaveBoundaryInitialDayKey { get; set; } = string.Empty;

    [JsonPropertyName("native_save_boundary_current_day_key")]
    public string NativeSaveBoundaryCurrentDayKey { get; set; } = string.Empty;

    [JsonPropertyName("native_save_boundary_initial_save_sha256")]
    public string NativeSaveBoundaryInitialSaveSha256 { get; set; } = string.Empty;

    [JsonPropertyName("native_save_boundary_current_save_sha256")]
    public string NativeSaveBoundaryCurrentSaveSha256 { get; set; } = string.Empty;

    [JsonPropertyName("stop_reason")]
    public string StopReason { get; set; } = string.Empty;

    [JsonPropertyName("objective_completed")]
    public bool ObjectiveCompleted { get; set; }

    [JsonPropertyName("active_objective_continuation")]
    public JsonObject? ActiveObjectiveContinuation { get; set; }

    [JsonPropertyName("social_objective_completed")]
    public bool SocialObjectiveCompleted { get; set; }

    [JsonPropertyName("active_social_continuation")]
    public JsonObject? ActiveSocialContinuation { get; set; }

    [JsonPropertyName("last_state_hash")]
    public string LastStateHash { get; set; } = string.Empty;

    [JsonPropertyName("last_queue_id")]
    public string LastQueueId { get; set; } = string.Empty;

    [JsonPropertyName("concurrency")]
    public int Concurrency { get; set; }

    [JsonPropertyName("execution")]
    public string Execution { get; set; } = "disabled";

    [JsonPropertyName("executor_feedback_required")]
    public bool ExecutorFeedbackRequired { get; set; }

    [JsonPropertyName("training_report")]
    public JsonObject? TrainingReport { get; set; }

    [JsonPropertyName("prediction")]
    public JsonObject? Prediction { get; set; }
}
