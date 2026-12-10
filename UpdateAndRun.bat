@powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\InvokeCosmosUpdateAndRun.ps1" -Mode "%~1" -ExtraArgument "%~2" & exit /b
