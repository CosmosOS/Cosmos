@echo off
setlocal DisableDelayedExpansion
set "COSMOS_UPDATER_SELF=%~f0"
set "COSMOS_UPDATER_ZIP=%~1"
set "COSMOS_UPDATER_EXTRA=%~2"
set "COSMOS_UPDATER_THIRD=%~3"
set "COSMOS_UPDATER_FOURTH=%~4"
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; $text=[IO.File]::ReadAllText($env:COSMOS_UPDATER_SELF); $marker='# POWERSHELL_PAYLOAD'; $i=$text.LastIndexOf($marker); if($i -lt 0){throw 'Missing updater payload'}; & ([scriptblock]::Create($text.Substring($i+$marker.Length)))" & if errorlevel 1 (exit /b 1) else (exit /b 0)
# POWERSHELL_PAYLOAD
$ErrorActionPreference = 'Stop'
$stage = $null
$updaterLock = $null
# Enable ANSI on modern Windows consoles; fall back to console colours.
$ansi = $false
if (-not [Console]::IsOutputRedirected -and -not (Test-Path Env:NO_COLOR)) {
    try {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CosmosConsoleColour {
    [DllImport("kernel32.dll", SetLastError=true)] public static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool SetConsoleMode(IntPtr h, uint mode);
}
'@
        $handle = [CosmosConsoleColour]::GetStdHandle(-11)
        [uint32]$mode = 0
        if ([CosmosConsoleColour]::GetConsoleMode($handle, [ref]$mode)) {
            $ansi = [CosmosConsoleColour]::SetConsoleMode($handle, ($mode -bor 4))
        }
    } catch { $ansi = $false }
}
function Write-UpdateLog([string]$Message, [string]$Status = '') {
    $body = if ($Status) { "${Status}: $Message" } else { $Message }
    if ([Console]::IsOutputRedirected -or (Test-Path Env:NO_COLOR)) {
        [Console]::WriteLine("[UPDATE] $body")
    } elseif ($ansi) {
        $esc = [char]27
        $colour = switch ($Status) {
            'FAIL' { '91' }
            'WARN' { '38;2;255;165;0' }
            'PASS' { '92' }
            default { '97' }
        }
        [Console]::WriteLine("${esc}[94m[UPDATE]${esc}[97m ${esc}[${colour}m${body}${esc}[0m")
    } else {
        Write-Host '[UPDATE] ' -ForegroundColor Blue -NoNewline
        $colour = switch ($Status) {
            'FAIL' { 'Red' }
            'WARN' { 'DarkYellow' }
            'PASS' { 'Green' }
            default { 'White' }
        }
        Write-Host $body -ForegroundColor $colour
    }
}


# Native timer writes only the console status line; child output remains in the build log.
function Start-UpdateSpinner([string]$message) {
    if ([Console]::IsOutputRedirected) { Write-UpdateLog $message; return $null }
    try {
        if (-not ('CosmosUpdateSpinner' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Threading;
public sealed class CosmosUpdateSpinner : IDisposable {
    private readonly object gate = new object();
    private readonly string prefix, message;
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly Timer timer;
    private int frame, width;
    private bool stopped;
    public CosmosUpdateSpinner(string message, bool ansi) {
        this.message = message;
        prefix = ansi ? "\u001b[94m[UPDATE]\u001b[97m " : "[UPDATE] ";
        Render(null);
        timer = new Timer(Render, null, 120, 120);
    }
    private void Render(object state) {
        lock (gate) {
            if (stopped) return;
            try {
                string body = "|/-\\"[frame++ & 3] + " " + message + " (" +
                    (int)watch.Elapsed.TotalSeconds + "s)";
                int limit = Math.Max(1, Console.WindowWidth - 10);
                if (body.Length > limit) body = body.Substring(0, limit);
                int length = 9 + body.Length;
                Console.Write("\r" + prefix + body + new string(' ', Math.Max(0, width - length)));
                width = length;
            } catch (Exception) { /* Console may disappear; never interrupt a build. */ }
        }
    }
    public void Dispose() {
        lock (gate) {
            if (stopped) return;
            stopped = true;
            timer.Dispose();
            try { Console.Write("\r" + new string(' ', width) + "\r"); } catch (Exception) {}
        }
    }
}
'@
        }
        return (New-Object CosmosUpdateSpinner -ArgumentList $message,$ansi)
    } catch { Write-UpdateLog $message; return $null }
}

# A gitcommand file is a local, one-shot patch queue, never a shell script.
function Invoke-GitCommandFile([string]$root) {
    $queue = Join-Path $root 'gitcommand'
    $running = Join-Path $root 'gitcommand.running'
    if (Test-Path -LiteralPath $running) { throw 'An interrupted gitcommand remains in gitcommand.running. Review git status and the file before removing or renaming it.' }
    if (-not $updaterLock) { throw 'Run the gitcommand queue from the Gen3 repository root.' }
    $bootstrap = Join-Path $root 'artifacts/gitcommand-bootstrap/gitcommand'
    if (Test-Path -LiteralPath $bootstrap) {
        if (Test-Path -LiteralPath $queue) { throw 'Both bootstrap and normal gitcommand queues are pending; review before proceeding.' }
        $item = Get-Item -LiteralPath $bootstrap -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ($item.Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ($item.Directory.Parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Bootstrap gitcommand must be a regular local file.' }
        [IO.File]::Move($bootstrap,$queue)
    }
    if (-not (Test-Path -LiteralPath $queue)) { return }
    $item = Get-Item -LiteralPath $queue -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'gitcommand must be a regular local file.' }
    $top = & git -C $root rev-parse --show-toplevel
    if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($top) -ine [IO.Path]::GetFullPath($root)) { throw 'Run the gitcommand queue from the Git repository root.' }
    # Validate the complete file before running any command. Intent-to-add
    # accepts one literal maintained source file; commit/push remain explicit.
    $addPattern = '^git add --intent-to-add -- (?:"([A-Za-z0-9_ ./+-]+)"|([A-Za-z0-9_./+-]+))$'
    $sourceRoots = @('src','examples','tests','docs')
    $sourceExtensions = @('.cs','.csproj','.fs','.fsproj','.vb','.vbproj','.c','.cc','.cpp','.h','.hpp','.s','.asm','.props','.targets','.slnx','.xml','.json','.md','.txt','.sh','.ps1','.bat','.cmd','.yml','.yaml','.config')

    $pattern = '^git\s+apply\s+(?:(--check)\s+)?(?:"([^"]+)"|''([^'']+)''|([^\s"'';|&<>]+))$'
    $commands = @()
    $lineNo = 0
    foreach ($raw in [IO.File]::ReadAllLines($queue)) {
        $lineNo++
        $line = $raw.Trim()
        if (-not $line -or $line.StartsWith('#')) { continue }
        if ($line -ceq 'git status' -or $line -ceq 'git status --short') {
            $commands += [pscustomobject]@{ Line=$lineNo; Text=$line; Args=@($line.Split(' ') | Select-Object -Skip 1) }
            continue
        }
        if ($line -cmatch $addPattern) {
            $name = if ($Matches[1]) { $Matches[1] } else { $Matches[2] }
            $parts = $name.Split('/')
            if ($parts.Count -lt 2 -or $parts[0] -cnotin $sourceRoots) { throw "Not a maintained source path: $name" }
            foreach ($part in $parts) {
                if (-not $part -or $part -in '.', '..', 'bin', 'obj', 'artifacts', 'logs', '.git' -or $part -match '[ .]$|^output-|^\.env|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$') { throw "Not a maintained source path: $name" }
            }
            $leaf = $parts[-1]
            if ($leaf -notin '.editorconfig','NuGet.Empty._' -and ([IO.Path]::GetExtension($leaf) -notin $sourceExtensions -or $leaf.StartsWith('.') -or $leaf -ieq 'global.json')) { throw "Not a maintained source file: $name" }
            $commands += [pscustomobject]@{ Line=$lineNo; Text=$line; Args=@('--literal-pathspecs','add','--intent-to-add','--',$name); AddPath=$name }
            continue
        }
        if ($line -cnotmatch $pattern) { throw "gitcommand line ${lineNo}: expected git apply [--check] <patch>, git add --intent-to-add -- <source-file>, or git status [--short]." }
        $check = $Matches[1]
        $path = if ($Matches[2]) { $Matches[2] } elseif ($Matches[3]) { $Matches[3] } else { $Matches[4] }
        if ($path -match '^\$HOME[\\/]') { $path = Join-Path $HOME $path.Substring(6) }
        if (-not [IO.Path]::IsPathRooted($path)) { $path = Join-Path $root $path }
        $path = [IO.Path]::GetFullPath($path)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "gitcommand line ${lineNo}: patch not found: $path" }
        $gitArgs = @('apply')
        if ($check) { $gitArgs += '--check' }
        $gitArgs += @('--', $path)
        $commands += [pscustomobject]@{ Line=$lineNo; Text=$line; Args=$gitArgs }
    }
    # Claim the queue before any mutation. An interrupted or failed queue is
    # never automatically replayed; keep it for manual review instead.
    [IO.File]::Move($queue,$running)
    foreach ($command in $commands) {
        Write-UpdateLog "gitcommand line $($command.Line): $($command.Text)"
        $gitArgs = $command.Args
        if ($command.AddPath) {
            $cursor = $root
            $parts = $command.AddPath.Split('/')
            for ($j=0; $j -lt $parts.Count; $j++) {
                $cursor = Join-Path $cursor $parts[$j]
                $item = Get-Item -LiteralPath $cursor -Force
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or (($j -lt $parts.Count-1) -ne $item.PSIsContainer)) { throw "Expected one regular source file: $($command.AddPath)" }
            }
        }
        $old = $ErrorActionPreference
        try { $ErrorActionPreference = 'Continue'; & git -C $root @gitArgs; $code = $LASTEXITCODE }
        finally { $ErrorActionPreference = $old }
        if ($code -ne 0) { throw "gitcommand line $($command.Line) failed (exit $code). Review gitcommand.running; requested action not started." }
    }
    $history = Join-Path $root 'artifacts/gitcommand-history'
    [void][IO.Directory]::CreateDirectory($history)
    $completed = Join-Path $history ([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N') + '.txt')
    [IO.File]::Move($running,$completed)
    Write-UpdateLog "gitcommand completed; archived to $completed" PASS
}

function Invoke-Gen3Build([string]$root, [string]$logs, [string]$iso) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $logfile = Join-Path $logs 'Update-Build.txt'
    [IO.File]::WriteAllText($logfile, '')
    $hostProjects = @('Cosmos.Build.API','Cosmos.Build.Common','Cosmos.Build.Asm','Cosmos.Build.CC','Cosmos.Build.Ilc','Cosmos.Build.Patcher','Cosmos.Build.Analyzer.Patcher.Package','Cosmos.Patcher','Cosmos.Tools')
    $neutral = $hostProjects + @('Cosmos.Build.Analyzer.Patcher','Cosmos.Build.Analyzer.Patcher.CodeFixes','Cosmos.Kernel.SourceGenerators')
    $native = @('Cosmos.Kernel.Native.X64','Cosmos.Kernel.Native.ARM64','Cosmos.Kernel.Native.MultiArch')
    $independent = @('Cosmos.Kernel.Drivers','Cosmos.Kernel.Debug','Cosmos.Kernel.Boot.Limine','Cosmos.Kernel.SourceGenerators','Cosmos.Kernel.Core.X64','Cosmos.Kernel.Core.ARM64','Cosmos.Kernel.HAL.X64','Cosmos.Kernel.HAL.ARM64')
    $multi = @('Cosmos.Kernel.Core','Cosmos.Kernel.HAL','Cosmos.Kernel.System','Cosmos.Kernel.Plugs','Cosmos.Kernel')
    $final = @('Cosmos.Sdk','Cosmos.Build.Templates')
    $ids = @($hostProjects + $native + $independent + $multi + $final | ForEach-Object { $_ -replace '^Cosmos\.Build\.Analyzer\.Patcher\.Package$', 'Cosmos.Build.Analyzer.Patcher' })
    $tools = @('Cosmos.Build.Common','Cosmos.Build.Asm','Cosmos.Build.CC','Cosmos.Build.Ilc','Cosmos.Build.Patcher')
    $globalfile = Join-Path $root 'global.json'; $cfg = Join-Path $root 'NuGet.Config'
    $originalGlobal = [IO.File]::ReadAllBytes($globalfile); $originalCfg = $null
    $devCfg = Join-Path $root 'examples\DevKernel\NuGet.Config'; $originalDevCfg = $null
    if (Test-Path -LiteralPath $devCfg -PathType Leaf) { $originalDevCfg = [IO.File]::ReadAllBytes($devCfg) }
    if (Test-Path -LiteralPath $cfg -PathType Leaf) { $originalCfg = [IO.File]::ReadAllBytes($cfg) }
    $config = Get-Content -LiteralPath $globalfile -Raw | ConvertFrom-Json
    $version = $config.'msbuild-sdks'.'Cosmos.Sdk'
    if ($version -notmatch '^\d+(?:\.\d+){2,3}(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid Cosmos SDK version' }
    $artifacts = Join-Path $root 'artifacts\windows'
    $feed = Join-Path $artifacts 'package\release'; $state = Join-Path $artifacts 'updater'
    $cache = Join-Path $state 'nuget'; $stamp = Join-Path $state 'packages.json'; $staging = Join-Path $state 'package-staging'
    foreach ($d in @($feed,$state,$cache)) { [void][IO.Directory]::CreateDirectory($d) }
    $configLogs = Join-Path $logs 'config'
    [void][IO.Directory]::CreateDirectory($configLogs)
    foreach ($oldBackup in @(Get-ChildItem -LiteralPath $logs -Directory -Filter 'config-*')) {
        if ($oldBackup.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        $destination = Join-Path $configLogs $oldBackup.Name
        if (-not (Test-Path -LiteralPath $destination)) { Move-Item -LiteralPath $oldBackup.FullName -Destination $destination }
        else { Write-UpdateLog "Configuration backup already exists; preserving $($oldBackup.FullName)" WARN }
    }
    $backup = Join-Path $configLogs ('config-' + [Guid]::NewGuid().ToString('N')); [void][IO.Directory]::CreateDirectory($backup)
    [IO.File]::WriteAllBytes((Join-Path $backup 'global.json'), $originalGlobal)
    if ($null -ne $originalCfg) { [IO.File]::WriteAllBytes((Join-Path $backup 'NuGet.Config'), $originalCfg) }
    if ($null -ne $originalDevCfg) { [IO.File]::WriteAllBytes((Join-Path $backup 'DevKernel.NuGet.Config'), $originalDevCfg) }
    $savedEnv = @{}; foreach ($k in @('NUGET_PACKAGES','VersionPrefix','Platform','PlatformTarget','RuntimeIdentifier','CosmosArch','TargetArchitecture')) { $savedEnv[$k] = [Environment]::GetEnvironmentVariable($k,'Process'); [Environment]::SetEnvironmentVariable($k,$null,'Process') }
    $env:NUGET_PACKAGES = $cache; $env:VersionPrefix = $version
    function Invoke-Checked([string]$exe, [string[]]$argv, [switch]$Capture) {
        if ($exe -eq 'dotnet' -and $argv[0] -in @('build','pack','restore','publish')) { $argv += "-p:ArtifactsPath=$artifacts" }
        Add-Content -LiteralPath $logfile -Encoding UTF8 -Value ("`n> $exe " + ($argv -join ' '))
        $old = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            if ($Capture) { $output = & $exe @argv 2>&1; $code = $LASTEXITCODE; $output | Out-File -LiteralPath $logfile -Append -Encoding utf8 }
            else { & $exe @argv 2>&1 | Out-File -LiteralPath $logfile -Append -Encoding utf8; $code = $LASTEXITCODE }
        } finally { $ErrorActionPreference = $old }
        if ($code -ne 0) { throw "$exe exited $code; see $logfile" }
        if ($Capture) { return @($output | ForEach-Object { $_.ToString() }) }
    }
    function Set-LocalFeed([string]$path) {
        $escaped = [Security.SecurityElement]::Escape($path)
        $patterns = ($ids | ForEach-Object { '<package pattern="' + $_ + '"/>' }) -join ''
        $xml = '<?xml version="1.0" encoding="utf-8"?><configuration><packageSources><clear/><add key="local-packages" value="'+$escaped+'"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><packageSourceMapping><clear/><packageSource key="local-packages">'+$patterns+'</packageSource><packageSource key="nuget.org"><package pattern="*"/></packageSource></packageSourceMapping></configuration>'
        [IO.File]::WriteAllText($cfg,$xml,(New-Object Text.UTF8Encoding($false)))
    }
    function Clear-LocalCache {
        foreach ($p in $ids) { $d = Join-Path (Join-Path $cache $p.ToLowerInvariant()) $version.ToLowerInvariant(); if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
    }
    function Get-Project([string]$p) { return (Join-Path $root "src\$p\$p.csproj") }
    function Test-AnyCpu([byte[]]$b) {
        $pe=[BitConverter]::ToInt32($b,60); $opt=$pe+24
        if ([BitConverter]::ToUInt32($b,$pe) -ne 0x4550 -or [BitConverter]::ToUInt16($b,$pe+4) -ne 0x14c -or [BitConverter]::ToUInt16($b,$opt) -ne 0x10b) { return $false }
        $cli=[BitConverter]::ToUInt32($b,$opt+96+14*8); $sect=$opt+[BitConverter]::ToUInt16($b,$pe+20); $sections=[BitConverter]::ToUInt16($b,$pe+6)
        for ($i=0;$i -lt $sections;$i++) {
            $o=$sect+$i*40; $size=[BitConverter]::ToUInt32($b,$o+8); $va=[BitConverter]::ToUInt32($b,$o+12); $rawsize=[BitConverter]::ToUInt32($b,$o+16); $raw=[BitConverter]::ToUInt32($b,$o+20)
            if ($cli -ge $va -and $cli -lt ($va+[Math]::Max($size,$rawsize))) { $flags=[BitConverter]::ToUInt32($b,[int]($raw+$cli-$va+16)); return (($flags -band 1) -eq 1 -and ($flags -band 0x20002) -eq 0) }
        }
        return $false
    }
    function Test-Packages([string]$path) {
        try {
            foreach ($p in $ids) {
                $package=Join-Path $path "$p.$version.nupkg"
                if (-not (Test-Path -LiteralPath $package -PathType Leaf)) { return $false }
                $zip=[IO.Compression.ZipFile]::OpenRead($package)
                try {
                    if (-not @($zip.Entries | Where-Object { $_.FullName.EndsWith('.nuspec') }).Count) { return $false }
                    if ($p -in $tools) {
                        $entries=@($zip.Entries | Where-Object { $_.FullName.StartsWith('tasks/') -and $_.FullName.EndsWith("/$p.dll") })
                        if (-not $entries.Count) { return $false }
                        foreach ($entry in $entries) {
                            $ms=New-Object IO.MemoryStream; $stream=$entry.Open()
                            try { $stream.CopyTo($ms); if (-not (Test-AnyCpu $ms.ToArray())) { return $false } } finally { $stream.Dispose(); $ms.Dispose() }
                        }
                    }
                    if ($p -in $multi) { foreach ($arch in @('x64','arm64')) { foreach ($tfm in $tfms) { if ($null -eq $zip.GetEntry("runtimes/linux-$arch/lib/$tfm/$p.dll")) { return $false } } } }
                } finally { $zip.Dispose() }
            }
            return $true
        } catch { Add-Content -LiteralPath $logfile -Value "Package validation: $_"; return $false }
    }
    function Get-PackageHashes([string]$path) { return @($ids | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $path "$_.$version.nupkg") -Algorithm SHA256).Hash }) }
    try {
        $sdk = @(Invoke-Checked 'dotnet' @('--version') -Capture)[-1].Trim()
        $tfmMatch=[regex]::Match((Get-Content (Join-Path $root 'Directory.Build.props') -Raw),'<CosmosKernelTargetFrameworks>([^<]+)</CosmosKernelTargetFrameworks>')
        if (-not $tfmMatch.Success) { throw 'Cannot determine kernel target frameworks' }
        $tfms=@($tfmMatch.Groups[1].Value.Split(';') | ForEach-Object { $_.Trim() })
        $required=($tfms | ForEach-Object { [int]([regex]::Match($_,'net(\d+)').Groups[1].Value) } | Measure-Object -Maximum).Maximum
        if ([int]($sdk.Split('.')[0]) -lt $required) {
            $candidates=@(Invoke-Checked 'dotnet' @('--list-sdks') -Capture | ForEach-Object { if ($_ -match '^(\d+\.\d+\.\d+) ' -and [int]($Matches[1].Split('.')[0]) -eq $required) { $Matches[1] } })
            if (-not $candidates.Count) { throw ".NET $required SDK required; install it and retry" }
            $sdk=$candidates | Sort-Object { [version]$_ } -Descending | Select-Object -First 1
            $config.sdk.version=$sdk; $config.sdk.rollForward='disable'
            [IO.File]::WriteAllText($globalfile,($config | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
            Write-UpdateLog "Using .NET $sdk temporarily for multi-framework packages." WARN
        }
        if (-not (Test-Path 'dotnet\runtime\src\coreclr\tools\Common\Internal\Runtime\MetadataBlob.cs') -or -not (Test-Path 'src\Cosmos.Kernel.Native.MultiArch\ACPI\uacpi\LICENSE')) {
            Write-UpdateLog 'Checking dependency submodules'; Invoke-Checked 'git' @('submodule','update','--init','--recursive','--depth','1')
        }
        foreach ($p in $neutral) {
            $path=Get-Project $p; $raw=[IO.File]::ReadAllBytes($path); $text=[IO.File]::ReadAllText($path)
            $m=[regex]::Match($text,'<Project\b[^>]*>'); if (-not $m.Success) { throw "Invalid project $path" }
            $opening=$m.Value; $a=[regex]::Match($opening,'TreatAsLocalProperty="([^"]*)"')
            $props=@(); if ($a.Success) { $props=@($a.Groups[1].Value.Split(';') | Where-Object { $_ }) }
            foreach ($k in @('PlatformTarget','Prefer32Bit')) { if ($k -notin $props) { $props += $k } }
            $attr='TreatAsLocalProperty="'+($props -join ';')+'"'
            if ($a.Success) { $newopening=$opening.Substring(0,$a.Index)+$attr+$opening.Substring($a.Index+$a.Length) } else { $newopening=$opening.Substring(0,$opening.Length-1)+' '+$attr+'>' }
            $newtext=$text.Substring(0,$m.Index)+$newopening+$text.Substring($m.Index+$m.Length)
            if ($newtext -notmatch '<PlatformTarget>AnyCPU</PlatformTarget>\s*<Prefer32Bit>false</Prefer32Bit>') {
                $pos=$newtext.LastIndexOf('</Project>'); $newtext=$newtext.Insert($pos,"  <PropertyGroup>`n    <!-- Host-side tools must not inherit the kernel architecture. -->`n    <PlatformTarget>AnyCPU</PlatformTarget>`n    <Prefer32Bit>false</Prefer32Bit>`n  </PropertyGroup>`n")
            }
            if ($newtext -cne $text) {
                [void][xml]$newtext; $dest=Join-Path $backup "source\src\$p\$p.csproj"; [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest)); [IO.File]::WriteAllBytes($dest,$raw)
                $bom=$raw.Length -ge 3 -and $raw[0] -eq 0xef -and $raw[1] -eq 0xbb -and $raw[2] -eq 0xbf
                [IO.File]::WriteAllText($path,$newtext,(New-Object Text.UTF8Encoding($bom))); Write-UpdateLog "Corrected host project $p"
            }
        }
        $sha=[Security.Cryptography.SHA256]::Create(); $fingerData=New-Object Text.StringBuilder
        # Redirect hard-coded package paths without replacing unrelated local edits.
        foreach ($change in @(
            @{Path='src\Directory.MultiArch.targets'; Old='$(_RepoRoot)artifacts/multiarch/'; New='$(ArtifactsPath)/multiarch/'},
            @{Path='src\Cosmos.Build.Common\Cosmos.Build.Common.csproj'; Old='..\..\artifacts\limine\*'; New='$(ArtifactsPath)/limine/*'}
        )) {
            $path = Join-Path $root $change.Path; $raw = [IO.File]::ReadAllBytes($path); $text = [IO.File]::ReadAllText($path)
            if ($text.Contains($change.Old)) {
                $updated = $text.Replace($change.Old,$change.New); [void][xml]$updated
                $dest = Join-Path (Join-Path $backup 'source') $change.Path
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
                if (-not (Test-Path -LiteralPath $dest)) { [IO.File]::WriteAllBytes($dest,$raw) }
                $bom = $raw.Length -ge 3 -and $raw[0] -eq 239 -and $raw[1] -eq 187 -and $raw[2] -eq 191
                [IO.File]::WriteAllText($path,$updated,(New-Object Text.UTF8Encoding($bom)))
            } elseif (-not $text.Contains($change.New)) { throw "Unexpected packaging path in $($change.Path); refusing to overwrite source." }
        }
        $ignore = Join-Path $root '.gitignore'
        $ignoreText = if (Test-Path -LiteralPath $ignore) { [IO.File]::ReadAllText($ignore) } else { '' }
        $missing = @('/output-windows-x64/','/output-linux-x64/' | Where-Object { ($ignoreText -split '\r?\n') -notcontains $_ })
        if ($missing.Count) {
            if (Test-Path -LiteralPath $ignore) { Copy-Item -LiteralPath $ignore -Destination (Join-Path $backup 'gitignore.original') }
            [IO.File]::AppendAllText($ignore, "`n" + ($missing -join "`n") + "`n", (New-Object Text.UTF8Encoding($false)))
        }
        [void]$fingerData.AppendLine("$version|$sdk|$($tfms -join ',')|updater-v3-windows")
        $files=@(Invoke-Checked 'git' @('ls-files','--cached','--others','--exclude-standard','--','src','Directory.Build.props','Directory.Build.targets','Directory.Packages.props','HostTaskArchitecture.targets','.gitmodules') -Capture | Sort-Object -Unique)
        foreach ($name in $files) { $path=Join-Path $root $name; if (Test-Path -LiteralPath $path -PathType Leaf) { [void]$fingerData.AppendLine("$name $((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)") } }
        [void]$fingerData.AppendLine((@(Invoke-Checked 'git' @('submodule','status','--recursive') -Capture) -join "`n"))
        $fingerprint=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($fingerData.ToString()))).Replace('-',''); $sha.Dispose()
        $valid=Test-Packages $feed
        if ($valid -and (Test-Path -LiteralPath $stamp)) { try { $recorded=Get-Content -LiteralPath $stamp -Raw | ConvertFrom-Json; $valid=$recorded.source -eq $fingerprint -and ($recorded.packages -join ',') -eq ((Get-PackageHashes $feed) -join ',') } catch { $valid=$false } } else { $valid=$false }
        if (-not $valid) {
            Write-UpdateLog 'Packages missing, stale, or invalid; rebuilding all 27 packages.' WARN
            Remove-Item -LiteralPath $stamp -Force -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }; [void][IO.Directory]::CreateDirectory($staging)
            Set-LocalFeed $staging; Clear-LocalCache; Invoke-Checked 'dotnet' @('build-server','shutdown')
            $limine=Join-Path $artifacts 'limine'
            if (-not (Test-Path (Join-Path $limine 'limine-bios.sys'))) {
                if (Test-Path -LiteralPath $limine) { throw 'Incomplete artifacts/limine; move it aside and retry' }
                Invoke-Checked 'git' @('clone','https://github.com/Limine-Bootloader/Limine.git','--branch=v10.x-binary','--depth=1',$limine)
                Remove-Item -LiteralPath (Join-Path $limine '.git') -Recurse -Force -ErrorAction SilentlyContinue
            }
            $anycpu=@('-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:Prefer32Bit=false'); $base=@('-c','Release','-p:GeneratePackageOnBuild=false',"-p:VersionPrefix=$version")
            function Build-Pack([string]$p,[switch]$NoCompile) {
                $proj=Get-Project $p; $packFlags=@()
                if (-not $NoCompile) { Invoke-Checked 'dotnet' (@('build',$proj)+$base+$anycpu+@('--no-incremental')); $packFlags=@('--no-build') }
                Invoke-Checked 'dotnet' (@('pack',$proj)+$base+$anycpu+$packFlags+@('-o',$staging)); Write-UpdateLog $p PASS
            }
            foreach ($p in $hostProjects) { Build-Pack $p }; foreach ($p in $native) { Build-Pack $p -NoCompile }; foreach ($p in $independent) { Build-Pack $p }
            foreach ($arch in @('x64','arm64')) {
                $platform=if ($arch -eq 'arm64') { 'ARM64' } else { 'x64' }; Write-UpdateLog "Building kernel libraries for $arch"
                foreach ($p in $multi) { foreach ($tfm in $tfms) { foreach ($suffix in @("release_${tfm}_linux-$arch","release_$tfm")) { Remove-Item -LiteralPath (Join-Path $artifacts "bin\$p\$suffix\$p.dll") -Force -ErrorAction SilentlyContinue } } }
                Invoke-Checked 'dotnet' (@('build',(Get-Project 'Cosmos.Kernel'))+$base+@('-r',"linux-$arch","-p:CosmosArch=$arch",'-p:Platform=AnyCPU',"-p:PlatformTarget=$platform",'--no-incremental'))
                foreach ($p in $multi) { foreach ($tfm in $tfms) {
                    $source=Join-Path $artifacts "bin\$p\release_${tfm}_linux-$arch\$p.dll"
                    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { $source=Join-Path $artifacts "bin\$p\release_$tfm\$p.dll" }
                    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing architecture-specific output: $source" }
                    $dest=Join-Path $artifacts "multiarch\$p\$arch\$tfm"; [void][IO.Directory]::CreateDirectory($dest); Copy-Item -LiteralPath $source -Destination $dest -Force
                } }
            }
            foreach ($p in $multi) { Invoke-Checked 'dotnet' (@('pack',(Get-Project $p))+$base+@('-p:NoBuild=true','-o',$staging)); Write-UpdateLog $p PASS }
            foreach ($p in $final) { if ($p -eq 'Cosmos.Sdk') { Build-Pack $p -NoCompile } else { Build-Pack $p } }
            if (-not (Test-Packages $staging)) { throw "Package inventory or host architecture verification failed; see $logfile" }
            foreach ($p in $ids) { Move-Item -LiteralPath (Join-Path $staging "$p.$version.nupkg") -Destination (Join-Path $feed "$p.$version.nupkg") -Force }
            @{source=$fingerprint;packages=@(Get-PackageHashes $feed)} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $stamp -Encoding UTF8; Clear-LocalCache
        }
        Set-LocalFeed $feed; [IO.File]::Copy($cfg,$devCfg,$true)
        function Test-SdkPackage([string]$path) {
            $archive=[IO.Compression.ZipFile]::OpenRead($path)
            try { return ($null -ne $archive.GetEntry('Sdk/Sdk.props') -and $null -ne $archive.GetEntry('Sdk/Sdk.targets')) } finally { $archive.Dispose() }
        }
        $sdkPackage=Join-Path $feed "Cosmos.Sdk.$version.nupkg"
        if (-not (Test-SdkPackage $sdkPackage)) {
            Write-UpdateLog 'SDK package missing import files; rebuilding only Cosmos.Sdk.' WARN
            $repair=Join-Path $state ('sdk-repair-'+[Guid]::NewGuid().ToString('N')); [void][IO.Directory]::CreateDirectory($repair)
            Invoke-Checked 'dotnet' @('pack',(Get-Project 'Cosmos.Sdk'),'-c','Release',"-p:VersionPrefix=$version",'-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:GeneratePackageOnBuild=false','-o',$repair)
            $newSdk=Join-Path $repair "Cosmos.Sdk.$version.nupkg"
            if (-not (Test-SdkPackage $newSdk)) { throw 'Repacked Cosmos.Sdk still lacks Sdk.props or Sdk.targets' }
            Copy-Item -LiteralPath $sdkPackage -Destination (Join-Path $backup 'Cosmos.Sdk.original.nupkg')
            Copy-Item -LiteralPath $newSdk -Destination $sdkPackage -Force
            @{source=$fingerprint;packages=@(Get-PackageHashes $feed)} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $stamp -Encoding UTF8
        }
        Invoke-Checked 'dotnet' @('build-server','shutdown')
        Clear-LocalCache
        Write-UpdateLog "$($ids.Count) required packages verified, including five AnyCPU task DLLs." PASS
        Invoke-Checked 'dotnet' @('restore',(Join-Path $root 'examples\DevKernel\DevKernel.csproj'),'--force','--disable-build-servers','-r','linux-x64','-p:CosmosArch=x64','-p:DefineConstants=ARCH_X64','-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU')
        $sdkImports=Join-Path $cache "cosmos.sdk\$version\Sdk"
        foreach ($name in @('Sdk.props','Sdk.targets')) { if (-not (Test-Path -LiteralPath (Join-Path $sdkImports $name) -PathType Leaf)) { throw "SDK restore did not extract $name into $sdkImports; see $logfile" } }
        Write-UpdateLog 'SDK package and cached imports verified.' PASS
        if (Test-Path -LiteralPath $iso) { Move-Item -LiteralPath $iso -Destination "$iso.previous" -Force }
        $spinner = Start-UpdateSpinner 'Building DevKernel and creating ISO'
        try {
            Invoke-Checked 'dotnet' @('publish',(Join-Path $root 'examples\DevKernel\DevKernel.csproj'),'--no-restore','-c','Debug','-r','linux-x64','-p:CosmosArch=x64','-p:DefineConstants=ARCH_X64','-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:UseSharedCompilation=false','-m:1','-nr:false','--disable-build-servers','-o',(Split-Path -Parent $iso),"-bl:$(Join-Path $logs 'Update-Build.binlog')")
            if (-not (Test-Path -LiteralPath $iso -PathType Leaf) -or (Get-Item -LiteralPath $iso).Length -eq 0) { throw "New ISO not found: $iso" }
        } finally { if ($null -ne $spinner) { $spinner.Dispose() } }
        Write-UpdateLog ("Build completed in {0:F1}s. ISO: {1}" -f $timer.Elapsed.TotalSeconds,$iso) PASS
    } finally {
        [IO.File]::WriteAllBytes($globalfile,$originalGlobal)
        if ($null -ne $originalCfg) { [IO.File]::WriteAllBytes($cfg,$originalCfg) } else { Remove-Item -LiteralPath $cfg -Force -ErrorAction SilentlyContinue }
        if ($null -ne $originalDevCfg) { [IO.File]::WriteAllBytes($devCfg,$originalDevCfg) } else { Remove-Item -LiteralPath $devCfg -Force -ErrorAction SilentlyContinue }
        foreach ($k in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($k,$savedEnv[$k],'Process') }
    }
}


# Commit maintained source and documentation, never build outputs or local SDK pins.
function Invoke-Gen3Commit([string]$root, [string]$message) {
    $gitOptions = @('-c','core.autocrlf=false','-c','rebase.updateRefs=false','-c','rebase.autoStash=false')
    function Git-Checked([string[]]$arguments) {
        $result = & git -C $root @gitOptions @arguments
        if ($LASTEXITCODE -ne 0) { throw "git $($arguments[0]) failed ($LASTEXITCODE). Inspect git status before retrying." }
        return $result
    }
    function Git-Code([string[]]$arguments) {
        & git -C $root @gitOptions @arguments | Out-Host
        return $LASTEXITCODE
    }
    function Test-Ancestor([string]$older,[string]$newer) {
        $code = Git-Code @('merge-base','--is-ancestor',$older,$newer)
        if ($code -notin 0,1) { throw 'Cannot compare local and remote Git history.' }
        return ($code -eq 0)
    }
    $top = Git-Checked @('rev-parse','--show-toplevel')
    if ([IO.Path]::GetFullPath($top) -ine [IO.Path]::GetFullPath($root)) { throw 'Run commit from the repository root.' }
    foreach ($operation in @('rebase-merge','rebase-apply','MERGE_HEAD','CHERRY_PICK_HEAD','REVERT_HEAD','sequencer','BISECT_START')) {
        $location = Git-Checked @('rev-parse','--git-path',$operation)
        if (-not [IO.Path]::IsPathRooted($location)) { $location = Join-Path $root $location }
        if (Test-Path -LiteralPath $location) { throw "Git operation already in progress ($operation); finish or abort it before committing." }
    }
    $branch = Git-Checked @('symbolic-ref','--short','HEAD')
    $remote = Git-Checked @('remote','get-url','--push','origin')
    function Get-RemoteCommit {
        $ref = "refs/heads/$branch"
        Write-UpdateLog "Checking remote branch '$branch'..."
        $code = Git-Code @('ls-remote','--exit-code','--heads','origin',$ref)
        if ($code -eq 2) {
            Write-UpdateLog 'Remote branch does not yet exist; a normal push will create it.' WARN
            return $null
        }
        if ($code -ne 0) { throw 'Cannot query origin; no further commit or rebase attempted.' }
        Git-Checked @('fetch','--no-tags','origin',$ref) | Out-Null
        return (Git-Checked @('rev-parse','--verify','FETCH_HEAD^{commit}'))
    }
    function Push-CurrentBranch {
        $remoteCommit = Get-RemoteCommit
        if ($remoteCommit -and -not (Test-Ancestor $remoteCommit 'HEAD')) {
            $before = Git-Checked @('rev-parse','HEAD')
            if ((Git-Code @('merge-base',$before,$remoteCommit)) -ne 0) { throw 'No common history found; fetch missing history or inspect the branch manually.' }
            $stash = $null
            if (@(Git-Checked @('status','--porcelain','--untracked-files=no')).Count) {
                $old = & git -C $root @gitOptions rev-parse --verify --quiet refs/stash
                Git-Checked @('stash','push','-m','Gen3 updater: preserve excluded local changes') | Out-Host
                $stash = Git-Checked @('rev-parse','--verify','refs/stash')
                if ($stash -eq $old) { throw 'Tracked changes could not be stashed; no rebase attempted.' }
                Write-UpdateLog "Preserved local settings in stash $stash."
            }
            try {
                if (@(Git-Checked @('status','--porcelain','--untracked-files=no')).Count) { throw 'Tracked changes remain (possibly a dirty submodule); no rebase attempted.' }
                if (Test-Ancestor $before $remoteCommit) {
                    Write-UpdateLog 'Fast-forwarding to the remote branch.'
                    $code = Git-Code @('merge','--ff-only',$remoteCommit)
                } else {
                    Write-UpdateLog 'Branches diverged; rebasing local commits on the fetched remote.' WARN
                    $code = Git-Code @('rebase','--no-autostash','--rebase-merges','--no-fork-point',$remoteCommit)
                }
                if ($code -ne 0) { throw 'Git synchronisation stopped. Resolve or abort the operation before retrying.' }
            } catch {
                if ($stash) { Write-UpdateLog "Local settings remain safe in stash $stash. Restore after resolving or aborting." WARN }
                throw
            }
            if ($stash) {
                if ((Git-Code @('stash','apply',$stash)) -ne 0) { throw "Local settings could not be restored cleanly. Stash $stash retained; resolve before pushing." }
                if ((Git-Checked @('rev-parse','--verify','refs/stash')) -eq $stash) { Git-Checked @('stash','drop','stash@{0}') | Out-Host }
                else { Write-UpdateLog "Stash stack changed; retained $stash to avoid dropping another entry." WARN }
                Write-UpdateLog 'Restored local settings.' PASS
            }
            Write-UpdateLog 'Git history synchronised.' PASS
        }
        Write-UpdateLog "Pushing current branch '$branch' to origin..."
        if ((Git-Code @('push','--set-upstream','origin',"HEAD:refs/heads/$branch")) -ne 0) { throw 'Git push failed. Local commits are retained; rerun commit to retry after checking the error. No force push was attempted.' }
        Write-UpdateLog "Pushed current branch '$branch' to origin." PASS
    }
    if ($message -and ($message -match '[\r\n]' -or -not $message.Trim())) { throw 'Supply a non-empty, single-line commit subject.' }
    $scope = @('src','examples','tests','docs','.devcontainer','.github','setup','update.bat','update.sh','Directory.Build.props','Directory.Build.targets','Directory.Packages.props','HostTaskArchitecture.targets','NuGet.Config','cosmos.slnx','Makefile','.gitignore','.gitattributes','.gitmodules','.editorconfig','README.md','CONTRIBUTING.md','LICENSE')
    $exclude = @(':(exclude,glob)**/bin/**',':(exclude,glob)**/obj/**',':(exclude,glob)**/artifacts/**',':(exclude,glob)**/Logs/**',':(exclude,glob)**/output-*/**',':(exclude,glob)**/*.iso',':(exclude,glob)**/*.nupkg',':(exclude,glob)**/*.binlog',':(exclude,glob)**/*.log',':(exclude,glob)**/*.zip',':(exclude,glob)**/*.bak',':(exclude,glob)**/*.img',':(exclude,glob)**/*.dll',':(exclude,glob)**/*.exe',':(exclude,glob)**/global.json',':(exclude,glob)**/.env*')
    function Get-ApprovedScopeNames {
        # Git applies the same pathspec and exclusions used by staging.
        # Check both sides of a rename independently.
        $allNames = @(Git-Checked @('diff','--cached','--name-only','--no-renames'))
        $allowed = @(Git-Checked (@('diff','--cached','--name-only','--no-renames','--') + $scope + $exclude))
        $blocked = @($allNames | Where-Object { $_ -cnotin $allowed })
        if ($blocked.Count) {
            Write-UpdateLog 'Staged files outside the maintained scope or matching exclusions:' WARN
            $blocked | ForEach-Object { Write-UpdateLog $_ }
            throw 'Protected staged files require manual review. Nothing was unstaged or committed. Run git restore --staged -- <file> for files you wish to exclude.'
        }
        return $allNames
    }
    $pending = @(Get-ApprovedScopeNames)
    if ($pending.Count) {
        Write-UpdateLog 'Existing staged changes detected. Review before approving:' WARN
        Git-Checked @('diff','--cached','--name-status','--no-renames') | ForEach-Object { Write-UpdateLog $_ }
        Git-Checked @('diff','--cached','--stat') | ForEach-Object { Write-UpdateLog $_ }
        $unstaged = @(Git-Checked (@('diff','--name-status','--no-renames','--') + $scope + $exclude))
        if ($unstaged.Count) {
            Write-UpdateLog 'Maintained working-tree changes not yet staged:' WARN
            $unstaged | ForEach-Object { Write-UpdateLog $_ }
        }
        $untracked = @(Git-Checked (@('ls-files','--others','--exclude-standard','--') + $scope + $exclude))
        if ($untracked.Count) {
            Write-UpdateLog 'New maintained files to be staged:' WARN
            $untracked | ForEach-Object { Write-UpdateLog $_ }
        }
        Write-UpdateLog 'Approval stages current maintained files, including any newer edits to staged paths, then commits and pushes. Excluded local files remain untouched.' WARN
        Write-UpdateLog 'Proceed? Type Y to approve; any other answer cancels.'
        if ([Console]::IsInputRedirected) { throw 'No interactive terminal available. Existing staging retained; review and unstage manually or rerun in a terminal.' }
        # Console input works without PowerShell Read-Host, even when the
        # batch launcher uses -NonInteractive.
        $answer = [Console]::ReadLine()
        if ($null -eq $answer -or $answer.Trim() -ine 'y') { throw 'Commit cancelled. Existing staged changes retained.' }
        Write-UpdateLog 'Existing staging approved for refresh and commit.' PASS
    }
    $null = Get-RemoteCommit
    $attributes = Join-Path $root '.gitattributes'
    $raw = [byte[]]@()
    if (Test-Path -LiteralPath $attributes) {
        $item = Get-Item -LiteralPath $attributes -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing to modify linked .gitattributes' }
        $raw = [IO.File]::ReadAllBytes($attributes)
    }
    $rules = "*.sh text eol=lf`n*.bat text eol=crlf`n*.cmd text eol=crlf`n"
    $normalized = [Text.Encoding]::UTF8.GetString($raw).Replace("`r`n","`n")
    if (-not $normalized.EndsWith($rules)) {
        $prefix = if ($raw.Length -and $raw[$raw.Length-1] -ne 10) { "`n" } else { '' }
        [IO.File]::WriteAllBytes($attributes,[byte[]]($raw + [Text.Encoding]::UTF8.GetBytes($prefix + $rules)))
    }
    $paths = @($scope | Where-Object { (Test-Path -LiteralPath (Join-Path $root $_)) -or @(Git-Checked @('ls-files','--',$_)).Count })
    if ($paths.Count) { Git-Checked (@('add','-A','--') + $paths + $exclude) | Out-Null }
    foreach ($script in @('update.bat','update.sh')) {
        if (Test-Path -LiteralPath (Join-Path $root $script) -PathType Leaf) { Git-Checked @('add','-f','--',$script) | Out-Null }
    }
    if (Test-Path -LiteralPath (Join-Path $root 'update.sh') -PathType Leaf) { Git-Checked @('update-index','--chmod=+x','update.sh') | Out-Null }
    $names = @(Get-ApprovedScopeNames)
    if (-not $names.Count) { Write-UpdateLog 'No maintained changes to commit; checking remote publication.' WARN; Push-CurrentBranch; return }
    $status = @(Git-Checked @('diff','--cached','--name-status','--no-renames'))
    $stat = @(Git-Checked @('diff','--cached','--stat'))
    if (-not $message) {
        $areas = @($names | ForEach-Object { $parts = $_.Split('/'); if ($parts.Count -gt 1 -and $parts[0] -eq 'src') { $parts[1] } elseif ($parts.Count -gt 1) { $parts[0] } else { $_ } } | Sort-Object -Unique)
        $message = if (@($names | Where-Object { $_ -in 'update.bat','update.sh' }).Count) { if ($names -contains '.gitattributes') { 'Improve Gen3 Git synchronisation and cross-platform line endings' } else { 'Update Gen3 build, run and GitHub release automation' } } else { 'Update ' + (($areas | Select-Object -First 3) -join ', ') }
        if ($areas.Count -gt 3) { $message += ' and related files' }
    }
    $dir = Join-Path $root 'docs/release'
    [void][IO.Directory]::CreateDirectory($dir)
    $relative = 'docs/release/' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.md'
    $lines = @(( '# ' + $message), '', ('Branch: ' + $branch), ('UTC: ' + [DateTime]::UtcNow.ToString('u')), '', '## Changes', '', '```text') + $status + @('```','','## Diff summary','','```text') + $stat + @('```','','## Verification','','This commit records the staged source changes. No build or boot tests were executed by the commit command. Review the build and serial logs separately.','','## Scope','','Generated outputs and local SDK pins are excluded. The release description is included in this commit.')
    [IO.File]::WriteAllLines((Join-Path $root $relative), [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
    Git-Checked @('add','-f','--',$relative) | Out-Null
    Write-UpdateLog "Branch: $branch"
    Write-UpdateLog "Commit: $message"
    $stat | ForEach-Object { Write-UpdateLog $_ }
    Write-UpdateLog "Description: $relative"
    Git-Checked @('commit','-m',$message,'-m',"Release description: $relative") | ForEach-Object { Write-UpdateLog $_ }
    $sha = Git-Checked @('rev-parse','--short','HEAD')
    Write-UpdateLog "Committed $sha locally." PASS
    Push-CurrentBranch
}

function Install-Gen3Archive([string]$root, [string]$explicit) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $history = Join-Path $root 'artifacts/updater-zip-history'
    $versionPattern = '^Gen3-Update-(\d+)-(\d+)-(\d+)(?: \(\d+\))?\.zip$'
    $version = $null
    if ($explicit) {
        $archive = Get-Item -LiteralPath $explicit -ErrorAction Stop
        if ($archive.PSIsContainer -or ($archive.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $archive.Extension -ine '.zip') { throw 'Expected a regular ZIP file.' }
    } else {
        $downloads = $env:COSMOS_DOWNLOADS
        if (-not $downloads) {
            $downloads = Join-Path $env:USERPROFILE 'Documents\Downloads'
            if (-not (Test-Path -LiteralPath $downloads -PathType Container)) { $downloads = Join-Path $env:USERPROFILE 'Downloads' }
        }
        if (-not (Test-Path -LiteralPath $downloads -PathType Container)) { Write-UpdateLog 'No pending Gen3 update ZIP.'; return }
        $candidates = @(Get-ChildItem -LiteralPath $downloads -File | Where-Object {
            $_.Name -match $versionPattern -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
        } | ForEach-Object {
            if ($_.Name -match $versionPattern) {
                [pscustomobject]@{File=$_; Version=[version]::new([int]$Matches[1],[int]$Matches[2],[int]$Matches[3])}
            }
        } | Sort-Object -Property @{Expression='Version';Descending=$true}, @{Expression={$_.File.LastWriteTimeUtc};Descending=$true})
        if (-not $candidates.Count) { Write-UpdateLog 'No pending Gen3 update ZIP.'; return }
        $archive = $candidates[0].File
    }
    if ($archive.Name -match $versionPattern) { $version = [version]::new([int]$Matches[1],[int]$Matches[2],[int]$Matches[3]) }
    if ($version -and -not $explicit -and (Test-Path -LiteralPath $history)) {
        foreach ($prior in @(Get-ChildItem -LiteralPath $history -File -Filter 'Gen3-Update-*.zip.sha256')) {
            if ($prior.Name -match '^Gen3-Update-(\d+)-(\d+)-(\d+)\.zip\.sha256$') {
                $installed = [version]::new([int]$Matches[1],[int]$Matches[2],[int]$Matches[3])
                if ($installed -gt $version) { Write-UpdateLog 'No newer Gen3 update ZIP.'; return }
            }
        }
    }
    $receiptName = if ($version) { 'Gen3-Update-' + $version.ToString().Replace('.','-') + '.zip.sha256' } else { $archive.Name + '.sha256' }
    [void][IO.Directory]::CreateDirectory($history)
    $receipt = Join-Path $history $receiptName
    $digest = (Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if (Test-Path -LiteralPath $receipt) {
        if ([IO.File]::ReadAllText($receipt).Trim() -ne $digest) { throw "ZIP version already installed with different contents: $($archive.Name). Use a new version." }
        Write-UpdateLog "ZIP already installed: $($archive.Name)" PASS
        return
    }
    Write-UpdateLog "ZIP: $($archive.FullName)"
    Write-UpdateLog "Destination: $root"
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('cosmos-update-' + [Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($stage)
    try {
    $zip = [IO.Compression.ZipFile]::OpenRead($archive.FullName)
    $entries = New-Object 'System.Collections.Generic.List[object]'
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    try {
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\','/')
            $parts = $name.TrimEnd('/').Split('/')
            foreach ($part in $parts) {
                if (-not $part -or $part -in '.', '..', '.git' -or $part -match '[<>:"|?*\x00-\x1f]' -or $part -match '[ .]$' -or $part -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$') { throw "Unsafe archive path: $name" }
            }
            $relative = $parts -join '\'
            if ($name -match '^(gitcommand\.running|artifacts/(\.updater-lock|updater-zip-history|gitcommand-history))(/|$)') { throw "Protected update state: $name" }
            if (-not $seen.Add($relative)) { throw "Duplicate archive path: $name" }
            # Unix file type, if present; reject links and special files.
            $kind = ($entry.ExternalAttributes -shr 16) -band 0xF000
            if ($kind -notin 0, 0x8000, 0x4000) { throw "Unsupported archive entry: $name" }
            $directory = $name.EndsWith('/')
            $dest = Join-Path $root $relative
            if ($dest -ieq $archive.FullName) { throw 'Archive would overwrite itself' }
            $cursor = $root
            for ($j=0; $j -lt $parts.Count; $j++) {
                $cursor = Join-Path $cursor $parts[$j]
                $item = Get-Item -LiteralPath $cursor -Force -ErrorAction SilentlyContinue
                if ($item) {
                    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link or junction destination: $cursor" }
                    if (($j -lt $parts.Count-1 -or $directory) -ne $item.PSIsContainer) { throw "File/directory conflict: $cursor" }
                }
            }
            $entries.Add([pscustomobject]@{Entry=$entry; Relative=$relative; Directory=$directory})
        }
        # Extract to a temporary folder first, so invalid paths or ZIP data do not affect the repository.
        foreach ($record in $entries) {
            $target = Join-Path $stage $record.Relative
            if ($record.Directory) { [void][IO.Directory]::CreateDirectory($target); continue }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($record.Entry, $target, $false)
        }
    } finally { $zip.Dispose() }
    if ($seen.Contains('gitcommand') -and (Test-Path -LiteralPath (Join-Path $root 'gitcommand'))) {
        foreach ($record in $entries) {
            if ($record.Directory) { continue }
            $installedFile = Join-Path $root $record.Relative
            $stagedFile = Join-Path $stage $record.Relative
            if (-not (Test-Path -LiteralPath $installedFile -PathType Leaf) -or
                (Get-FileHash -LiteralPath $installedFile -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $stagedFile -Algorithm SHA256).Hash) {
                throw 'A different gitcommand is already pending or the bootstrap files differ. Complete or move the queue before installing.'
            }
        }
        [IO.File]::WriteAllText($receipt,$digest,[Text.Encoding]::ASCII)
        Write-UpdateLog 'ZIP already extracted; recorded installation.' PASS
        return
    }
    $count = 0
    # Publish the command queue only after every other archive file is in place.
    foreach ($record in @($entries | Sort-Object @{Expression={if ($_.Relative -ieq 'gitcommand') {1} else {0}}})) {
        $target = Join-Path $root $record.Relative
        if ($record.Directory) { [void][IO.Directory]::CreateDirectory($target); continue }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        $tmp = Join-Path ([IO.Path]::GetDirectoryName($target)) ('.cosmos-update-' + [Guid]::NewGuid().ToString('N'))
        try {
            [IO.File]::Copy((Join-Path $stage $record.Relative), $tmp, $false)
            if ([IO.File]::Exists($target)) {
                $backupFile = Join-Path ([IO.Path]::GetDirectoryName($target)) ('.cosmos-backup-' + [Guid]::NewGuid().ToString('N'))
                [IO.File]::Replace($tmp, $target, $backupFile)
                try { [IO.File]::Delete($backupFile) }
                catch { Write-UpdateLog "Replacement succeeded; backup retained: $backupFile" WARN }
            }
            else { [IO.File]::Move($tmp, $target) }
        } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
        $count++
    }
    [IO.File]::WriteAllText($receipt,$digest,[Text.Encoding]::ASCII)
    Write-UpdateLog "Applied $count files successfully." PASS
    } finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue } }
}

try {
    $root = (Get-Location).ProviderPath
    if ((Test-Path -LiteralPath (Join-Path $root 'global.json') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $root 'src') -PathType Container)) {
        $candidate = Join-Path $root 'artifacts\.updater-lock'
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $candidate))
        try { [void](New-Item -ItemType Directory -Path $candidate -ErrorAction Stop) }
        catch { throw "Another updater is active, or a stale lock exists: $candidate. Do not remove while an updater is running." }
        $updaterLock = $candidate
    }
    if (-not $updaterLock) { throw 'Run the updater from the Gen3 repository root.' }
    $top = & git -C $root rev-parse --show-toplevel
    if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($top) -ine [IO.Path]::GetFullPath($root)) { throw 'Run the updater from the Git repository root.' }
    if (Test-Path -LiteralPath (Join-Path $root 'gitcommand.running')) { throw 'An interrupted gitcommand remains. Review gitcommand.running before installing an update.' }
    if ($env:COSMOS_UPDATER_FOURTH) { throw 'Usage: update.bat [ZIP] [build|run|commit ["message"]]' }
    $action = $env:COSMOS_UPDATER_ZIP
    $message = $env:COSMOS_UPDATER_EXTRA
    $explicit = $null
    if ($action -and $action -notin 'build','run','commit') {
        $explicit = $action
        $action = $env:COSMOS_UPDATER_EXTRA
        $message = $env:COSMOS_UPDATER_THIRD
    } elseif ($env:COSMOS_UPDATER_THIRD) { throw 'Usage: update.bat [ZIP] [build|run|commit ["message"]]' }
    if (($action -and $action -notin 'build','run','commit') -or ($message -and $action -ine 'commit')) { throw 'Usage: update.bat [ZIP] [build|run|commit ["message"]]' }
    if (Test-Path -LiteralPath (Join-Path $root 'artifacts/gitcommand-bootstrap/gitcommand')) { Invoke-GitCommandFile $root }
    Install-Gen3Archive $root $explicit
    Invoke-GitCommandFile $root
    if ($action -ieq 'commit') { Invoke-Gen3Commit $root $message; exit 0 }
    if ($action -in 'build', 'run') {
        $logs = Join-Path $root 'Logs\Windows'
        [void][IO.Directory]::CreateDirectory($logs)
        $iso = Join-Path $root 'output-windows-x64\DevKernel.iso'
        if ($action -ieq 'run') {
            # Preserve the last successful Windows ISO from the pre-isolation updater.
            $legacy = Join-Path $root 'output-x64\DevKernel.iso'
            if (-not (Test-Path -LiteralPath $iso) -and (Test-Path -LiteralPath $legacy -PathType Leaf)) {
                [void][IO.Directory]::CreateDirectory((Split-Path -Parent $iso)); Copy-Item -LiteralPath $legacy -Destination $iso
                Write-UpdateLog 'Copied legacy ISO into Windows output directory.' WARN
            }
            if (-not (Test-Path -LiteralPath $iso -PathType Leaf)) { throw "ISO not found: $iso. Run update.bat build first." }
            $qemu = $null
            if ($env:QEMU_PATH) {
                if (-not (Test-Path -LiteralPath $env:QEMU_PATH -PathType Leaf)) { throw 'QEMU_PATH must point to qemu-system-x86_64.exe.' }
                $qemu = (Get-Item -LiteralPath $env:QEMU_PATH).FullName
            } else {
                $candidates = @()
                if ($env:LOCALAPPDATA) {
                    $candidates += Join-Path $env:LOCALAPPDATA 'Cosmos\Tools\qemu\qemu-system-x86_64.exe'
                    $candidates += Join-Path $env:LOCALAPPDATA 'Cosmos\Tools\qemu\bin\qemu-system-x86_64.exe'
                }
                foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
                    if ($base) { $candidates += Join-Path $base 'qemu\qemu-system-x86_64.exe' }
                }
                $candidates += Join-Path $root 'tools\qemu\qemu-system-x86_64.exe'
                $candidates += Join-Path $root 'tools\qemu\bin\qemu-system-x86_64.exe'
                foreach ($candidate in $candidates) {
                    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $qemu = $candidate; break }
                }
                if (-not $qemu) {
                    $command = Get-Command qemu-system-x86_64.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($command) { $qemu = $command.Source }
                }
            }
            if (-not $qemu) { throw 'QEMU not found in the Cosmos tool bundle, standard installation folders or PATH. Install QEMU or set QEMU_PATH to its executable.' }
            Write-UpdateLog "QEMU: $qemu"
            # Bundled QEMU requires an explicit firmware data directory.
            $qemuDir = Split-Path -Parent $qemu
            $qemuParent = Split-Path -Parent $qemuDir
            $firmwareCandidates = @()
            if ($env:QEMU_FIRMWARE_PATH) {
                $firmwareCandidates += $env:QEMU_FIRMWARE_PATH
            } else {
                $firmwareCandidates += Join-Path $qemuParent 'share\qemu'
                $firmwareCandidates += Join-Path $qemuDir 'share\qemu'
                $firmwareCandidates += Join-Path $qemuDir 'share'
                $firmwareCandidates += $qemuDir
            }
            $firmware = $null
            foreach ($candidate in $firmwareCandidates) {
                if (Test-Path -LiteralPath (Join-Path $candidate 'bios-256k.bin') -PathType Leaf) {
                    $firmware = (Get-Item -LiteralPath $candidate).FullName
                    break
                }
            }
            $firmwareArgs = @()
            if ($firmware) {
                Write-UpdateLog "Firmware: $firmware"
                $firmwareArgs = @('-L', $firmware)
            } elseif ($env:QEMU_FIRMWARE_PATH -or ($qemu -match '[\\/]Cosmos[\\/]Tools[\\/]qemu[\\/]')) {
                throw 'QEMU firmware bios-256k.bin not found. Repair the QEMU bundle or set QEMU_FIRMWARE_PATH to the directory containing it.'
            } else {
                Write-UpdateLog 'Using QEMU default firmware search path.' WARN
            }
            Write-UpdateLog "Running $iso"
            & $qemu @firmwareArgs -M q35 -cpu max -m 1024 -smp ([Environment]::ProcessorCount) -cdrom $iso -boot d -serial "file:$(Join-Path $logs 'last-serial.log')" -no-reboot -no-shutdown
            if ($LASTEXITCODE -ne 0) { throw "QEMU exited with code $LASTEXITCODE" }
            Write-UpdateLog 'QEMU exited successfully.' PASS
            exit 0
        }
        $project = Join-Path $root 'examples\DevKernel\DevKernel.csproj'
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw "Gen3 project not found: $project" }
        Invoke-Gen3Build $root $logs $iso
        exit 0
    }
} catch {
    Write-UpdateLog $_.Exception.Message FAIL
    exit 1
} finally {
    if ($updaterLock) { Remove-Item -LiteralPath $updaterLock -ErrorAction SilentlyContinue }
    if ($stage -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}
exit 0
