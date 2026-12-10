#Requires -Version 5.1
<#
.SYNOPSIS
  Audits the completed Cosmos build from both MSBuild and native logs.
.DESCRIPTION
  Zero warnings means zero distinct compiler diagnostic locations, not an
  empty/incomplete log. A failed, unfinished, or incomplete architecture
  build is never reported as clean. No source or build settings are changed.
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot = '',
    [switch]$AllowWarnings,
    [switch]$RequireBothArchitectures
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
        $RepositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    }
    $logs = Join-Path $RepositoryRoot 'Logs'
    if (-not (Test-Path -LiteralPath $logs -PathType Container)) {
        throw "Cosmos Logs folder was not found: $logs"
    }

    $buildPath = Join-Path $logs 'BuildOutput.txt'
    $msbuildPath = Join-Path $logs 'BuildMSBuildOutput.txt'
    $nativePath = Join-Path $logs 'BuildNativeOutput.txt'
    if (-not (Test-Path -LiteralPath $buildPath -PathType Leaf)) {
        throw "Cannot certify a complete Cosmos build: $buildPath is missing."
    }
    if (-not (Test-Path -LiteralPath $msbuildPath -PathType Leaf) -and
        -not (Test-Path -LiteralPath $nativePath -PathType Leaf)) {
        throw 'Neither an MSBuild nor native diagnostic log exists.'
    }

    # One diagnostic may be printed in all three logs and at the end of a
    # build. Identify it by source location, diagnostic code, and message;
    # ignore the repeated project suffix and whitespace differences.
    $items = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    $files = @($msbuildPath, $nativePath, $buildPath) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    $diagnosticPattern = '(?i)^(?<location>.*?)\s*:\s*(?<level>warning|error)\s+(?<code>[A-Z]+[0-9]+)\s*:\s*(?<message>.*?)(?:\s+\[[^\[\]]+\.csproj\])?\s*$'
    foreach ($path in $files) {
        $reader = [IO.StreamReader]::new($path)
        try {
            while (($line = $reader.ReadLine()) -ne $null) {
                if ($line -match $diagnosticPattern) {
                    $level = $Matches['level'].ToLowerInvariant()
                    $code = $Matches['code'].ToUpperInvariant()
                    $location = $Matches['location'].Trim()
                    $message = $Matches['message'].Trim()
                    $key = "$level|$code|$location|$message"
                    if (-not $items.ContainsKey($key)) {
                        $items.Add($key, [pscustomobject]@{
                            Level = $level
                            Code = $code
                            Location = $location
                            Message = $message
                        })
                    }
                }
            }
        } finally {
            $reader.Dispose()
        }
    }

    $buildText = [IO.File]::ReadAllText($buildPath)
    # The transcript appends consolidated diagnostics after it prints its
    # overall build result. Do not mistake individual 'Build succeeded.'
    # summaries for completion of the entire Cosmos workflow.
    $complete = $buildText -match '(?m)^DevKernel ISO created:' -or
                $buildText -match '(?m)^DevKernel ISO created\s*:'
    $failed = $buildText -match '(?im)^\s*(?:Update/build failed:|Build failed\.|Cosmos build failed:|Error: Cosmos update/build failed\.)' -or
              $buildText -match '(?im)^\s*Build warning count UNVERIFIED:'
    # BuildCosmos-Windows.ps1 normally ends with the ISO marker. A completed
    # -PackagesOnly run is not a complete bootable-kernel build.
    $x64Staged = $buildText.Contains('Staged Cosmos.Kernel.Core (x64)')
    $arm64Staged = $buildText.Contains('Staged Cosmos.Kernel.Core (arm64)')
    $warnings = @($items.Values | Where-Object { $_.Level -eq 'warning' } | Sort-Object Location, Code, Message)
    $errors = @($items.Values | Where-Object { $_.Level -eq 'error' } | Sort-Object Location, Code, Message)
    $status = if ($failed -or $errors.Count -gt 0) {
        'FAILED'
    } elseif (-not $complete) {
        'INCOMPLETE OR UNVERIFIED'
    } elseif ($RequireBothArchitectures -and (-not $x64Staged -or -not $arm64Staged)) {
        'ARCHITECTURES NOT VERIFIED'
    } elseif ($warnings.Count -gt 0) {
        'COMPLETED WITH WARNINGS'
    } else {
        'COMPLETED WITHOUT CAPTURED DIAGNOSTICS'
    }

    $outPath = Join-Path $logs 'BuildDiagnosticsAudit.txt'
    $report = [Collections.Generic.List[string]]::new()
    $report.Add("Cosmos diagnostic audit: $status")
    $report.Add("Timestamp: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')")
    $report.Add("Logs: $($files -join ', ')")
    $report.Add("DevKernel ISO completion marker: $complete")
    $report.Add("x64 staging: $x64Staged; ARM64 staging: $arm64Staged")
    $report.Add("Distinct warning locations: $($warnings.Count)")
    $report.Add("Distinct error locations: $($errors.Count)")
    foreach ($group in @($items.Values | Group-Object Level, Code | Sort-Object Name)) {
        $report.Add("$($group.Name): $($group.Count)")
    }
    $report.Add('')
    foreach ($item in @($warnings) + @($errors)) {
        $report.Add("$($item.Location): $($item.Level) $($item.Code): $($item.Message)")
    }
    [IO.File]::WriteAllLines($outPath, $report.ToArray(), [Text.UTF8Encoding]::new($false))
    $report | Select-Object -First 8 | ForEach-Object { Write-Host $_ }
    Write-Host "Full report: $outPath"

    if ($failed -or $errors.Count -gt 0 -or -not $complete) { exit 1 }
    if ($RequireBothArchitectures -and (-not $x64Staged -or -not $arm64Staged)) { exit 1 }
    if ($warnings.Count -gt 0 -and -not $AllowWarnings) { exit 1 }
    exit 0
}
catch {
    Write-Host ("Cosmos diagnostic audit failed: " + $_.Exception.Message) -ForegroundColor Red
    exit 2
}
