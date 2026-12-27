function Find-RuntimeScenarioRoute {
    param($Edges, [string] $StartLocation, [string] $TargetLocation)
    if ($null -eq $Edges) { return @() }
    $resolvedEdges = @($Edges | Where-Object {
        $_.resolved -eq $true -and
        -not [string]::IsNullOrWhiteSpace([string]$_.from_location) -and
        -not [string]::IsNullOrWhiteSpace([string]$_.target_location) -and
        $null -ne $_.from_x -and $null -ne $_.from_y
    })
    $queue = New-Object System.Collections.Queue
    $queue.Enqueue($StartLocation)
    $visited = @{ $StartLocation = $true }
    $previousLocation = @{}
    $previousEdge = @{}
    while ($queue.Count -gt 0) {
        $location = [string]$queue.Dequeue()
        if ($location -eq $TargetLocation) { break }
        foreach ($edge in @($resolvedEdges | Where-Object { ([string]$_.from_location) -eq $location } | Sort-Object from_y, from_x, target_location)) {
            $next = [string]$edge.target_location
            if ($visited.ContainsKey($next)) { continue }
            $visited[$next] = $true
            $previousLocation[$next] = $location
            $previousEdge[$next] = $edge
            $queue.Enqueue($next)
        }
    }
    if (-not $visited.ContainsKey($TargetLocation)) { return @() }
    $path = @()
    $cursor = $TargetLocation
    while ($cursor -ne $StartLocation) {
        $edge = $previousEdge[$cursor]
        $path = @($edge) + $path
        $cursor = $previousLocation[$cursor]
    }
    return $path
}
