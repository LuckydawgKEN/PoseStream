<#
Takes a capture from the PoseStream app all the way into the game, in one step.

    .\add-emote.ps1 -Bvh "...\PoseStream_Take_20261201_141208.bvh" -Name "Wave"

What it does:
  1. Blender converts the BVH into an FBX with Mixamo bone names (bvh_to_fbx.py).
  2. The FBX is copied into the game project's Assets\Emotes\.
  3. Unity re-imports it as a HUMANOID clip and rebuilds the game scene, which
     wires the emote to the next free number key.

Why Unity does the retargeting and Blender does not: both the character and the
capture are humanoid rigs, so Unity maps bone-to-bone by itself and a clip
recorded on one body plays correctly on another. Retargeting inside Blender was
tried first and drifted badly (hips exact, ~20 cm off by the head), because the
BVH importer and the FBX importer use different bone axis conventions.

Options:
  -Trim 30 300   keep only those frames (cut the walk to and from the keyboard)
  -NoRebuild     copy the FBX but do not rebuild the scene
  -Game <path>   a different game project
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Bvh,
    [Parameter(Mandatory = $true)][string]$Name,
    [int[]]$Trim,
    [switch]$NoRebuild,
    [string]$Game = "C:\Users\Anuvrat\PoseStreamGame",
    [string]$Character = "C:\Users\Anuvrat\pose stream\Assets\Models\YBot_StandingIdle.fbx",
    [string]$Blender = "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe",
    [string]$Unity = "C:\Program Files\Unity\Hub\Editor\6000.3.22f1\Editor\Unity.exe"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $Bvh))      { throw "Capture not found: $Bvh" }
if (-not (Test-Path $Blender))  { throw "Blender not found: $Blender" }
if (-not (Test-Path $Unity))    { throw "Unity not found: $Unity" }
if (-not (Test-Path $Game))     { throw "Game project not found: $Game" }

# A clip name becomes a file name and a Unity asset name, so keep it plain.
$safe = ($Name -replace '[^A-Za-z0-9_]', '')
if (-not $safe) { throw "Give -Name something alphanumeric, e.g. Wave" }

$script = Join-Path $PSScriptRoot "blender\bvh_to_fbx.py"
if (-not (Test-Path $script)) { throw "Missing $script" }

$emoteDir = Join-Path $Game "Assets\Emotes"
New-Item -ItemType Directory -Force -Path $emoteDir | Out-Null
$outFbx = Join-Path $emoteDir "$safe.fbx"

Write-Host "1/3  Blender: $([IO.Path]::GetFileName($Bvh))  ->  $safe.fbx" -ForegroundColor Cyan
$blArgs = @("--background", "--factory-startup", "--python", $script, "--",
            "--bvh", $Bvh, "--out", $outFbx, "--name", $safe, "--no-mesh")
if ($Trim -and $Trim.Count -eq 2) { $blArgs += @("--trim", "$($Trim[0])", "$($Trim[1])") }
$blOut = & $Blender @blArgs 2>&1
$json = ($blOut | Select-String "###JSON###").Line -replace '.*###JSON###', ''
if (-not $json) {
    $blOut | Where-Object { $_ -notmatch "User property|^$" } | Select-Object -Last 15
    throw "Blender conversion failed."
}
$info = $json | ConvertFrom-Json
"     {0} frames at {1} fps  ({2}s), {3} bones -> {4} MB" -f `
    ($info.frames[1] - $info.frames[0] + 1), $info.fps, $info.seconds, $info.bones, $info.out_mb

if ($NoRebuild) { Write-Host "done (scene not rebuilt)" -ForegroundColor Green; return }

Write-Host "2/3  Unity: import as humanoid and rebuild the scene" -ForegroundColor Cyan
$log = Join-Path $env:TEMP "posestream_add_emote.log"
if (Test-Path $log) { Remove-Item $log }
$ua = "-batchmode -quit -projectPath `"$Game`" -executeMethod BuildGameScene.Build -logFile `"$log`""
(Start-Process -FilePath $Unity -ArgumentList $ua -PassThru) | Wait-Process -Timeout 1800

$errs = Select-String -Path $log -Pattern "error CS" -ErrorAction SilentlyContinue
if ($errs) { $errs | Select-Object -First 5 | ForEach-Object { $_.Line }; throw "Unity reported compile errors." }

$txt = Get-Content $log -Raw
$i = $txt.IndexOf("###BUILD###")
if ($i -ge 0) {
    ($txt.Substring($i) -split "`n" | Select-Object -First 12) | Where-Object { $_ -match "emote|scene|character" } | ForEach-Object { "     $_".TrimEnd() }
} else { throw "Scene rebuild produced no report - see $log" }

Write-Host "3/3  done. Open the game project and press Play, or rebuild the exe:" -ForegroundColor Green
Write-Host "     PoseStream > Build standalone game" -ForegroundColor Green
