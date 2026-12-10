# Cosmos diagnostic audit for the most recent build logs.
# Run from the Cosmos repository root:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\CheckCosmosDiagnostics.ps1
# This script does not modify source, suppress warnings or run QEMU.
param(
    [string]$RepositoryRoot = '',
    [switch]$AllowWarnings
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    $RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
}
$logDir = Join-Path $RepositoryRoot 'Logs'
$preferredLogs = @('BuildMSBuildOutput.txt', 'BuildNativeOutput.txt', 'BuildOutput.txt')
$paths = @($preferredLogs | ForEach-Object { Join-Path $logDir $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
if ($paths.Count -eq 0) {
    Write-Error "No Cosmos build log found in $logDir"
    exit 2
}

# Prefer the structured MSBuild log when it is present, rather than counting
# its warnings a second time from BuildOutput's summary.
$primary = $paths[0]
$allLines = @(Get-Content -LiteralPath $primary -ErrorAction Stop)
$diagnostics = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in $allLines) {
    if ($line -match '(?i)\b(?<level>warning|error)\s+(?<code>[A-Z][A-Z0-9]+)\s*:\s*(?<detail>.+)') {
        $level = $Matches['level'].ToLowerInvariant()
        $code = $Matches['code'].ToUpperInvariant()
        # Normalize repeated entries while preserving every distinct diagnostic.
        $key = $line.Trim()
        if (-not $diagnostics.ContainsKey($key)) {
            $diagnostics.Add($key, [pscustomobject]@{ Level = $level; Code = $code; Line = $line.Trim() })
        }
    }
}
$values = @($diagnostics.Values)
$warnings = @($values | Where-Object { $_.Level -eq 'warning' })
$errors = @($values | Where-Object { $_.Level -eq 'error' })
Write-Host ("Source: {0}" -f $primary)
Write-Host ("Distinct warnings: {0}; distinct errors: {1}" -f $warnings.Count, $errors.Count)
$groups = @($values | Group-Object Level, Code | Sort-Object Name)
foreach ($group in $groups) {
    Write-Host ("{0,-25} {1,5}" -f $group.Name, $group.Count)
}
$reportFile = Join-Path $logDir 'BuildDiagnosticsAudit.txt'
@(
    "Source: $primary",
    "Distinct warnings: $($warnings.Count)",
    "Distinct errors: $($errors.Count)",
    '',
    @($values | ForEach-Object { $_.Line })
) | Set-Content -LiteralPath $reportFile -Encoding UTF8
Write-Host "Details: $reportFile"
if ($errors.Count -gt 0) { exit 1 }
if (-not $AllowWarnings -and $warnings.Count -gt 0) { exit 1 }
exit 0
