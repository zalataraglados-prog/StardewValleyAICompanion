#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ManifestPath,
    [Parameter(Mandatory)] [string] $BinaryRoot,
    [Parameter(Mandatory)] [string] $OutputPath,
    [ValidateRange(1, 64)] [int] $MaxCases = 16
)

$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw 'Replay output must be a new file.' }
$manifestFile = (Resolve-Path -LiteralPath $ManifestPath).Path
$manifestHash = (Get-FileHash -LiteralPath $manifestFile -Algorithm SHA256).Hash
$manifest = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json -Depth 64
$cases = @($manifest.cases)
if ($manifest.schema_version -ne 'native_contract_replay.v1' -or $cases.Count -lt 1 -or $cases.Count -gt $MaxCases) {
    throw 'Replay needs a supported manifest and a bounded, nonempty case list.'
}
$roles = @('queue', 'before', 'receipt', 'after')
$ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($case in $cases) {
    if ([string]::IsNullOrWhiteSpace($case.case_id) -or -not $ids.Add($case.case_id) -or
        [string]::IsNullOrWhiteSpace($case.run_id) -or $case.executor -notin @('product', 'runtime') -or
        $case.expected -notin @('accepted', 'rejected') -or
        ($case.expected -eq 'rejected' -and [string]::IsNullOrWhiteSpace($case.expected_rejection)) -or
        $case.scope -notin @('queue', 'product_frame') -or
        ($case.scope -eq 'product_frame' -and $case.executor -ne 'product')) {
        throw 'Invalid or duplicate replay case identity/profile.'
    }
    foreach ($role in $roles) {
        $inputFile = $case.inputs.$role
        if (-not [IO.Path]::IsPathFullyQualified([string]$inputFile.path) -or
            $inputFile.sha256 -notmatch '^[0-9a-fA-F]{64}$' -or
            [string]::Equals($output, [IO.Path]::GetFullPath($inputFile.path), [StringComparison]::OrdinalIgnoreCase)) {
            throw "Invalid replay input binding or output alias: $($case.case_id)/$role"
        }
    }
}
$assemblies = @('StardewAI.Contracts.dll', 'StardewAI.Core.dll', 'StardewAI.GoalConditionedBootstrap.dll')
$binaryPins = [ordered]@{}
foreach ($name in $assemblies) {
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $BinaryRoot $name))
    $binaryPins[$name] = (Get-FileHash -LiteralPath $assembly.Location -Algorithm SHA256).Hash
}
$bootstrap = [StardewAI.GoalConditionedBootstrap.CropTeacherSiteClearance].Assembly
$reader = $bootstrap.GetType('StardewAI.GoalConditionedBootstrap.NativeExecutionActionSourceReader', $true)
$method = $reader.GetMethod('ReadAppliedNativeWorkQueue', [Reflection.BindingFlags]'NonPublic,Static')
if ($null -eq $method -or $method.GetParameters().Count -ne 7) { throw 'Original native reader signature changed; update the diagnostic adapter, not the producer.' }

$timer = [Diagnostics.Stopwatch]::StartNew()
$results = [Collections.Generic.List[object]]::new()
$saveRoots = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($case in $cases) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $stage = 'inputs'; $status = 'input_error'; $detail = ''; $producerStatus = ''; $actionCount = 0
    $checkedInputs = [ordered]@{}
    try {
        foreach ($role in $roles) {
            $inputFile = $case.inputs.$role
            if (-not (Test-Path -LiteralPath $inputFile.path -PathType Leaf)) {
                throw [IO.FileNotFoundException]::new("Captured replay input missing: $role", $inputFile.path)
            }
            $hash = (Get-FileHash -LiteralPath $inputFile.path -Algorithm SHA256).Hash
            if ($hash -ine $inputFile.sha256) { throw [IO.InvalidDataException]::new("Captured input SHA256 mismatch: $role") }
            $checkedInputs[$role] = @{ path = $inputFile.path; sha256 = $hash }
        }
        $receipt = Get-Content -LiteralPath $case.inputs.receipt.path -Raw | ConvertFrom-Json -Depth 100
        $producerStatus = [string]$receipt.status
        if ($case.scope -eq 'queue' -and [string]::IsNullOrWhiteSpace($receipt.selected_candidate_id)) {
            throw 'Captured queue receipt lacks selected_candidate_id.'
        }
        $stage = 'consumer'
        $session = [StardewAI.Core.Infrastructure.InvocationReadSession]::Start([string[]]@($checkedInputs.Values | ForEach-Object { $_.path }))
        try {
            if ($case.scope -eq 'product_frame') {
                $native = [StardewAI.Core.Infrastructure.NativeExecutionFrameReader]::ReadVerifiedProduct(
                    $case.inputs.queue.path, $case.inputs.receipt.path, $case.inputs.after.path)
                if ($native.Result.RunId -cne $case.run_id -or -not [string]::Equals(
                    [IO.Path]::GetFullPath($native.BeforeSnapshotPath), [IO.Path]::GetFullPath($case.inputs.before.path),
                    [StringComparison]::OrdinalIgnoreCase)) { throw 'Native frame differs from the manifest run/before binding.' }
                $actions = @($native)
            }
            else {
                $native = $method.Invoke($null, @($case.inputs.queue.path, $case.inputs.before.path,
                    $case.inputs.receipt.path, $case.inputs.after.path, $case.run_id,
                    [string]$receipt.selected_candidate_id, [bool]($case.executor -eq 'product')))
                $actions = @($native.Actions)
            }
            $actionCount = $actions.Count
            foreach ($action in $actions) { [void]$saveRoots.Add([IO.Path]::GetFullPath($action.Request.SaveIsolationPath)) }
            $status = if ($producerStatus -eq 'applied') { 'accepted' } else { 'unsafe_acceptance' }
        }
        finally { $session.Dispose() }
    }
    catch {
        $errorObject = $_.Exception
        while ($errorObject.InnerException) { $errorObject = $errorObject.InnerException }
        $detail = $errorObject.Message
        if ($detail.Length -gt 1600) { $detail = $detail.Substring(0, 1600) }
        if ($stage -eq 'consumer') {
            $status = if ($errorObject -is [IO.FileNotFoundException] -or $errorObject -is [IO.DirectoryNotFoundException]) {
                'input_unavailable'
            } else { 'rejected' }
        }
    }
    foreach ($binding in $checkedInputs.Values) {
        if (-not (Test-Path -LiteralPath $binding.path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $binding.path -Algorithm SHA256).Hash -ine $binding.sha256) {
            $status = 'input_changed'; $detail = 'Captured input changed during read-only replay.'
        }
    }
    $results.Add([ordered]@{
        case_id = $case.case_id; scope = $case.scope; expected = $case.expected; status = $status
        expected_rejection = $case.expected_rejection
        matches_expected = ($status -eq $case.expected -and ($case.expected -ne 'rejected' -or
            [string]::Equals($detail, [string]$case.expected_rejection, [StringComparison]::Ordinal)))
        reported_producer_status = $producerStatus
        stage = $stage; first_rejection = $detail; native_action_count = $actionCount
        elapsed_ms = $watch.ElapsedMilliseconds; input_bindings = $checkedInputs
    })
}
foreach ($root in $saveRoots) {
    if ([string]::Equals($output, $root, [StringComparison]::OrdinalIgnoreCase) -or
        $output.StartsWith($root.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Diagnostic output must stay outside the original native save roots.'
    }
}
$findings = @($results | Where-Object { -not $_.matches_expected })
if ((Get-FileHash -LiteralPath $manifestFile -Algorithm SHA256).Hash -ine $manifestHash) {
    throw 'Replay manifest changed during read-only evaluation.'
}
$summary = [ordered]@{
    case_count = $results.Count; accepted = @($results | Where-Object status -eq 'accepted').Count
    expected_rejections = @($results | Where-Object { $_.status -eq 'rejected' -and $_.matches_expected }).Count
    unexpected_findings = $findings.Count; elapsed_ms = $timer.ElapsedMilliseconds
    first_finding = if ($findings.Count) { $findings[0] } else { $null }
}
$report = [ordered]@{
    schema_version = 'native_contract_replay_report.v1'; scope = 'original_native_wire_consumption_only'
    read_only_inputs = $true; game_started = $false; native_execution_replayed = $false
    formal_training_authorized = $false; strategy_quality_verified = $false
    reader_sha256 = (Get-FileHash -LiteralPath $bootstrap.Location -Algorithm SHA256).Hash
    consumer_assemblies_sha256 = $binaryPins
    manifest_sha256 = $manifestHash
    summary = $summary; cases = $results
}
$bytes = [Text.UTF8Encoding]::new($false).GetBytes(($report | ConvertTo-Json -Depth 32))
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
$stream = [IO.File]::Open($output, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
$summary | ConvertTo-Json -Depth 12
if ($findings.Count) { exit 2 }
