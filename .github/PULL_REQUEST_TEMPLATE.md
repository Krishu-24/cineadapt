## What and why

<!-- One topic per pull request. Link the issue if there is one: "Fixes #123". -->

## How it was checked

- [ ] `.\Windows\build.ps1 -Test` passes: ___ PASS
- [ ] New behavior has a check in `Windows/tests/CineAdapt.Checks`
- [ ] Tried in the app (screenshot for visual changes)

## Project rules

- [ ] No new dependency, download or network access (or discussed in an issue first)
- [ ] Media stays parsed only inside the sandboxed helper
- [ ] Diagnostics report what happened, not what was requested
- [ ] Docs and `CHANGELOG.md` updated for user-visible changes
