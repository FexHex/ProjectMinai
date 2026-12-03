# Setup_GameFiles.ps1
# Copies Minecraft 1.16.5 Forge from TLauncher + downloads portable Java 17
# Run from project root AFTER building; run as Administrator if copying fails

param(
    # inside an unpacked release (launcher next to this script) set up right here; no '#' in the path
    [string]$out   = $(if (Test-Path (Join-Path $PSScriptRoot "Minai_Launcher.exe")) { $PSScriptRoot } else { Join-Path $PSScriptRoot "MinAI_Release" }),
    [string]$mcSrc = "$env:APPDATA\.tlauncher\legacy\Minecraft\game"
)
$gameDir = "$out\GameFiles"
$javaDir = "$out\java"

if (-not (Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

# ── 1. Copy GameFiles ────────────────────────────────────────────────────────
Write-Host "[1/3] Copying Minecraft game files..."
if (-not (Test-Path $mcSrc)) {
    Write-Host "[ERROR] TLauncher game folder not found: $mcSrc" -ForegroundColor Red
    exit 1
}

$foldersToSkip = @("logs","crash-reports","saves","screenshots","server-resource-packs")
New-Item -ItemType Directory -Path $gameDir -Force | Out-Null

Get-ChildItem $mcSrc | ForEach-Object {
    if ($foldersToSkip -contains $_.Name) {
        Write-Host "  [SKIP] $($_.Name)"
    } else {
        Write-Host "  [COPY] $($_.Name)..."
        Copy-Item $_.FullName -Destination $gameDir -Recurse -Force
    }
}

# Create mods folder and copy our mod
New-Item -ItemType Directory -Path "$gameDir\mods" -Force | Out-Null
$modJar = "$out\Mods\minaitracking_mod.jar"
if (Test-Path $modJar) {
    Copy-Item $modJar -Destination "$gameDir\mods\" -Force
    Write-Host "  [OK] Mod copied to GameFiles\mods\"
}

Write-Host "[OK] GameFiles copied."

# ── 2. Download portable Java 17 ─────────────────────────────────────────────
Write-Host "`n[2/3] Downloading portable Java 17 (Temurin)..."

$javaZip = "$env:TEMP\java17.zip"
# Eclipse Temurin 17 Windows x64 portable zip
$javaUrl = "https://github.com/adoptium/temurin17-binaries/releases/download/jdk-17.0.15%2B6/OpenJDK17U-jdk_x64_windows_hotspot_17.0.15_6.zip"

if (-not (Test-Path $javaZip)) {
    Write-Host "  Downloading from Adoptium..."
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $javaUrl -OutFile $javaZip -UseBasicParsing
        Write-Host "  Download complete."
    } catch {
        Write-Host "[ERROR] Download failed: $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "  Download Java 17 manually from https://adoptium.net and extract to $javaDir" -ForegroundColor Yellow
        exit 1
    }
}

Write-Host "  Extracting Java 17..."
$expandDest = "$env:TEMP\java17_extracted"
if (Test-Path $expandDest) { Remove-Item $expandDest -Recurse -Force }
Expand-Archive -Path $javaZip -DestinationPath $expandDest -Force

# Move the jdk folder into our java\ dir
$jdkFolder = Get-ChildItem $expandDest | Select-Object -First 1
if (Test-Path $javaDir) { Remove-Item $javaDir -Recurse -Force }
Move-Item $jdkFolder.FullName -Destination $javaDir
Write-Host "  [OK] Java 17 installed to $javaDir"

# Verify javaw.exe
if (Test-Path "$javaDir\bin\javaw.exe") {
    Write-Host "  [OK] javaw.exe found."
} else {
    Write-Host "[WARNING] javaw.exe not at $javaDir\bin\javaw.exe" -ForegroundColor Yellow
    Write-Host "  Contents: $(Get-ChildItem $javaDir | Select-Object -ExpandProperty Name)"
}

# ── 3. Summary ───────────────────────────────────────────────────────────────
$totalMB = [math]::Round((Get-ChildItem $out -Recurse -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum / 1MB, 0)
Write-Host "`n============================================" -ForegroundColor Green
Write-Host " SETUP COMPLETE  ->  $out" -ForegroundColor Green
Write-Host " Total size: $totalMB MB" -ForegroundColor Green
Write-Host "============================================" -ForegroundColor Green
Write-Host ""
Write-Host "  Structure:"
Write-Host "    Minai_Launcher.exe    - run this"
Write-Host "    java\bin\javaw.exe    - portable Java 17"
Write-Host "    GameFiles\            - Minecraft 1.16.5 Forge"
Write-Host "    GameFiles\mods\       - our AI mod"
Write-Host "    TrackingAgent\Main.exe - AI tracking agent"
