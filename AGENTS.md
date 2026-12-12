# AGENTS.md

## Mission

Build CineAdapt as a secure, modular, local-first macOS cinema player. Fidelity and honest diagnostics matter more than feature count. Never claim a format or output mode merely because metadata was parsed.

## Library interaction

A movie's main-screen details appear on explicit selection by click, tap, or keyboard selection. Hover may highlight the row. It must leave the detail panel alone and must not start media inspection. Opening or filtering a collection leaves it unselected unless the user's existing selection is still visible.

## Playback defaults and fidelity

See the [full project policy](outputs/CineAdapt-project-policy.pdf) for requirements covering fidelity, security, compatibility, diagnostics, and verification.

1. Automatically choose the highest-fidelity route the source, current output and runtime conditions can sustain. Preserve picture detail, original cadence, channel layouts and audio objects when an eligible path exists.
2. Prefer verified, unchanged compressed passthrough or native Apple processing where the full source presentation survives. Use the sandboxed player pipeline for data the platform cannot accept directly. Avoid lossy re-encoding, unnecessary conversion and processing that discards source data.
3. Keep compatibility modes and user overrides available. A mode that drops source information must not displace a working mode that preserves it merely because the fallback is simpler or supports an optional effect.
4. Eligible TrueHD Atmos on stereo Bluetooth defaults to Apple's Fixed headphone render of the decoded bed and objects. The user can select channel PCM for macOS Head Tracked Spatial Audio. Preserve that choice for the movie session. Use channel PCM automatically if object rendering is unavailable or fails, and explain why.
5. Show what the source contains, what the app submitted, what the renderer or output confirmed, and where any loss or conversion occurred. Never claim native Atmos, Dolby Vision, HDR10+ or receiver passthrough solely from source metadata.

## Safety rules

1. Do not install dependencies, change system settings, request broad filesystem access, add network entitlements, or execute media-provided code without explicit user approval.
2. Treat media, subtitles, fonts, metadata, playlists, mpv config, scripts, and IPC clients as untrusted.
3. Never form a shell command from a media path. Use `Process.executableURL` plus an argument array.
4. Keep inputs user-selected and read-only. The eventual app sandbox must not request whole-disk, Movies-folder, Downloads-folder, network, microphone, camera, contacts, or automation access.
5. Bound external helpers by time, output size, memory/CPU where practical, and process lifetime. Parser crashes must not crash the UI.
6. Use a private random IPC endpoint inside the app container. mpv JSON IPC is explicitly unauthenticated and permits dangerous commands; never expose it as a network socket or predictable shared `/tmp` socket.
7. Start mpv with isolated configuration and scripts disabled. Any future script/plugin feature must have a separate threat review.
8. Store no media metadata or history until retention and deletion behavior are explicit and tested.
9. Preserve unrelated user changes. Prefer small, reviewable commits and reversible experiments.
10. Record requested behavior separately from observed behavior. Unknown stays unknown.

## Architecture boundaries

- `SystemProfiler`: immutable host facts and evidence source.
- `DisplayProfiler` / `AudioProfiler`: future live device snapshots; no model-name guesses.
- `MediaAnalyzer`: untrusted parser boundary; currently bounded external ffprobe, later an XPC service.
- `CapabilityRegistry`: maps measured facts to backend features and verification status.
- `PlaybackOptimizer`: pure deterministic decision logic; no process launching.
- `PlaybackBackend`: replaceable adapter; external mpv first, libmpv or native Metal later.
- `DiagnosticsEngine`: compares requested plan with observed backend properties.
- `UserInterface`: sandboxed SwiftUI/AppKit client with user-selected read-only file access.

Do not let UI types, mpv option strings, or FFmpeg JSON leak across these domain boundaries without adapters.

## Current progress (2026-11-24)

- Swift package, core models, native system profiler, bounded ffprobe analyzer, optimizer, CLI, fixtures, and four unit tests are implemented.
- Tests pass on the development environment.
- Host CLI verification reported arm64, 8 GiB RAM, macOS 26.5, hardware H.264/HEVC decoding, and no hardware VP9/AV1 through `VTIsHardwareDecodeSupported`.
- The restricted development process could not obtain Metal or AppKit display telemetry; this is reported as unavailable, not inferred.
- mpv is not installed and playback has not been enabled.

## Next safe increment

- Native library, analyzer and local build live in `App/`, `Analyzer/`, `AppTests/` and `scripts/local-build.sh`. Use `make app`, `make check-xpc` and `make clean`.

Follow the delivery sequence in [the implementation plan](outputs/CineAdapt-implementation-plan.md). The user authorized explicit folder selection for a read-only MKV library. Keep folder enumeration in the UI process and give the analyzer only the movie being inspected. Present findings and next steps as bullets or tables.

The library uses a private descriptor-only, sandboxed XPC header reader. The signed service rejected a truncated fixture and accepted the intact generated MKV. On 2026-11-25 the user verified Choose Folder, H.264 96 × 64, stereo FLAC at 48 kHz and live default-device updates. The original SwiftUI drop registered without opening a collection. Its replacement is a dedicated AppKit drop area using Finder file URL objects, with visible feedback. This rebuilt drop path still needs an interactive check. Spatial Audio is a playback test. Preserve the standalone ffprobe CLI for deeper comparison.

Native preview baseline: the user confirmed multichannel Spatial Audio and Head Tracked mode on AirPods Pro 3 for both 5.1 AAC and MKV-derived PCM, then confirmed the selected-file library preview works. The short preview has separate signed regression tests.

**Play MKV** streams H.264 or HEVC Main/Main 10 with compatible FLAC, AAC, AC-3, E-AC-3, TrueHD or DTS-family audio through descriptor-only XPC and macOS sample buffer renderers. It offers compatible audio-track changes, embedded SubRip and chapters. Signed short tests verified hardware HEVC decoding, audio changes, cue timing, chapter seeking and HDR rejection. The earlier signed H.264 scale fixtures verified a late seek beyond the 100 GB offset and a short 74.5 Mb/s clip. The real-movie soak is deferred until the user supplies samples. HDR10 now uses the native HEVC route with bounded static metadata and VideoToolbox BT.709 fallback. Run `make check-stream-hdr10` for the short signed HDR fixture. The signed HDR10+ fixtures verified exact in-band and Matroska payload delivery to Core Media and the HDR10-to-SDR fallback. Run `make check-stream-hdr10plus`. The signed Profile 8.1 fixture verified hardware decode with a Dolby RPU attachment on macOS 27.2.1, HDR10 base and SDR fallback, and CRC rejection. Run `make check-stream-dolby81`. The signed audio checks verified TrueHD and DTS-family channel PCM, audio changes, seeking, and corrupt TrueHD handling. Run `make check-stream-audio` and the optional reference target. Active AirPods head tracking on these codecs, encoded object audio, physical HDR output, additional Dolby profiles and real-movie validation remain pending. See the [current handoff](ROADMAP.md#handoff-for-25-november-2026).

## Definition of done for any capability

A capability is complete only when detection, decision, fallback, diagnostics, tests, documentation, and verification status are all updated. “The library supports it” is theoretical support, not verified output.
