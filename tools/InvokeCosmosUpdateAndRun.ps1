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
$root = $null

function Invoke-Child([string]$Script, [string[]]$Arguments) {
    if (-not (Test-Path -LiteralPath $Script -PathType Leaf)) {
        Write-Host "ERROR: Required script missing: $Script" -ForegroundColor Red
        return 2
    }
    & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $Script @Arguments | Out-Host
    $childExitCode = [int]$LASTEXITCODE
    return $childExitCode
}

function Repair-ManagedSmpGcCommitWhitespace([string]$RepositoryRoot) {
    # Only repair the two previously delivered SMP/GC source patch scripts.
    # The actual scripts may contain local work not yet pushed to GitHub;
    # therefore DO NOT replace them with a package copy or a generic template.
    foreach ($relative in @('tools/ApplyManagedSmpGc76.ps1', 'tools/ApplyManagedSmpGc77.ps1')) {
        $path = Join-Path $RepositoryRoot ($relative.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Write-Host "[COSMOS] Whitespace check: not present; skipping $relative"
            continue
        }

        # Preserve UTF-8 BOM and existing LF/CRLF line endings. Changing the
        # content only if needed avoids unintended worktree modifications.
        $bytes = [System.IO.File]::ReadAllBytes($path)
        $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and
            $bytes[1] -eq 187 -and $bytes[2] -eq 191
        $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
        $text = $utf8.GetString($bytes, $(if ($hasBom) { 3 } else { 0 }),
            $bytes.Length - $(if ($hasBom) { 3 } else { 0 }))
        $clean = [regex]::Replace($text, '(?m)[ \t]+(?=\r?$)', '')
        if ($clean -cne $text) {
            $writerEncoding = New-Object System.Text.UTF8Encoding($hasBom)
            [System.IO.File]::WriteAllText($path, $clean, $writerEncoding)
            Write-Host "[COSMOS] Removed trailing whitespace: $relative" -ForegroundColor Green
        } else {
            Write-Host "[COSMOS] Whitespace already clean: $relative"
        }
    }
}

try {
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
        Repair-ManagedSmpGcCommitWhitespace $root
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

    & $builder
    $buildExit = [int]$LASTEXITCODE

    Write-Host ''
    Write-Host '[COSMOS] Auditing current build logs for both architectures...'
    $auditReport = Join-Path $root 'Logs\BuildDiagnosticsAudit.txt'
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
