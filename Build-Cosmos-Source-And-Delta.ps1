#Requires -Version 5.1
<#+
  Reconstructs patched full-source and changed-files archives from the
  ProjectLithos/Cosmos Multi-Kernel-Development branch.
  Does not overwrite a checkout or launch QEMU.
  Important: uses GitHub's source archive, which does not include submodule contents.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'Output'),
    [string]$SourceZipUrl = 'https://github.com/ProjectLithos/Cosmos/archive/refs/heads/Multi-Kernel-Development.zip'
)
$ErrorActionPreference = 'Stop'
$branch = 'Multi-Kernel-Development'
$version = 'IDE0019-verified-fix-20261210'
$relative = 'src/Cosmos.Kernel.System/Network/NativeTcpSocketBackend.cs'
$old = @'
            Address4? configured = NetworkManager.Primary.IPConfig?.Address as Address4;
            if (configured is null) { return NativeSocketDescriptors.NetworkUnreachable; }
'@
$new = @'
            if (NetworkManager.Primary.IPConfig?.Address is not Address4 configured)
            {
                return NativeSocketDescriptors.NetworkUnreachable;
            }
'@
$buildRoot = Join-Path $OutputDirectory '_staging'
if (Test-Path -LiteralPath $buildRoot) { Remove-Item -LiteralPath $buildRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $buildRoot, $OutputDirectory | Out-Null
$archive = Join-Path $buildRoot 'branch.zip'
Write-Host "Retrieving the $branch branch from GitHub..."
Invoke-WebRequest -Uri $SourceZipUrl -OutFile $archive -UseBasicParsing
$extract = Join-Path $buildRoot 'extracted'
Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
$folders = @(Get-ChildItem -LiteralPath $extract -Directory)
if ($folders.Count -ne 1) { throw 'Expected one top-level folder in downloaded source archive.' }
$sourceRoot = $folders[0].FullName
$sourcePath = Join-Path $sourceRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
if (-not (Test-Path -LiteralPath $sourcePath)) { throw "Missing source file: $relative" }
$content = [IO.File]::ReadAllText($sourcePath)
$oldCount = ([regex]::Matches($content, [regex]::Escape($old))).Count
if ($oldCount -ne 1) { throw "Refusing to patch: expected exact statement once, found $oldCount. Branch may have changed." }
$updated = $content.Replace($old, $new)
# Preserve existing UTF-8 BOM if present.
$bytes = [IO.File]::ReadAllBytes($sourcePath)
$hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
$utf8 = New-Object System.Text.UTF8Encoding($hasBom)
[IO.File]::WriteAllText($sourcePath, $updated, $utf8)
$manifest = @"
Package: Cosmos $branch - $version
Source: $SourceZipUrl
Changed:
  $relative
    Fixed IDE0019 at Connect(), replacing 'as' + null check with 'is not Address4 configured'.
Outstanding:
  NAOT0007 in Diagnostics/Log.cs - requires a real layer-boundary change; NOT suppressed.
  IDE0060/CA2201 diagnostics elsewhere - NOT corrected in this package.
Verification:
  Patch text verified against branch source; compilation and boot NOT tested.
Notes:
  GitHub source archives omit Git submodule contents; acquire submodules separately if required.
"@
$manifestPath = Join-Path $sourceRoot 'COSMOS_PATCH_MANIFEST.txt'
[IO.File]::WriteAllText($manifestPath, $manifest, (New-Object System.Text.UTF8Encoding($false)))
$deltaRoot = Join-Path $buildRoot 'delta'
$deltaPath = Join-Path $deltaRoot ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
New-Item -ItemType Directory -Force -Path (Split-Path $deltaPath -Parent) | Out-Null
Copy-Item -LiteralPath $sourcePath -Destination $deltaPath
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $deltaRoot 'COSMOS_PATCH_MANIFEST.txt')
$fullZip = Join-Path $OutputDirectory "Cosmos-$branch-Full-$version.zip"
$deltaZip = Join-Path $OutputDirectory "Cosmos-$branch-Changed-Files-$version.zip"
foreach ($file in @($fullZip,$deltaZip)) { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force } }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($sourceRoot, $fullZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
[System.IO.Compression.ZipFile]::CreateFromDirectory($deltaRoot, $deltaZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Full source ZIP: $fullZip"
Write-Host "Changed-files ZIP: $deltaZip"
Write-Warning 'This build fixes IDE0019 only. NAOT0007 and the other diagnostics remain outstanding. No compilation was run.'
Remove-Item -LiteralPath $buildRoot -Recurse -Force
