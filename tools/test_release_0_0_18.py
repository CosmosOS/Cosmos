#!/usr/bin/env python3
"""Regression checks for the Cosmos 0.0.18 Git staging change."""
from pathlib import Path
import tempfile
import subprocess


def git(repo, *args, check=True):
    return subprocess.run(['git', '-C', str(repo), *args], capture_output=True, text=True, check=check)


def run():
    script = Path(__file__).with_name('CommitCosmos-GitHub.ps1').read_text(encoding='utf-8')
    assert "Invoke-Git -Arguments @('add', '--all', '--', '.')" in script
    assert "':(exclude)" not in script
    assert "Invoke-Git -Arguments @('diff', '--cached', '--check')" in script
    assert "Invoke-Git -Arguments @('push', '--set-upstream', 'origin'" in script
    assert 'output[^/]*' in script
    assert 'Sensitive or generated path is staged' in script
    assert "'--force'" not in script
    with tempfile.TemporaryDirectory() as temp:
        repo = Path(temp)
        git(repo, 'init', '-q')
        (repo / '.gitignore').write_text('Logs/\nartifacts/\noutput*/\n*.iso\n*.log\n', encoding='utf-8')
        (repo / 'old-source.cs').write_text('before', encoding='utf-8')
        git(repo, 'add', '-A', '--', '.')
        git(repo, '-c', 'user.name=Cosmos Test', '-c', 'user.email=test@example.invalid', 'commit', '-qm', 'baseline')
        (repo / 'old-source.cs').unlink()
        (repo / 'new-source.cs').write_text('after', encoding='utf-8')
        for directory, filename in [('Logs','BuildOutput.txt'),('artifacts','compiled.dll'),('output-x64','image.bin')]:
            (repo / directory).mkdir()
            (repo / directory / filename).write_text('generated', encoding='utf-8')
        old = git(repo, 'add', '-A', '--', '.', ':(exclude)Logs/**', ':(exclude)artifacts/**', check=False)
        assert old.returncode != 0 and 'ignored' in old.stderr.lower(), old.stderr
        git(repo, 'add', '--all', '--', '.')
        staged = git(repo, 'diff', '--cached', '--name-only').stdout.splitlines()
        assert set(staged) == {'old-source.cs','new-source.cs'}, staged
        git(repo, 'diff', '--cached', '--check')
    print('Cosmos 0.0.18 regression: PASS')

if __name__ == '__main__':
    run()
