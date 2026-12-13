<div align="center">

# CineAdapt

**A free, open-source movie player for your own MKV files, with a Family mode that skips the scenes you choose.**

It also picks the best picture and sound path your screen and speakers can handle, and tells you plainly what actually reached them.

[![License: MIT](https://img.shields.io/badge/license-MIT-f7e0c2.svg)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0c0d0f.svg)](#quick-start)
[![.NET 10](https://img.shields.io/badge/.NET-10-512bd4.svg)](https://dotnet.microsoft.com/)
[![Latest release](https://img.shields.io/github/v/release/Krishu-24/cineadapt?include_prereleases&color=f7e0c2)](https://github.com/Krishu-24/cineadapt/releases)
[![Windows build](https://github.com/Krishu-24/cineadapt/actions/workflows/windows.yml/badge.svg)](https://github.com/Krishu-24/cineadapt/actions/workflows/windows.yml)

![CineAdapt library with Family mode on a movie card](docs/images/library.png)

</div>

## Why CineAdapt?

**Watch movies you own with your family, without the scenes you'd rather skip.** Families, teachers and anyone watching with kids ask for this regularly: on the [Plex forums](https://forums.plex.tv/t/profanity-filter/182952), the [VLC forums](https://forum.videolan.org/viewtopic.php?p=499165) and in [EDL support requests](https://forums.plex.tv/t/add-support-for-edl-files/937210). The answers they get are usually one of these:

- **A paid subscription** (Clean Media Player, ParentFilter), or a **streaming-only** service (VidAngel).
- **Hand-written [EDL text files](https://kodi.wiki/view/Edit_decision_list)** placed next to each video for Kodi or MPlayer: seconds and action codes typed by hand, one file per movie, with no editor to check them.
- **Re-encoding a "clean" copy** of the movie, which takes hours and doubles the storage.

CineAdapt builds this into the player:

| | CineAdapt |
|---|---|
| Cost | Free and open source (MIT) |
| Your files | Played as they are. Never copied, re-encoded or uploaded |
| Choosing scenes | A table in the app: Start, End, checked as you type. No text files |
| Accuracy | Frame-accurate. The automated checks found no video frame from inside a skipped scene during normal playback |
| Seeking | Seek bar, chapters, ±10 s, arrow keys and remote media keys all jump *over* a skipped scene, never into it |
| One switch | **Family mode** turns skipping on or off for every movie; your scenes stay saved |
| Privacy | Saved on your PC only, under a hash of the file name and size. No titles, paths or watch history |

See the [full comparison and the research behind it](docs/COMPARISON.md).

## Features

### Family mode
![Family mode editor](docs/images/family-mode-editor.png)

- **Scenes to skip…** opens a table: one row per scene, with **Start**, **End** and **Length**. Mistakes are flagged as you type, and overlapping scenes are merged when saved.
- The seek bar shows skipped scenes. A small notice confirms each skip.
- Works with keyboard and TV remotes (arrows, OK, Back).
- Read the [Family mode guide](docs/FAMILY-MODE.md).

### Best picture and sound, chosen for you
![Player with the Playback panel](docs/images/player.png)

- Detects HDR10, HLG, Dolby Vision, Atmos, TrueHD, DTS and more from the file, then chooses a route your display and audio device can actually play: HDR or SDR tone mapping, bitstream or PCM.
- **Honest diagnostics:** it shows what the file contains, what was sent, and what the device confirmed. It never claims Atmos or Dolby Vision just because the file says so.
- Re-plans automatically when you plug in headphones, change the default speaker or move the window to another screen, keeping your position.

### Fast and safe
- Opens a 1080p movie in about **2 seconds**. Seeks land in **~0.1–0.3 s**. Rapid presses are merged into one jump instead of queuing up.
- Media is parsed in an isolated **Windows AppContainer sandbox** with no network and no file access beyond the one movie you opened, so a malformed file cannot reach your PC.
- Downloads only pinned, hash-checked components (mpv and FFmpeg), and only after you approve them.

## Quick start

> CineAdapt is pre-release (v0.1). It builds from source in a few commands; no installer yet.

**You need:** Windows 10 or 11 (x64), [Visual Studio 2022 or later](https://visualstudio.microsoft.com/downloads/) or the Build Tools with *Desktop development with C++*, Python 3 (optional), and Git.

```powershell
git clone https://github.com/Krishu-24/cineadapt.git
cd cineadapt
.\Windows\scripts\setup-dotnet.ps1 -Approved    # pinned .NET 10 SDK into WindowsBuild\ (nothing installed system-wide)
.\Windows\scripts\setup-runtime.ps1 -Approved   # pinned, hash-checked mpv + FFmpeg into WindowsBuild\
.\Windows\build.ps1 -Run                        # build and open CineAdapt
```

`-Approved` confirms you have read [what will be downloaded](Windows/DEPENDENCIES.md). Everything goes into the git-ignored `WindowsBuild\` folder; delete it to remove everything.

Then: **Choose Folder…** (or drag a folder onto the window) → pick a movie → **Play MKV**.

| Key | Action |
|---|---|
| Space | Play / pause |
| ← / → | Back / forward 10 s |
| 1–4, Shift+1–4 | Jump +3 s, +10 s, +1 min, +5 min (Shift goes back) |
| F11 or Ctrl+Enter | Full screen (Esc leaves) |

## How it works

```
 Library window (WPF)                     Isolated helper (AppContainer, no network)
 ├─ device profiler (CoreAudio, DXGI)     ├─ mpv + FFmpeg: decode, render, audio out
 ├─ playback planner  ──── plan ────────▶ │   receives one read-only file handle,
 ├─ Family mode rules ──── ranges ──────▶ │   never a path
 └─ diagnostics  ◀──── private pipe ───── └─ reports what it actually did
```

- **Planner** (`Windows/src/CineAdapt.Core`): pure decision code that turns source + device facts into a playback plan.
- **Backend** (`Windows/src/CineAdapt.Playback/Mpv`): the only code that talks to mpv. It enforces Family mode itself, so every seek route gets the same rules.
- **Sandbox** (`Windows/src/CineAdapt.Sandbox`): AppContainer launch, job limits, private IPC, pinned-runtime integrity.

Details: [Windows/README.md](Windows/README.md) · [architecture](docs/WINDOWS-ARCHITECTURE.md) · [security model](docs/SECURITY.md).

## Status

| Area | State |
|---|---|
| Local MKV playback, library, seeking, tracks, subtitles, chapters | ✅ Works; covered by 161 automated checks |
| Family mode | ✅ Works; frame- and sample-checked on a generated test movie |
| HDR10 → HDR or SDR | ✅ Works; physical colour accuracy not measured |
| HDMI bitstream (Atmos/DTS:X to a receiver) | 🧪 Implemented; receiver confirmation pending |
| Dolby Vision | 🧪 Detected; Windows cannot pass DV through, so the HDR10 base is used |
| Installer / signed release | ⏳ Not yet |
| macOS prototype | 🧪 In this repo ([docs/MAC.md](docs/MAC.md)), not the current focus |

See the [roadmap](ROADMAP.md) and the [changelog](CHANGELOG.md).

## FAQ

<details><summary><b>Is skipping scenes in movies I own legal?</b></summary>

CineAdapt never modifies, copies, decrypts or distributes a movie; it only decides which parts of your own file to play. In the US, the Family Movie Act of 2005 is commonly cited for private playback-time filtering. Laws differ by country; this is not legal advice.
</details>

<details><summary><b>Does it work with streaming services or DVDs/Blu-ray discs?</b></summary>

No. It plays local video files (MKV first, plus other containers the bundled FFmpeg supports). It does not break copy protection.
</details>

<details><summary><b>Can I share my scene lists?</b></summary>

Not yet. Sharing and importing lists is on the roadmap. Today you can paste lines like `00:12:30 - 00:13:48` into the editor.
</details>

<details><summary><b>Does it mute profanity?</b></summary>

Not yet. Muting ranges is a planned extension of Family mode.
</details>

<details><summary><b>Why does it ask before downloading?</b></summary>

Media players run third-party code (mpv, FFmpeg). CineAdapt pins exact versions with SHA-256 hashes and downloads nothing without your explicit `-Approved`.
</details>

## Contributing

Bug reports, ideas and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. Good first areas: sharing scene lists, profanity muting, an installer, and testing on more displays and receivers.

Security issues: please report privately (see [SECURITY.md](SECURITY.md)).

## License

[MIT](LICENSE). CineAdapt downloads and runs separate third-party programs (mpv, FFmpeg) under their own licenses; see [Windows/DEPENDENCIES.md](Windows/DEPENDENCIES.md). Dolby, Dolby Vision, Dolby Atmos, DTS and HDR10+ are trademarks of their owners; CineAdapt is not affiliated with them.
