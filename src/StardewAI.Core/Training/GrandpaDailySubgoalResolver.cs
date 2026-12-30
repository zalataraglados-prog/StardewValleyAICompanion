using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Goals;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Goals;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.Strategy;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Training
{
    public sealed partial class GrandpaDailySubgoalResolver
    {
        private readonly GrandpaDirectionDailyCandidateBinding binding;
        private readonly WorldModelProjector projector;
        private readonly GrandpaEvaluationGoalEvaluator evaluator;
        private readonly GrandpaTrainingSampleAdapter adapter;
        private readonly DailyPlanCompiler dailyCompiler;
        private readonly Lazy<ActionQueueCompiler> queueCompiler;

        public GrandpaDailySubgoalResolver()
            : this(
                new GrandpaDirectionDailyCandidateBinding(),
                new WorldModelProjector(),
                new GrandpaEvaluationGoalEvaluator(),
                new GrandpaTrainingSampleAdapter())
        {
        }

        public GrandpaDailySubgoalResolver(
            GrandpaDirectionDailyCandidateBinding binding,
            WorldModelProjector projector,
            GrandpaEvaluationGoalEvaluator evaluator,
            GrandpaTrainingSampleAdapter adapter,
            DailyPlanCompiler? dailyCompiler = null,
            ActionQueueCompiler? queueCompiler = null)
        {
            this.binding = binding;
            this.projector = projector;
            this.evaluator = evaluator;
            this.adapter = adapter;
            this.dailyCompiler = dailyCompiler ?? new DailyPlanCompiler();
            this.queueCompiler = new Lazy<ActionQueueCompiler>(() => queueCompiler ?? new ActionQueueCompiler());
        }

        public PlanningGoalResolution Resolve(
            SnapshotEnvelope snapshot,
            string requestedGoalId,
            PolicyEventCandidatePrediction[] broadRankedCandidates)
        {
            return ResolveWithBinding(
                snapshot,
                requestedGoalId,
                broadRankedCandidates).GoalResolution;
        }

        public GrandpaDailySubgoalResolution ResolveWithBinding(
            SnapshotEnvelope snapshot,
            string requestedGoalId,
            PolicyEventCandidatePrediction[] broadRankedCandidates)
            => ResolveWithBinding(snapshot, requestedGoalId, broadRankedCandidates, Array.Empty<string>());

        public GrandpaDailySubgoalResolution ResolveWithBinding(
            SnapshotEnvelope snapshot,
            string requestedGoalId,
            PolicyEventCandidatePrediction[] broadRankedCandidates,
            IReadOnlyCollection<string> excludedDirectionIds)
            => ResolveWithBinding(snapshot, requestedGoalId, broadRankedCandidates, excludedDirectionIds, null);

        public GrandpaDailySubgoalResolution ResolveWithBinding(
            SnapshotEnvelope snapshot,
            string requestedGoalId,
            PolicyEventCandidatePrediction[] broadRankedCandidates,
            IReadOnlyCollection<string> excludedDirectionIds,
            StrategyCommitmentLedger? commitmentLedger,
            bool compareInitialProduction = false,
            bool planDayClose = false, StrategyCommitmentRead? currentRead = null,
            IReadOnlyCollection<JsonObject>? localWorkSuppressions = null,
            bool reviewSuppressedIncome = false)
        {
            var excluded = new HashSet<string>(excludedDirectionIds, StringComparer.Ordinal);
            if (excluded.Count != excludedDirectionIds.Count ||
                excluded.Any(id => !GrandpaDirectionCatalog.Entries.Any(entry => entry.DirectionId == id)))
                throw new ArgumentException("Excluded directions must be distinct registered direction IDs.", nameof(excludedDirectionIds));
            var requested = (requestedGoalId ?? string.Empty).Trim();
            if (!GrandpaEvaluationGoalDefinition.IsMaximumScoreGoal(requested))
            {
                return Detailed(Result(
                    "not_applicable",
                    requested,
                    requested,
                    snapshot.StateHash,
                    "requested_goal_is_not_grandpa_max_score"));
            }

            var worldModel = projector.Project(
                snapshot,
                GrandpaEvaluationGoalDefinition.StrategicGoal,
                "strategic");
            var report = evaluator.Evaluate(worldModel);
            var sample = adapter.Build(worldModel, report);
            if (sample.Target.Complete)
            {
                return Detailed(Result(
                    "target_complete",
                    requested,
                    requested,
                    snapshot.StateHash,
                    "grandpa_max_score_already_complete"));
            }

            var allCandidates = broadRankedCandidates ??
                Array.Empty<PolicyEventCandidatePrediction>();
            var ordinary = TeacherProductionTradeBudget.WithoutCollectionOnly(allCandidates);
            GrandpaDailySubgoalResolution? deferredCollection = null;
            var considered = new List<string>();
            foreach (var direction in sample.CandidateDirections.Where(
                         candidate =>
                             candidate.Known &&
                             !candidate.Blocked &&
                             candidate.PotentialPoints > 0 &&
                             !excluded.Contains(candidate.DirectionId)))
            {
                considered.Add(direction.DirectionId);
                var catalog = GrandpaDirectionCatalog.Entries.FirstOrDefault(
                    entry => string.Equals(
                        entry.DirectionId,
                        direction.DirectionId,
                        StringComparison.Ordinal));
                if (catalog is null)
                {
                    continue;
                }

                var candidates = direction.DirectionId == "complete_full_shipment" ? allCandidates : ordinary;
                if (!HasCandidateSurface(catalog, candidates))
                {
                    if (RequiresCropProductionTeacherHandoff(
                            snapshot,
                            direction.DirectionId,
                            candidates))
                    {
                        return CropProductionTeacherHandoff(
                            snapshot,
                            requested,
                            catalog,
                            considered);
                    }

                    continue;
                }

                var bound = binding.Bind(
                    new GrandpaDirectionBindingRequest
                    {
                        StateHash = snapshot.StateHash,
                        DirectionId = direction.DirectionId,
                        RankedCandidates = candidates
                    },
                    snapshot,
                    commitmentLedger, currentRead);
                if (!string.Equals(
                        bound.BindingStatus,
                        "ready",
                        StringComparison.Ordinal) ||
                    bound.BoundCandidates.Length == 0)
                {
                    if (RequiresCropProductionTeacherHandoff(
                            snapshot,
                            direction.DirectionId,
                            candidates))
                    {
                        return CropProductionTeacherHandoff(
                            snapshot,
                            requested,
                            catalog,
                            considered);
                    }

                    continue;
                }

                if (compareInitialProduction && direction.DirectionId == "earn_money" &&
                    TeacherTradeComparison.DeferredTradeCeiling(bound.BoundCandidates) is decimal ceiling &&
                    PreferInitialCropReview(snapshot, commitmentLedger, ceiling))
                    return CropProductionTeacherHandoff(snapshot, requested, catalog, considered);

                var selected = bound.BoundCandidates;
                var defer = false;
                if (direction.DirectionId == "complete_full_shipment" && ordinary != allCandidates &&
                    CollectionHasSlack(snapshot, selected))
                {
                    var unprotected = TeacherProductionTradeBudget.WithoutCollectionOnly(selected);
                    if (unprotected.Length > 0) selected = unprotected;
                    else defer = true;
                }

                var ready = Detailed(
                    new PlanningGoalResolution
                    {
                        Status = "resolved",
                        RequestedGoalId = requested,
                        EffectiveGoalId = catalog.EffectiveGoalId,
                        DirectionId = direction.DirectionId,
                        DemandFamily = catalog.DemandFamily,
                        Reason =
                            "current_snapshot_and_candidate_binding_ready",
                        SourceStateHash = snapshot.StateHash,
                        BoundCandidateIds = selected
                            .Select(candidate => candidate.CandidateId)
                            .Where(id => !string.IsNullOrWhiteSpace(id))
                            .Distinct(StringComparer.Ordinal)
                            .ToArray(),
                        BindingRuleId = bound.BindingRuleId,
                        ConsideredDirectionIds = considered.ToArray()
                    },
                    selected);
                if (!defer) return ready;
                deferredCollection = ready;
            }

            if (deferredCollection is not null &&
                !HasLocalAlternative(snapshot, commitmentLedger, requested,
                    DailyObjectiveFilter.RetainForComparison(RankRetained(allCandidates, ordinary), localWorkSuppressions),
                    planDayClose, currentRead))
            {
                deferredCollection.GoalResolution.ConsideredDirectionIds = considered.ToArray();
                return deferredCollection;
            }

            // An exhausted trade binding is still excluded. Only the existing
            // same-frame retry can ask for a layout review, never another sale.
            if (reviewSuppressedIncome && compareInitialProduction && planDayClose &&
                deferredCollection is null && excluded.Contains("earn_money") &&
                localWorkSuppressions is { Count: > 0 } &&
                sample.CandidateDirections.Any(d => d.DirectionId == "earn_money" &&
                    d.Known && !d.Blocked && d.PotentialPoints > 0))
            {
                var income = binding.Bind(new GrandpaDirectionBindingRequest
                {
                    StateHash = snapshot.StateHash, DirectionId = "earn_money", RankedCandidates = ordinary
                }, snapshot, commitmentLedger, currentRead);
                if (income.BindingStatus == "ready" && income.BoundCandidates.Length > 0 &&
                    income.BoundCandidates.All(c => c.OptionId is "economy.ship_items" or "economy.sell_items") &&
                    DailyObjectiveFilter.RetainForComparison(income.BoundCandidates, localWorkSuppressions).Length == 0 &&
                    PreferInitialCropReview(snapshot, commitmentLedger, 0m, requireCurrentSite: true))
                    return CropProductionTeacherHandoff(snapshot, requested,
                        GrandpaDirectionCatalog.Entries.Single(e => e.DirectionId == "earn_money"),
                        considered.Append("earn_money").ToArray());
            }

            var unresolved = Result(
                "no_actionable_direction",
                requested,
                requested,
                snapshot.StateHash,
                deferredCollection is null ? "no_current_direction_has_exact_ready_candidate_binding" :
                    "protected_first_shipment_deferred_for_local_work");
            unresolved.ConsideredDirectionIds = considered.ToArray();
            return Detailed(unresolved);
        }

        private static PolicyEventCandidatePrediction[] RankRetained(
            PolicyEventCandidatePrediction[] rankedCandidates, PolicyEventCandidatePrediction[] retained)
        {
            // A removed collection exception cannot occupy the first position.
            // Preserve the original scores, order and broad ranking used by other goals.
            if (retained.Length != rankedCandidates.Length &&
                !rankedCandidates.Where((row, index) => row.Rank != index + 1).Any())
                retained = retained.Select((row, index) => row.CopyWithRank(index + 1)).ToArray();
            return retained;
        }

        public PolicyEventCandidatePrediction[] ApplyBindingProvenance(
            PolicyEventCandidatePrediction[] rankedCandidates,
            GrandpaDailySubgoalResolution resolution)
        {
            // A collection exception must not leak back into unrelated optional work.
            var retained = TeacherProductionTradeBudget.WithoutCollectionOnly(rankedCandidates,
                resolution.GoalResolution is { Status: "resolved", DirectionId: "complete_full_shipment" }
                    ? resolution.GoalResolution.BoundCandidateIds : null);
            rankedCandidates = RankRetained(rankedCandidates, retained);
            if (!string.Equals(
                    resolution.GoalResolution.Status,
                    "resolved",
                    StringComparison.Ordinal) ||
                resolution.BoundCandidates.Length == 0)
            {
                return rankedCandidates;
            }

            var boundById = resolution.BoundCandidates
                .Where(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.CandidateId))
                .GroupBy(
                    candidate => candidate.CandidateId,
                    StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.Ordinal);
            foreach (var candidate in rankedCandidates)
            {
                if (!boundById.TryGetValue(
                        candidate.CandidateId,
                        out var bound))
                {
                    continue;
                }

                var provenance = (bound.Parameters ??
                                  Array.Empty<SmallModelActionParameter>())
                    .Where(IsGrandpaBindingParameter)
                    .ToArray();
                candidate.Parameters = (candidate.Parameters ??
                                        Array.Empty<SmallModelActionParameter>())
                    .Where(parameter =>
                        !IsGrandpaBindingParameter(parameter))
                    .Concat(provenance)
                    .ToArray();
            }

            return rankedCandidates;
        }

        private static bool HasCandidateSurface(
            GrandpaDirectionCatalogEntry catalog,
            IEnumerable<PolicyEventCandidatePrediction> candidates)
        {
            return candidates.Any(candidate =>
                catalog.PermittedOptionIds.Contains(
                    candidate.OptionId,
                    StringComparer.Ordinal) &&
                catalog.PermittedCandidateKinds.Contains(
                    candidate.Kind,
                    StringComparer.Ordinal));
        }

        private static bool RequiresCropProductionTeacherHandoff(
            SnapshotEnvelope snapshot,
            string directionId,
            PolicyEventCandidatePrediction[] candidates)
        {
            if (!string.Equals(
                    directionId,
                    "earn_money",
                    StringComparison.Ordinal) ||
                !ReadableStatus(ReadStateFieldStatus(
                    snapshot,
                    "player",
                    "seed_inventory")) ||
                !ReadableStatus(ReadStateFieldStatus(
                    snapshot,
                    "farm",
                    "crops")))
            {
                return false;
            }

            var seeds = ReadStateFieldValue(
                snapshot,
                "player",
                "seed_inventory");
            var crops = ReadStateFieldValue(snapshot, "farm", "crops");
            if (!seeds.HasValue ||
                seeds.Value.ValueKind != JsonValueKind.Array ||
                !crops.HasValue ||
                crops.Value.ValueKind != JsonValueKind.Array ||
                crops.Value.GetArrayLength() != 0)
            {
                return false;
            }

            var ownedSeed = seeds.Value.EnumerateArray().Any(seed =>
                seed.ValueKind == JsonValueKind.Object &&
                ReadInt(seed, "stack") > 0 &&
                ReadBool(seed, "crop_catalog_match") &&
                !string.IsNullOrWhiteSpace(
                    ReadString(seed, "qualified_item_id")));
            return (ownedSeed || HasPurchasableCropSeed(snapshot, candidates)) &&
                !CurrentCropWindowIsProvenInfeasible(snapshot);
        }

        private static bool HasPurchasableCropSeed(
            SnapshotEnvelope snapshot,
            PolicyEventCandidatePrediction[] candidates)
        {
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "crop_catalog")) ||
                !ReadableStatus(ReadStateFieldStatus(snapshot, "player", "money")))
                return false;
            var catalog = ReadStateFieldValue(snapshot, "farm", "crop_catalog");
            var money = ReadStateFieldIntOptional(snapshot, "player", "money");
            if (catalog is not { ValueKind: JsonValueKind.Array } crops || money is null or <= 0)
                return false;
            var seedIds = crops.EnumerateArray()
                .Where(crop => crop.ValueKind == JsonValueKind.Object &&
                    !string.IsNullOrWhiteSpace(ReadString(crop, "seed_id")))
                .Select(crop => "(O)" + ReadString(crop, "seed_id"))
                .ToHashSet(StringComparer.Ordinal);
            return candidates.Any(candidate =>
                candidate.OptionId == "economy.buy_supplies" &&
                candidate.Available && candidate.AllowedToday == true &&
                candidate.TimelineStatus != "blocked" &&
                candidate.BlockReasons.Length == 0 &&
                seedIds.Contains(candidate.QualifiedItemId) &&
                candidate.Quantity > 0 && candidate.UnitPrice > 0 &&
                candidate.TotalValue > 0 && candidate.TotalValue <= money);
        }

        private static (string Season, int Today, int End, JsonElement Catalog)? ReadCropWindow(SnapshotEnvelope snapshot)
        {
            foreach (var field in new[] { "season", "day", "total_days" })
            {
                if (!ReadableStatus(ReadStateFieldStatus(snapshot, "time", field)))
                    return null;
            }
            if (!ReadableStatus(ReadStateFieldStatus(snapshot, "farm", "crop_catalog")))
                return null;

            var season = ReadStateFieldString(snapshot, "time", "season");
            var day = ReadStateFieldIntOptional(snapshot, "time", "day");
            var totalDay = ReadStateFieldIntOptional(snapshot, "time", "total_days");
            var catalog = ReadStateFieldValue(snapshot, "farm", "crop_catalog");
            if (string.IsNullOrWhiteSpace(season) || day is null or < 1 or > 28 ||
                totalDay is null or < 0 || totalDay > int.MaxValue - 28 ||
                !catalog.HasValue || catalog.Value.ValueKind != JsonValueKind.Array ||
                catalog.Value.GetArrayLength() == 0)
                return null;

            return (season, totalDay.Value, totalDay.Value + 28 - day.Value, catalog.Value);
        }

        private static bool CurrentCropWindowIsProvenInfeasible(SnapshotEnvelope snapshot)
        {
            if (ReadCropWindow(snapshot) is not { } window) return false;
            // Unknown metadata still belongs to the original Teacher. Only a
            // fully known impossible window may defer this immediate handoff.
            foreach (var crop in window.Catalog.EnumerateArray())
            {
                if (crop.ValueKind != JsonValueKind.Object ||
                    !crop.TryGetProperty("seasons", out var seasons) ||
                    seasons.ValueKind != JsonValueKind.Array ||
                    seasons.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
                    return false;
                if (!seasons.EnumerateArray().Any(value => string.Equals(
                        value.GetString(), window.Season, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var growDays = ReadIntOptional(crop, "grow_days");
                if (!growDays.HasValue ||
                    CropProductionObligationProjector.FirstHarvestFitsWindow(
                        window.Today, growDays.Value, window.End))
                    return false;
            }
            return true;
        }

        private static GrandpaDailySubgoalResolution CropProductionTeacherHandoff(
            SnapshotEnvelope snapshot,
            string requestedGoalId,
            GrandpaDirectionCatalogEntry catalog,
            IReadOnlyCollection<string> consideredDirectionIds)
        {
            return Detailed(new PlanningGoalResolution
            {
                Status = "planning_handoff_required",
                RequestedGoalId = requestedGoalId,
                EffectiveGoalId = catalog.EffectiveGoalId,
                DirectionId = catalog.DirectionId,
                DemandFamily = catalog.DemandFamily,
                Reason = "crop_production_teacher_handoff_required",
                SourceStateHash = snapshot.StateHash,
                BindingRuleId = catalog.BindingRuleId,
                ConsideredDirectionIds = consideredDirectionIds.ToArray(),
                PlanningHandoff = new PlanningGoalHandoff
                {
                    HandoffKind = "crop_production_teacher",
                    RequiredSnapshotProfiles = new[] { "farm_layout" },
                    RequestedCapability =
                        "establish_initial_crop_production",
                    AutomaticDispatchRequired = true
                }
            });
        }

        private static PlanningGoalResolution Result(
            string status,
            string requestedGoalId,
            string effectiveGoalId,
            string stateHash,
            string reason)
        {
            return new PlanningGoalResolution
            {
                Status = status,
                RequestedGoalId = requestedGoalId,
                EffectiveGoalId = effectiveGoalId,
                SourceStateHash = stateHash,
                Reason = reason
            };
        }

        private static GrandpaDailySubgoalResolution Detailed(
            PlanningGoalResolution goalResolution,
            PolicyEventCandidatePrediction[]? boundCandidates = null)
        {
            return new GrandpaDailySubgoalResolution
            {
                GoalResolution = goalResolution,
                BoundCandidates = boundCandidates ??
                    Array.Empty<PolicyEventCandidatePrediction>()
            };
        }

        private static bool IsGrandpaBindingParameter(
            SmallModelActionParameter parameter)
        {
            return parameter.Name.StartsWith(
                "grandpa_",
                StringComparison.Ordinal);
        }

    }

    public sealed class GrandpaDailySubgoalResolution
    {
        public PlanningGoalResolution GoalResolution { get; set; } = new();

        public PolicyEventCandidatePrediction[] BoundCandidates { get; set; } =
            Array.Empty<PolicyEventCandidatePrediction>();
    }
}
