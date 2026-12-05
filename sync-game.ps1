<#
Copies the live PoseStreamGame project's committable folders into game-project\
so the repo stays in sync. Same contract as sync-unity.ps1:

    powershell -ExecutionPolicy Bypass -File .\sync-game.ps1           # safe
    powershell -ExecutionPolicy Bypass -File .\sync-game.ps1 -Purge    # also delete

Deletions are OPT-IN. Anything present only in the mirror is listed as ORPHANED
and left alone. The live project is the ONLY source -- never add an asset to
game-project\, it is generated.
#>
[CmdletBinding()]
param([switch]$Purge)

$src     = "C:\Users\Anuvrat\PoseStreamGame"
$dst     = "$PSScriptRoot\game-project"
$folders = @("Assets", "Packages", "ProjectSettings")

if (-not (Test-Path $src)) { Write-Error "Game project not found: $src"; exit 1 }

$orphans = @()
foreach ($f in $folders) {
    $s = Join-Path $src $f
    $d = Join-Path $dst $f
    if (-not (Test-Path $d)) { continue }
    $inSrc = @{}
    if (Test-Path $s) {
        foreach ($file in Get-ChildItem $s -Recurse -File -ErrorAction SilentlyContinue) {
            $inSrc[$file.FullName.Substring($s.Length).TrimStart('\').ToLower()] = $true
        }
    }
    foreach ($file in Get-ChildItem $d -Recurse -File -ErrorAction SilentlyContinue) {
        $rel = $file.FullName.Substring($d.Length).TrimStart('\')
        if (-not $inSrc.ContainsKey($rel.ToLower())) {
            $orphans += [pscustomobject]@{ Rel = Join-Path $f $rel; Path = $file.FullName; MB = [math]::Round($file.Length / 1MB, 2) }
        }
    }
}

if ($orphans.Count -gt 0) {
    Write-Host ""
    Write-Host "ORPHANED -- in game-project\ but NOT in the live project:" -ForegroundColor Yellow
    foreach ($o in $orphans) { Write-Host ("    {0}  ({1} MB)" -f $o.Rel, $o.MB) }
    Write-Host ""
    if ($Purge) {
        Write-Host "-Purge given: deleting the files listed above." -ForegroundColor Red
        foreach ($o in $orphans) { Remove-Item -LiteralPath $o.Path -Force -Confirm:$false }
    } else {
        Write-Host "NOT deleted. Re-run with -Purge if the list really is stale." -ForegroundColor Yellow
    }
    Write-Host ""
}

foreach ($f in $folders) {
    $s = Join-Path $src $f
    if (-not (Test-Path $s)) { continue }
    robocopy $s (Join-Path $dst $f) /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Error "robocopy failed for '$f' (exit $LASTEXITCODE)"; exit 1 }
}
Write-Host "game-project\ synced from '$src'." -ForegroundColor Green
