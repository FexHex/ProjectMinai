# Package_Release.ps1
# Collects already-built parts into a release folder (default: .\MinAI_Release).
# Build first: launcher (MSBuild), mod (gradlew build), agent (MinaiTracking_Agent\Build_Agent.ps1).
param([string]$out = (Join-Path $PSScriptRoot "MinAI_Release"))

$root        = $PSScriptRoot
$launcherSrc = "$root\Minai_Launcher\Minai_Launcher\bin\x64\Release"
$agentDist   = "$root\MinaiTracking_Agent\DIST_FOLDER"
$modJar      = "$root\MinaiTracking_Mod-1.16.5\build\libs\examplemod-1.0.0.jar"

foreach ($f in "$agentDist\TrackingAgent\MinaiAgent.exe", "$launcherSrc\Minai_Launcher.exe", $modJar) {
    if (-not (Test-Path $f)) { Write-Host "[ERROR] Not found: $f" -ForegroundColor Red; exit 1 }
}

Write-Host "[INFO] All sources found. Packaging..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $out -Force | Out-Null
foreach ($d in "TrackingAgent", "TrackingAgent_CUDA", "AgentModel", "Mods") {
    if (Test-Path "$out\$d") { Remove-Item "$out\$d" -Recurse -Force }
}
New-Item -ItemType Directory -Path "$out\Mods" | Out-Null

Write-Host "[1/3] Copying launcher..."
Get-ChildItem "$launcherSrc\*" -Include "*.exe", "*.dll", "*.config" | Copy-Item -Destination "$out\" -Force

Write-Host "[2/3] Copying tracking agents and models..."
Copy-Item "$agentDist\*" -Destination "$out\" -Recurse -Force

Write-Host "[3/3] Copying mod..."
Copy-Item $modJar -Destination "$out\Mods\minaitracking_mod.jar" -Force
if (Test-Path "$out\GameFiles\mods") {
    Copy-Item $modJar -Destination "$out\GameFiles\mods\minaitracking_mod.jar" -Force
}

$totalMB = [math]::Round((Get-ChildItem $out -Recurse | Measure-Object -Property Length -Sum).Sum / 1MB, 0)
Write-Host ""
Write-Host "============================================" -ForegroundColor Green
Write-Host " DONE -> $out" -ForegroundColor Green
Write-Host " Total size: $totalMB MB" -ForegroundColor Green
Write-Host "============================================" -ForegroundColor Green
Write-Host "  Minai_Launcher.exe   - run this"
Write-Host "  TrackingAgent\       - AI agent, DirectML (any GPU) / CPU"
Write-Host "  TrackingAgent_CUDA\  - AI agent, NVIDIA CUDA (optional)"
Write-Host "  AgentModel\          - YOLO26 pose models"
Write-Host "  Run Setup_GameFiles.ps1 -out `"$out`" once to add Minecraft Forge + Java"
