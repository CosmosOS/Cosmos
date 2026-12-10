#Requires -Version 5.1
<#
Cosmos update/build/audit/launch controller.
UpdateAndRun.bat is deliberately a SINGLE LINE: an installer may replace that
batch file during UpdateAndBuild.bat, so it must never resume reading more
batch instructions at a stale offset after extraction.
#>
[CmdletBinding()]
param(
    [string]$Mode = '',
    [string]$ExtraArgument = ''
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Resolve the repository root from this script's location, not from batch arguments.
$root = $null

function Invoke-Child([string]$Script, [string[]]$Arguments) {
    if (-not (Test-Path -LiteralPath $Script -PathType Leaf)) {
        Write-Host "ERROR: Required script missing: $Script" -ForegroundColor Red
        return 2
    }
    # Child processes return a concrete, captured exit code. No error-level
    # expansion in a parenthesized cmd.exe block and no fragile batch labels.
    # Native PowerShell stdout is otherwise collected in the return value of
    # this function alongside its integer exit code. Route it to the host;
    # return exactly one integer for reliable comparison and error messages.
    & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $Script @Arguments | Out-Host
    $childExitCode = [int]$LASTEXITCODE
    return $childExitCode
}

try {
    # Do not accept the repository root from cmd.exe. The script resides in
    # <repository>\tools and derives its root from that trusted location.
    # This avoids cmd.exe quoting and trailing-backslash argument corruption.
    $root = [IO.Path]::GetFullPath((Join-Path -Path $PSScriptRoot -ChildPath '..'))
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "Repository root does not exist: $root"
    }
    if (-not [string]::IsNullOrEmpty($ExtraArgument)) {
        throw 'Usage: UpdateAndRun.bat [run|commit]'
    }
    if ($Mode -ieq 'run') {
        exit (Invoke-Child (Join-Path $root 'tools\RunCosmos-Qemu.ps1') @())
    }
    if ($Mode -ieq 'commit') {
        exit (Invoke-Child (Join-Path $root 'tools\CommitCosmos-GitHub.ps1') @())
    }
    if (-not [string]::IsNullOrEmpty($Mode)) {
        throw 'Usage: UpdateAndRun.bat [run|commit]'
    }

    $builder = Join-Path $root 'UpdateAndBuild.bat'
    $audit = Join-Path $root 'tools\CheckCosmosDiagnostics.ps1'
    if (-not (Test-Path -LiteralPath $builder -PathType Leaf)) {
        throw "Missing builder: $builder"
    }
    if (-not (Test-Path -LiteralPath $audit -PathType Leaf)) {
        throw "Missing diagnostics auditor: $audit"
    }

    # Run the builder as a child; it may replace UpdateAndRun.bat while it is
    # running without changing this separate PowerShell controller's code.
    & $builder
    $buildExit = [int]$LASTEXITCODE

    Write-Host ''
    Write-Host '[COSMOS] Auditing current build logs for both architectures...'
    $auditReport = Join-Path $root 'Logs\BuildDiagnosticsAudit.txt'
    # A current run must generate its own audit. Never accept a cached report.
    if (Test-Path -LiteralPath $auditReport -PathType Leaf) {
        Remove-Item -LiteralPath $auditReport -Force
    }
    $auditExit = Invoke-Child $audit @('-RequireBothArchitectures')
    if ($auditExit -eq 0 -and -not (Test-Path -LiteralPath $auditReport -PathType Leaf)) {
        Write-Host 'ERROR: Diagnostics returned success without writing a report.' -ForegroundColor Red
        $auditExit = 2
    }
    if ($auditExit -eq 0) {
        $auditText = [IO.File]::ReadAllText($auditReport)
        if (-not $auditText.Contains('COMPLETED WITHOUT CAPTURED DIAGNOSTICS')) {
            Write-Host 'ERROR: Diagnostics report does not certify a clean build.' -ForegroundColor Red
            $auditExit = 2
        }
    }

    if ($buildExit -ne 0) {
        Write-Host "ERROR: Build failed (exit code $buildExit). QEMU not launched." -ForegroundColor Red
        exit 1
    }
    if ($auditExit -ne 0) {
        Write-Host "ERROR: Diagnostics audit failed (exit code $auditExit). See Logs\BuildDiagnosticsAudit.txt." -ForegroundColor Red
        Write-Host 'QEMU not launched. A completed ISO is preserved.'
        exit 1
    }
    Write-Host '[COSMOS] Build and diagnostics succeeded. Launching QEMU...' -ForegroundColor Green
    exit (Invoke-Child (Join-Path $root 'tools\RunCosmos-Qemu.ps1') @())
}
catch {
    Write-Host ('ERROR: Cosmos launcher: ' + $_.Exception.Message) -ForegroundColor Red
    exit 2
}
