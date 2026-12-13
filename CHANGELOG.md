# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-13

First public pre-release of the Windows player.

### Added
- **Family mode**: choose scenes to skip per movie in a table editor (Start, End, Length, checked as you type, paste support). Skips are enforced in the playback backend for normal playback and every seek route; one switch for all movies; saved locally under a hash of the file name and size.
- Library: choose or drop a folder (up to 5,000 MKVs), search, details on selection, Picture and Sound path cards with format badges.
- Automatic playback plan from the source and the current display and audio device: HDR10 or SDR tone mapping, PCM or HDMI bitstream, with honest source / submitted / confirmed diagnostics.
- Re-planning on audio device, display and power changes, resuming at the same position.
- Sandboxed playback: mpv and FFmpeg in an AppContainer with a single read-only file handle, private IPC, job limits and pinned, hash-verified runtime.
- Seek queue (rapid presses become one jump), embedded audio/subtitle tracks, chapters, full screen, keyboard and remote keys.
- 161 automated checks, including frame- and sample-exact Family mode checks and an open/seek responsiveness tool.

### Fixed
- An unreadable drive is reported as a drive read error before any helper starts, instead of hanging or failing as a parser error.
- A brief false "end of movie" during a Family mode jump that could make Play restart the movie from the beginning.

[Unreleased]: https://github.com/Krishu-24/cineadapt/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/Krishu-24/cineadapt/releases/tag/v0.1.0
