<#
Re-copies the live Unity project's committable folders into unity-project/ so
the repo stays in sync. Run this before committing Unity changes:

    powershell -ExecutionPolicy Bypass -File .\sync-unity.ps1           # safe
    powershell -ExecutionPolicy Bypass -File .\sync-unity.ps1 -Purge    # also delete

WHY -Purge EXISTS
    This script used to run `robocopy /MIR`, which deletes anything in
    unity-project\ that is not in the live project. A model dropped into
    unity-project\Assets\Models\ by hand was therefore destroyed on the next
    sync: no warning, no prompt, and robocopy does not use the Recycle Bin.
    That is exactly how "Standing Idle.fbx" was lost.

    Deletions are now OPT-IN. By default this copies and updates but never
    deletes. Anything that exists ONLY in the mirror is listed as ORPHANED so
    you can look at it first. Re-run with -Purge once you are satisfied the
    list is genuinely stale (e.g. scripts you really did delete in Unity).

REMEMBER: the live project is the ONLY source. Never put a new asset in
unity-project\ -- put it in the live project and sync.
#>
[CmdletBinding()]
param([switch]$Purge)

$src     = "C:\Users\Anuvrat\pose stream"
$dst     = "$PSScriptRoot\unity-project"
$folders = @("Assets", "Packages", "ProjectSettings")

if (-not (Test-Path $src)) {
    Write-Error "Live Unity project not found: $src"
    exit 1
}

# ---- find files that exist ONLY in the mirror (what /MIR would have nuked) --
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
            $orphans += [pscustomobject]@{
                Rel  = Join-Path $f $rel
                Path = $file.FullName
                MB   = [math]::Round($file.Length / 1MB, 2)
            }
        }
    }
}

if ($orphans.Count -gt 0) {
    Write-Host ""
    Write-Host "ORPHANED -- in unity-project\ but NOT in the live project:" -ForegroundColor Yellow
    foreach ($o in $orphans) {
        Write-Host ("    {0}  ({1} MB)" -f $o.Rel, $o.MB)
    }
    Write-Host ""
    if ($Purge) {
        Write-Host "-Purge given: deleting the files listed above." -ForegroundColor Red
        foreach ($o in $orphans) {
            Remove-Item -LiteralPath $o.Path -Force -Confirm:$false
        }
    } else {
        Write-Host "NOT deleted. If any of those is an asset you added by hand, move it to" -ForegroundColor Yellow
        Write-Host "    $src\<folder>\" -ForegroundColor Yellow
        Write-Host "and run this again. If the list really is stale, re-run with -Purge." -ForegroundColor Yellow
    }
    Write-Host ""
}

# ---- copy and update, but never delete (/E, not /MIR) ----------------------
foreach ($f in $folders) {
    $s = Join-Path $src $f
    if (-not (Test-Path $s)) {
        Write-Host "skipping '$f' (not in the live project)"
        continue
    }
    robocopy $s (Join-Path $dst $f) /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) {
        Write-Error "robocopy failed for '$f' (exit code $LASTEXITCODE)"
        exit 1
    }
}

Write-Host "unity-project\ synced from '$src'." -ForegroundColor Green
if ($orphans.Count -gt 0 -and -not $Purge) {
    Write-Host "($($orphans.Count) orphaned file(s) left in place -- see the list above.)"
}
