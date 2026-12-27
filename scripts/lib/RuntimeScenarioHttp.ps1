# Parsed REST responses for scenario scripts. Raw evidence requests keep their separate wire handling.
function Invoke-RuntimeScenarioJsonPost {
    param([string] $Url, $Body, [int] $Depth, [int] $TimeoutSeconds)
    $json = $Body | ConvertTo-Json -Depth $Depth
    Invoke-RestMethod -Method Post -Uri $Url -ContentType "application/json; charset=utf-8" -Body $json -TimeoutSec $TimeoutSeconds
}

function Invoke-RuntimeScenarioJsonGet {
    param([string] $Url, [int] $TimeoutSeconds)
    Invoke-RestMethod -Method Get -Uri $Url -Headers @{ "Accept" = "application/json" } -TimeoutSec $TimeoutSeconds
}
