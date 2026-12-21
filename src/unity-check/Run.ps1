param([Parameter(Mandatory)][string]$GameDir, [switch]$Mission)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path
$version = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$player = Join-Path $PSScriptRoot 'Player'
$release = Join-Path $version 'Release'
$log = Join-Path $PSScriptRoot 'unity-player.log'
$output = Join-Path $PSScriptRoot 'player-output'
& (Join-Path $version 'Build.bat') $game
if ($LASTEXITCODE) { throw 'Release build failed' }
if ((Get-Item (Join-Path $game 'UnityPlayer.dll')).VersionInfo.FileMajorPart -ge 6000) { $release = Join-Path $release 'Unity6' }
robocopy $game $player /E /XD BepInEx /NFL /NDL /NJH /NJS /NP
if ($LASTEXITCODE -ge 8) { throw "Unity Player copy failed ($LASTEXITCODE)" }
$plugins = Join-Path $player 'BepInEx/plugins'
New-Item $plugins -ItemType Directory -Force | Out-Null
Copy-Item (Join-Path $game 'BepInEx/core') (Join-Path $player 'BepInEx') -Recurse -Force
dotnet build (Join-Path $PSScriptRoot 'UnityCheck.csproj') -t:Rebuild -c Release -o $output
if ($LASTEXITCODE) { throw 'Unity test build failed' }
if (Test-Path 'C:/msys64/mingw64/bin/g++.exe') { $env:Path="C:/msys64/mingw64/bin;$env:Path" }
g++ -shared -static -O2 (Join-Path $PSScriptRoot 'Timing.cpp') -o (Join-Path $player 'Timing.dll')
if ($LASTEXITCODE) { throw 'Timing build failed' }
Copy-Item (Join-Path $release 'NuclearOption.ThermalCamera.dll'), (Join-Path $output 'UnityCheck.dll') $plugins -Force
$result = Join-Path $player 'thermal-unity-results.txt'
Set-Content -LiteralPath $result -Value '' -NoNewline
$mode = if ($Mission) { '-thermalMission -screen-fullscreen 0 -screen-width 1600 -screen-height 900' } else { '-batchmode -force-gfx-direct' }
$success = if ($Mission) { 'MISSION CHECK PASSED' } else { 'UNITY CHECK PASSED' }
$run = Start-Process (Join-Path $player 'NuclearOption.exe') -WorkingDirectory $player -WindowStyle Hidden -ArgumentList $mode, '-force-d3d11', '-logFile', ('"' + $log + '"') -PassThru
if (!$run.WaitForExit(100000)) {
    Stop-Process -InputObject $run
    throw "Unity test timed out. See $log"
}
Get-Content -LiteralPath $result
if ($run.ExitCode -ne 0 -or !(Select-String -LiteralPath $result -SimpleMatch $success)) {
    throw "Unity test failed. See $log"
}
if ($Mission) {
    $frames = New-Item (Join-Path $release 'MissionFrames') -ItemType Directory -Force
    Copy-Item (Join-Path $player 'MissionFrames/*.png'), $result, (Join-Path $PSScriptRoot 'Mission.html') $frames.FullName -Force
    return
}
Copy-Item -LiteralPath $result -Destination $release -Force
foreach ($view in "visible","thermal") {
    foreach ($scene in "coast","coast-low","horizon","summit","Destroyer1","Frigate1","Fighter1","Multirole1","MBT1","AFV8_IFV","Fighter1-wide","Destroyer1-wide") {
        Copy-Item (Join-Path $player "$view-$scene.png") $release -Force
    }
}
