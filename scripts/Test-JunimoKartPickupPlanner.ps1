#requires -Version 7.4
# Offline decision fixtures only. No live game, save, simulated score or quest submission.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $GamePath,
    [string] $HarnessPath = (Join-Path $PSScriptRoot '../tools/StardewAI.RuntimeTestHarness/bin/Debug/net6.0'),
    [string] $Packages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' })
)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom("$Packages\lib.harmony\2.3.3\lib\net8.0\0Harmony.dll")
foreach($name in 'MonoGame.Framework.dll','xTile.dll','StardewValley.GameData.dll','Stardew Valley.dll','StardewModdingAPI.dll'){
    [void][Reflection.Assembly]::LoadFrom((Join-Path $gamePath $name))
}
foreach($name in 'StardewAI.RuntimePrimitives.dll','StardewAI.Contracts.dll','StardewAI.RuntimeTestHarness.dll'){
    [void][Reflection.Assembly]::LoadFrom((Join-Path $harnessPath $name))
}
function New-KartFixture([int]$lastRail=29,[int]$nextRail=30) {
    $game=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([StardewValley.Minigames.MineCart])
    $game.tileSize=16
    $game.gameState=[StardewValley.Minigames.MineCart+GameStates]::Ingame
    $player=[StardewValley.Minigames.MineCart+PlayerMineCartCharacter]::new()
    $player.position=[Microsoft.Xna.Framework.Vector2]::new(100,142)
    $player.velocity=[Microsoft.Xna.Framework.Vector2]::new(120,0)
    $flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
    $player.GetType().GetField('_game',$flags).SetValue($player,$game)
    $game.GetType().GetField('player',$flags).SetValue($game,$player)
    foreach($field in '_tracks','_entities','_collectedFruit'){
        $info=$game.GetType().GetField($field,$flags)
        $info.SetValue($game,[Activator]::CreateInstance($info.FieldType))
    }
    $tracks=$game.GetType().GetField('_tracks',$flags).GetValue($game)
    $entities=$game.GetType().GetField('_entities',$flags).GetValue($game)
    for($i=0;$i -lt 30;$i++){
        if($i -gt $lastRail -and $i -lt $nextRail){continue}
        $rail=[StardewValley.Minigames.MineCart+Track]::new('Straight',$false)
        $rail.position=[Microsoft.Xna.Framework.Vector2]::new(16*$i,144)
        $list=[Collections.Generic.List[StardewValley.Minigames.MineCart+Track]]::new()
        $list.Add($rail)
        $tracks.Add($i,$list)
    }
    $type=[StardewAI.RuntimeTestHarness.ModEntry].GetNestedType('ActiveJunimoKart','NonPublic')
    $active=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($type)
    $type.GetField('<Game>k__BackingField',$flags).SetValue($active,$game)
    $active.Pickups=[Activator]::CreateInstance($type.GetProperty('Pickups').PropertyType)
    return @{active=$active;entities=$entities;game=$game;player=$player}
}
function Get-KartDecision($fixture) {
    $choice=[StardewAI.RuntimeTestHarness.ModEntry].GetMethod('ShouldPressJunimoKartInput',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($fixture.active))
    $plan = if ($choice) { $fixture.active.LastJumpPlan }
    return [pscustomobject]@{Jump=$choice;Landing=$plan.LandingX;Hold=$plan.HoldTicks;Runway=$plan.ForwardRunway;Gain=$plan.PickupGain;Coins=$plan.Pickups.Coins;Fruit=$plan.Pickups.Fruits;Fallback=$fixture.active.PlannerFallbacks}
}
function Add-KartReward($f,[int]$x,[int]$y,[switch]$Fruit) {
    $item=if($Fruit){[StardewValley.Minigames.MineCart+Fruit]::new('Cherry')}else{[StardewValley.Minigames.MineCart+Coin]::new()}
    $item.position=[Microsoft.Xna.Framework.Vector2]::new($x,$y)
    $f.entities.Add($item)
}
$cases = [ordered]@{}
$f = New-KartFixture
$cases['flat'] = Get-KartDecision $f
Add-KartReward $f 144 104 -Fruit
$cases['fruit'] = Get-KartDecision $f
$f = New-KartFixture
foreach ($x in 132,144,156) { Add-KartReward $f $x 104 }
$cases['coin-line'] = Get-KartDecision $f
foreach ($item in $f.entities) { $item.collected = $true }
$cases['already-taken'] = Get-KartDecision $f
$f = New-KartFixture 9 29
foreach ($x in 132,144,156) { Add-KartReward $f $x 104 }
$cases['gap'] = Get-KartDecision $f
$f = New-KartFixture
Add-KartReward $f 144 70
$cases['high-coin'] = Get-KartDecision $f
Add-KartReward $f 144 128 -Fruit
$cases['keep-fruit'] = Get-KartDecision $f
$f = New-KartFixture 6 16
$f.player.position = [Microsoft.Xna.Framework.Vector2]::new(110,142)
$cases['edge-before'] = Get-KartDecision $f
$f.player.position = [Microsoft.Xna.Framework.Vector2]::new(114,142)
$cases['edge-after'] = Get-KartDecision $f


foreach ($name in 'flat','already-taken','gap','keep-fruit','edge-before') {
    if ($cases[$name].Jump) { throw "Unexpected jump in $name" }
}
foreach ($name in 'fruit','coin-line','high-coin','edge-after') {
    $step = $cases[$name]
    if (!$step.Jump -or $step.Fallback -or $step.Runway -lt 32) {
        throw "Expected a planned jump with safe landing in $name"
    }
}
if ($cases.fruit.Fruit -ne 1 -or $cases.fruit.Gain -ne 1000 -or
    $cases['coin-line'].Coins -ne 3 -or $cases['coin-line'].Gain -ne 90 -or
    $cases['high-coin'].Gain -ne 30 -or $cases['edge-after'].Landing -lt 252) {
    throw 'Pickup projection or far-rail landing mismatch.'
}
# At X=152 the oncoming bubble at X=160 would hit the cart on the next tick.
$f = New-KartFixture 6 9
$bubble = [StardewValley.Minigames.MineCart+Bubble]::new(180,12)
$bubble.position = [Microsoft.Xna.Framework.Vector2]::new(165,136)
$f.entities.Add($bubble)
$cases['bubble-exit'] = Get-KartDecision $f
$exit = $cases['bubble-exit']
if (!$exit.Jump -or $exit.Fallback -or $exit.Landing -lt 168 -or $exit.Runway -lt 32) {
    throw "Unsafe landing before moving bubble: $($exit.Landing)"
}
# Three sticky rails followed by a flat upper ledge, and the same climb
# with the ledge removed. Only the first route offers a safe speed bypass.
$f=New-KartFixture
$flags=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$f.game.GetType().GetField('currentTheme',$flags).SetValue($f.game,5)
$f.player.velocity=[Microsoft.Xna.Framework.Vector2]::new(100,0)
$rails=$f.game.GetType().GetField('_tracks',$flags).GetValue($f.game)
foreach($i in 7..9) {
    $rails[$i][0].trackType = [StardewValley.Minigames.MineCart+Track+TrackType]::SlimeUpSlope
    $rails[$i][0].position=[Microsoft.Xna.Framework.Vector2]::new($i*16,(144-16*($i-7)))
}
foreach($i in 10..29){$rails[$i][0].position=[Microsoft.Xna.Framework.Vector2]::new($i*16,96)}
$cases['sticky-climb'] = Get-KartDecision $f
if (!$cases['sticky-climb'].Jump -or $cases['sticky-climb'].Landing -lt 160 -or
    $cases['sticky-climb'].Fallback -or $f.active.Pickups.SlopeJumps -ne 1) {
    throw 'Expected a safe jump past the sticky rails.'
}
foreach ($i in 10..29) { [void]$rails.Remove($i) }
$cases['sticky-no-exit'] = Get-KartDecision $f
if ($cases['sticky-no-exit'].Jump) { throw 'A sticky rail alone cannot force a blind jump.' }
$cases | ConvertTo-Json -Depth 4
