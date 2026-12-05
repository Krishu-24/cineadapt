# Roadmap

The [current implementation plan](outputs/CineAdapt-implementation-plan.md) sets delivery order, folder permissions, library interactions, route-aware audio experiments and acceptance criteria. The phase checklist below records the original baseline.

Each phase has a security gate. Later work must not bypass an earlier gate merely to demonstrate playback.

## Handoff for 25 November 2026

The test Mac is an arm64 MacBook Air with 8 GiB of memory. The earlier baseline used macOS 26.5, and the Profile 8.1 verification used macOS 27.2.1. The playback target is user-owned MKVs of 3–3½ hours and roughly 3–100 GB. Short real-file startup, seeking within an incomplete UHD MKV, and live HDR/SDR switching have passed. A complete high-bitrate movie through credits is still pending.

### What works and how it was verified

| Area | Observed result |
|---|---|
| Folder library | The user verified **Choose Folder**, track details and live default-audio-device updates. The reference MKV showed H.264 at 96 × 64 and stereo FLAC at 48 kHz. The first drag-and-drop implementation registered the drop without opening the folder. The replacement AppKit drop area awaits an interactive Finder test. |
| Media inspection | The signed, separate XPC header reader received one read-only file descriptor and accepted an intact generated MKV while rejecting its truncated copy. Library diagnostics show source tags, display EDR headroom and default route information. CoreAudio supplies the route name and device channels. |
| Native audio previews | The user observed multichannel Spatial Audio on AirPods Pro 3, including audible head tracking, with the 5.1 AAC and MKV-derived 5.1 PCM fixtures. The user also confirmed that **Preview selected MKV** worked. The sandboxed conversion preview processes up to 30 seconds, and signed checks exercised temporary-output cleanup. |
| Native MKV streaming | **Play MKV** passes compressed H.264 or HEVC and decoded PCM to synchronized Apple renderers. The signed H.264 app advanced, sought, resumed and paused on a generated 24-second clip. An earlier UI check exercised **Choose Folder → Play MKV → Pause → Done**. |
| HEVC and audio selection | VideoToolbox returned a hardware-decoded frame from the generated SDR Main 10 fixture. The signed app started on default 5.1 AC-3 and resumed after switching to stereo AAC, 7.1 FLAC and 5.1 E-AC-3. These were muted checks. |
| TrueHD and DTS streaming | Signed tests compared sample-exact 5.1 TrueHD PCM and the first DTS-HD MA 7.1 wide PCM block against known samples. DTS core, DTS-HD HRA, 192 kHz DTS-HD MA and 7.1 PCM from a TrueHD Atmos source played. Seeks and track changes passed. Muted tests verified multichannel eligibility. Active AirPods Spatial Audio remains to be checked for these streams. |
| Subtitles and chapters | The signed test received the selected embedded SubRip cue, jumped to a named chapter, received the new cue and cleared it when captions were turned off. |
| HDR10 decode and SDR fallback | The signed HDR10 test verified HEVC hardware decode in 10-bit PQ, exact mastering/content-light metadata in Core Media, and VideoToolbox conversion to BT.709 SDR. Four gray patch levels remained distinct. The fixture resumed after a seek in SDR and after switching back. HLG was rejected. Physical HDR output remains pending. |
| HDR10+ playback | Signed fixtures delivered exact HDR10+ per-frame metadata from both HEVC SEI and Matroska BlockAdditions to Core Media. Static metadata survived filtering. SDR base conversion and seeking also passed. Native dynamic rendering requires separate display verification. |
| Dolby Vision Profile 8.1 | A signed synthetic fixture reached VideoToolbox and hardware decoded with an observed Dolby Vision RPU attachment. The separately tested HDR10 base decoded the same PQ patches without the RPU. SDR conversion and seeking passed. A failed RPU checksum used the base path. Profile 5 and 7 records were rejected. Physical Dolby Vision output is unverified. |
| Large offsets and duration | Muted signed playback resumed after an indexed seek to **3:29:54** in a **3½-hour** synthetic MKV whose media was stored beyond byte **100,000,000,000**. The sparse fixture occupied only a few megabytes on disk. |
| High-bitrate throughput | The signed app played **7.9 seconds in about 7.8 seconds** from a 14-second, **74.5 Mb/s** synthetic 1080p H.264 clip. The app's maximum resident size was about **129 MiB**, excluding the XPC helper. The test was muted. |

The streaming prototype accepts H.264 and HEVC Main/Main 10 through 3840 × 2160, with compatible FLAC, AAC, AC-3, E-AC-3, TrueHD and DTS-family tracks. The reader uses 64-bit offsets, Matroska cues, one read-only regular-file descriptor, its own sandboxed XPC service and bounded requests. The app uses renderer backpressure and bounded lookahead. Embedded SubRip is displayed as plain text. Streaming creates no disk playback cache. The short conversion preview and the standalone analysis CLI remain available separately.

### Grey desktop report

- After the playback work, the user reported that the macOS desktop wallpaper went grey. During the preceding automated picker check, macOS returned a ScreenCaptureKit audio/video capture failure. The test subsequently returned to the library, played the short fixture and closed playback. A link between the capture error, the player and the wallpaper remains unestablished.
- A targeted source search found no wallpaper-setting code in the app, streaming helper or build scripts. Process status could not be confirmed from the restricted shell. Wallpaper recovery has not been reported.
- The user suspects the desktop symptom came from the automated capture and asked to continue with codec and controls work. The new signed checks used generated clips, muted playback and no screen capture. If the symptom returns, record the timestamp and what immediately preceded it.

### Current validation priorities

The [validation checklist](docs/VALIDATION-CHECKLIST.md) separates manual device and full-movie tests from automated fixture tests. The local release audit added seek-coalescing and recovery checks, session diagnostics, helper deployment-target checks, and a source-only Git baseline.

### Work left, in resume order

| Order | Work | Evidence needed |
|---|---|---|
| 1 | Verify physical HDR output and assess more Dolby Vision profiles. | Measure HDR10, HDR10+, and Profile 8.1 presentation on the selected display. Run an on-screen Profile 7 FEL cadence and metadata check and a longer playback soak on a real UHD MKV. Keep Profile 5 and HLG-compatible Profile 8.4 as separate cases. [Apple HDR metadata specification](https://developer.apple.com/av-foundation/High-Dynamic-Range-Metadata-for-Apple-Devices.pdf) |
| 2 | Extend audio and subtitle support where samples require it. | Assess additional layouts and PGS/ASS subtitle handling in separate bounded increments. Evaluate encoded Atmos and DTS:X only on a separately verified output path. Verify actual AirPods Spatial Audio, Fixed/Head Tracked modes and route-switch recovery during streaming. |
| 3 | Run a complete real-movie soak. | Verify startup, seeks and playback through credits on 3–100 GB files. Capture stalls, A/V sync, dropped frames, combined app/helper memory, CPU, energy and thermal behavior. |
| 4 | Harden and package. | Check Finder drag-and-drop, malformed streams, missing cues, helper crash/restart, sleep/wake, memory pressure and interrupted cleanup. Verify dependency provenance, signing, OS support and additional devices. |

### Build and cleanup

| Command or path | Use |
|---|---|
| `make app` and `CineAdaptBuild/CineAdapt.app` | Build and ad-hoc sign the app in the project, or open the existing bundle in Finder. The streaming helper was built and tested on this Mac's OS and toolchain. |
| `make check`, `make check-xpc`, `make check-preview`, `make check-library-preview` | Library discovery, signed header reader, native fixture preview and selected-MKV preview checks. |
| `make check-stream`, `make check-stream-scale`, `make check-stream-throughput`, `make check-stream-codecs`, `make check-stream-hdr10`, `make check-stream-hdr10plus`, `make check-stream-dolby81`, `make check-stream-audio` | Repeat the signed short, sparse, bitrate, format, HDR and audio tests from a macOS login session. |
| `make fetch-converter` | Fetch and verify pinned FFmpeg 9.0.2 source for the optional converter and streaming helper when its local build tree is absent. Obtain approval before a fresh download. Docker and mpv are unnecessary for this path. The attempted mpv candidate was rejected by Gatekeeper and was never run. |
| `make clean` | After quitting CineAdapt, removes the marked, disposable `CineAdaptBuild` directory, including its FFmpeg build tree, generated fixtures and app. Keep personal files outside that directory. Recreate native playback helpers from the pinned dependency as needed. |

The earlier [implementation plan](outputs/CineAdapt-implementation-plan.md), [research notes](docs/RESEARCH.md), [security notes](docs/SECURITY.md) and [capability matrix](docs/CAPABILITIES.md) retain the design background and validation gates. The exploratory phases below record the original baseline and options.

## Phase 0 — research and bounded analysis

- [x] Inspect toolchain without installing or changing anything.
- [x] Research Apple EDR, VideoToolbox, mpv, libplacebo, FFmpeg, IINA, and mpv IPC.
- [x] Create modular Swift core and documentation.
- [x] Implement system profile, ffprobe analysis, and an unverified playback plan.
- [x] Add metadata and optimizer tests.
- [ ] Add hostile/truncated/oversized ffprobe fixtures and process timeout integration tests.
- [ ] Record a full display profile from a normally launched GUI process.

Security gate: no shell invocation, bounded helper output/time, no network, no playback.

## Phase 1 — sandboxed proof of playback

- Build a code-signed SwiftUI app with App Sandbox and only user-selected read-only file access.
- Move parsing into a stateless XPC service with its own minimal sandbox.
- Pin and bundle reviewed arm64 `ffprobe` and mpv builds; generate an SBOM and license notices.
- Create a private per-launch IPC directory/socket, reject commands outside a typed allowlist, and delete it on exit.
- Launch mpv with configs/scripts/network hooks disabled and collect read-only diagnostics.
- Add a watchdog and automatic fallback after sustained missed frame deadlines.

Security gate: malformed-file corpus, parser/player crash containment, code-signature validation, zero network entitlements, and no writes outside the app container.

## Phase 2 — native GUI and honest diagnostics

- Drag/drop and open panel with scoped access lifetime.
- Device/display-change observation and replanning.
- Track/chapter controls and technical overlay.
- Requested-versus-observed pipeline states.
- Explicit “unknown/unverified” UI states.

Quality gate: 4K REMUX soak tests, seek storms, sleep/wake, external display attach/detach, and memory-pressure recovery.

## Phase 3 — advanced HDR/EDR experiments

- Validate mpv 0.42/libplacebo Dolby Vision Profile 7 FEL behavior against base-layer playback.
- Validate HDR10+ scene metadata use and Apple EDR mapping using test patterns and capture/measurement where possible.
- Prototype native Metal EDR output (`rgba16Float`, extended linear color space) only if it produces measurable benefit.
- Test ICC/gamut behavior and refresh-dependent frame scheduling.

Truth gate: label native HDR, EDR mapping, SDR tone mapping, metadata processing, and certified Dolby Vision output as distinct outcomes.

## Phase 4 — integration and audio routing

- Compare external mpv, libmpv, and native rendering for stability, licensing, and sandbox fit.
- Add CoreAudio device capability snapshots and route-change handling.
- Prefer decoded PCM until encoded passthrough is proven end-to-end on a named OS/device/connection combination.
- Package notarized builds with reproducible dependency provenance.

## Phase 5 — validation matrix

- Codec/bit-depth/chroma/HDR-profile corpus.
- Internal LCD, external SDR, HDR LCD, OLED TV, multiple refresh rates.
- Stereo, headphones, USB DAC, HDMI multichannel.
- Objective dropped-frame, A/V sync, power, thermal, and memory measurements.
- Publish every unsupported or unverified path.
