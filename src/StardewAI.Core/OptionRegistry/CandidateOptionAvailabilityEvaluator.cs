using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private static readonly HashSet<string> ExplicitTargetCandidateIds =
            new(StringComparer.Ordinal)
            {
                "exploration.visit_location"
            };

        private readonly OptionRegistry optionRegistry;
        private readonly Verifier.Verifier verifier;
        private readonly ActionQueueCompiler compiler;
        private readonly int socialCandidateLimit;
        private readonly bool useNativeSinglePlayerScope;
        private readonly IReadOnlyDictionary<string, Func<SnapshotEnvelope, SmallModelActionParameter[], EventCandidate[]>> eventCandidateProviders;
        private readonly SnapshotStateCache<EventCandidate[]>
            routeConnectorCandidatesBySnapshot = new();
        private readonly SnapshotStateCache<
            Dictionary<string, NpcFuturePresenceWindowResolution>>
            ownerServicePresenceBySnapshot = new();
        private static readonly SnapshotStateCache<CurrentRouteDistanceIndex>
            currentRouteDistanceBySnapshot = new();

        internal int RouteConnectorCandidateBuildCount =>
            routeConnectorCandidatesBySnapshot.BuildCount;

        internal int CurrentRouteDistanceBuildCount(
            SnapshotEnvelope snapshot) =>
            currentRouteDistanceBySnapshot.GetBuildCount(snapshot);

        public CandidateOptionAvailabilityEvaluator()
            : this(new OptionRegistry(), new Verifier.Verifier())
        {
        }

        public CandidateOptionAvailabilityEvaluator(OptionRegistry optionRegistry, Verifier.Verifier verifier)
            : this(optionRegistry, verifier, 64)
        {
        }

        private CandidateOptionAvailabilityEvaluator(
            OptionRegistry optionRegistry, Verifier.Verifier verifier, int socialCandidateLimit,
            bool useNativeSinglePlayerScope = true)
        {
            this.optionRegistry = optionRegistry;
            this.verifier = verifier;
            this.socialCandidateLimit = socialCandidateLimit;
            this.useNativeSinglePlayerScope = useNativeSinglePlayerScope;
            compiler = new ActionQueueCompiler(optionRegistry, verifier);
            eventCandidateProviders = CreateEventCandidateProviders();
        }

        public int? SocialCandidateLimit => socialCandidateLimit == int.MaxValue ? null : socialCandidateLimit;

        // Offline comparison needs the complete source; runtime constructors keep their bounded interface.
        public static CandidateOptionAvailabilityEvaluator ForCompleteOfflineSocialComparison() =>
            new(new OptionRegistry(), new Verifier.Verifier(), int.MaxValue);

        // Reproduce the stricter historical projection only when verifying frozen evidence.
        public static CandidateOptionAvailabilityEvaluator ForConservativeEvidenceReplay(bool completeSocialComparison = false) =>
            new(new OptionRegistry(), new Verifier.Verifier(), completeSocialComparison ? int.MaxValue : 64,
                useNativeSinglePlayerScope: false);

        public OptionAvailabilityEnvelope Evaluate(
            SnapshotEnvelope snapshot,
            string[] candidateOptionIds,
            bool includeExecutorCalibrationOptions = false,
            StrategyCommitmentLedger? commitmentLedger = null,
            StrategyCommitmentRead? commitmentRead = null)
        {
            var candidates = candidateOptionIds.Length > 0
                ? candidateOptionIds.Select(optionId => new OptionAvailabilityCandidate { OptionId = optionId }).ToArray()
                : DefaultCandidates(includeExecutorCalibrationOptions);

            return Evaluate(snapshot, candidates, includeExecutorCalibrationOptions, commitmentLedger, commitmentRead);
        }

        public OptionAvailabilityEnvelope EvaluateForAutonomousRuntimePlanning(
            SnapshotEnvelope snapshot,
            string[] candidateOptionIds,
            StrategyCommitmentLedger? commitmentLedger = null,
            bool prepareSkullKey = false,
            bool prepareStorage = false,
            bool protectProductionStock = false,
            StrategyCommitmentRead? commitmentRead = null,
            bool prepareLocalPlanting = false,
            bool planDayClose = false,
            bool prepareCurrentContacts = false,
            bool prepareLocalHarvest = false)
        {
            if (RequiresExclusiveRecovery(snapshot, planDayClose))
            {
                return Evaluate(
                    snapshot,
                    new[] { "recovery.stabilize_day" },
                    commitmentLedger: commitmentLedger);
            }

            if (candidateOptionIds.Length > 0)
            {
                return Evaluate(snapshot, candidateOptionIds, commitmentLedger: commitmentLedger, commitmentRead: commitmentRead);
            }

            var ingress = prepareSkullKey ? SkullKeyIngressRequest(snapshot, commitmentLedger) : null;
            var candidates = DefaultAutonomousRuntimeOptionIds()
                .Select(optionId => ingress?.OptionId == optionId
                    ? ingress
                    : new OptionAvailabilityCandidate { OptionId = optionId })
                .ToArray();
            var storage = (prepareStorage || protectProductionStock) && commitmentLedger is not null
                ? StorageExpansionDemandProjection.Evaluate(snapshot) : null;
            var trade = protectProductionStock
                ? TeacherProductionTradeBudget.Create(snapshot, commitmentLedger, storage, commitmentRead) : null;
            var availability = EvaluateCandidates(snapshot, candidates, commitmentLedger, trade, commitmentRead);
            if (prepareCurrentContacts)
                AdmitCurrentTeacherContacts(snapshot, availability);
            // The control plane still owns menu, dialogue and animation recovery.
            // Only suppress the clock-generated ordinary trip, including its repair prefix.
            if (planDayClose)
                foreach (var recovery in availability.Options.Where(row => row.OptionId == "recovery.stabilize_day"))
                    recovery.EventCandidates = recovery.EventCandidates
                        .Where(row => row.CandidateId != "recovery:return_home").ToArray();
            if (protectProductionStock)
                availability.TeacherTradeReplacementGold = trade?.ReplacementGold ?? new(StringComparer.Ordinal);
            if (prepareStorage && commitmentLedger is not null && storage is not null)
                AddTeacherStorageSupport(snapshot, commitmentLedger, availability, storage);
            if ((prepareLocalPlanting || prepareLocalHarvest) && commitmentLedger is not null &&
                (commitmentRead?.Matches(snapshot, commitmentLedger) ?? (commitmentLedger.SourceStateHash == snapshot.StateHash)))
                AddLocalCropWork(snapshot, commitmentLedger, availability, prepareLocalPlanting, prepareLocalHarvest);
            return availability;
        }

        public string[] DefaultAutonomousRuntimeOptionIds()
        {
            return DefaultCandidates(includeExecutorCalibrationOptions: false)
                .Select(candidate => candidate.OptionId)
                .Append("recovery.stabilize_day")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(optionId => optionId, StringComparer.Ordinal)
                .ToArray();
        }

        public static bool RequiresExclusiveRecovery(SnapshotEnvelope snapshot, bool planDayClose = false)
        {
            var time = ReadStateFieldInt(snapshot, "time", "time");
            return (planDayClose ? time >= 2400 : GameClockBudgetPolicy.RecoveryWindowStarted(time)) ||
                OrdinaryMineReadiness.NeedsSurfaceRecovery(snapshot) ||
                Infrastructure.SleepPromptResumeProjection.IsAvailable(snapshot);
        }

        public OptionAvailabilityEnvelope Evaluate(
            SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate[] candidates,
            bool includeExecutorCalibrationOptions = false,
            StrategyCommitmentLedger? commitmentLedger = null,
            StrategyCommitmentRead? commitmentRead = null)
        {
            var effectiveCandidates = candidates.Length > 0
                ? candidates
                : DefaultCandidates(includeExecutorCalibrationOptions);
            return EvaluateCandidates(snapshot, effectiveCandidates, commitmentLedger, null, commitmentRead);
        }

        public OptionAvailabilityEnvelope RefreshTeacherTrade(SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate, StrategyCommitmentRead read)
        {
            if (candidate.OptionId is not ("economy.ship_items" or "economy.sell_items"))
                throw new ArgumentException("Expected a trade option.", nameof(candidate));
            var budget = TeacherProductionTradeBudget.Create(snapshot, read.Ledger,
                StorageExpansionDemandProjection.Evaluate(snapshot), read);
            var availability = EvaluateCandidates(snapshot, [candidate], read.Ledger, budget, read);
            availability.TeacherTradeReplacementGold = budget?.ReplacementGold ?? new(StringComparer.Ordinal);
            return availability;
        }

        public OptionAvailabilityEnvelope RefreshTeacherGift(SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate, StrategyCommitmentRead read)
        {
            if (candidate.OptionId is not ("social.gift_npc" or "quest.advance"))
                throw new ArgumentException("Expected a gift-capable option.", nameof(candidate));
            return EvaluateCandidates(snapshot, [candidate], read.Ledger,
                TeacherProductionTradeBudget.Create(snapshot, read.Ledger, null, read));
        }

        private OptionAvailabilityEnvelope EvaluateCandidates(SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate[] candidates, StrategyCommitmentLedger? ledger, TeacherProductionTradeBudget? trade,
            StrategyCommitmentRead? read = null)
        {
            return new OptionAvailabilityEnvelope
            {
                StateHash = snapshot.StateHash,
                CurrentTime = ReadStateFieldInt(snapshot, "time", "time"),
                Options = candidates.Select(candidate => EvaluateOne(snapshot, candidate, ledger, trade: trade, read: read)).ToArray()
            };
        }

        private OptionAvailabilityCandidate[] DefaultCandidates(bool includeExecutorCalibrationOptions)
        {
            return optionRegistry.All
                .Where(option => includeExecutorCalibrationOptions || option.TrainingRole != TrainingRoles.ExecutorCalibration)
                .Where(option => option.InvocationPolicy != OptionInvocationPolicy.PlayerCommandOnly)
                .Where(option => !ExplicitTargetCandidateIds.Contains(option.OptionId))
                .Select(option => new OptionAvailabilityCandidate { OptionId = option.OptionId })
                .OrderBy(candidate => candidate.OptionId, StringComparer.Ordinal)
                .ToArray();
        }

        private OptionAvailability EvaluateOne(
            SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate,
            StrategyCommitmentLedger? commitmentLedger,
            EventCandidate[]? scopedEvents = null,
            TeacherProductionTradeBudget? trade = null,
            StrategyCommitmentRead? read = null)
        {
            if (candidate.AllowCropSaleStockPreparationPreview)
                return EvaluateSaleStockPreparationPreview(snapshot, candidate, commitmentLedger);
            OptionSpec option;
            try
            {
                option = optionRegistry.GetRequired(candidate.OptionId);
            }
            catch (KeyNotFoundException)
            {
                return new OptionAvailability
                {
                    OptionId = candidate.OptionId,
                    Parameters = candidate.Parameters,
                    Available = false,
                    Status = "blocked",
                    BlockingReasons = new[] { "unknown_option_id" },
                    HardBlockReasons = new[] { "unknown_option_id" },
                    AvailabilityNotes = new[] { "candidate_rejected_before_model_scoring" }
                };
            }

            var safety = verifier.Verify(snapshot, option);
            var stockCandidates = candidate.OptionId == "inventory.transfer_item" && commitmentLedger?.PreparedMaterialTransfer is not null &&
                candidate.Parameters.Any(row => CropSaleStockMaterialTransferBinding.IsControlParameter(row.Name))
                    ? EventCandidates(snapshot, option.OptionId, safety.MissingStateFactors, candidate.Parameters, commitmentLedger) : null;
            var compilerProbe = stockCandidates is not null
                ? ProbeDailyPlan(snapshot, commitmentLedger!, option.OptionId, commitmentLedger!.PreparedMaterialTransfer!.GoalId, stockCandidates)
                : scopedEvents is not null
                ? safety.MissingStateFactors.Length == 0 && scopedEvents.Any(row => row.Available)
                    ? ProbeDailyPlan(snapshot, commitmentLedger!, option.OptionId, "grandpa.maximum_21",
                        scopedEvents.Where(row => row.Available).ToArray())
                    : new CompilerProbeResult()
                : IsUnboundSocialCandidate(candidate) ||
                IsSocialContinuationCandidate(candidate) ||
                IsMasterAnglerIntentCandidate(candidate) ||
                IsMaterialTransferApproachCandidate(candidate) ||
                IsPurchaseContinuationCandidate(candidate) ||
                IsSaleContinuationCandidate(candidate)
                ? new CompilerProbeResult()
                : ProbeCompiler(snapshot, candidate, commitmentLedger, read);
            var safetyPolicy = SafetyPolicyGate.Evaluate(option, candidate, useNativeSinglePlayerScope ? snapshot : null);
            var saleStock = option.OptionId is "economy.ship_items" or "economy.sell_items"
                ? ReadSaleStockBudget(snapshot, commitmentLedger, read) : null;
            var eventCandidates = scopedEvents is not null
                ? safety.MissingStateFactors.Length == 0 ? scopedEvents : Array.Empty<EventCandidate>()
                : stockCandidates ?? EventCandidates(snapshot, option.OptionId, safety.MissingStateFactors, candidate.Parameters, commitmentLedger, saleStock);
            var notes = new List<string>();
            ApplyInteractionTraps(snapshot, eventCandidates);
            // Includes the walnut prerequisite producer as well as direct geode processing.
            if (commitmentLedger?.MaterialReservations.Length > 0)
                foreach (var row in eventCandidates.Where(c => c.Available && c.Kind == "crack_geode"))
                    if (!ReservedSlotConsumption.Allows(snapshot, commitmentLedger, "executor.crack_geode", row.Parameters))
                    {
                        row.Available = false;
                        row.AllowedNow = row.AllowedToday = false;
                        row.BlockReasons = row.BlockReasons.Append(ReservedSlotConsumption.Conflict).ToArray();
                    }
            var economicCandidates = EconomicCandidates(
                snapshot,
                option.OptionId,
                candidate.Parameters,
                saleStock);
            if (commitmentLedger?.CurrencyReservations.Length > 0 ||
                economicCandidates.Any(c => c.Kind == "buy_shop_item" && c.Available) ||
                eventCandidates.Any(c => c.Kind == "buy_shop_item" && (c.Available || c.AllowedToday == true)))
                CheckPurchaseFunds(snapshot, commitmentLedger, eventCandidates, economicCandidates);
            if (option.OptionId is "economy.sell_items" or "economy.ship_items")
                trade?.Apply(option.OptionId, eventCandidates, economicCandidates, notes);
            if (trade is not null && option.OptionId == "quest.advance")
                foreach (var row in eventCandidates.Where(row => ReadParameter(row.Parameters, "quest_interaction_kind") == "gift"))
                    trade.GuardBundleGift(row);
            if (trade?.Choices.Any == true && option.OptionId == "community_center.donate_bundle_items" &&
                commitmentLedger != null)
            {
                var stamp = TeacherBundleTrade.Stamp(snapshot.StateHash, commitmentLedger);
                foreach (var row in eventCandidates)
                    trade.Choices.GuardDonation(row, stamp);
            }
            var socialCandidates = SocialCandidatesCore(snapshot, option.OptionId, safety.MissingStateFactors,
                candidate.Parameters, commitmentLedger, trade);
            return AssessCandidates(snapshot, candidate, new AdmissionChecks(option, safety, compilerProbe, safetyPolicy),
                eventCandidates, economicCandidates, socialCandidates, notes);
        }

        private static void ApplyInteractionTraps(SnapshotEnvelope snapshot, EventCandidate[] eventCandidates)
        {
            foreach (var row in eventCandidates)
            {
                if (row.Available && row.Kind == "route_connector_tile" &&
                    EntryGiftCapacity.Block(snapshot, ReadParameter(row.Parameters, "execution_option_id"),
                        row.Parameters) is { } reason)
                {
                    row.Available = false;
                    row.AllowedNow = false;
                    row.BlockReasons = row.BlockReasons.Append(reason).ToArray();
                }
            }
            foreach (var row in eventCandidates.Where(c => c.Available && ObjectInteractionTrap.Blocks(snapshot, c)))
            {
                row.Available = false;
                row.AllowedNow = row.AllowedToday = false;
                row.BlockReasons = row.BlockReasons.Append(ObjectInteractionTrap.Reason).ToArray();
            }
        }

        private readonly record struct AdmissionChecks(OptionSpec Option, SafetyResult Safety,
            CompilerProbeResult Probe, SafetyPolicyResult Policy);

        private static OptionAvailability AssessCandidates(SnapshotEnvelope snapshot, OptionAvailabilityCandidate candidate,
            AdmissionChecks checks, EventCandidate[] eventCandidates, EconomicCandidate[] economicCandidates,
            EventCandidate[] socialCandidates, List<string> notes)
        {
            var (option, safety, compilerProbe, safetyPolicy) = checks;
            var reasons = new List<string>(safety.BlockingReasons);
            var compilerReasons = compilerProbe.BlockingReasons;
            var valueReasons = safety.MissingStateFactors.Length == 0
                ? ValueGateBlockingReasons(
                    snapshot,
                    option.OptionId,
                    economicCandidates,
                    eventCandidates)
                : Array.Empty<string>();
            var eventCandidateReasons = option.OptionId == "mining.reach_depth" ||
                option.OptionId == "mining.obtain_skull_key" ||
                option.OptionId == "mining.acquire_golden_scythe" ||
                option.OptionId == "volcano.reach_caldera" ||
                safety.MissingStateFactors.Length == 0
                ? EventCandidateGateBlockingReasons(option.OptionId, eventCandidates, candidate.Parameters.Length > 0)
                : Array.Empty<string>();
            var socialCandidateReasons = safety.MissingStateFactors.Length == 0
                ? SocialCandidateGateBlockingReasons(option.OptionId, socialCandidates, candidate.Parameters.Length > 0)
                : Array.Empty<string>();
            reasons.AddRange(compilerReasons);
            reasons.AddRange(valueReasons);
            reasons.AddRange(eventCandidateReasons);
            reasons.AddRange(socialCandidateReasons);
            reasons.AddRange(safetyPolicy.BlockingReasons);
            var executorEnabled = IsExecutorEnabled(option.OptionId);
            var previewOnly = IsPreviewOnly(option.OptionId, option.TrainingRole, executorEnabled);

            if (!executorEnabled)
            {
                reasons.Add(ExecutorDisabledReason(option.OptionId));
            }

            if (previewOnly)
            {
                notes.Add("preview_only_candidate_not_runtime_executable");
            }

            if (option.HarnessDispatchSupported && !option.ProductExecutorSupported)
            {
                notes.Add("runtime_test_harness_dispatch_is_not_product_executor_support");
            }

            if (option.TrainingRole == TrainingRoles.ExecutorCalibration)
            {
                notes.Add("executor_calibration_option_excluded_from_default_policy_ranking");
            }

            if (option.InvocationPolicy == OptionInvocationPolicy.PlayerCommandOnly)
            {
                notes.Add("player_command_only_excluded_from_default_candidates_and_policy_training");
            }

            var hasMissingState = safety.MissingStateFactors.Length > 0;
            var hasParameterBlock = compilerReasons.Length > 0;
            var hasValueBlock = valueReasons.Length > 0;
            var hasEventCandidateBlock = eventCandidateReasons.Length > 0;
            var hasSocialCandidateBlock = socialCandidateReasons.Length > 0;
            var hasDomainBlock = hasValueBlock || hasEventCandidateBlock || hasSocialCandidateBlock;
            var compileReady = compilerProbe.CompileStatus == "ready";
            var executionAuthorized = safetyPolicy.ExecutionAuthorization == "authorized";
            var available = safety.ReadEligible &&
                compilerProbe.BindingStatus == "bound" &&
                compileReady &&
                executionAuthorized &&
                !hasDomainBlock &&
                !previewOnly &&
                executorEnabled;
            var status = !safety.ReadEligible ||
                hasParameterBlock ||
                hasDomainBlock ||
                safetyPolicy.ExecutionAuthorization == "denied"
                    ? "blocked"
                    : safetyPolicy.ExecutionAuthorization == "confirmation_required"
                        ? "confirmation_required"
                        : previewOnly
                            ? "preview_available"
                            : !executorEnabled
                                ? "product_not_integrated"
                                : compilerProbe.BindingStatus == "unbound"
                                    ? "unbound"
                                    : compilerProbe.CompileStatus == "blocked"
                                        ? "blocked"
                                        : "available";

            return new OptionAvailability
            {
                OptionId = option.OptionId,
                Available = available,
                ReadEligible = safety.ReadEligible,
                BindingStatus = compilerProbe.BindingStatus,
                CompileStatus = compilerProbe.CompileStatus,
                ExecutionAuthorization = safetyPolicy.ExecutionAuthorization,
                RuntimeEvidenceStatus = option.RuntimeStatus,
                // Registry metadata is mode-independent; scoped admission is resolved by the training consumer.
                TrainingEligibility = option.TrainingEligibility,
                InvocationPolicy = option.InvocationPolicy,
                ProductStatus = option.ProductStatus,
                ProductIntegrationStatus = option.ProductIntegrationStatus,
                HarnessDispatchSupported = option.HarnessDispatchSupported,
                ProductExecutorSupported = option.ProductExecutorSupported,
                Status = status,
                PreviewOnly = previewOnly,
                ExecutorEnabled = executorEnabled,
                TrainingRole = option.TrainingRole,
                BehaviorCategory = option.BehaviorCategory,
                CompilerResponsibility = option.CompilerResponsibility,
                RequiredStateFactors = option.RequiredStateFactors,
                Parameters = candidate.Parameters,
                MissingStateFactors = safety.MissingStateFactors,
                BlockingReasons = reasons.Distinct(StringComparer.Ordinal).ToArray(),
                HardBlockReasons = safety.BlockingReasons
                    .Concat(safetyPolicy.BlockingReasons)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                PreconditionResults = safety.PreconditionResults,
                AvailabilityNotes = notes.ToArray(),
                EconomicCandidates = economicCandidates,
                EventCandidates = eventCandidates,
                SocialCandidates = socialCandidates
            };
        }

    }
}
