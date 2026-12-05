# Security model

## Assets and trust boundaries

Protect the user's files, credentials, privacy, system stability, and display/audio settings. Media containers, elementary streams, subtitles, embedded fonts, chapters, cover art, playlists, filenames, metadata, and downloaded binaries are untrusted. FFmpeg/mpv/libass are complex native parsers and must be assumed exploitable.

The UI, analyzer, and player are separate failure domains. The user grants one read-only media URL. That grant must not become permission to enumerate sibling files or scan a library.

## Standalone CLI safeguards

- No network operations or entitlements.
- The analysis CLI does not start playback or alter system settings.
- No shell; file paths are process arguments.
- Only regular, readable files are analyzed.
- ffprobe uses a fixed executable search list and minimal environment.
- stdin is closed; runtime is capped at 20 seconds; stdout is capped at 16 MiB; stderr at 64 KiB.
- Parsing output uses typed decoding; unknown data is ignored and unsupported state remains unknown.
- Generated mpv options disable inherited configuration, scripts, file-directory config, and ytdl.

Development Homebrew paths are acceptable only for this local proof of concept. They are user-writable trust roots and therefore unacceptable in a release.

## Native streaming controls

- The app keeps playback diagnostics in memory. The streaming XPC service accepts one read-only regular-file descriptor per session. Matroska uses bounded custom I/O. Secondary file and URL opens are denied.
- The statically linked FFmpeg subset enables only the parsers and audio decoders needed by the native path. Compressed video is handed to macOS. Audio selections refer to validated track indices.
- The helper caps stream count, native allocation size, packet size, batch size and per-request time. The UI bounds text subtitle size, queued cues and chapter count. Subtitle text is rendered literally. Embedded fonts, styled and bitmap subtitles, external subtitle files and media-supplied scripts are outside this path.
- The app can skip unsupported audio tracks when choosing a compatible default and can report service or renderer failures without continuing playback. Compatible HEVC Main 10 HDR10 is admitted after checking the container against the bounded HEVC configuration. Static fields are range-checked. Unexpected Dolby Vision NAL units, unsupported profile records, HLG and conflicting base-layer color signals fail closed.
- The Profile 8.1 reader admits only a single compatible PQ base layer with the expected Dolby configuration. It strips each RPU from the base access unit, checks its syntax and checksum in the sandbox with the pinned FFmpeg parser, and sends at most 4 KiB separately. The native path can append one validated unit to a sample. HDR10 base and SDR paths omit it. RPU validation failure disables native Dolby Vision for the session. Dolby parser state is cleared on seeks.
- The HDR10+ filter bounds each SEI and packet, removes recognized dynamic SEI from the compressed base while preserving other messages, and sends at most 913 bytes of validated per-frame metadata over XPC. A separate bounded path normalizes supported Matroska BlockAdditions. Conflicting or unsupported payloads stay on the static HDR10 base. VideoToolbox SDR conversion receives the static base.
- VideoToolbox SDR conversion runs off the UI thread with one submitted frame at a time and at most eight queued uncompressed frames ahead of playback, including the presentation-order buffer. Seeks discard stale conversions. Streaming creates no converted movie files or playback cache.

- TrueHD and DTS-family decoders use the existing read-only descriptor and sandbox. PCM frames are validated against the declared sample rate and speaker layout and small frames are batched. TrueHD seeks bound resynchronization by packet count and media time. The app reports audio decode failures and rejects a DTS-HD stream that falls back to a lower profile during decoding.

- The native Dolby Digital Plus route validates complete independent syncframes in the streaming sandbox and caps the compressed payload at 4,096 bytes. It passes the selected track's original packets to Apple with a bounded dec3 description. Unsupported input or renderer rejection retries with channel PCM. This route opens no sibling files and adds no entitlements.

## Release design

1. Enable App Sandbox with only `com.apple.security.files.user-selected.read-only`. No broad folder or network entitlements.
2. Balance every security-scoped URL acquisition with `stopAccessingSecurityScopedResource` using `defer`.
3. Bundle pinned, hardened-runtime, code-signed helpers. Validate the containing app signature and refuse substituted helpers.
4. Parse in a stateless XPC service. Pass only the selected file bookmark and return bounded normalized metadata, never raw parser objects.
5. Apply per-process resource limits where compatible; use watchdog deadlines and kill a hung helper.
6. Put mpv IPC in a random directory inside the app container with owner-only permissions. Never listen on TCP. Expose only typed, reviewed commands and reject `run` or arbitrary scripts/options.
7. Do not auto-load external subtitles, sibling files, fonts, playlists, discs, URLs, or attachments beyond what playback strictly requires. Add each category only after its own review.
8. Keep crash logs free of full media paths by default. Store no history until retention/deletion controls exist.
9. Notarize releases, publish hashes/SBOM/licenses, monitor upstream CVEs, and make helper updates atomic and rollbackable.

## Stability controls

- Replanning is event-driven and debounced; display changes cannot restart playback in a loop.
- Performance fallback requires sustained evidence (missed deadlines/dropped frames), hysteresis, and a recorded reason.
- Memory pressure drops optional caches first. No unbounded frame, subtitle, metadata, log, or IPC queues.
- Thermal/power readings are advisory. The app never changes global power, display, audio, or color settings.
- A helper crash ends or restarts only that session; repeated identical crashes trip a circuit breaker and present a safe error.

## Explicit exclusions

No torrenting, URL playback, remote control, web views, update daemon, kernel extension, privileged helper, accessibility control, screen recording, microphone, camera, Apple Events, or full-disk access is required for the stated product.

Report suspected vulnerabilities privately to the project owner; do not attach copyrighted media or personal file paths to public reports.

## TrueHD object decoder review, November 27, 2026

The proposed LibTrueHD wrapper at [12b26e4](https://github.com/superuser404notfound/LibTrueHD/commit/12b26e487a2ade918e53380d47f5727883fedafc) is excluded from the application. The review read source and package archives without executing the candidate decoder, its build hooks, or a new Rust toolchain.

| Area | Result |
| --- | --- |
| Provenance | The reviewed wrapper files match the pinned Git tree. GitHub reports the wrapper and the [decoder fork revision](https://github.com/superuser404notfound/truehdd/commit/33bae1657ceb25b5fe0347f42c544c3414e2760e) as unsigned. The fork archive reviewed had SHA-256 `739dae943f8f5d1272c92f9203fd3367a7eb1cda95e75c60aa398e0429546cb1`. |
| Dependency integrity | The 12 crates.io archives matched the wrapper's lockfile checksums. OSV returned no advisory matches for those exact versions on the review date. The check covers known advisories in those registry dependencies. |
| Build execution | The wrapper has a build script that reads its lockfile. Four registry dependencies have build scripts that invoke compiler probes or write generated files. The `thiserror-impl` procedural macro also executes at build time. Review and contain builds separately from the playback service. |
| Malformed input | The pinned fork diverges from upstream and omits a [header bounds fix](https://github.com/truehdd/truehdd/commit/4ec0447dbdd4a0ea5634f9922339ef5743bd6205) and an [extra-data bounds fix](https://github.com/truehdd/truehdd/commit/f912f97215ce1f183a72c5656287640140e6216b). The wrapper limits pending input and catches Rust unwinds. Out-of-memory termination and invalid memory access are outside that recovery. |
| Runtime containment | The signed streaming service already receives the selected read-only descriptor and has an eight-second watchdog on open, read, and seek. Its FFmpeg allocation cap applies to FFmpeg. An object decoder needs its own memory bounds and validation of returned channel counts, sample buffers, and timed metadata at the FFI and XPC boundaries. |
| Fidelity | LibTrueHD's default package omits matrix interpolation. The exact-decoding option is required for streams that carry it. Recovering object PCM and metadata still requires validating how those objects are rendered on each output. |

The [upstream snapshot reviewed](https://github.com/truehdd/truehdd/commit/1f626f03c565b2fe71dab4a683c6fea61165cd03) includes those hardening fixes. It has a newer metadata parser dependency and lacks the wrapper's fork-specific interpolation toggle. Adapting the wrapper requires a new source and lockfile review. Build the resulting candidate from reviewed source in an isolated environment with network access disabled during compilation. Before enabling object playback, validate malformed inputs and seek recovery within resource limits, then check source object positions and timing on a supported output. CineAdapt currently delivers TrueHD as channel PCM.

### First-party object audio prototype

Run `make check-object-audio` to check CineAdapt's separate decoded-block validator and seek timeline against synthetic PCM and metadata. It uses the system Swift compiler and is separate from the signed app. The validator checks object and bed lane uniqueness, sample counts, offsets, and per-block PCM and metadata bounds. The timeline rejects stale replies after a seek. The prototype preserves sample values and metadata bytes as supplied. A future sandboxed decoder adapter must apply the same limits before allocating or copying from its native buffers, validate the metadata's meaning, and verify rendering on a supported output.

### Isolated upstream decoder experiment

The separately built candidate uses the fixed upstream revision [1f626f0](https://github.com/truehdd/truehdd/commit/1f626f03c565b2fe71dab4a683c6fea61165cd03) with CineAdapt's own probe. It excludes the previously rejected wrapper and fork. The 12 locked registry archives matched their checksums and the OSV query returned no matches for those versions. The Rust 1.95.0 archives matched the official release manifest. The offline build used an empty inherited environment, a project-local dependency and compiler cache, and an OS sandbox that passed outside-read and outside-write denial tests. The probe uses an additional read-only, network-free rule set, a 2 MiB input ceiling, output and CPU limits, and a six-second wall time cap.

The upstream source code was unchanged. The prototype manifest omits unused optional Evolution protection dependencies. The candidate remains a development probe because its integration, resource use on long streams, and malformed-input coverage need separate validation. The normal app build links its existing codecs.

The object-rendering experiment passes only bounded PCM lanes and timed pose values from the isolated decoder to a first-party check. It validates the sample count, layout, position ranges, gain and update timing before using AVFoundation's offline mode. The system renderer has no device I/O in this mode. The decoder's sample limit and the check's wall-time limit apply before playback integration. The experimental bridge handles point locations and gains. Full Dolby object render semantics, including size, zone and screen anchoring, still require validation.

### Speaker and Fixed headphone object playback

The object renderer runs in the existing signed streaming XPC service and uses the Apple output profile selected for the current route. It uses the selected read-only movie descriptor and the existing sandbox and watchdog. The decoder bounds compressed input to 128 KiB, accepts a fixed 48 kHz presentation with at most 16 lanes, and validates PCM, pose events and the source sample clock before rendering. One native renderer per seek segment consumes bounded PCM blocks. The audio engine uses manual rendering and returns only stereo PCM to the player. The app uses its existing audio/video clock and leaves Spatial Audio disabled for this already-rendered stereo signal.

Decoder and renderer rejection switch back to channel PCM. If the helper exits while enabling or playing objects, the player can reopen the same selected descriptor once and resume with channel PCM. The library's routing monitor reads the active hardware properties and never changes device settings. The object audio path is selected automatically for eligible tracks on confirmed built-in speakers or stereo Bluetooth. A session override or runtime failure restores channel PCM. The decoder is linked from the previously reviewed project-local cache and uses no new entitlements.

## Windows helper hardening, 5 December 2026

Scope: the Windows port's isolated mpv helper. See [Windows architecture](WINDOWS-ARCHITECTURE.md) for the mechanisms. All items below were checked on the development laptop with generated fixtures; none has been reviewed by a third party.

| Control | Evidence |
| --- | --- |
| Exploit mitigations and job UI limits on the helper | Read back from inside the sandboxed helper by `IsolationProbe` |
| No cross-process window relation to the UI | Frozen helper: resize, minimize and restore took about 21 ms on the UI thread; before the change a frozen helper blocked it for 4.2 s |
| Verified runtime held open, write and rename denied | Automated check opens and renames a verified executable and expects failure |
| Reversible sandbox grants | `--cleanup-sandbox` and an automated check confirm no AppContainer ACE remains and playback re-grants afterwards |

Not done: signed runtime manifest and an admin-only install location (the lock and binaries are user-writable, so same-user malware can replace them); a minimal pinned build of mpv/FFmpeg in place of the third-party full build; sandboxing or packaging the UI broker; dynamic-code prohibition, Win32k lockdown and Less Privileged AppContainer, which need separate GPU-driver compatibility testing; and the unverified first-party helper executables (`ContainerProbe`, `IsolationProbe`, object probe), which are built locally and not hash-checked at launch.
