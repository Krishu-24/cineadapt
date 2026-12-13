# CineAdapt for Windows

Open `WindowsBuild/CineAdapt.exe` from Explorer. Choose a local movie or folder, then **Play MKV**. The updated user scope prioritizes the laptop's current output; the external receiver test is optional device validation. The Mac and iPad targets are unchanged.

The WPF library follows the Mac application's layout: folder drop area, searchable sidebar, click or keyboard selection for movie details, centered movie card, Picture/Sound source-to-output lanes and expandable format details. Playback uses the full video viewport with compact translucent controls and an Advanced Playback menu. The broker hosts the isolated D3D11 video surface; UI and media decoding remain separate.

The collection, pins, metadata and diagnostics last for the app session. Folder scans cover up to 5,000 top-level MKVs; individual selection also accepts other local containers supported by the pinned backend. Links and network paths are rejected. User movies are not copied, transcoded or modified.

| Control | Behavior |
|---|---|
| Space / Left / Right | Play/pause; seek −10/+10 seconds |
| 1–4 / Shift+1–4 | Seek +3 s, +10 s, +1 min, +5 min; Shift reverses |
| F11 / Ctrl+Enter / Full screen | Toggle fullscreen; Esc exits |
| Picture | Automatic, compatible HDR10 base, forced SDR tone mapping |
| Sound | Automatic, channel PCM, bitstream on an eligible measured route |
| Audio / subtitles / chapters | Embedded track selection and chapter jumps |
| Family mode | Library card or Playback settings: **Family mode** checkbox (all movies) and **Scenes to skip…** (a table: one row per scene with Start and End, checked as you type; pasting `00:12:30 - 00:13:48` lines fills rows). The bar pill shows whether Family mode is on; the scenes are marked on the seek bar. Playback and every seek (seek bar, chapters, keys, remote media keys) avoid them; enforced in the playback backend |
| Diagnostics / Retry | Current-session evidence / reopen from the beginning |

Windows endpoint, display and power notifications invalidate device snapshots; callbacks do not query drivers or restart playback themselves. Debounced readings detect endpoint replacement and changes to the same endpoint's mix/encoded formats. Playback reopens at the current position with the selected tracks and pause state. A periodic audit covers missed notifications. Read-ahead adapts to available memory and Energy Saver without changing system settings.

The notification listener and profiler share one CoreAudio interop definition. A regression check keeps notifications registered while querying the endpoint on a worker thread; this catches the COM interface conflict that previously made the live UI show an unavailable device. The corrected library view was visually checked against the measured Realtek stereo/48 kHz route. Playback overlays hide when focus leaves the player, and the advanced menu scrolls within a short window.

Automatic requests D3D11 hardware decoding with software fallback, GPU rendering and original timestamps. Unknown/inactive DXGI HDR state uses SDR. Picture selection is retained during frame drops. HDMI bitstream requires an API-reported digital-display endpoint and accepted driver format queries; failed initialization retries PCM. The submitted PCM layout may differ from the device mix layout. Neither proves physical output or preserved audio objects.

## Build and playback checks

The solution targets current-LTS .NET (10) and builds with a pinned, project-local SDK; there are no NuGet packages and nothing is installed system-wide. The two first-party native probes still use the installed Visual Studio C++ tools. Run from the repository root in a normal Windows desktop session, outside an outer sandbox that prevents named-pipe access:

```powershell
.\Windows\scripts\setup-dotnet.ps1 -Approved  # pinned .NET SDK into WindowsBuild\dotnet, after dependency approval
.\Windows\scripts\setup-runtime.ps1 -Approved # mpv/FFmpeg, after dependency approval
.\Windows\scripts\generate-fixtures.ps1
.\Windows\build.ps1 -Test
.\Windows\build.ps1 -Run
```

`-Test` covers policy, library scans, malformed media, descriptor seeking, six-codec PCM, embedded subtitle/chapter selection, muted GPU playback, UI responsiveness and z-order with a frozen renderer, runtime-file locking and sandbox-grant cleanup (79 checks at the last run). The GPU checks briefly show small renderer windows; run them in a normal desktop session. It does **not** run IsolationProbe. Read `WindowsBuild/test-results.txt`. Short generated fixtures do not establish UHD throughput, a zero-drop multi-hour run, sample-exact audio or physical A/V sync. Startup drop counts varied between runs.

## Solution layout

```
Windows/
├── build.ps1                    Entry point: builds everything; -Test runs the checks, -Run starts the app
├── CineAdapt.Windows.slnx       Solution (five libraries/apps + checks)
├── Directory.Build.props/.targets, .editorconfig, nuget.config   Shared build and code-style settings
├── DEPENDENCIES.md              Every pinned third-party download, with its approval and hash
├── scripts/                     One-off setup, fixture and measurement scripts (all project-local, all optional except setup)
├── native/                      First-party C++ helpers: ContainerProbe (sandboxed MKV header reader), IsolationProbe, ObjectDecoderProbe
├── src/
│   ├── CineAdapt.Core/          Pure logic, no Windows APIs
│   │   ├── Playback/            IPlaybackBackend contract, PlaybackPlan + Optimizer, ContainerEvidence
│   │   ├── Media/               Movie library, format badges, source presentation/diagnostics text, timecodes
│   │   ├── Devices/             Audio/display snapshots, hardware baseline, EDID parser
│   │   ├── Audio/               Software object renderer (not connected to playback)
│   │   ├── FamilyMode/          Scene-range parsing/merging (SkipRanges) and the per-PC store (SkipStore)
│   │   └── Common/              Minimal JSON reader/writer
│   ├── CineAdapt.Devices/       Read-only CoreAudio (Audio/) and DXGI (Display/) profiling, notifications, resource budget
│   ├── CineAdapt.Sandbox/       AppContainer launch, job limits, private pipe, runtime integrity and signing
│   ├── CineAdapt.Playback/      Backend factory, container probe, object decode; Mpv/ holds the only mpv-specific code
│   └── CineAdapt.App/           CineAdapt.exe
│       ├── Library/             Library window (LibraryWindow.cs + Library.xaml)
│       ├── Player/              Player window and its transport bar (PlayerWindow, TransportOverlay, Transport.xaml)
│       ├── FamilyMode/          Family mode editor (scenes to skip) and status line
│       └── Design/              Shared styles (Styles.xaml), brushes/icons (Cinema), badges
└── tests/CineAdapt.Checks/      CineAdapt.Checks.exe: checks grouped like the code (Playback/, FamilyMode/, Library/, Devices/, Audio/) plus Tools/
```

Namespaces follow the project, not the folder (`CineAdapt.Windows`), so moving a file between folders never changes code.

| Project | Role | Depends on |
|---|---|---|
| `src/CineAdapt.Core` | Pure decision logic and data: library, playback plan/optimizer, device snapshots, container evidence, JSON, the `IPlaybackBackend` contract, and source/diagnostics text built only from that contract | nothing |
| `src/CineAdapt.Devices` | Read-only CoreAudio/DXGI profiling, change notifications, resource budget | Core |
| `src/CineAdapt.Sandbox` | AppContainer launch, job limits, private pipe, runtime integrity | Core |
| `src/CineAdapt.Playback` | `MpvBackend` (the only code that knows mpv property names, option strings and IPC JSON), isolated video surface, bounded container probe, backend factory | Core, Devices, Sandbox |
| `src/CineAdapt.App` | WPF/WinForms client (`CineAdapt.exe`) | all of the above |
| `tests/CineAdapt.Checks` | Development checks and tools (`CineAdapt.Checks.exe self-test \| skip \| responsiveness <file> \| isolation \| objects \| scale \| build-objects \| movies <folder>`) | all libraries |

`Windows/.editorconfig` requires one statement per line and reports unused `using` directives; format with `dotnet format whitespace Windows --folder --include src/ tests/` using the project-local SDK.

The shipped client contains no check or build-tool entry points. Both executables find the pinned runtime in `WindowsBuild\dotnet` through an app-relative apphost (`Directory.Build.targets`), so no .NET install, PATH or registry change is needed.

`--review-fixture` opens only the generated codec fixture and writes its device-query summary to `WindowsBuild/review-fixture.txt`; normal playback does not write that review log.

Run `.\Windows\scripts\check-scale.ps1` separately for the generated 3½-hour sparse MKV. It passed seeks near the end and back near the beginning with media beyond the 100 GB logical offset; physical allocation was about 17 MiB. This checks 64-bit file offsets and timeline seeking, not sustained UHD throughput or a full-length playback soak. Read `WindowsBuild/scale-checks.txt`.

The visible H.264 fixture showed the test pattern in the attached player, with correct fullscreen aspect ratio. The helper creates its own window; the broker adopts only that process's surface. Minimized startup produced a black attached surface despite valid decode telemetry and was removed. Native pipe handles must not be bound to the parent's CLR completion port before inheritance: the child's overlapped operations caused a parent CLR crash with the original implementation.

## Signed runtime lock

`runtime-lock.json` lists the SHA-256 of every pinned mpv/FFmpeg file. By itself it only detects change after it was written. To make it a publisher-controlled check:

```powershell
.\WindowsBuild\CineAdapt.Checks.exe new-runtime-key D:\keys        # private key (current user only) + public key text; keep the key off this machine
.\Windows\build.ps1 -RuntimePublicKey (Get-Content D:\keys\runtime-public-key.txt)
.\WindowsBuild\CineAdapt.Checks.exe sign-runtime D:\keys\runtime-signing-key.pem   # writes WindowsBuild\runtime-lock.sig
```

With a key pinned, an unsigned or wrongly signed lock is refused before any component is trusted. Development builds pin no key and do not enforce it. The private key is never stored in the repository. This does not replace an admin-only install location; it closes lock tampering by code that lacks the key.

## Hardware baseline

`.\Windows\scripts\hdmi-baseline.ps1` records every attached display (DXGI and Windows colour readings plus the EDID the display advertises) and every active audio endpoint (format and spatial readings, exclusive-mode PCM matrix, encoded-transport acceptance) to `WindowsBuild/hdmi-baseline.md`. It is read-only. Run it with the HDMI route connected and again after a reconnect; fill in the manual TV/receiver rows from their own signal screens. See `docs/WINDOWS-BASELINE.md`. The checks cover the EDID parser against a synthetic display (6 checks) and that the inventory renders on this machine.

## Separate isolation check

`build.ps1 -IsolationCheck` is an optional, separate development check. It passed AppContainer identification, read-only selected-handle access, denied selected-path/sibling reads, denied outside writes, denied child creation, and read-back of the applied exploit mitigations and job UI restrictions from inside the helper. The token had no network capabilities; a two-second loopback connection attempt timed out. This is not an explicit network access-denied result or firewall audit.

The first console-subsystem probe failed and produced Windows error dialogs during development. The corrected probe uses a Windows-subsystem entry point. Process-specific error handling now avoids OS error UI. No global error-reporting or security settings were changed. The probe is not part of normal player startup or the playback test suite.

## Advanced object decoder

The user approved project-local Rust tools and pinned source. These are optional development inputs, not enabled object playback:

```powershell
python Windows/scripts/setup-object-tools.py
.\Windows\scripts\prepare-object-linker.ps1
.\Windows\build.ps1
$build = Start-Process .\WindowsBuild\CineAdapt.Checks.exe 'build-objects' -WindowStyle Hidden -PassThru -Wait
Get-Content WindowsBuild/object-build.log
.\Windows\scripts\build-object-probe.ps1
$check = Start-Process .\WindowsBuild\CineAdapt.Checks.exe 'objects' -WindowStyle Hidden -PassThru -Wait
Get-Content WindowsBuild/object-checks.txt
```

Build scripts run offline in a separate AppContainer: at most 16 processes, 6 GiB job memory and three minutes per Cargo command. Writes are limited to generated target/tmp/cargo-home/probe directories. The Microsoft linker/import libraries are copied from the installed toolchain into the project cache; installed permissions are unchanged. The player keeps its stricter one-process policy.

The existing `Streaming/TrueHDObjects.rs` bridge compiled to a Windows DLL. The read-only, six-second/512 MiB reference check returned 16,000 frames/12 lanes/121 position events and 5,600 frames/16 lanes/60 events. It rejected the bed-only reference, unsupported 192 kHz presentation, three-byte input and oversized input. The live bridge discards preroll, so these counts differ from the deeper Mac decoder probe. This verifies extraction and admission, not a Windows spatial renderer or reference render comparison.

## Feature parity status

| Mac feature | Windows status / evidence |
|---|---|
| Session library, filtering, pinning, forgetting | Implemented; native file selection/source inspection and automated folder scan checked |
| Local playback, pause, seek, retry | Implemented; generated fixtures and visible UI checked |
| Hardware H.264 / HEVC Main 10 | D3D11VA reported, including P010 HEVC surfaces |
| FLAC, AAC, AC-3, E-AC-3, TrueHD, DTS | Six generated tracks decoded to six-channel PCM; track changes and seeks checked |
| DTS-HD HRA/MA, 7.1, 192 kHz | Upstream potential; matching Windows references pending |
| SubRip / chapters | Embedded selection and timestamp seek checked; visual cue timing pending |
| Fullscreen / shortcuts | Implemented; visible fullscreen/aspect ratio checked; complete shortcut matrix pending |
| HDR10 to SDR | PQ/BT.2020 P010 source and SDR BT.709 target reported; physical color/luminance pending |
| Physical HDR10 | Automatic path present; HDR display validation pending |
| Dolby Vision 8.1 / HDR10+ | Upstream renderer potential; Windows references/output unverified |
| Profile 7 FEL reconstruction | Mac Metal code is not ported; enhancement layers must not be claimed preserved |
| TrueHD object extraction | Separate Windows DLL/probe built and reference-tested; not connected to playback |
| Fixed speaker/headphone objects | Software stereo renderer (`Core/Audio/ObjectRenderer.cs`: bed fold, constant-power object pan, parametric headphone ITD, gain/pose ramps) checked numerically and on decoded fixtures. **Not connected to playback**: needs a container demuxer for TrueHD packets and a clock-locked audio output. Not Dolby's renderer, not HRTF binaural; fixtures are near-silent so loudness is unverified |
| AirPods head tracking | Apple framework integration unavailable on Windows; no equivalent claimed |
| HDMI bitstream | Policy, driver queries and PCM initialization fallback implemented; receiver test pending |
| Route changes | Native notifications, debounced snapshots and position-preserving reopen implemented; physical reconnect testing pending |
| Sparse 100 GB / 3½-hour timeline | Generated sparse fixture passed early/late seeks; sustained UHD and full-length soak pending |
| Incomplete MKVs | Conservative seek-bound handling remains pending |

This is a development player, **not complete Mac feature parity**. Continue with the Windows object renderer, synchronization, Dolby/HDR references, incomplete-file seek bounds and long-file checks before marking parity complete.

## Isolation and retention

The parser receives one read-only regular-file handle, private inherited duplex IPC and a bounded diagnostic pipe. It receives no media path, folder grant or network capabilities. Config, scripts, default keybindings, external references/tracks, embedded fonts and disk caches are disabled. Only allowlisted first-party key commands are registered. Helpers are job-bound, memory-limited, heartbeat-monitored and terminated on session close.

AppContainer creates Windows-managed per-app profile storage. Runtime grants apply only to generated project directories and are written only when missing; `WindowsBuild\CineAdapt.exe --cleanup-sandbox` removes them and deletes the container profiles. The UI broker is not sandboxed: it runs with the user's rights, enumerates the chosen folder and opens the selected file, then hands the helper only that handle. The UI is a normal desktop broker, not an AppContainer app. It writes no movie history or user-media diagnostics. The one exception the user creates is Family mode: `%LOCALAPPDATA%\CineAdapt\marked-scenes.json` holds the Family mode setting and each movie's scenes to skip under a SHA-256 of its file name and size (no path or title), until **Clear all** in the editor or the file is deleted; test logs concern generated/reviewed fixtures. The runtime lock is a development integrity check, not a signed distribution trust root. Signing, packaging, uninstall/cleanup, full dependency auditing and broader containment tests remain open.
