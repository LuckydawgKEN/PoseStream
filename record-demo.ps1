<#  The capture -> Blender -> game chain, run hands-free for a screen recording.
    Start the recorder (Win+Shift+R), then:
      .\record-demo.ps1 -Bvh "...\Wave .bvh" -Name Wave
    Unity must be closed (add-emote.ps1 imports headless). #>
param(
    [Parameter(Mandatory)][string]$Bvh,
    [Parameter(Mandatory)][string]$Name,
    [string]$Skin = "$PSScriptRoot\Skins\Blender\Markerman.fbx",
    [int]$PreviewSeconds = 15,
    [string]$Blender = "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe",
    [string]$Game = "C:\Users\Anuvrat\PoseStreamGame"
)
$ErrorActionPreference = "Stop"
function Step($t) { Write-Host ""; Write-Host "== $t ==" -ForegroundColor Cyan }
$out = "$PSScriptRoot\exports\${Name}_$([IO.Path]::GetFileNameWithoutExtension($Skin)).fbx"

Step "1/4  Put the capture on the character (Blender, headless)"
& $Blender --background --factory-startup --python "$PSScriptRoot\blender\bvh_to_fbx.py" -- `
    --bvh $Bvh --out $out --name $Name --character $Skin 2>&1 |
    Select-String '###JSON###' | ForEach-Object { ($_ -replace '.*###JSON###', '') | ConvertFrom-Json } |
    ForEach-Object { "  {0}s of motion, bone error {1} deg -> {2}" -f $_.seconds, $_.retarget.segment_direction_error_deg, $out }

Step "2/4  Watch it in Blender"
& $Blender --factory-startup --python "$PSScriptRoot\blender\preview.py" -- $out $PreviewSeconds | Out-Null

Step "3/4  Add the emote to the game"
& "$PSScriptRoot\add-emote.ps1" -Bvh $Bvh -Name $Name
& "C:\Program Files\Unity\Hub\Editor\6000.3.22f1\Editor\Unity.exe" -batchmode -quit -projectPath $Game `
    -executeMethod BuildPlayer.Build -logFile "$Game\Logs\demo_player.log" | Out-Null
"  game rebuilt"

Step "4/4  Play"
Start-Process "$Game\Builds\PoseStreamEmotes\PoseStreamEmotes.exe" -ArgumentList "-demo"   # plays itself, then quits
