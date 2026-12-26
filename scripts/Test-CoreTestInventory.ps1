# Compare evaluated sources, not the spelling of Compile Include in the project.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../tests/StardewAI.Core.Tests')).Path

function Get-Sources([bool] $GameFree) {
    $result = dotnet msbuild (Join-Path $root 'StardewAI.Core.Tests.csproj') -nologo -getItem:Compile -p:Configuration=Release "-p:GameFreeGovernance=$GameFree"
    if ($LASTEXITCODE -ne 0) { throw "Compile evaluation failed (GameFreeGovernance=$GameFree): $result" }
    $items = ($result | Out-String | ConvertFrom-Json).Items.Compile
    if (!$items) { throw "Empty Compile evaluation (GameFreeGovernance=$GameFree)." }
    foreach ($item in $items) {
        $path = [IO.Path]::GetRelativePath($root, $item.FullPath).Replace('\', '/')
        # Shared linked sources outside the Core test directory have their own owners.
        if ($path.StartsWith('../')) { continue }
        if (!(Test-Path -LiteralPath $item.FullPath -PathType Leaf)) { throw "Missing Compile source: $path" }
        $path
    }
}

$default = @(Get-Sources $false)
$portable = @(Get-Sources $true)
$exceptions = @(Get-Content -LiteralPath (Join-Path $root 'GameFreeDefaultOnly.txt') |
    ForEach-Object { $_.Trim() } | Where-Object { $_ -and !$_.StartsWith('#') })
$classified = $portable + $exceptions
$problems = @(
    foreach ($path in $default) {
        if ($classified -cnotcontains $path) { "Not registered for GameFreeGovernance or explicitly default-only: $path" }
    }
    foreach ($group in ($classified | Group-Object -CaseSensitive)) {
        if ($group.Count -ne 1) { "Multiple registrations: $($group.Name)" }
        if ($default -cnotcontains $group.Name) { "Stale registration outside default Compile: $($group.Name)" }
    }
)
if ($problems) { throw ($problems -join [Environment]::NewLine) }
Write-Host "Core test sources: $($default.Count) default, $($portable.Count) game-free, $($exceptions.Count) default-only."
$portable | Sort-Object | ForEach-Object { Write-Output "GameFreeGovernance: $_" }
