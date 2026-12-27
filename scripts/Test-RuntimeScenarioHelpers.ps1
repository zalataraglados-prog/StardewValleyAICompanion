[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

# Shadow the transport within this test. No game or HTTP endpoint is required.
function Invoke-RestMethod {
    param($Method, $Uri, $ContentType, $Body, $Headers, $TimeoutSec)
    if ($Uri -eq 'mock://fail') { throw 'transport failure' }
    [pscustomobject]@{
        Method = $Method
        Url = $Uri
        ContentType = $ContentType
        Body = $Body
        Headers = $Headers
        Timeout = $TimeoutSec
    }
}

. (Join-Path $PSScriptRoot 'lib\RuntimeScenarioHttp.ps1')
. (Join-Path $PSScriptRoot 'lib\RuntimeScenarioRoute.ps1')

$body = [ordered]@{ plan = @{ targets = @('Town', 'Forest') }; selected = $false }
$post = Invoke-RuntimeScenarioJsonPost -Url 'mock://post' -Body $body -Depth 48 -TimeoutSeconds 180
if ($post.Method -ne 'Post' -or $post.Url -ne 'mock://post' -or $post.Timeout -ne 180 -or
    $post.ContentType -ne 'application/json; charset=utf-8' -or
    $post.Body -cne ($body | ConvertTo-Json -Depth 48)) { throw 'Scenario POST changed.' }
$get = Invoke-RuntimeScenarioJsonGet -Url 'mock://get' -TimeoutSeconds 30
if ($get.Method -ne 'Get' -or $get.Url -ne 'mock://get' -or $get.Timeout -ne 30 -or
    $get.Headers.Accept -ne 'application/json') { throw 'Scenario GET changed.' }
try {
    Invoke-RuntimeScenarioJsonPost -Url 'mock://fail' -Body $body -Depth 32 -TimeoutSeconds 1
    throw 'Transport error was swallowed.'
}
catch {
    if ($_.Exception.Message -ne 'transport failure') { throw }
}

function New-ScenarioTestEdge($From, $To, $X, $Y, $Resolved = $true) {
    [pscustomobject]@{ from_location = $From; target_location = $To; from_x = $X; from_y = $Y; resolved = $Resolved }
}

$edges = @(
    New-ScenarioTestEdge 'Farm' 'Shop' 0 0 $false
    New-ScenarioTestEdge 'Farm' 'Shop' $null 0
    New-ScenarioTestEdge 'Farm' 'Forest' 2 3
    New-ScenarioTestEdge 'Farm' 'Town' 3 2
    New-ScenarioTestEdge 'Town' 'Farm' 1 1
    New-ScenarioTestEdge 'Town' 'Shop' 1 2
    New-ScenarioTestEdge 'Forest' 'Shop' 1 1
)
$route = @(Find-RuntimeScenarioRoute -Edges $edges -StartLocation 'Farm' -TargetLocation 'Shop')
if ($route.Count -ne 2 -or -not [object]::ReferenceEquals($edges[3], $route[0]) -or
    -not [object]::ReferenceEquals($edges[5], $route[1])) { throw 'Ordered shortest path changed.' }
if (@(Find-RuntimeScenarioRoute -Edges $edges -StartLocation 'Farm' -TargetLocation 'Mine').Count -or
    @(Find-RuntimeScenarioRoute -Edges $edges -StartLocation 'Farm' -TargetLocation 'Farm').Count -or
    @(Find-RuntimeScenarioRoute -Edges $null -StartLocation 'Farm' -TargetLocation 'Shop').Count) {
    throw 'Unexpected route for missing or empty path.'
}
'Scenario HTTP and route checks passed.'
