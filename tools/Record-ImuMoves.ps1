<#
.SYNOPSIS
  M10 G0: records the glasses' IMU while a voice tells you which body move to make, and writes
  the move labels with wall-clock times next to the recording (for the step detector).
.DESCRIPTION
  Run in Windows PowerShell 5.1 (it has System.Speech):
    powershell -ExecutionPolicy Bypass -File tools\Record-ImuMoves.ps1 -Mode standing
    powershell -ExecutionPolicy Bypass -File tools\Record-ImuMoves.ps1 -Mode seated
    powershell -ExecutionPolicy Bypass -File tools\Record-ImuMoves.ps1 -Mode camera   # G2b: + colour camera, seated then standing
  Output: artifacts\imu\g0\<mode>-<time>.xrcap (+ .xrimu) and <mode>-<time>.labels.csv
  (utc, label, role, seconds). The .xrcap chunks carry wall-clock times, so labels line up with samples.
  Needs: glasses connected, no workspace or head look running, xrs built (dotnet build tools/XrealScreen.Cli).
#>
param(
    [Parameter(Mandatory)][ValidateSet('standing', 'seated', 'camera')][string]$Mode,
    [int]$Repeats = 10,
    [int]$ReadySeconds = 10,
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot '..\artifacts\imu\g0' } # $PSScriptRoot is empty in param defaults on PS 5.1
Add-Type -AssemblyName System.Speech
$voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
$voice.Rate = 1

# (label, role, spoken text, seconds until the next prompt)
$moves = New-Object System.Collections.Generic.List[object]
function Add-Move($label, $role, $text, $seconds) { $moves.Add(@($label, $role, $text, $seconds)) }

if ($Mode -eq 'standing') {
    foreach ($i in 1..$Repeats) { Add-Move 'step_forward' 'out' 'Step forward' 3.5; Add-Move 'step_back' 'return' 'Back' 3.5 }
    foreach ($i in 1..$Repeats) { Add-Move 'step_back' 'out' 'Step back' 3.5; Add-Move 'step_forward' 'return' 'Forward' 3.5 }
    foreach ($i in 1..$Repeats) { Add-Move 'step_left' 'out' 'Step left' 3.5; Add-Move 'step_right' 'return' 'Middle' 3.5 }
    foreach ($i in 1..$Repeats) { Add-Move 'step_right' 'out' 'Step right' 3.5; Add-Move 'step_left' 'return' 'Middle' 3.5 }
    foreach ($i in 1..5) { Add-Move 'crouch' 'out' 'Crouch' 3; Add-Move 'stand_up' 'return' 'Stand up' 3 }
    foreach ($i in 1..5) { Add-Move 'hop' 'out' 'Hop' 4 }
    foreach ($i in 1..5) { Add-Move 'double_nod' 'out' 'Nod twice' 4 }
    Add-Move 'walk_in_place_slow' 'out' 'Walk in place, slowly' 20
    Add-Move 'walk_in_place_fast' 'out' 'Now faster, like running' 15
    Add-Move 'still' 'return' 'Stop and stand still' 4
}
elseif ($Mode -eq 'camera') {
    # G2b: can the colour camera see leans and steps? Seated first, then standing; hands down, out of view.
    foreach ($dir in 'forward', 'back', 'left', 'right') {
        foreach ($i in 1..6) { Add-Move "lean_$dir" 'out' "Lean $dir" 3; Add-Move 'upright' 'return' 'Upright' 3 }
    }
    Add-Move 'free_look' 'out' 'Look around freely while sitting, but do not lean. Forty seconds.' 40
    Add-Move 'stand_transition' 'out' 'Now stand up, in the middle, and look ahead.' 8
    foreach ($i in 1..5) { Add-Move 'step_forward' 'out' 'Step forward' 3.5; Add-Move 'step_back' 'return' 'Back' 3.5 }
    foreach ($i in 1..5) { Add-Move 'step_left' 'out' 'Step left' 3.5; Add-Move 'step_right' 'return' 'Middle' 3.5 }
    foreach ($i in 1..5) { Add-Move 'step_right' 'out' 'Step right' 3.5; Add-Move 'step_left' 'return' 'Middle' 3.5 }
    Add-Move 'free_look' 'out' 'Look around freely while standing, but do not step. Forty seconds.' 40
}
else {
    foreach ($dir in 'forward', 'back', 'left', 'right') {
        foreach ($i in 1..$Repeats) { Add-Move "lean_$dir" 'out' "Lean $dir" 3; Add-Move 'upright' 'return' 'Upright' 3 }
    }
    foreach ($i in 1..5) { Add-Move 'double_nod' 'out' 'Nod twice' 4 }
}
if ($Mode -ne 'camera') { Add-Move 'free_look' 'out' 'Now look around freely, like in a game, but do not step or lean. One minute.' 60 }
Add-Move 'end' 'out' 'Done. Thank you.' 2

$total = [int][Math]::Ceiling(($moves | ForEach-Object { $_[3] } | Measure-Object -Sum).Sum) + 12
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$base = Join-Path (Resolve-Path $OutDir) "$Mode-$stamp"
$xrs = Join-Path $PSScriptRoot '..\tools\XrealScreen.Cli\bin\Debug\net10.0-windows10.0.26100.0\xrs.exe'
if (-not (Test-Path $xrs)) { throw "xrs not built: dotnet build tools/XrealScreen.Cli" }

Write-Host "Get ready: recording starts in $ReadySeconds s"
$voice.Speak("Get ready. The recording starts in $ReadySeconds seconds.")
Start-Sleep -Seconds $ReadySeconds
Write-Host "Recording $total s to $base.xrcap"
$proc = Start-Process -FilePath $xrs -ArgumentList @('imu', 'record', '--seconds', $total, '--out', "$base.xrcap", '--note', "M10-G0-$Mode") `
    -NoNewWindow -PassThru -RedirectStandardOutput "$base.xrs.log" -RedirectStandardError "$base.xrs.err"
$cam = $null
if ($Mode -eq 'camera') {
    $cam = Start-Process -FilePath $xrs -ArgumentList @('camera', 'colour', '--seconds', $total, '--out', "$base.hevc") `
        -NoNewWindow -PassThru -RedirectStandardOutput "$base.cam.log" -RedirectStandardError "$base.cam.err"
}
$voice.Speak("Recording $Mode moves for about $([Math]::Round($total / 60)) minutes. Make sure the cable has slack. Stand in the middle and look ahead.")
if ($proc.HasExited) { throw "xrs stopped: $(Get-Content "$base.xrs.err" -Raw) $(Get-Content "$base.xrs.log" -Raw)" }
if ($cam -and $cam.HasExited) { $proc.Kill(); throw "camera stopped: $(Get-Content "$base.cam.err" -Raw) $(Get-Content "$base.cam.log" -Raw)" }

$rows = New-Object System.Collections.Generic.List[string]
$rows.Add('utc,label,role,seconds')
$n = 0
foreach ($m in $moves) {
    $n++
    $t0 = [DateTime]::UtcNow
    $rows.Add(('{0:o},{1},{2},{3}' -f $t0, $m[0], $m[1], $m[3]))
    Write-Host ("[{0}/{1}] {2}" -f $n, $moves.Count, $m[2])
    $voice.Speak($m[2])
    $left = $m[3] - ([DateTime]::UtcNow - $t0).TotalSeconds
    if ($left -gt 0) { Start-Sleep -Milliseconds ([int]($left * 1000)) }
}

$rows | Set-Content -Encoding UTF8 "$base.labels.csv"
$proc.WaitForExit()
if ($cam) { $cam.WaitForExit(); Get-Content "$base.cam.log" -Tail 2 }
Write-Host "Saved: $base.xrcap, $base.xrimu, $base.labels.csv"
Get-Content "$base.xrs.log" -Tail 3
