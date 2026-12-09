@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Cosmos Gen3 update/build/run launcher.
rem   UpdateAndRun.bat      - install newest downloaded Cosmos ZIP, build, then run ISO
rem   UpdateAndRun.bat run    - run newest built ISO immediately (NO update or build)
rem   UpdateAndRun.bat commit - commit and push local source to ProjectLithos/Cosmos
rem Keep this file in the Cosmos repository root beside UpdateAndBuild.bat.

if /I "%~1"=="run" (
    if not "%~2"=="" goto :usage
    goto :launch
)
if /I "%~1"=="commit" (
    if not "%~2"=="" goto :usage
    goto :commit
)
if not "%~1"=="" goto :usage

if not exist "%~dp0UpdateAndBuild.bat" (
    echo ERROR: UpdateAndBuild.bat was not found beside UpdateAndRun.bat.
    exit /b 1
)

rem Always delegate the update and build to the existing proven updater.
rem A failed build must NEVER start QEMU or fall back to an old ISO.
call "%~dp0UpdateAndBuild.bat"
if errorlevel 1 (
    echo ERROR: Cosmos update/build failed. QEMU will NOT be launched.
    exit /b 1
)

:launch
if not exist "%~dp0tools\RunCosmos-Qemu.ps1" (
    echo ERROR: tools\RunCosmos-Qemu.ps1 was not found.
    exit /b 1
)
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\RunCosmos-Qemu.ps1"
exit /b %ERRORLEVEL%

:commit
if not exist "%~dp0tools\CommitCosmos-GitHub.ps1" (
    echo ERROR: tools\CommitCosmos-GitHub.ps1 was not found.
    exit /b 1
)
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\CommitCosmos-GitHub.ps1"
exit /b %ERRORLEVEL%

:usage
echo Usage: UpdateAndRun.bat [run^|commit]
echo   no argument : update, build, and run only if the build succeeds
echo   run         : launch newest ISO in QEMU; no update and no build
echo   commit      : commit and push current source to ProjectLithos/Cosmos; no update/build/run
exit /b 2
