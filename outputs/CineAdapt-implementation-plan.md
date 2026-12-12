# CineAdapt implementation plan

| Decision | Working plan · 24 November 2026 |
|---|---|
| First usable milestone | Choose a movie folder, browse its MKVs immediately, and inspect a title when the viewer selects it. |
| Playback architecture | SwiftUI library, isolated file analyzer, deterministic planner, supervised playback backend. Start MKV playback experiments with mpv. Evaluate Apple audio rendering on a matched clip before committing to a second playback engine. |
| Default scope | One explicitly selected local folder, top-level files, session-only index. Include subfolders and remember the folder through separate user choices. |
| Meaning of “best” | Highest source fidelity achievable with the selected tracks, installed backend, current screen and audio route, subject to smooth playback. Unknown capabilities stay visible. |

## 1. What the current code can support

| Component reviewed | Evidence today | Change needed before exposing it in the library |
|---|---|---|
| Swift CLI and tests | Earlier run passed four fixture/optimizer tests and a generated 0.25-second H.264 MKV smoke test. | Establish real HEVC REMUX, multi-track, display and audio baselines. The smoke test measures the analysis path only. |
| SystemProfiler | Earlier run observed arm64 and 8 GiB. VideoToolbox reported H.264/HEVC acceleration. Display and Metal data were unavailable in that process. | Snapshot the playback window’s screen, its current and potential EDR headroom, and actual output device. Refresh on route, screen, brightness/headroom and sleep/wake changes. |
| MediaAnalyzer | Reads stream-level ffprobe JSON. Missing transfer defaults to SDR, PQ alone becomes HDR10, and missing dynamic side data becomes false. | Represent transfer, static metadata, compatibility IDs, dynamic metadata and probe coverage independently. A bounded sample can establish presence. An incomplete sample leaves absence unknown. Inspect the selected main stream and exclude cover art. |
| PlaybackOptimizer | Any EDR-capable attached display influences the plan. An EL flag is treated as FEL. The HDR field can say “mapped” although generated arguments do not configure or observe that path. Audio is a fixed PCM description. | Supply a screen, selected tracks, backend build/features and audio route explicitly. Distinguish capability, requested conversion, observed behavior and fallback reason. An EL flag alone establishes neither FEL nor MEL. |
| Isolation | The CLI launches the local ffprobe executable. Its timeout and byte limits contain some failures. Helpers found under Homebrew retain the launching process’s permissions. | Add a signed, separately sandboxed analyzer before connecting folder browsing to media parsing. Limit opens to the selected object and disable secondary protocols/resources. Verify these limits in a running signed build. |

## 2. Library and playback experience

1. **Choose Folder** opens the native macOS picker. A quiet toolbar shows the collection name, search and view controls. A scrollable shelf or compact list shows local titles as soon as filenames are available. The filename supplies a display title only. Start with typographic tiles so a large folder opens without thumbnail decoding or external poster requests.
2. **Select a title** by click, tap, or keyboard selection to show its details. Hover may highlight a row. Only selection starts inspection or changes the details on the main screen. Support arrow keys, Escape, VoiceOver and Reduce Motion. Keep focus on the title as metadata arrives. Playback starts through a separate Play action.
3. **Progressive disclosure** keeps the bar readable. Its first line shows title, source format, predicted picture treatment and active audio route. Expand for resolution, frame rate, aspect, bit depth/chroma, HDR metadata, audio languages/codecs/layouts, subtitles, chapters, and precise limits of inspection.
4. **Playback** reuses the same panel for live diagnostics. Keep fullscreen, seek, audio/subtitle selection, chapters and volume accessible. If a display move, headphone disconnect or sustained frame loss changes the plan, show the old path, new path and reason.

| Illustrative selection details for one hypothetical title | What the viewer learns |
|---|---|
| Source · 2160p HEVC · Dolby Vision P7 · English TrueHD 7.1 | Container signals a base layer, EL and RPU. EL type still unknown. |
| Picture · HDR10-compatible base → SDR tone map | Example assumes a verified compatible base, a known SDR destination and a backend that supports the conversion. Detail view explains highlight compression, original aspect and cadence. Source file stays intact. |
| Sound · TrueHD 7.1 → multichannel PCM → compatible AirPods | Proposed Apple renderer receives labeled channels. Spatialization is eligible where the route supports it. Control Center owns the listening mode. Object metadata preservation needs separate evidence. |
| Before play · Predicted; during play · Observed | Replace individual fields as evidence arrives. Show “Unavailable” for renderer or device telemetry the backend cannot expose. |

## 3. Route-aware playback policy

| Input or event | Proposed behavior | Evidence required |
|---|---|---|
| SDR, PQ or HLG | Preserve source cadence, aspect and color. Choose EDR mapping for an eligible window/renderer and SDR mapping for a known SDR target. Reconsider headroom as it changes. | Source tags, active screen, renderer surface and actual color target. Confirm visual behavior with reference ramps. |
| HDR10+ or Dolby Vision | Track metadata present, delivered to renderer, applied, and output signaling separately. For P7, test MEL/FEL and BL-only paths. For P8, use compatibility ID to distinguish HDR10, HLG or SDR bases. Require a compatible DV path for P5 before recommending playback. | Reference clips plus decoder/renderer observations. Suppress unsupported claims about native HDR, dynamic signaling or certification. |
| Stereo speakers, wired headphones, USB DAC | Honor language, main mix and user track choice. Preserve a native stereo mix or downmix with known channel labels. Negotiate sample rate through the existing route. | CoreAudio actual device ID, output stream layout, supported formats and current nominal rate. |
| Compatible AirPods | Compare mpv/CoreAudio baseline with AVPlayerItem on a supported reference asset. Then feed timestamped, channel-labeled multichannel PCM from an MKV demux/decode path to AVSampleBufferAudioRenderer. Preserve stereo/binaural intent and respect Control Center. | Check channel-ID clip, route changes and available Off/Fixed/Head Tracked controls on actual headphones. App permission to spatialize is only evidence of eligibility. Ordinary channel PCM has no claim to the original Atmos objects. |
| HDMI receiver | Compare compatible multichannel PCM with original encoded audio only where the codec, backend, OS and sink can all deliver it. | Verify actual channel map. Require receiver confirmation for a passthrough claim. Treat AC-3, E-AC-3, TrueHD, DTS-HD and object extensions separately. |
| Runtime pressure | Prefer VideoToolbox if the selected stream and metadata survive decoding. Use the GPU for sampling, scaling and color. Use CPU decoding where measured gains justify the cost. Automatic balances fidelity and stability, Maximum Fidelity admits heavier verified paths, Efficiency minimizes copies and optional work. | Measure frame deadlines, dropped frames, power/thermal state, memory pressure and sync. Reduce optional scaling cost first. Use sustained thresholds, cooldown and a logged explanation. |

- Audio and video need a shared presentation clock. In the Apple experiment, use timestamped samples and AVSampleBufferRenderSynchronizer with both renderers. Test pause, seek, rate, flush, reconnect and drift. Promote the path only if it preserves video quality and audio timing across these operations.
- Track source channels, renderer input, negotiated output and listener mode independently. Bluetooth output channel count alone cannot determine which source mix to choose. Rank complete playable paths after honoring language, commentary and accessibility preferences.

## 4. Folder permissions, isolation and resource budgets

| Boundary | Design | Verification |
|---|---|---|
| Library | UI holds the read-only grant for the chosen directory. Enumerate regular MKVs in pages. Skip aliases, symlinks, packages and mount crossings by default. Offer explicit subfolder inclusion. Use a read-only security-scoped bookmark only for “Remember folder.” | Test cancellation, stale bookmark, moved folder, denied access, unplugged drive and multiple same-name files. Forget Folder closes access, cancels queued work and removes bookmark and cached entries. |
| Analyzer | UI opens a candidate relative to the authorized directory with no symlink traversal and validates the open descriptor. Pass that read-only descriptor to a private XPC service. Use seekable descriptor-backed I/O for Matroska. Bundle a pinned parser, restrict formats/protocols, and bound returned fields, CPU time, bytes sampled, result size and wall time. | Denial tests for sibling-file/network access, bounded failure on malformed/huge inputs, service crash recovery and clean cancellation. Validate signed entitlements. |
| Scheduling | Start with one cancellable probe, prioritize the stable focused tile, deduplicate requests and suspend background work during playback or memory pressure. Use file identity, size, modification time and analyzer version for cache invalidation. Cache device-dependent plans separately and invalidate them on route/display changes. | Rapid scrolling cannot spawn a process per tile. A stale result cannot update a different title. Measure with a synthetic 1,000-entry library on the 8 GiB machine. |
| Player | Run the pinned backend under explicit sandbox restrictions. Use inherited private IPC where supported, typed commands, disabled scripts/config and selected-file-only input. | Check child entitlements, crash containment, bounded restarts and teardown. Keep the source read-only through every fallback. |
| Optional guest OS | Native macOS handles interactive playback. A disposable VM can isolate parser robustness tests with one copied test fixture, limited memory/CPU, and networking and host shares disabled. Docker Desktop runs Linux containers through a VM on Mac. Use it for reproducible Linux parser tests if needed. | Compare parser results across builds. Measure EDR, CoreAudio and AirPods on the host. Consider a runtime VM only if a demonstrated isolation need justifies its memory, startup and maintenance costs. [Docker VMM](https://docs.docker.com/desktop/features/vmm/) |

## 5. Delivery order and acceptance

| Order | Deliverable | Acceptance demonstration |
|---|---|---|
| 1 | Sandboxed SwiftUI shell, folder scope and library bar using fixture metadata | Select a folder, navigate by keyboard or pointer, inspect a title, remove the folder. Scrolling remains responsive during enumeration. Mark fixture output explicitly. |
| 2 | Signed analyzer and real source metadata | One generated MKV populates the same bar from a read-only descriptor. Test missing tags, multiple tracks, HDR10+, DV P5/P7/P8, timeout and cancellation. |
| 3 | Route/display profilers and corrected planner | Move the window between screens and switch audio devices. Source metadata remains cached while predicted output updates. Headless or disconnected devices produce explicit unknowns. |
| 4 | First supervised MKV playback and live bar | Play, seek and stop a rights-cleared representative REMUX. Show observed decoder, output, drops and A/V offset wherever exposed. Compare against the same mpv build and an Apple-supported reference asset. |
| 5 | Native spatial-audio experiment and backend decision | Test labeled 5.1/7.1, stereo, binaural and available Atmos reference material on speakers and compatible AirPods. Record eligible/observed/manual evidence. Compare sync, energy and fidelity. Adopt the Apple path only for combinations that pass. |
| 6 | Adaptive HDR, stability and packaging | Compare native Metal/Apple EDR against gpu-next on the same display. Run a 30-minute steady-state test, repeated seeks, sleep/wake, output disconnect and corrupt-file recovery. Ship with pinned dependency versions, licenses, signature checks and a device-specific capability matrix. |

- **Proposed initial targets** for a local reference set: cached focus changes under 100 ms at p95, one active background analyzer, steady-state frame drops below 0.1%, absolute A/V offset under 40 ms at p95 after warm-up, and bounded memory over the soak test. Record cold start and seek recovery separately. Revisit budgets from measured data and retain test conditions with results.
- **Progress format** after each increment: a table with *Delivered*, *Verified on*, *Unknown or limited*, and *Next acceptance test*. A real-device observation always identifies the OS, backend build, display, audio route and test clip.

## 6. Design and technical references

- Kodi’s folder-source library informs navigation. IINA provides a macOS reference for mpv integration. Use an original SwiftUI presentation and review dependency licenses individually. [Kodi video library](https://kodi.wiki/view/Video_library) · [IINA](https://github.com/iina/iina)
- Apple documents spatialization for both player items and queued audio samples. The local macOS SDK declares the APIs available from macOS 11 and 12 respectively. The app can allow channel layouts and the listener controls the mode. [AVPlayerItem](https://developer.apple.com/documentation/avfoundation/avplayeritem/allowedaudiospatializationformats) · [AVSampleBufferAudioRenderer](https://developer.apple.com/documentation/avfoundation/avsamplebufferaudiorenderer/allowedaudiospatializationformats) · [AirPods listening controls](https://support.apple.com/guide/airpods/dev00eb7e0a3/web)
- Scope the folder grant to the library process and associate display decisions with the current window. [Apple App Sandbox file access](https://developer.apple.com/documentation/security/accessing-files-from-the-macos-app-sandbox) · [Apple EDR headroom](https://developer.apple.com/documentation/metal/determining-support-for-edr-values)
