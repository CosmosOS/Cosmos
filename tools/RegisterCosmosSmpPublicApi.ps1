#Requires -Version 5.1
<#
Normalize the SMP System public API declarations before CoreCompile.
0.0.61 accidentally omitted the Roslyn-required `static ` modifier on 34
member declarations. Remove exactly those stale declarations and install the
correct signatures. Preserve every unrelated API line. Idempotent.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$ProjectDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$api = Join-Path $ProjectDirectory 'PublicAPI.Unshipped.txt'
$additions = Join-Path $ProjectDirectory 'SmpPublicAPI.Additions.txt'
if (-not (Test-Path -LiteralPath $api -PathType Leaf)) { throw "Missing API baseline: $api" }
if (-not (Test-Path -LiteralPath $additions -PathType Leaf)) { throw "Missing SMP API entries: $additions" }

$wanted = [IO.File]::ReadAllLines($additions)
$existing = [IO.File]::ReadAllLines($api)
$declared = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in $wanted) {
    if (-not [string]::IsNullOrWhiteSpace($entry)) { [void]$declared.Add($entry) }
}

# Only touch the incorrect entries introduced by 0.0.61. Do not strip
# anything belonging to other components, including the bare class entry.
$bad = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in $wanted) {
    if ($entry.StartsWith('static Cosmos.Kernel.System.Diagnostics.SmpHardwareDiagnostics.', [StringComparison]::Ordinal)) {
        [void]$bad.Add($entry.Substring(7))
    }
}

$result = [Collections.Generic.List[string]]::new()
$present = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$removed = 0
foreach ($entry in $existing) {
    if ($bad.Contains($entry)) { $removed++; continue }
    $result.Add($entry)
    [void]$present.Add($entry)
}
$added = 0
foreach ($entry in $wanted) {
    if (-not [string]::IsNullOrWhiteSpace($entry) -and $present.Add($entry)) {
        $result.Add($entry)
        $added++
    }
}
if ($removed -eq 0 -and $added -eq 0) {
    Write-Host '[SMP] Public API declarations already correct.'
    exit 0
}

# Reuse the existing release-backup folder, but write a separate before-0.0.62
# backup so the originally saved copy is never overwritten.
$root = [IO.Path]::GetFullPath((Join-Path $ProjectDirectory '..\..'))
$backupDir = Join-Path $root 'artifacts\cosmos-updater\backups\0.0.62-smp-api-normalization'
New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
$backup = Join-Path $backupDir 'PublicAPI.Unshipped.txt.before-0.0.62'
if (-not (Test-Path -LiteralPath $backup -PathType Leaf)) {
    Copy-Item -LiteralPath $api -Destination $backup
}
[IO.File]::WriteAllLines($api, $result.ToArray(), [Text.UTF8Encoding]::new($false))
Write-Host "[SMP] Corrected API declarations: removed $removed invalid entries; added $added valid entries."
