using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Capabilities;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.OptionRegistry
{
    public sealed partial class CandidateOptionAvailabilityEvaluator
    {
        private sealed class CompilerProbeResult
        {
            public string BindingStatus { get; init; } = "unbound";
            public string CompileStatus { get; init; } = "not_evaluated";
            public string[] BlockingReasons { get; init; } = Array.Empty<string>();
        }

        private string[] CompilerProbeBlockingReasons(
            SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate,
            StrategyCommitmentLedger? commitmentLedger = null)
        {
            return ProbeCompiler(snapshot, candidate, commitmentLedger).BlockingReasons;
        }

        private CompilerProbeResult ProbeDailyPlan(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger,
            string optionId, string goal, EventCandidate[] candidates)
        {
            var availability = new OptionAvailabilityEnvelope { StateHash = snapshot.StateHash,
                Options = new[] { new OptionAvailability { OptionId = optionId, Available = true, ReadEligible = true,
                    EventCandidates = candidates } } };
            var ranked = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability, goal);
            var plan = new DailyPlanCompiler().Compile(ranked, snapshot.StateHash, goalId: goal, maxCandidates: 1);
            var queue = compiler.Compile(plan, snapshot, ledger);
            var reasons = candidates.SelectMany(row => row.BlockReasons)
                .Concat(queue.CompilerDiagnostics).Concat(queue.Items.SelectMany(CompilerProbeBlockingReasons)).Distinct(StringComparer.Ordinal).ToArray();
            if (queue.Items.Length == 0) reasons = reasons.Append("compiler_probe_did_not_return_queue_item").ToArray();
            return new CompilerProbeResult { BindingStatus = "bound", CompileStatus = queue.Status == "pending" && reasons.Length == 0 ? "ready" : "blocked",
                BlockingReasons = reasons };
        }

        private CompilerProbeResult ProbeCompiler(
            SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate,
            StrategyCommitmentLedger? commitmentLedger = null,
            StrategyCommitmentRead? read = null)
        {
            return ProbeCompiler(optionRegistry, compiler, snapshot, candidate, commitmentLedger, read);
        }

        private static CompilerProbeResult ProbeCompiler(OptionRegistry optionRegistry, ActionQueueCompiler compiler,
            SnapshotEnvelope snapshot, OptionAvailabilityCandidate candidate, StrategyCommitmentLedger? commitmentLedger,
            StrategyCommitmentRead? read = null)
        {
            var option = optionRegistry.GetRequired(candidate.OptionId);
            var parameterBound = candidate.Parameters.Length > 0 ||
                option.ParameterSchema == ParameterSchemaPolicy.NoParameters;
            if (!parameterBound)
            {
                return new CompilerProbeResult();
            }

            var item = CompilerProbeItem(compiler, snapshot, candidate, commitmentLedger, read);
            if (item is null)
            {
                return new CompilerProbeResult
                {
                    BindingStatus = "bound",
                    CompileStatus = "blocked",
                    BlockingReasons = new[] { "compiler_probe_did_not_return_queue_item" }
                };
            }

            var reasons = CompilerProbeBlockingReasons(item);
            return new CompilerProbeResult
            {
                BindingStatus = "bound",
                CompileStatus = item.Status == "pending" && reasons.Length == 0 ? "ready" : "blocked",
                BlockingReasons = reasons
            };
        }

        private ActionQueueItem? CompilerProbeItem(
            SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate,
            StrategyCommitmentLedger? commitmentLedger = null)
        {
            return CompilerProbeItem(compiler, snapshot, candidate, commitmentLedger);
        }

        private static ActionQueueItem? CompilerProbeItem(ActionQueueCompiler compiler, SnapshotEnvelope snapshot,
            OptionAvailabilityCandidate candidate, StrategyCommitmentLedger? commitmentLedger, StrategyCommitmentRead? read = null)
        {
            var envelope = new SmallModelActionEnvelope
            {
                ModelOutputId = "availability.synthetic",
                SourceModel = "candidate-availability.evaluator",
                StateHash = snapshot.StateHash,
                GoalId = "candidate.availability",
                ExecutionMode = "training_singleplayer",
                Actor = new ActionActorRef
                {
                    ActorId = "training_farmer.availability",
                    ActorType = "training_farmer",
                    ControlSurface = "training_sandbox"
                },
                Actions = new[]
                {
                    new SmallModelAction
                    {
                        ActionId = "availability.synthetic.action",
                        OptionId = candidate.OptionId,
                        Rationale = "candidate availability parameter-bound validation",
                        Parameters = candidate.Parameters
                    }
                }
            };

            var queue = compiler.Compile(envelope, snapshot, commitmentLedger, read);
            return queue.Items.FirstOrDefault();
        }

        private static string[] CompilerProbeBlockingReasons(ActionQueueItem? item)
        {
            if (item is null)
            {
                return Array.Empty<string>();
            }

            return item.BlockingReasons
                .Where(reason => reason != "queue_global_compiler_block")
                .ToArray();
        }

        private static string ReadParameter(IEnumerable<SmallModelActionParameter> parameters, string name) =>
            ReadOrdinalParameter(parameters, name);

        private static int? ReadParameterInt(IEnumerable<SmallModelActionParameter> parameters, string name) =>
            ReadOrdinalParameterInt(parameters, name);

        private static bool IsExecutorEnabled(string optionId)
        {
            return OptionCapabilityRegistrySource.GetRequired(optionId).InternalExecutionPipelineSupported;
        }

        private static bool IsPreviewOnly(string optionId, string trainingRole, bool executorEnabled)
        {
            if (trainingRole == TrainingRoles.ExecutorCalibration)
            {
                return !executorEnabled;
            }

            return optionId == "economy.ship_items" ||
                optionId == "social.talk_npc" ||
                optionId == "social.gift_npc" ||
                optionId == "social.advance_partnership" ||
                optionId == "quest.advance";
        }

        private static string ExecutorDisabledReason(string optionId)
        {
            if (optionId == "social.talk_npc" ||
                optionId == "social.gift_npc" ||
                optionId == "social.advance_partnership")
            {
                return "social_high_level_direct_executor_disabled_use_daily_plan_compiler";
            }

            if (optionId == "quest.advance")
            {
                return "quest_high_level_direct_executor_disabled_use_typed_daily_plan_compiler";
            }

            if (optionId == "executor.harvest_crop")
            {
                return "harvest_executor_disabled";
            }

            return "product_executor_not_integrated";
        }

        private sealed class FullShipmentItemIndexEntry
        {
            public int CurrentShippedCount { get; set; }
            public bool Shipped { get; set; }
        }

        private static IReadOnlyDictionary<string, FullShipmentItemIndexEntry>? ReadFullShipmentIndex(SnapshotEnvelope snapshot)
        {
            if (!snapshot.State.TryGetValue("world_progress", out var worldSection) ||
                worldSection.ValueKind != JsonValueKind.Object ||
                !worldSection.TryGetProperty("full_shipment_progress", out var envelope) ||
                envelope.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var status = ReadString(envelope, "status");
            if (status != "available" && status != "derived")
            {
                return null;
            }

            if (!envelope.TryGetProperty("value", out var value) ||
                value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!value.TryGetProperty("eligible_item_count", out var eligibleCount) ||
                eligibleCount.ValueKind != JsonValueKind.Number ||
                !eligibleCount.TryGetInt32(out var expectedCount) ||
                expectedCount < 0)
            {
                return null;
            }

            if (!value.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var index = new Dictionary<string, FullShipmentItemIndexEntry>(StringComparer.Ordinal);
            foreach (var entry in items.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var itemId = ReadString(entry, "item_id");
                if (string.IsNullOrWhiteSpace(itemId))
                {
                    return null;
                }

                if (!entry.TryGetProperty("current_shipped_count", out var currentCountEl) ||
                    currentCountEl.ValueKind != JsonValueKind.Number ||
                    !currentCountEl.TryGetInt32(out var currentCount) ||
                    currentCount < 0)
                {
                    return null;
                }

                if (!entry.TryGetProperty("shipped", out var shippedEl) ||
                    (shippedEl.ValueKind != JsonValueKind.True && shippedEl.ValueKind != JsonValueKind.False))
                {
                    return null;
                }
                var shipped = shippedEl.ValueKind == JsonValueKind.True;

                if (shipped != (currentCount > 0))
                {
                    return null;
                }

                if (!index.TryAdd(itemId, new FullShipmentItemIndexEntry
                {
                    CurrentShippedCount = currentCount,
                    Shipped = shipped
                }))
                {
                    return null;
                }
            }

            if (index.Count != expectedCount)
            {
                return null;
            }

            return index;
        }    }
}
