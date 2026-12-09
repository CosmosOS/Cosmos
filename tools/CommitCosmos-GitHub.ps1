#Requires -Version 5.1
<#
.SYNOPSIS
  Commits the local Cosmos source changes and pushes them to ProjectLithos/Cosmos.
.DESCRIPTION
  No update, build, QEMU launch, force push or automatic merge. This runs under
  the user's local Git authentication, not the ChatGPT GitHub connection.
  Refuses an unexpected remote, detached HEAD, or unexpected branch.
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
        throw "git $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

try {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw 'Git for Windows is not on PATH.'
    }
    $inside = (& git -C $RepoRoot rev-parse --is-inside-work-tree 2>$null)
    if ($LASTEXITCODE -ne 0 -or "$inside".Trim() -ne 'true') {
        throw "Not a Git checkout: $RepoRoot"
    }

    $top = (& git -C $RepoRoot rev-parse --show-toplevel)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine Git worktree root.' }
    if ([IO.Path]::GetFullPath(($top -replace '/', '\')).TrimEnd('\') -ine $RepoRoot.TrimEnd('\')) {
        throw 'UpdateAndRun.bat must be in the root of the Cosmos Git checkout.'
    }

    $remote = (& git -C $RepoRoot remote get-url origin)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($remote)) {
        throw "Git remote 'origin' is not configured."
    }
    $remote = "$remote".Trim()
    if ($remote -notmatch '^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)ProjectLithos/Cosmos(?:\.git)?/?$') {
        throw "Refusing to push to unexpected origin '$remote'. Expected https://github.com/$ExpectedRepo."
    }

    $branch = (& git -C $RepoRoot symbolic-ref --quiet --short HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($branch)) {
        throw 'Detached HEAD: select a local branch before committing.'
    }
    $branch = "$branch".Trim()
    if ($branch -cne $ExpectedBranch) {
        throw "Refusing to push branch '$branch': this launcher is configured for '$ExpectedBranch'."
    }

    Write-Host "Repository: $ExpectedRepo" -ForegroundColor Cyan
    Write-Host "Branch:     $branch" -ForegroundColor Cyan
    Write-Host 'Local changes before staging:' -ForegroundColor Cyan
    Invoke-Git -Arguments @('status', '--short')

    # Combining a broad pathspec with :(exclude) patterns causes Git to reject
    # ignored directories such as Logs and artifacts. Use ordinary traversal:
    # git add --all -- . respects .gitignore without forcing ignored files.
    # The staged-file audit below still rejects protected output and credentials,
    # including files already tracked or manually staged before this command.
    Invoke-Git -Arguments @('add', '--all', '--', '.')

    $staged = @(& git -C $RepoRoot diff --cached --name-only --diff-filter=ACMRD)
    if ($LASTEXITCODE -ne 0) { throw 'Could not examine staged file list.' }
    if ($staged.Count -eq 0) {
        Write-Host 'Nothing new to commit.' -ForegroundColor Green
        exit 0
    }

    # Abort rather than uploading credentials or machine-only artifacts to a
    # public repository. Leave the index intact for inspection if aborted.
    foreach ($file in $staged) {
        if ($file -match '(^|/)(\.env(?:\..*)?|Logs|artifacts|output[^/]*)(/|$)' -or
            $file -match '\.(?:pem|p12|pfx|key|iso|img|raw|qcow2|nupkg|binlog|log)$') {
            throw "Sensitive or generated path is staged: $file. Unstage it before committing."
        }
    }

    Write-Host "Committing $($staged.Count) changed paths:" -ForegroundColor Cyan
    $staged | ForEach-Object { Write-Host "  $_" }
    Invoke-Git -Arguments @('diff', '--cached', '--check')
    $message = 'Cosmos source update ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
    Invoke-Git -Arguments @('commit', '-m', $message)
    $sha = (& git -C $RepoRoot rev-parse --short HEAD)
    if ($LASTEXITCODE -ne 0) { throw 'Commit created but could not read its SHA.' }
    Write-Host "Created local commit: $sha" -ForegroundColor Green

    # Normal push only: if remote changed, Git rejects rather than overwriting.
    Invoke-Git -Arguments @('push', '--set-upstream', 'origin', "HEAD:refs/heads/$branch")
    Write-Host "Commit pushed to https://github.com/$ExpectedRepo/tree/$branch" -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ('GitHub commit/push failed: ' + $_.Exception.Message) -ForegroundColor Red
    Write-Host 'No force push was attempted. If a local commit was created it is preserved.' -ForegroundColor Yellow
    exit 1
}
