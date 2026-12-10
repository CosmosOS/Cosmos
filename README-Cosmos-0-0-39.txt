Cosmos OS 0.0.39 — Git commit/push hotfix

Fixes the invalid fetch refspec caused by PowerShell interpreting
$ExpectedBranch:refs as scoped-variable syntax. The fetch refspec now
uses ${ExpectedBranch} inside the interpolated argument.

Your commits 106f34d4 and 903e86c6 are not deleted or reset by the update.
The tool fetches and, when needed, attempts a normal rebase and push.
On a rebase conflict it attempts to abort, preserving local history.
There is NO force push.

Note: A dirty dotnet/runtime submodule may prevent Git from rebasing.
This script does not clean, reset, or discard submodule changes.

Install via UpdateAndRun.bat, then run UpdateAndRun.bat commit.
No kernel/audio changes.
