# CineAdapt for macOS (development)

The Mac app is the original prototype. For the Windows player, see the [main README](../README.md) and [Windows/README.md](../Windows/README.md).

Windows development player: see [build/run instructions and parity status](../Windows/README.md). The laptop output is the initial target; an external receiver is not required. Advanced Windows object rendering and Profile 7 FEL reconstruction remain incomplete.

See the [current handoff and remaining work](../ROADMAP.md#handoff-for-25-november-2026) for the verified playback baseline, large-file test results and open desktop report.

For the checks that need a complete movie, a display or AirPods, see [the validation checklist](VALIDATION-CHECKLIST.md).

## Run the native library on your Mac

| From the cineapt project folder | Result |
|---|---|
| `make app` | Generates the short playback fixtures with local FFmpeg, checks the MKV conversion, then builds and ad-hoc signs `CineAdaptBuild/CineAdapt.app` using Xcode. |
| `make app-universal` | Builds an optimized, locally signed app and all its bundled executables for Apple silicon and Intel. Requires the pinned local FFmpeg source archive. |
| `make run` | Builds and opens the app. You can also double-click the existing app in Finder. |
| `make validate` | Runs the generated native app checks in a macOS login session with the pinned FFmpeg source archive present. |
| `make check-stream-recovery` | Checks that playback recovers after an invalid descriptor and resumes at the last of several rapid seeks. |
| `make check` | Exercises library discovery on a generated fixture with mixed-case extensions, hidden files, a subfolder and a symbolic link. |
| `make check-xpc` | Uses the installed ffmpeg to generate an H.264/FLAC clip and checks that the signed app's sandboxed service rejects a truncated copy and accepts the intact clip. Run in a macOS login session. |
| `make check-preview` | Checks the bundled stereo, 5.1 AAC, and MKV-origin 5.1 PCM tracks, then advances and pauses muted native playback. Run in a macOS login session. |
| `make fetch-converter` | Downloads and verifies the pinned FFmpeg source, then builds the optional static converter under `CineAdaptBuild`. Run `make app` to bundle it. |
| `make check-library-preview` | Verifies signed library preview playback, corrupt and unsupported input handling, and cancellation cleanup. Run in a macOS login session after fetching the converter. |
| `make check-stream` | Opens, plays muted, seeks, resumes and pauses the generated short MKV in the signed app. Run in a macOS login session. |
| `make check-stream-incomplete` | Verifies that the signed player plays a truncated fixture, seeks in both directions within the available range and stops at the available end. |
| `make check-player-layout` | Verifies playback shortcut mappings, native fullscreen window configuration, aspect-fit resizing and display backing scale. |
| `make check-stream-scale` | Exercises a 3½-hour generated MKV with indexed media located past a sparse 100 GB offset. The sparse fixture occupies only a few megabytes. |
| `make check-stream-throughput` | Generates a 14-second padded H.264 clip at about 75 Mb/s and checks sustained muted playback and seek with both the live system budget and a simulated reduced budget. |
| `make check-stream-codecs` | Generates a short HEVC Main 10 fixture and checks hardware decode, audio switching, subtitles, chapter seeking and HLG rejection. |
| `make check-stream-hdr10` | Generates a 10-second HDR test pattern. Checks PQ decode, static metadata, live BT.709 conversion, seeking, and switching back. The muted check runs without a playback window or screen capture. |
| `make check-stream-hdr-shadows` | Checks that four dark luminance levels remain distinct in hardware-decoded PQ and tone-mapped SDR buffers. |
| `make check-stream-hdr10plus` | Checks two generated HDR10+ files with matching in-band and Matroska metadata, selective filtering, SDR conversion, seeking and return to HDR. |
| `make check-stream-dolby81` | Checks synthetic Profile 8.1 hardware decode, the HDR10 base, SDR seek recovery, invalid RPU fallback, and rejection of unsupported profile records. |
| `make check-stream-dolby7` | Checks automatic Profile 7 base playback, source cadence, preserved PQ pixels and static metadata, SDR seeking, and rejection of incompatible base signaling. |
| `make check-stream-audio` | Generates a TrueHD and DTS MKV with local FFmpeg. Checks sample-exact TrueHD PCM, track changes, seeks and a clean error for damaged TrueHD. |
| `make check-stream-audio-references` | Uses local checksum-verified FFmpeg reference files to check DTS-HD MA, HRA, TrueHD Atmos channel PCM and 192 kHz. |
| `make clean` | After quitting the app, permanently deletes this project's marked `CineAdaptBuild` directory. Rebuild with `make app`. Restoring the optional converter and streaming helpers after cleanup also requires the pinned FFmpeg source. |

- Use **Choose Folder** or drag one movie folder from Finder onto **Drop a movie folder here**. The drop area highlights and reports the result above the movie list. Select or hover a title for the Picture and Sound playback paths. Each lane shows the source, the proposed processing and the selected output device. If that title is playing, the panel shows what was submitted to macOS and the player window’s output route. Expand **Source and device details** for track metadata and device readings. **Library Options → Forget Collection** drops the session's folder reference and clears the library. CineAdapt indexes up to 5,000 top-level MKVs.
- Open **Audio format lookup** below the Sound path to compare supported codecs and common unsupported inputs. **File header** identifies the source codec family. **Active track** uses the detected playback profile and shows the channel layout and sample rate sent to macOS as PCM. **Dolby Digital Plus (E‑AC‑3)** and detected **Dolby Digital Plus with Atmos (JOC)** have distinct labels. Channel PCM omits Atmos and DTS:X objects. A compatible, complete TrueHD Atmos MKV uses the Mac speaker renderer automatically on a confirmed built-in speaker route when the local object decoder is bundled.
- The details bar shows current and potential EDR headroom, plus the default audio device's channel count and nominal sample rate where macOS exposes them. The device name comes from CoreAudio. The source channel count, available device channels and Spatial Audio session state are distinct. Verify the listening mode during playback using macOS controls.
- Track details include tagged BT.709 or BT.2020 primaries, bit depth, MaxCLL and MaxFALL when present in Matroska headers. A PQ or HLG tag describes the source transfer. Frame-level metadata application requires playback verification.
- A private, separately sandboxed XPC service gets one read-only descriptor. The native header reader inspects the first 2 MiB with an 8,192-element budget, a 64-track limit and a five-second service watchdog. It reads encoded track identifiers, dimensions, tagged transfer, Dolby Vision configuration mappings, channel count and sample rate. Files with later track headers may exceed the budget. This inspection leaves HDR10+ frame metadata, Dolby Vision FEL/MEL and actual output modes unverified.
- The native app workflow keeps its app bundle, compiler module cache, test executable and temporary build files inside `CineAdaptBuild`. Keep source and personal files outside that disposable directory. macOS manages its own sandbox container and window preferences separately. The app stores no movie index between launches.
- **Playback Preview** plays bundled 24-second stereo and 5.1 test clips through AVFoundation. Each starts paused and alternates quiet tones among its source channels. **MKV → 5.1 PCM** plays the prepared copy of `CineAdaptBuild/preview-source.mkv`. The build copies H.264 packets into MOV, decodes 5.1 FLAC to 16-bit PCM and checks both streams by comparing fingerprints. To check the MKV-derived output, connect compatible AirPods and look at the Spatial Audio controls while the clip plays. The preview currently uses bundled test media. The build conversion accepts only the fixture it generates.
- **Preview selected MKV** uses the optional static converter to prepare up to 30 seconds of a selected library movie. It supports H.264 up to 3840 × 2160 and a first FLAC audio track with 2, 6, or 8 channels, 8–96 kHz and up to 24 bits. CineAdapt excludes detected HDR tags. A separate sandboxed XPC service receives input and output descriptors. It copies video, converts FLAC to 24-bit PCM and produces a private MOV. AVFoundation checks that the channel count and sample rate match before playback. Closing or canceling the preview removes the temporary workspace. A forced process exit can leave system-managed temporary files.
- The helper has a 25-second conversion deadline and a 128 MiB output-file ceiling, so large or incompatible inputs can fail cleanly. The standalone FFmpeg and mpv executables remain outside the app's library preview path.
- **Advanced Playback → Playback Diagnostics** shows session rebuffers, the latest seek refill time, renderer frame drops when macOS provides them, and whether the app is reducing background work. Playback budgets depend on installed RAM, active CPU count, thermal state, Low Power Mode and memory pressure. CineAdapt adjusts read-ahead, queue limits and polling cadence while keeping the selected picture and sound paths. After a recoverable open or playback error, **Retry** opens the same selected movie again from the beginning.
- **Play MKV** streams H.264 and HEVC Main/Main 10 MKVs with compatible FLAC, AAC, AC-3, E-AC-3, TrueHD or DTS-family audio. It builds a bounded list of supported mono, stereo, 5.1, 7.1 and 7.1 wide tracks, prefers the container's compatible default track, and resumes from the current position after an audio change. Embedded UTF-8 SubRip tracks and chapter jumps are available during playback. Subtitles start off. A seek can skip a cue that started before the seek preroll.
- If the MKV is incomplete, **Play MKV** opens the available footage from the beginning. CineAdapt shows how far the seek bar can go using the video keyframes it found in the available clusters. Playback can continue beyond the last seekable point until it reaches the available end. Chapter jumps follow the same limit. If the helper cannot find a usable index, playback stays linear. Picture mode can change while the playhead is inside the seekable range. Audio track changes require a complete copy.
- With the player focused, **Space** plays or pauses and **← / →** jump 10 seconds. **1–4** jump forward by 3 seconds, 10 seconds, 1 minute, or 5 minutes. Hold **Shift** with a number to jump back by the same amount.
- When playing a movie, click **Full Screen**, press **Control–Command–F**, or use the green window button. Move the pointer to the bottom to reveal the transparent controls, then click **Exit Full Screen** or press **Esc**. Play/Pause and the 10-second skips sit in the center over a 10%-opacity black tile. **Advanced Playback** contains the picture mode, track, subtitle and chapter controls where applicable. macOS fills the current display at its existing resolution and refresh rate. The player preserves the source aspect ratio with black bars as needed and uses the same synchronized audio and video renderers during resizing.
- TrueHD and DTS decode in the sandboxed helper. This includes DTS core and compatible DTS-HD High Resolution and Master Audio at up to 192 kHz. The PCM path preserves the decoded channel samples and speaker labels. The player shows the source format and current system output. An Atmos or DTS:X source label describes the file. The output is channel PCM. The renderer makes multichannel PCM eligible for macOS Spatial Audio, and active head tracking is checked in Control Centre during listening.
- For a 48 kHz TrueHD Atmos track, **Advanced Playback → Render objects on Mac speakers** uses the sandboxed TrueHD object decoder and Apple's speaker profile. This sends rendered stereo PCM on the video clock. Automatic enables this mode for compatible tracks on a confirmed internal speaker route. Turning off the switch keeps channel PCM for the current movie. Other routes and decoding rejection use channel PCM. The speaker profile uses decoded bed labels, object positions, gains and ramps. Full Dolby renderer semantics and headphone object mode remain open.
- When the reviewed Rust cache is available, the local build links its object decoder offline into the streaming service. The default cache is `CineAdaptBuild/truehd-check.tijMna`, and `CINEADAPT_TRUEHD_PROBE` can name another reviewed cache from the generated build directory. A build without that cache uses the existing channel PCM path. The Intel object slice also requires the matching official Intel Rust standard library in the cache.
- The app sends compressed video and integer PCM from a separate sandboxed XPC service to Apple’s synchronized renderers. Playback creates no converted movie or disk cache. CineAdapt prefers hardware decoding and probes the system decoder for a specific HEVC track if hardware support is unavailable. Playback diagnostics report nominal source cadence, and the renderer uses the original presentation timestamps.
- Compatible HDR10 uses HEVC Main 10 with consistent 10-bit 4:2:0 PQ and BT.2020 signaling. The app passes available mastering metadata and content light levels to Core Media. **Picture → Automatic** requests macOS HDR presentation on EDR-capable displays and uses VideoToolbox to convert to BT.709 SDR on other or unknown displays. **Picture → SDR (Tone Mapped)** forces conversion. The app can verify converted buffers and the metadata given to macOS. Physical HDR output remains to be measured. HLG remains unsupported.
- Compatible HDR10+ keeps the HDR10 base. On the native HDR path CineAdapt supplies validated per-frame metadata from HEVC SEI or supported single-window Matroska BlockAdditions to Core Media. The app reports when the metadata was supplied. Dynamic tone mapping on the physical display remains unverified. The SDR route converts the static HDR10 base. Container-only metadata with additional windows, luminance grids or saturation mapping uses the static base in this version. Encoded Dolby Atmos and DTS:X passthrough remain out of scope for this path.
- Dolby Vision Profile 8.1 with a single 10-bit PQ base layer and uncompressed RPU metadata can use the native path on macOS 27 and later. **Picture → Dolby Vision** selects it explicitly. **Automatic** also requests it when an EDR-capable display is reported. On macOS, a separate hardware decode session hands 10-bit PQ frames with their original per-frame metadata to the system renderer. If that decode path cannot verify metadata, the player retries the native compressed Dolby Vision path. **Picture → HDR10 Base** uses the stripped compatible base and **Picture → SDR (Tone Mapped)** converts that base to BT.709. An RPU validation failure or native renderer failure switches the session to the HDR10 base and is reported in Advanced Playback. Frame drops are reported separately. Automatic keeps the selected HDR format during performance drops. Native hardware decode with an RPU attachment was verified on macOS 27.2.1. Physical Dolby Vision output is pending.
- On an HDR display, **Automatic** requests Profile 7 dual-layer reconstruction for supported single-track UHD MKVs on Apple Silicon with macOS 27 or later. The sandboxed reader verifies matched picture order and per-frame metadata. Two hardware decoders and Metal combine both layers at 12-bit precision, then dither to the system’s 10-bit PQ presentation path and attach the display metadata. Advanced Playback identifies reconstruction and any downgrade to HDR10 Base. **HDR10 Base** and **SDR (Tone Mapped)** are also available. Separate-layer tracks and unsupported layer configurations use the compatible base when available.
- The tested scaling envelope includes playback and seek near the end of a generated 3½-hour file whose real media starts past byte 100,000,000,000, and a separate 74.5 Mb/s padded 1080p fixture. These tests do not cover a full high-bitrate 3½-hour run or UHD HEVC/HDR throughput. Codec and layout checks for TrueHD and DTS use shorter fixtures. The separately linked streaming helper is built for this development Mac's toolchain and OS; portability is unverified.
- The separate SwiftPM CLI development workflow below uses SwiftPM's own `.build` directory and may use toolchain caches elsewhere. The library app does not require that workflow.

CineAdapt is an experimental local-first macOS cinema player. The native library and the separate developer CLI share a project. The CLI profiles the host, analyzes a single file with ffprobe, and produces an **unverified playback plan**.

## Current status

- Native Swift capability model with evidence labels (`measured`, `api-reported`, `estimated`, `unavailable`).
- VideoToolbox hardware-decode queries for H.264, HEVC, VP9, and AV1.
- Metal and display/EDR discovery through supported Apple APIs when available to the process.
- Bounded `ffprobe` analysis for container, video, audio, subtitles, chapters, color tags, HDR10 metadata, HDR10+, and Dolby Vision configuration records.
- Deterministic planning for Automatic, Maximum Fidelity, and Efficiency modes.
- The CLI emits plans marked `verified: false`. The sandboxed app has independently tested preview and limited MKV streaming paths.

The development machine inspection on 2026-11-24 found arm64 macOS 26.5, Xcode 26.5, Swift 6.3.2, Clang 21, FFmpeg/ffprobe 9.0.2 with VideoToolbox support, and no `mpv` in the trusted development locations. Nothing was installed.

## Try the proof of concept

```sh
swift build
swift run cineadapt system
swift run cineadapt analyze "/absolute/path/to/movie.mkv"
swift run cineadapt plan "/absolute/path/to/movie.mkv" --mode automatic
swift test
```

In a restricted environment that already supplies an outer sandbox, SwiftPM may require `--disable-sandbox` because its nested sandbox cannot start. That flag is not needed for a normal local build and does not belong in release packaging.

## Building from a clean checkout

Keep personal media outside the generated `CineAdaptBuild` directory. Git ignores media files, build outputs and local signing material. The app build uses the local Xcode toolchain and a developer FFmpeg executable for generated fixtures. Set `FFMPEG` to its absolute path if it lives outside the two Homebrew default locations. The separately sandboxed MKV helpers are built from the checksum-pinned archive. With build-time download approval, `make fetch-converter` acquires that archive. `make app` builds from an existing archive offline and verifies the staged bundle's signature before replacing the current build.

## Dependencies

- Development uses Xcode and Swift 6. The fixture generators use a local FFmpeg executable with the encoders listed in the Makefile.
- The universal app and each bundled executable target macOS 13 or later. Rendition decisions use the current window’s display capability, available hardware decoders and the active macOS audio route. HEVC without advertised hardware support requires a successful VideoToolbox decoder probe. Dolby Vision Profile 8.1 uses its compatible HDR10 base where the required macOS path is unavailable. Native playback on physical Intel Macs and additional display panels, including OLED, remains a validation task.
- The standalone SwiftPM CLI uses an FFprobe executable from a fixed local search list. The app streams through the bundled, sandboxed reader and Apple's audio and video renderers.

## Non-goals for this milestone

- Certified Dolby Vision output, Atmos/DTS:X passthrough, or native HDR passthrough claims.
- Software decoding of high-bitrate 4K as a default.
- Transcoding, enhancement filters, motion interpolation, networking, plugins, or media-library crawling.

See [Architecture](ARCHITECTURE.md), [Security](SECURITY.md), [research](RESEARCH.md), and the [capability matrix](CAPABILITIES.md).
