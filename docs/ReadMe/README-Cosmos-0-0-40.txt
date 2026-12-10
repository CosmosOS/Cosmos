Cosmos OS 0.0.40 - Release note organisation

Change: Numbered README-Cosmos-x-y-z.txt files now belong in Docs/ReadMe.

The updated tools/CommitCosmos-GitHub.ps1 moves older numbered README
files from the repository root into Docs/ReadMe before staging changes.
The script refuses to overwrite a destination file that already exists.
Git then records the moves as part of your next normal commit.

The Git helper still fetches, rebases if necessary, and pushes without force.
If dotnet/runtime has uncommitted changes, rebasing may still be blocked;
the helper will stop rather than delete those changes.

Install: Copy Cosmos-0-0-40.zip to Downloads and run UpdateAndRun.bat.
Then run UpdateAndRun.bat commit when ready to commit and synchronise.
