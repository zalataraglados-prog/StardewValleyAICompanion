using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.Options;
using StardewAI.Contracts.Plans;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;
using StardewAI.Contracts.Training;
using StardewAI.Core.Goals;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;
using StardewAI.Core.Strategy;
using StardewAI.Core.Training;
using StardewAI.Core.Verifier;
using StardewAI.Core.WorldModel;
using static StardewAI.Core.Infrastructure.SnapshotValueReader;

namespace StardewAI.Core.Execution
{
    public sealed partial class ActionQueueCompiler
    {
        private const int DefaultMaxMoveRouteRepairClears = 2;
        private const int HardMaxMoveRouteRepairClears = 4;
        private const int DefaultMoveRouteRepairMinutesPerClear = 2;
        private readonly OptionRegistry.OptionRegistry optionRegistry;
        private readonly Verifier.Verifier verifier;
        internal CurrencyReservation? AcquisitionPayment { get; init; }
        internal MachineInputClaim? AcquisitionMachineInput { get; init; }
        internal MachineInputClaim? AcquisitionSeedInput { get; init; }
        private readonly SnapshotStateCache<
            ClearObstacleValidationIndex> clearObstacleValidationBySnapshot =
                new();

        internal int ClearObstacleValidationBuildCount =>
            clearObstacleValidationBySnapshot.BuildCount;

        public ActionQueueCompiler()
            : this(new OptionRegistry.OptionRegistry(), new Verifier.Verifier())
        {
        }

        public ActionQueueCompiler(OptionRegistry.OptionRegistry optionRegistry, Verifier.Verifier verifier)
        {
            this.optionRegistry = optionRegistry;
            this.verifier = verifier;
        }

        public ActionQueueEnvelope Compile(
            SmallModelActionEnvelope modelOutput,
            SnapshotEnvelope snapshot,
            StrategyCommitmentLedger? commitmentLedger = null,
            StrategyCommitmentRead? commitmentRead = null)
            => CompileEnvelope(modelOutput, snapshot, commitmentLedger, null, commitmentRead);

        private ActionQueueEnvelope CompileEnvelope(
            SmallModelActionEnvelope modelOutput,
            SnapshotEnvelope snapshot,
            StrategyCommitmentLedger? commitmentLedger,
            SmallModelPlanStep[]? planSteps,
            StrategyCommitmentRead? commitmentRead)
        {
            var diagnostics = new List<string>();
            if (modelOutput.SchemaVersion != "small_model_action.v1")
            {
                diagnostics.Add("unsupported_small_model_action_schema:" + modelOutput.SchemaVersion);
            }

            if (!string.Equals(modelOutput.StateHash, snapshot.StateHash, StringComparison.Ordinal))
            {
                diagnostics.Add("state_hash_mismatch");
            }

            if (modelOutput.Actions.Length == 0)
            {
                diagnostics.Add("empty_action_list");
            }

            diagnostics.AddRange(ValidateExecutionTarget(modelOutput.ExecutionMode, modelOutput.Actor));
            if (!TeacherProductionTradeBudget.PreservesChoices(snapshot, commitmentLedger, modelOutput.Actions))
                diagnostics.Add("teacher_bundle_material_required");
            if (modelOutput.Actions.Length > 1 && modelOutput.Actions.Any(a =>
                a.Parameters.Any(p => p.Name == TeacherBundleChoices.DonationMarker)))
                diagnostics.Add("shared_bundle_donation_fresh_snapshot_required");
            if (modelOutput.Actions.SkipLast(1).Any(a => WorkshopMaterialSupply.Applies(a.OptionId)))
                diagnostics.Add("workshop_fresh_snapshot_required");
            // Each placement binds the observed stack before a native one-unit change.
            // Another placement from that slot needs a new projection, even if stock remains.
            if (modelOutput.Actions.Where(a => ReservedSlotConsumption.IsPlacement(a.OptionId))
                .GroupBy(a => ReadIntParameter(a, "inventory_slot_index")).Any(g => g.Count() > 1))
                diagnostics.Add("placement_stack_recheck_required");

            if (planSteps is not null)
                for (var i = 0; i < planSteps.Length; i++)
                    if (AdjacentWorkApproach.Applies(planSteps[i]) &&
                        (planSteps[i].Parameters.Any(p => p.Name == AdjacentWorkApproach.Tiles(planSteps[i].Kind)) ||
                         WateringRefill.RequiresQuote(snapshot, planSteps, i)) &&
                        !AdjacentWorkApproach.Matches(snapshot, planSteps, i))
                        diagnostics.Add(planSteps[i].Kind switch
                        {
                            "water_crop" => "watering_route_changed",
                            "rummage_garbage" or "pan_ore_spot" or "pet_interact" or "fill_pet_bowl" => "interaction_route_changed",
                            "place_crab_pot" or "load_crab_pot_bait" or "collect_crab_pot" => "crab_pot_route_changed",
                            _ => "farm_route_changed"
                        });

            var payments = new PurchaseBudget(snapshot, commitmentLedger, AcquisitionPayment);
            var farmInputs = modelOutput.Actions.Any(a => FarmInputSupply.Applies(a.OptionId))
                ? FarmInputSupply.Create(snapshot, commitmentLedger) : null;
            var machineLoads = new MachineLoadBudget();
            var items = modelOutput.Actions
                .Select((action, index) => CompileAction(
                    action,
                    snapshot,
                    modelOutput.GoalId,
                    modelOutput.ExecutionMode,
                    modelOutput.Actor,
                    diagnostics.Count > 0,
                    commitmentLedger,
                    commitmentRead,
                    payments,
                    farmInputs,
                    machineLoads,
                    index > 0 && planSteps is not null && action.OptionId == "executor.traverse_connector"
                        ? PlanTileProjection.EndTile(snapshot, planSteps, index) : null,
                    planSteps is not null && modelOutput.ExecutionMode == "training_singleplayer" &&
                        IsKartEntry(modelOutput.Actions, index, snapshot)))
                .ToArray();
            if (planSteps is not null && diagnostics.Count == 0)
                for (var i = 0; i < items.Length; i++)
                    if (AdjacentWorkApproach.Applies(planSteps[i]) && AdjacentWorkApproach.Read(planSteps[i]) is { } route &&
                        items[i].NormalizedCommand.Steps is [var work] && work.StepType == planSteps[i].Kind &&
                        work.StepType is not ("collect_crab_pot" or "rummage_garbage"))
                        work.EstimatedTicks = AdjacentWorkApproach.Ticks(work.StepType, route.MovementTileCount, route.RefillWalkTiles);
            var blocked = diagnostics.Count > 0 || items.Any(item => item.Status == "blocked");

            return new ActionQueueEnvelope
            {
                QueueId = "queue." + Guid.NewGuid().ToString("N"),
                SourceModelOutputId = modelOutput.ModelOutputId,
                SourceModel = modelOutput.SourceModel,
                StateHash = snapshot.StateHash,
                GoalId = modelOutput.GoalId,
                ExecutionMode = modelOutput.ExecutionMode,
                Actor = modelOutput.Actor,
                Status = blocked ? "blocked" : "pending",
                Items = items,
                CompilerDiagnostics = diagnostics.ToArray()
            };
        }

        public ActionQueueEnvelope Compile(
            SmallModelPlanEnvelope planOutput,
            SnapshotEnvelope snapshot,
            StrategyCommitmentLedger? commitmentLedger = null,
            StrategyCommitmentRead? commitmentRead = null)
        {
            var actions = new List<SmallModelAction>();
            var activeMenuOpenBeforeStep = ActiveMenuOpen(snapshot);
            var activeMenuTypeBeforeStep = activeMenuOpenBeforeStep ? ActiveMenuType(snapshot) : string.Empty;
            var playerLocationBeforeStep = ReadStateFieldString(
                snapshot,
                "player",
                "location_id");
            var playerTileXBeforeStep = ReadStateFieldIntOptional(
                snapshot,
                "player",
                "tile_x");
            var playerTileYBeforeStep = ReadStateFieldIntOptional(
                snapshot,
                "player",
                "tile_y");
            var routedSteps = ExpandCrossLocationMovePrefix(planOutput, snapshot);
            var actionableSteps = RemoveSatisfiedMovePrefix(
                routedSteps,
                snapshot);
            var expandedSteps = ExpandMoveRouteRepairs(
                actionableSteps,
                snapshot);
            for (var index = 0; index < expandedSteps.Length; index++)
            {
                var step = expandedSteps[index];
                actions.Add(PlanStepToAction(
                    step,
                    index,
                    expandedSteps.Length,
                    index > 0 && ShopMenuReadinessWaitMatchesPurchase(
                        expandedSteps[index - 1],
                        step),
                    activeMenuOpenBeforeStep,
                    activeMenuTypeBeforeStep,
                    playerLocationBeforeStep,
                    playerTileXBeforeStep,
                    playerTileYBeforeStep));
                if (PlanTileProjection.MovesOnMap(step, playerLocationBeforeStep))
                {
                    playerTileXBeforeStep = step.TargetTileX;
                    playerTileYBeforeStep = step.TargetTileY;
                }
                if (string.Equals(step.Kind, "close_menu", StringComparison.Ordinal) ||
                    StepClosesMenu(step))
                {
                    activeMenuOpenBeforeStep = false;
                    activeMenuTypeBeforeStep = string.Empty;
                }
                else if (StepOpensMenu(step))
                {
                    activeMenuOpenBeforeStep = true;
                    activeMenuTypeBeforeStep = InferredOpenedMenuType(step);
                }
            }

            var actionEnvelope = new SmallModelActionEnvelope
            {
                ModelOutputId = string.IsNullOrWhiteSpace(planOutput.PlanId)
                    ? "plan." + Guid.NewGuid().ToString("N")
                    : planOutput.PlanId,
                SourceModel = planOutput.SourceModel,
                StateHash = planOutput.StateHash,
                GoalId = planOutput.GoalId,
                ExecutionMode = planOutput.ExecutionMode,
                Actor = planOutput.Actor,
                Actions = actions.ToArray()
            };

            if (planOutput.SchemaVersion != "small_model_plan.v1")
            {
                actionEnvelope.SchemaVersion = "unsupported_plan_schema:" + planOutput.SchemaVersion;
            }

            var queue = CompileEnvelope(actionEnvelope, snapshot, commitmentLedger, expandedSteps, commitmentRead);
            queue.CandidateAudit = planOutput.CandidateAudit;
            return queue;
        }

    }
}
