#Requires -Version 5.1
<#
Commit the Cosmos development branch safely. Commit subject describes the
release or the actual staged changes; body lists the affected source areas.
No force push, unrelated remote, or unresolved Git integration is allowed.
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$ExpectedRepo = 'ProjectLithos/Cosmos'
$ExpectedBranch = 'Multi-Kernel-Development'

function Invoke-Git([string[]]$Arguments) {
    & git -C $RepoRoot @Arguments
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed (exit code $LASTEXITCODE)." }
}
function Git-Result([string[]]$Arguments) {
    $lines = @(& git -C $RepoRoot @Arguments)
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed (exit code $LASTEXITCODE)." }
    return ($lines -join "`n").Trim()
}
function Get-CommitDescription([string[]]$StagedFiles) {
    # A numbered release note is the best record of author intent. Prefer its
    # title over guessing from paths; a filename alone does not describe work.
    $notes = @($StagedFiles | Where-Object {
        $_ -match '^Docs/ReadMe/README-Cosmos-(\d+)-(\d+)-(\d+)\.txt$'
    } | Sort-Object {
        if ($_ -match 'README-Cosmos-(\d+)-(\d+)-(\d+)') {
            return ([long]$Matches[1] * 1000000000000L + [long]$Matches[2] * 1000000L + [long]$Matches[3])
        }
        return 0L
    } -Descending)
    if ($notes.Count -gt 0) {
        $path = $notes[0]
        $releaseNumber = [regex]::Match($path, 'README-Cosmos-(\d+)-(\d+)-(\d+)\.txt$')
        $version = "$($releaseNumber.Groups[1].Value).$($releaseNumber.Groups[2].Value).$($releaseNumber.Groups[3].Value)"
        $content = @(Get-Content -LiteralPath (Join-Path $RepoRoot ($path -replace '/', '\')) -TotalCount 12)
        foreach ($line in $content) {
            $title = $line.Trim()
            if ($title -match '^(?i:Cosmos)(?:\s+OS)?(?:\s+v?\d+\.\d+\.\d+)?\s*(?:--|—|–|:|-)\s*(.+)$') {
                $description = $Matches[1].Trim()
                if ($description.Length -gt 0) {
                    return "Cosmos $version`: $description"
                }
            }
        }
    }
    # No release note: report actual changed areas rather than a timestamp.
    $areas = [Collections.Generic.List[string]]::new()
    foreach ($file in $StagedFiles) {
        $area = if ($file -match '^src/Cosmos\.Kernel/Bootstrap/') { 'native boot/SMP' }
          elseif ($file -match '^src/Cosmos\.Kernel\.System/') { 'System kernel API' }
          elseif ($file -match '^src/Cosmos\.Kernel\.Core/') { 'Core kernel' }
          elseif ($file -match '^examples/DevKernel/Commands/') { 'DevKernel commands' }
          elseif ($file -match '^tools/.*(?:GitHub|Commit)') { 'GitHub commit workflow' }
          elseif ($file -match '^tools/') { 'build and developer tools' }
          elseif ($file -match '^Docs/') { 'documentation' }
          else { ($file -split '/')[0] }
        if (-not $areas.Contains($area)) { $areas.Add($area) }
    }
    if ($areas.Count -eq 0) { throw 'No staged files from which to compose a commit message.' }
    $subject = 'Update ' + (($areas | Select-Object -First 3) -join ', ')
    if ($areas.Count -gt 3) { $subject += ' and related files' }
    return $subject
}

try {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'Git for Windows is not on PATH.' }
    if ((Git-Result -Arguments @('rev-parse', '--is-inside-work-tree')) -ne 'true') { throw "Not a Git repository: $RepoRoot" }
    $top = Git-Result -Arguments @('rev-parse', '--show-toplevel')
    if ([IO.Path]::GetFullPath(($top -replace '/', '\')).TrimEnd('\') -ine $RepoRoot.TrimEnd('\')) {
        throw 'The commit script must run from the Cosmos repository checkout.'
    }
    $remote = Git-Result -Arguments @('remote', 'get-url', 'origin')
    if ($remote -notmatch '^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)ProjectLithos/Cosmos(?:\.git)?/?$') {
        throw "Refusing unexpected origin '$remote'."
    }
    $branch = Git-Result -Arguments @('symbolic-ref', '--quiet', '--short', 'HEAD')
    if ($branch -cne $ExpectedBranch) { throw "Refusing branch '$branch'; expected '$ExpectedBranch'." }
    $gitDir = Git-Result -Arguments @('rev-parse', '--absolute-git-dir')
    foreach ($name in @('rebase-merge', 'rebase-apply', 'MERGE_HEAD', 'CHERRY_PICK_HEAD')) {
        if (Test-Path -LiteralPath (Join-Path $gitDir $name)) {
            throw "An existing Git operation ($name) must be resolved before committing."
        }
    }
    Write-Host "Repository: $ExpectedRepo; branch: $branch" -ForegroundColor Cyan

    $readmeDir = Join-Path $RepoRoot 'Docs\ReadMe'
    $legacyReadmes = @(Get-ChildItem -LiteralPath $RepoRoot -File -ErrorAction Stop |
        Where-Object { $_.Name -match '(?i)^README-Cosmos-\d+-\d+-\d+\.txt$' })
    if ($legacyReadmes.Count -gt 0) {
        New-Item -ItemType Directory -Path $readmeDir -Force | Out-Null
        foreach ($readme in $legacyReadmes) {
            $destination = Join-Path $readmeDir $readme.Name
            if (Test-Path -LiteralPath $destination) { throw "Release note already exists: $destination" }
            Move-Item -LiteralPath $readme.FullName -Destination $destination -ErrorAction Stop
            Write-Host "Moved release note: Docs/ReadMe/$($readme.Name)" -ForegroundColor Cyan
        }
    }
    Invoke-Git -Arguments @('status', '--short')
    Invoke-Git -Arguments @('add', '--all', '--', '.')
    $staged = @(& git -C $RepoRoot diff --cached --name-only --diff-filter=ACMRD)
    if ($LASTEXITCODE -ne 0) { throw 'Unable to inspect staged files.' }
    foreach ($file in $staged) {
        if ($file -match '(^|/)(\.env(?:\..*)?|Logs|artifacts|output[^/]*)(/|$)' -or
            $file -match '\.(?:pem|p12|pfx|key|iso|img|raw|qcow2|nupkg|binlog|log)$') {
            throw "Sensitive/generated file is staged: $file. Unstage before retrying."
        }
    }
    if ($staged.Count -gt 0) {
        Invoke-Git -Arguments @('diff', '--cached', '--check')
        $message = Get-CommitDescription $staged
        # Git subjects are bounded to 100 characters, without losing the
        # detailed file changes preserved in the commit body.
        if ($message.Length -gt 100) { $message = $message.Substring(0, 97).TrimEnd() + '...' }
        $body = 'Changed files:' + "`n" + (($staged | ForEach-Object { '- ' + $_ }) -join "`n")
        Write-Host "Commit message: $message" -ForegroundColor Cyan
        Invoke-Git -Arguments @('commit', '-m', $message, '-m', $body)
        Write-Host ('Created local commit: ' + (Git-Result -Arguments @('rev-parse', '--short', 'HEAD'))) -ForegroundColor Green
    } else {
        Write-Host 'No new files to commit; checking for unpushed existing commits.' -ForegroundColor DarkGreen
    }
    Invoke-Git -Arguments @('fetch', '--no-tags', 'origin', "refs/heads/${ExpectedBranch}:refs/remotes/origin/${ExpectedBranch}")
    $remoteRef = "refs/remotes/origin/$ExpectedBranch"
    $remoteSha = Git-Result -Arguments @('rev-parse', '--verify', $remoteRef)
    $localSha = Git-Result -Arguments @('rev-parse', '--verify', 'HEAD')
    Write-Host "Local: $localSha" -ForegroundColor Cyan
    Write-Host "Remote: $remoteSha" -ForegroundColor Cyan
    & git -C $RepoRoot merge-base --is-ancestor $remoteRef HEAD
    $remoteIsAncestor = ($LASTEXITCODE -eq 0)
    if ($LASTEXITCODE -notin @(0, 1)) { throw 'Could not compare local and remote history.' }
    if (-not $remoteIsAncestor) {
        if ((Git-Result -Arguments @('status', '--porcelain')).Length -gt 0) { throw 'Working tree not clean; cannot safely rebase.' }
        Write-Host 'Remote has new commits; replaying local commits on origin...' -ForegroundColor Yellow
        & git -C $RepoRoot rebase $remoteRef
        if ($LASTEXITCODE -ne 0) {
            Write-Host 'Rebase conflicted; restoring local commits.' -ForegroundColor Yellow
            & git -C $RepoRoot rebase --abort
            if ($LASTEXITCODE -ne 0) { throw 'Rebase failed and abort failed; resolve Git state manually.' }
            throw 'Automatic rebase conflicted. Local commits restored; no push attempted.'
        }
    }
    Invoke-Git -Arguments @('push', '--set-upstream', 'origin', "HEAD:refs/heads/$ExpectedBranch")
    Write-Host "Commit(s) pushed to https://github.com/$ExpectedRepo/tree/$ExpectedBranch" -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ('GitHub commit/push failed: ' + $_.Exception.Message) -ForegroundColor Red
    Write-Host 'No force push or history deletion was attempted.' -ForegroundColor Yellow
    exit 1
}
