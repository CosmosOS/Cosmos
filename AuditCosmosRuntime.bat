@echo off
setlocal EnableExtensions
rem Cosmos architecture and linked-ELF audit.
rem Does not modify source, rebuild packages or launch QEMU.
cd /d "%~dp0" || exit /b 1

set "COSMOS_PYTHON=python"
where py >nul 2>nul
if not errorlevel 1 (
    py -3 -c "import sys; assert sys.version_info >= (3,8)" >nul 2>nul
    if not errorlevel 1 set "COSMOS_PYTHON=py -3"
)

if "%COSMOS_PYTHON%"=="python" (
    where python >nul 2>nul
    if errorlevel 1 (
        echo Python 3.8 or later is required for this standalone audit.
        echo The working Cosmos build has NOT been changed.
        exit /b 2
    )
)

if not exist "artifacts\architecture-audit" mkdir "artifacts\architecture-audit"
set "COSMOS_ELF=output-x64\DevKernel.elf"
if not "%~1"=="" set "COSMOS_ELF=%~1"

if exist "%COSMOS_ELF%" (
    echo Auditing sources and linked ELF: %COSMOS_ELF%
    %COSMOS_PYTHON% "tools\audit_cosmos_runtime.py" --elf "%COSMOS_ELF%" --arch x64 --json "artifacts\architecture-audit\latest.json" --markdown "artifacts\architecture-audit\latest.md"
) else (
    echo No linked ELF found at "%COSMOS_ELF%". Auditing source ONLY.
    echo A source-only report does NOT establish kernel binary correctness.
    %COSMOS_PYTHON% "tools\audit_cosmos_runtime.py" --json "artifacts\architecture-audit\latest.json" --markdown "artifacts\architecture-audit\latest.md"
)
set "COSMOS_STATUS=%ERRORLEVEL%"
echo.
echo Report: artifacts\architecture-audit\latest.md
exit /b %COSMOS_STATUS%
