#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SnapshotDirectory,
    [Parameter(Mandatory)][ValidateRange(1, 999999)][int]$Iteration,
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
function Read-Artifact([string]$prefix, [type]$contract) {
    $file = Join-Path $SnapshotDirectory ('{0}-{1:D4}.json' -f $prefix, $Iteration)
    $text = [StardewAI.Core.Infrastructure.ContentAddressedJsonArtifactReader]::ReadAllText($file)
    return [Text.Json.JsonSerializer]::Deserialize($text, $contract, $options)
}
$snapshot = Read-Artifact 'before-snapshot' ([StardewAI.Contracts.State.SnapshotEnvelope])
$plan = Read-Artifact 'model-plan' ([StardewAI.Contracts.Execution.SmallModelPlanEnvelope])
$queue = Read-Artifact 'compiled-queue' ([StardewAI.Contracts.Execution.ActionQueueEnvelope])
$review = [StardewAI.Core.Training.TeacherWateringRouteReplay]::Review($snapshot, $plan, $queue)

# Check only the recorded reference after projection. Per-tile candidate completions do not
# imply a single Teacher preference label, and fresh rebindings can change later item IDs.
$execution = Read-Artifact 'execution' ([Text.Json.JsonElement])
$receipt = $execution.GetRawText() | ConvertFrom-Json -Depth 100
$after = Read-Artifact 'after-snapshot' ([StardewAI.Contracts.State.SnapshotEnvelope])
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
[Text.Json.JsonSerializer]::Serialize($review, $review.GetType(), $options)
