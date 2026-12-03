@echo off
setlocal enabledelayedexpansion

set "ROOT=%~dp0"
set "LAUNCHER_PROJ=%ROOT%Minai_Launcher\Minai_Launcher\Minai_Launcher.csproj"
set "MOD_DIR=%ROOT%MinaiTracking_Mod-1.16.5"
set "AGENT_DIR=%ROOT%MinaiTracking_Agent"
set "OUT=%ROOT%MinAI_Release"

:: ── Find MSBuild ────────────────────────────────────────────────────────────
for /f "delims=" %%i in ('"C:\Program Files\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe') do set MSBUILD=%%i
if not defined MSBUILD (
    echo [ERROR] MSBuild not found. Install Visual Studio Build Tools.
    pause & exit /b 1
)
echo [OK] MSBuild: %MSBUILD%

:: ── Fix JAVA_HOME ───────────────────────────────────────────────────────────
for /f "delims=" %%i in ('where java') do (
    set "_JAVA_EXE=%%i"
    goto :java_found
)
:java_found
for %%i in ("%_JAVA_EXE%") do set "JAVA_HOME=%%~dpi..\.."
echo [OK] JAVA_HOME: %JAVA_HOME%

:: ── 1. Build C# Launcher ────────────────────────────────────────────────────
echo.
echo [1/3] Building C# Launcher...
"%MSBUILD%" "%LAUNCHER_PROJ%" /p:Configuration=Release /p:Platform=x64 /t:Restore,Build /v:minimal
if errorlevel 1 ( echo [ERROR] Launcher build failed! & pause & exit /b 1 )
echo [OK] Launcher built.

:: ── 2. Build Forge Mod ──────────────────────────────────────────────────────
echo.
echo [2/3] Building Forge Mod...
pushd "%MOD_DIR%"
call gradlew.bat build --no-daemon --warning-mode none 2>nul
popd
if not exist "%MOD_DIR%\build\libs\examplemod-1.0.0.jar" (
    echo [ERROR] Mod jar not found!
    pause & exit /b 1
)
echo [OK] Mod built.

:: ── 3. Build Tracking Agent (C#) ───────────────────────────────────────────
echo.
echo [3/3] Building Tracking Agent (C#, DirectML + CUDA)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%AGENT_DIR%\Build_Agent.ps1"
if not exist "%AGENT_DIR%\DIST_FOLDER\TrackingAgent\MinaiAgent.exe" (
    echo [ERROR] Agent exe not found!
    pause & exit /b 1
)
echo [OK] Agent built.

:: ── 4. Package ──────────────────────────────────────────────────────────────
echo.
echo [4/4] Packaging into %OUT% ...

if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%"
mkdir "%OUT%\Mods"

:: Launcher exe + deps
copy "%ROOT%Minai_Launcher\Minai_Launcher\bin\x64\Release\Minai_Launcher.exe" "%OUT%\"
copy "%ROOT%Minai_Launcher\Minai_Launcher\bin\x64\Release\Minai_Launcher.exe.config" "%OUT%\"
for %%f in ("%ROOT%Minai_Launcher\Minai_Launcher\bin\x64\Release\*.dll") do copy "%%f" "%OUT%\"

:: Tracking agents + shared models
xcopy "%AGENT_DIR%\DIST_FOLDER" "%OUT%\" /E /I /Q

:: Forge mod
copy "%MOD_DIR%\build\libs\examplemod-1.0.0.jar" "%OUT%\Mods\minaitracking_mod.jar"

echo.
echo ══════════════════════════════════════════
echo  BUILD COMPLETE  -^>  %OUT%
echo ══════════════════════════════════════════
echo.
echo  Minai_Launcher.exe    — launch this to start
echo  TrackingAgent\        — AI tracking agent (DirectML: any GPU)
echo  TrackingAgent_CUDA\   — AI tracking agent (NVIDIA CUDA)
echo  AgentModel\           — YOLO26 pose models
echo  Mods\                 — drop jar into GameFiles\mods
echo.
echo  Then run Setup_GameFiles.ps1 to add Minecraft Forge + Java.
echo.
pause
