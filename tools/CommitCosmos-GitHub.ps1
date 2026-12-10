#Requires -Version 5.1
<#
.SYNOPSIS
  Commit local Cosmos source, reconcile remote changes by a safe rebase and push.
.DESCRIPTION
  Works on ProjectLithos/Cosmos, Multi-Kernel-Development only.
  Does not force push, merge unrelated histories, or throw away local commits.
  If a rebase conflicts it is aborted and the user's commits are preserved.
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
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed (exit code $LASTEXITCODE)."
    }
}

function Git-Result([string[]]$Arguments) {
    $lines = @(& git -C $RepoRoot @Arguments)
    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed (exit code $LASTEXITCODE)."
    }
    return ($lines -join "`n").Trim()
}

try {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw 'Git for Windows is not on PATH.'
    }
    if ((Git-Result -Arguments @('rev-parse', '--is-inside-work-tree')) -ne 'true') {
        throw "Not a Git repository: $RepoRoot"
    }
    $top = Git-Result -Arguments @('rev-parse', '--show-toplevel')
    if ([IO.Path]::GetFullPath(($top -replace '/', '\')).TrimEnd('\') -ine $RepoRoot.TrimEnd('\')) {
        throw 'The commit script must run from the Cosmos repository checkout.'
    }
    $remote = Git-Result -Arguments @('remote', 'get-url', 'origin')
    if ($remote -notmatch '^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)ProjectLithos/Cosmos(?:\.git)?/?$') {
        throw "Refusing unexpected origin '$remote'."
    }
    $branch = Git-Result -Arguments @('symbolic-ref', '--quiet', '--short', 'HEAD')
    if ($branch -cne $ExpectedBranch) {
        throw "Refusing branch '$branch'; expected '$ExpectedBranch'."
    }
    # Do not begin while another integration operation is unresolved.
    $gitDir = Git-Result -Arguments @('rev-parse', '--absolute-git-dir')
    foreach ($name in @('rebase-merge', 'rebase-apply', 'MERGE_HEAD', 'CHERRY_PICK_HEAD')) {
        if (Test-Path -LiteralPath (Join-Path $gitDir $name)) {
            throw "An existing Git operation ($name) must be resolved before committing."
        }
    }
    Write-Host "Repository: $ExpectedRepo; branch: $branch" -ForegroundColor Cyan

    # Keep all numbered Cosmos release notes under Docs/ReadMe, not in the
    # checkout root. Perform this before staging, so git records the moves.
    # Never overwrite differing contents or remove a user's existing file.
    $readmeDir = Join-Path $RepoRoot 'Docs\ReadMe'
    $legacyReadmes = @(Get-ChildItem -LiteralPath $RepoRoot -File -ErrorAction Stop |
        Where-Object { $_.Name -match '(?i)^README-Cosmos-\d+-\d+-\d+\.txt$' })
    if ($legacyReadmes.Count -gt 0) {
        New-Item -ItemType Directory -Path $readmeDir -Force | Out-Null
        foreach ($readme in $legacyReadmes) {
            $destination = Join-Path $readmeDir $readme.Name
            if (Test-Path -LiteralPath $destination) {
                throw "Release note destination already exists: $destination. Compare the files before moving; neither was overwritten."
            }
            Move-Item -LiteralPath $readme.FullName -Destination $destination -ErrorAction Stop
            Write-Host "Moved release note: Docs/ReadMe/$($readme.Name)" -ForegroundColor Cyan
        }
    }

    Invoke-Git -Arguments @('status', '--short')
    Invoke-Git -Arguments @('add', '--all', '--', '.')
    $staged = @( & git -C $RepoRoot diff --cached --name-only --diff-filter=ACMRD )
    if ($LASTEXITCODE -ne 0) { throw 'Unable to inspect staged files.' }
    foreach ($file in $staged) {
        if ($file -match '(^|/)(\.env(?:\..*)?|Logs|artifacts|output[^/]*)(/|$)' -or
            $file -match '\.(?:pem|p12|pfx|key|iso|img|raw|qcow2|nupkg|binlog|log)$') {
            throw "Sensitive/generated file is staged: $file. Unstage before retrying."
        }
    }
    if ($staged.Count -gt 0) {
        Invoke-Git -Arguments @('diff', '--cached', '--check')
        $message = 'Cosmos source update ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
        Invoke-Git -Arguments @('commit', '-m', $message)
        Write-Host ('Created local commit: ' + (Git-Result -Arguments @('rev-parse', '--short', 'HEAD'))) -ForegroundColor Green
    } else {
        Write-Host 'No new files to commit; checking for unpushed existing commits.' -ForegroundColor DarkGreen
    }

    # Braced interpolation is essential here: PowerShell treats $name:foo as a scoped variable,
    # which produced the invalid refs/heads//remotes/origin/... refspec in 0.0.38.
    # Fetch exactly the expected remote branch. Never pull/merge automatically,
    # force push, or overwrite a remote history we have not seen.
    Invoke-Git -Arguments @('fetch', '--no-tags', 'origin', "refs/heads/${ExpectedBranch}:refs/remotes/origin/${ExpectedBranch}")
    $remoteRef = "refs/remotes/origin/$ExpectedBranch"
    $remoteSha = Git-Result -Arguments @('rev-parse', '--verify', $remoteRef)
    $localSha = Git-Result -Arguments @('rev-parse', '--verify', 'HEAD')
    Write-Host "Local: $localSha" -ForegroundColor Cyan
    Write-Host "Remote: $remoteSha" -ForegroundColor Cyan

    & git -C $RepoRoot merge-base --is-ancestor $remoteRef HEAD
    $remoteIsAncestor = ($LASTEXITCODE -eq 0)
    if ($LASTEXITCODE -notin @(0, 1)) { throw 'Could not compare the local and remote history.' }

    if (-not $remoteIsAncestor) {
        # Rebase requires a clean tree. We are deliberately strict here:
        # an untracked/modified file must never be silently overwritten.
        $status = Git-Result -Arguments @('status', '--porcelain')
        if ($status.Length -gt 0) { throw 'Working tree is not clean; cannot safely rebase.' }

        Write-Host 'Remote has new commits; replaying local commits on top of origin...' -ForegroundColor Yellow
        & git -C $RepoRoot rebase $remoteRef
        if ($LASTEXITCODE -ne 0) {
            Write-Host 'Rebase conflicted. Aborting rebase to preserve all local commits.' -ForegroundColor Yellow
            & git -C $RepoRoot rebase --abort
            if ($LASTEXITCODE -ne 0) {
                throw 'Rebase failed, and rebase --abort also failed. Resolve Git state manually; no push attempted.'
            }
            throw 'Automatic rebase conflicted. Local commits were restored; no push attempted.'
        }
    }

    # Normal push only. A concurrent remote push can still safely reject this.
    Invoke-Git -Arguments @('push', '--set-upstream', 'origin', "HEAD:refs/heads/$ExpectedBranch")
    Write-Host "Commit(s) pushed to https://github.com/$ExpectedRepo/tree/$ExpectedBranch" -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ('GitHub commit/push failed: ' + $_.Exception.Message) -ForegroundColor Red
    Write-Host 'No force push or history deletion was attempted.' -ForegroundColor Yellow
    exit 1
}
