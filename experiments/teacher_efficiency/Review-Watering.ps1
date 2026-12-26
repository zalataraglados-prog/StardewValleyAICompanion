#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SnapshotDirectory,
    [Parameter(Mandatory)][ValidateRange(1, 999999)][int]$Iteration,
    [switch]$ThroughNextMove,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$bin = Join-Path $PSScriptRoot "../../src/StardewAI.Core/bin/$Configuration/netstandard2.1"
foreach ($name in 'StardewAI.Contracts.dll', 'StardewAI.Core.dll') {
    $path = (Resolve-Path -LiteralPath (Join-Path $bin $name)).Path
    $assembly = [Reflection.Assembly]::LoadFrom($path)
    if ($assembly.Location -ne $path -or
        $assembly.GetName().Version -ne [Reflection.AssemblyName]::GetAssemblyName($path).Version) {
        throw 'Use a fresh pwsh process with only the intended build loaded.'
    }
}
$options = [Text.Json.JsonSerializerOptions]::new([Text.Json.JsonSerializerDefaults]::Web)
function Read-Artifact([int]$index, [string]$prefix, [type]$contract) {
    $file = Join-Path $SnapshotDirectory ('{0}-{1:D4}.json' -f $prefix, $index)
    $text = [StardewAI.Core.Infrastructure.ContentAddressedJsonArtifactReader]::ReadAllText($file)
    return [Text.Json.JsonSerializer]::Deserialize($text, $contract, $options)
}
function Read-WateringBatch([int]$index) {
    $snapshot = Read-Artifact $index 'before-snapshot' ([StardewAI.Contracts.State.SnapshotEnvelope])
    $plan = Read-Artifact $index 'model-plan' ([StardewAI.Contracts.Execution.SmallModelPlanEnvelope])
    $queue = Read-Artifact $index 'compiled-queue' ([StardewAI.Contracts.Execution.ActionQueueEnvelope])
    $review = [StardewAI.Core.Training.TeacherWateringRouteReplay]::Review($snapshot, $plan, $queue)

    # Check only the recorded reference after projection. Per-tile candidate completions do not
    # imply a single Teacher preference label, and fresh rebindings can change later item IDs.
    $execution = Read-Artifact $index 'execution' ([Text.Json.JsonElement])
    $receipt = $execution.GetRawText() | ConvertFrom-Json -Depth 100
    $after = Read-Artifact $index 'after-snapshot' ([StardewAI.Contracts.State.SnapshotEnvelope])
    $count = $queue.Items.Length
    if ($receipt.queue_id -cne $queue.QueueId -or $receipt.source_state_hash -cne $snapshot.StateHash -or
        $receipt.queue_progress_verified -isnot [bool] -or !$receipt.queue_progress_verified -or $receipt.status -cne 'applied' -or
        $receipt.planned_item_count -ne $count -or $receipt.executed_item_count -ne $count -or
        $receipt.final_pending_item_count -ne 0 -or $receipt.step_results.Count -ne $count -or
        $receipt.after_state_hash -cne $after.StateHash -or
        [StardewAI.Contracts.State.SnapshotHash]::ComputeStateHash($after.State) -cne $after.StateHash) {
        throw 'Reference receipt does not cover the recorded queue.'
    }
    $hash = $snapshot.StateHash
    for ($i = 0; $i -lt $count; $i++) {
        $step = $receipt.step_results[$i]
        $target = $plan.Steps[$i]
        if ($step.queue_item_index -ne $i -or $step.effective_before_state_hash -cne $hash -or
            !$step.after_state_hash -or $step.after_snapshot_fresh -isnot [bool] -or !$step.after_snapshot_fresh -or
            $step.option_id -cne 'executor.water_crop' -or $step.status -cne 'applied' -or
            $step.primitive_verification_status -cne 'verified' -or $step.watered_count -ne 1 -or
            $step.tool_power -ne 0 -or $step.target_location -cne $target.TargetLocation -or
            $step.target_tile_x -ne $target.TargetTileX -or $step.target_tile_y -ne $target.TargetTileY) {
            throw "Reference watering mismatch at step $i."
        }
        $hash = $step.after_state_hash
    }
    $player = $after.State['player'].GetRawText() | ConvertFrom-Json
    $first = $receipt.step_results[0]
    $last = $receipt.step_results[-1]
    if ($hash -cne $after.StateHash -or $player.location_id.status -cne 'available' -or
        $player.tile_x.status -cne 'available' -or $player.tile_y.status -cne 'available' -or
        $player.location_id.value -cne $plan.Steps[0].TargetLocation -or
        $null -in @($first.water_before, $last.water_after, $first.energy_before, $last.energy_after) -or
        $player.tile_x.value -ne $review.Reference.End.EndTileX -or $player.tile_y.value -ne $review.Reference.End.EndTileY -or
        $first.water_before - $last.water_after -ne $review.Reference.Water -or
        [Math]::Abs($first.energy_before - $last.energy_after - $review.Reference.Energy) -gt 0.001) {
        throw 'Reference end position or resource use differs from the projection.'
    }
    return @{ Before=$snapshot; After=$after; Plan=$plan; Queue=$queue; Review=$review; Run=$receipt.run_id }
}

function Assert-Join($end, $start) {
    # Projection fields can differ between two captures at the same game tick.
    if (!$end.SaveId.Value -or !$end.PlayerId.Value -or $end.SaveId.Value -cne $start.SaveId.Value -or
        $end.PlayerId.Value -cne $start.PlayerId.Value -or $end.GameTick -ne $start.GameTick) {
        throw 'Non-contiguous save, player or tick.'
    }
    foreach ($section in 'player','time') {
        $a = $end.State[$section].GetRawText() | ConvertFrom-Json
        $b = $start.State[$section].GetRawText() | ConvertFrom-Json
        $fields = if ($section -eq 'player') { 'location_id','tile_x','tile_y','energy' } else { 'total_days','time' }
        foreach ($key in $fields) {
            if ($a.$key.status -cne 'available' -or $b.$key.status -cne 'available' -or
                $null -eq $a.$key.value -or $a.$key.value -cne $b.$key.value) {
                throw "Non-contiguous field: $section.$key."
            }
        }
        if ($section -eq 'player' -and ($a.watering_can_state.status -cne 'available' -or
            $b.watering_can_state.status -cne 'available' -or
            $a.watering_can_state.value.water_left -ne $b.watering_can_state.value.water_left)) {
            throw 'Non-contiguous watering can.'
        }
    }
}

$first = Read-WateringBatch $Iteration
$review = $first.Review
if ($ThroughNextMove) {
    $second = Read-WateringBatch ($Iteration + 1)
    $index = $Iteration + 2
    $before = Read-Artifact $index 'before-snapshot' ([StardewAI.Contracts.State.SnapshotEnvelope])
    $queue = Read-Artifact $index 'compiled-queue' ([StardewAI.Contracts.Execution.ActionQueueEnvelope])
    $receipt = (Read-Artifact $index 'execution' ([Text.Json.JsonElement])).GetRawText() | ConvertFrom-Json -Depth 100
    Assert-Join $first.After $second.Before
    Assert-Join $second.After $before
    $move = $queue.Items[0]
    $step = $receipt.step_results[0]
    $command = $move.NormalizedCommand
    $location = $first.Plan.Steps[0].TargetLocation
    if (!$first.Run -or $first.Run -cne $second.Run -or $first.Run -cne $receipt.run_id -or
        $first.Plan.GoalId -cne $second.Plan.GoalId -or $queue.ExecutionMode -cne $first.Plan.ExecutionMode -or
        $queue.Actor.ActorId -cne $first.Plan.Actor.ActorId -or $queue.QueueId -cne $receipt.queue_id -or
        $before.StateHash -cne [StardewAI.Contracts.State.SnapshotHash]::ComputeStateHash($before.State) -or
        $queue.StateHash -cne $before.StateHash -or $command.StateHash -cne $before.StateHash -or
        $step.effective_before_state_hash -cne $before.StateHash -or $queue.Status -cne 'pending' -or
        $move.Status -cne 'pending' -or $move.QueueItemId -cne $step.queue_item_id -or
        $move.OptionId -cne 'executor.move_to_tile' -or $step.option_id -cne $move.OptionId -or
        $command.OptionId -cne $move.OptionId -or $command.Steps.Length -ne 1 -or
        $command.Steps[0].StepType -cne 'move_to_tile' -or $step.status -cne 'applied' -or
        $step.primitive_verification_status -cne 'verified' -or $step.observed_effect -cnotmatch '^player\.tile=(\d+),(\d+)$') {
        throw 'Expected a bound and verified follow-up move.'
    }
    $x, $y = [int]$Matches[1], [int]$Matches[2]
    if ($command.Steps[0].Target -cne "$location($x,$y)") { throw 'Move target differs from observed tile.' }
    $review = [StardewAI.Core.Training.TeacherWateringRouteReplay]::ProjectThroughMove(
        $first.Before, $first.Plan, $first.Queue, $second.Review.Reference.Order, $x, $y)
}
[Text.Json.JsonSerializer]::Serialize($review, $review.GetType(), $options)
