using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StardewAI.Contracts.Execution;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Training;
using StardewAI.Core.Execution;
using StardewAI.Core.Infrastructure;
using StardewAI.Core.OptionRegistry;

namespace StardewAI.Core.Training;

public sealed record TeacherWateringRoute(
    string[] Order, CropMaintenanceRouteEvaluation End, int Minutes, double Energy, int Water);

public sealed record TeacherWateringAlternative(
    string Status, TeacherWateringRoute? Route, int? MinutesSaved);

// Offline only. A complete maintenance queue is the unit of comparison, not a day or a training label.
public sealed record TeacherWateringRouteReplay(
    string StateHash, TeacherWateringRoute Reference, TeacherWateringAlternative[] Alternatives)
{
    public static TeacherWateringRouteReplay Review(
        SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan, ActionQueueEnvelope queue)
        => Compare(snapshot, plan, queue, Array.Empty<string>(), null);

    // The caller supplies obligations, never future inventory, eligibility or predicted rewards.
    public static TeacherWateringRouteReplay ProjectThroughMove(
        SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan, ActionQueueEnvelope queue,
        string[] nextWateringIds, int standX, int standY)
    {
        if (nextWateringIds.Length is < 2 or > 4)
            throw new InvalidDataException("watering_replay_continuation_size");
        return Compare(snapshot, plan, queue, nextWateringIds, (standX, standY));
    }

    private static TeacherWateringRouteReplay Compare(
        SnapshotEnvelope snapshot, SmallModelPlanEnvelope plan, ActionQueueEnvelope queue,
        string[] nextWateringIds, (int X, int Y)? nextStand)
    {
        var hash = snapshot.StateHash;
        if (hash != SnapshotHash.ComputeStateHash(snapshot.State) || plan.StateHash != hash ||
            plan.ExecutionMode != ExecutionTargetProfiles.TrainingSingleplayer ||
            plan.Steps.Length is < 2 or > 4 || plan.PrimaryCandidateIds is not null ||
            string.IsNullOrWhiteSpace(plan.GoalId) || string.IsNullOrWhiteSpace(plan.PlanId))
            throw new InvalidDataException("watering_replay_source_or_scope_mismatch");

        var first = ReadBoundOrder(plan, queue);
        var ids = first.Concat(nextWateringIds).ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new InvalidDataException("watering_replay_duplicate_target");
        var clock = SnapshotGameClockBudgetReader.CurrentTime(snapshot)
            ?? throw new InvalidDataException("watering_replay_missing_clock");
        var availability = new CandidateOptionAvailabilityEvaluator().Evaluate(
            snapshot, new[] { "farm.maintain_crops" }, includeExecutorCalibrationOptions: true);
        var rows = new EventCandidateRanker().Rank(new BaselineTrainingReport(), availability, plan.GoalId)
            .Where(c => c.Kind == "water_crop_tile" && c.Available && c.TimelineStatus == "ready_now" &&
                c.BlockReasons.Length == 0 && c.TileX.HasValue && c.TileY.HasValue)
            .ToDictionary(c => c.CandidateId, StringComparer.Ordinal);
        if (ids.Any(id => !rows.TryGetValue(id, out var row) || row.LocationId != plan.Steps[0].TargetLocation))
            throw new InvalidDataException("watering_replay_candidate_not_visible");

        var compiler = new DailyPlanCompiler();
        var actions = new ActionQueueCompiler();
        var reference = Measure(ids) ?? throw new InvalidDataException("watering_replay_reference_not_feasible");
        var alternatives = new List<TeacherWateringAlternative>();
        foreach (var order in AlternativeOrders(first, nextWateringIds))
        {
            var route = Measure(order);
            if (route is null)
                alternatives.Add(new("not_feasible", null, null));
            else if (route.End.EndTileX != reference.End.EndTileX || route.End.EndTileY != reference.End.EndTileY)
                alternatives.Add(new("different_end_position", route, null));
            else
                alternatives.Add(new("same_service", route, reference.Minutes - route.Minutes));
        }
        return new(hash, reference, alternatives.ToArray());

        TeacherWateringRoute? Measure(string[] order)
        {
            // These ranks are local to this replay, never the recorded ranking or an online policy.
            var candidates = order.Select(id => rows[id]).ToArray();
            for (var k = 0; k < candidates.Length; k++) candidates[k].Rank = k + 1;
            var compiled = compiler.CompileWithJointCalendar(candidates, hash, clock, plan.GoalId,
                plan.ExecutionMode, order.Length, DailyPlanResourceBudget.AvailablePlanMinutes(clock, candidates),
                DailyPlanResourceBudget.JointEnergyBudget(snapshot));
            if (compiled.Steps.Length != order.Length) return null;
            var rebuilt = actions.Compile(compiled, snapshot);
            if (rebuilt.Status != "pending" || !ReadBoundOrder(compiled, rebuilt).SequenceEqual(order)) return null;
            var targets = candidates.Select(c =>
                new CropMaintenanceTileTarget(c.TileX!.Value, c.TileY!.Value, false, true, false, false)).ToArray();
            var budget = CropMaintenanceCapacityEvaluator.EvaluateWateringOrder(
                snapshot, candidates[0].LocationId, targets, out var end, nextStand);
            if (end is null || budget.BlockingReasons.Length != 0) return null;
            return new(order, end.Value, budget.RequiredGameMinutes, budget.RequiredEnergy,
                budget.WateringCanBottomless == true ? 0 : budget.WaterActionCount);
        }
    }

    // At most 23 + 23 within-batch changes and 16 exchanges. Do not expand to eight factorial.
    private static IEnumerable<string[]> AlternativeOrders(string[] first, string[] second)
    {
        foreach (var order in Permutations(first.ToArray(), 0))
            if (!order.SequenceEqual(first))
                yield return order.Concat(second).ToArray();
        foreach (var order in Permutations(second.ToArray(), 0))
            if (!order.SequenceEqual(second))
                yield return first.Concat(order).ToArray();
        for (var i = 0; i < first.Length; i++)
        for (var j = first.Length; j < first.Length + second.Length; j++)
        {
            var order = first.Concat(second).ToArray();
            (order[i], order[j]) = (order[j], order[i]);
            yield return order;
        }
    }

    private static IEnumerable<string[]> Permutations(string[] ids, int index)
    {
        if (index == ids.Length)
        {
            yield return ids.ToArray();
            yield break;
        }
        for (var i = index; i < ids.Length; i++)
        {
            (ids[index], ids[i]) = (ids[i], ids[index]);
            foreach (var order in Permutations(ids, index + 1))
                yield return order;
            (ids[index], ids[i]) = (ids[i], ids[index]);
        }
    }

    private static string[] ReadBoundOrder(SmallModelPlanEnvelope plan, ActionQueueEnvelope queue)
    {
        var actor = ExecutionTargetProfiles.CreateActor(plan.ExecutionMode);
        bool MatchesActor(ActionActorRef value) => value.ActorId == actor.ActorId &&
            value.ActorType == actor.ActorType && value.ControlSurface == actor.ControlSurface;
        if (!MatchesActor(plan.Actor) || !MatchesActor(queue.Actor) || string.IsNullOrWhiteSpace(queue.QueueId) ||
            queue.Status != "pending" || queue.StateHash != plan.StateHash ||
            queue.SourceModelOutputId != plan.PlanId || queue.GoalId != plan.GoalId ||
            queue.ExecutionMode != plan.ExecutionMode || queue.Items.Length != plan.Steps.Length)
            throw new InvalidDataException("watering_replay_queue_mismatch");
        var ids = new string[plan.Steps.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var step = plan.Steps[i];
            var item = queue.Items[i];
            var command = item.NormalizedCommand;
            bool Exact(string key, string value) => command.Parameters.Where(p => p.Name == key)
                .Select(p => p.Value).SequenceEqual(new[] { value });
            var id = $"water:{step.TargetLocation}:{step.TargetTileX},{step.TargetTileY}";
            if (step.Kind != "water_crop" || step.TargetLocation != plan.Steps[0].TargetLocation ||
                !step.TargetTileX.HasValue || !step.TargetTileY.HasValue ||
                !step.Preconditions.Where(p => p.StartsWith("candidate_id:", StringComparison.Ordinal))
                    .SequenceEqual(new[] { "candidate_id:" + id }) ||
                item.SourceActionId != step.StepId || item.OptionId != "executor.water_crop" ||
                item.Status != "pending" || item.BlockingReasons.Length != 0 ||
                !MatchesActor(command.Actor) || command.ExecutionMode != plan.ExecutionMode ||
                command.StateHash != plan.StateHash || command.OptionId != item.OptionId ||
                !Exact("target_location", step.TargetLocation) ||
                !Exact("target_tile_x", step.TargetTileX.Value.ToString()) ||
                !Exact("target_tile_y", step.TargetTileY.Value.ToString()) ||
                command.Steps.Length != 1 || command.Steps[0].StepType != "water_crop" ||
                command.Steps[0].Target != $"{step.TargetLocation}({step.TargetTileX},{step.TargetTileY})")
                throw new InvalidDataException("watering_replay_action_mismatch");
            ids[i] = id;
        }
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new InvalidDataException("watering_replay_duplicate_target");
        return ids;
    }
}
