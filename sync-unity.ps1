# Re-copies the live Unity project's committable folders into unity-project/
# so the repo stays in sync. Run this before committing Unity changes:
#   powershell -ExecutionPolicy Bypass -File .\sync-unity.ps1
$src = "C:\Users\Anuvrat\pose stream"
$dst = "$PSScriptRoot\unity-project"
foreach ($f in @("Assets","Packages","ProjectSettings")) {
    robocopy "$src\$f" "$dst\$f" /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
}
Write-Host "unity-project/ synced from '$src'."
