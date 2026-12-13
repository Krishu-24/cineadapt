# Contributing to CineAdapt

Thanks for helping! CineAdapt is a small project, so every bug report, test on new hardware and pull request matters.

## Ways to help

- **Report a bug** with the [bug template](https://github.com/Krishu-24/cineadapt/issues/new?template=bug_report.yml). Include the Playback panel's diagnostics (⚙ → *Show playback diagnostics*) and the file's format (not the file itself).
- **Test on your hardware**: HDR TVs, AV receivers (Atmos/DTS:X bitstream) and remotes are the least-tested areas. See [docs/VALIDATION-CHECKLIST.md](docs/VALIDATION-CHECKLIST.md).
- **Pick an open idea**: sharing scene lists, profanity muting in Family mode, an installer, more containers.

## Build and test

Follow the [Quick start](README.md#quick-start), then:

```powershell
.\Windows\scripts\generate-fixtures.ps1   # short generated test movies (uses the pinned FFmpeg)
.\Windows\build.ps1 -Test                 # builds and runs all checks; results in WindowsBuild\test-results.txt
```

Focused checks: `WindowsBuild\CineAdapt.Checks.exe skip` (Family mode), `... responsiveness <movie>` (open/seek timings). The GPU checks briefly show small windows; run them in a normal desktop session.

Where things live: see the folder map in [Windows/README.md](Windows/README.md#solution-layout).

## Pull request checklist

- [ ] One topic per pull request; small and reviewable.
- [ ] `build.ps1 -Test` passes (paste the PASS count in the description).
- [ ] New behavior has a check in `Windows/tests/CineAdapt.Checks`.
- [ ] User-visible changes are documented (README, `docs/`, `CHANGELOG.md`).
- [ ] No new dependency, download or network access without discussing it in an issue first.

## Project rules (from [AGENTS.md](AGENTS.md))

These keep the player safe and honest; pull requests that break them cannot be merged.

1. **Media is untrusted.** Files, subtitles, fonts, metadata and IPC clients are parsed only inside the sandboxed helper. Never build a shell command from a media path.
2. **No silent installs or network access.** Dependencies are pinned by hash and downloaded only with explicit approval.
3. **Report what happened, not what was requested.** Never claim Atmos, Dolby Vision, HDR10+ or passthrough from metadata alone; unknown stays unknown.
4. **No media history.** Store nothing about what users watch, except what they explicitly save (Family mode scenes), with a documented way to delete it.
5. **Prefer preserving the source.** Don't make a lossy path the default when a lossless one works.

## Code style

- C# with `Windows/.editorconfig`: one statement per line, braces on the same line, no unused `using`s (the build reports them).
- Comments explain *why*, including measured numbers when a choice came from a measurement.
- Keep mpv option names and IPC JSON inside `CineAdapt.Playback/Mpv`.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE) and you follow the [Code of Conduct](CODE_OF_CONDUCT.md).
