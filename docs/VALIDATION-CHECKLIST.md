# CineAdapt validation checklist

Use the locally built `CineAdaptBuild/CineAdapt.app` from a macOS login session. Quit any earlier instance before opening this bundle. Open a folder through CineAdapt and use local MKVs you already have permission to play.

| Order | Check | What to do | Passing result |
|---|---|---|---|
| 1 | Library and fullscreen | Choose a folder, then try dropping the same folder from Finder. Filter, hover, pin and select a title. Play it, enter fullscreen, resize or exit, and resume. | The folder loads, the paths follow the expected title, and the transparent controls preserve proportions and playback position. |
| 2 | Seeking on a complete movie | Open a complete high-bitrate 4K MKV. Open **Advanced Playback → Playback Diagnostics**, then seek near 10%, 50%, 90%, back near the start, and to a chapter. Try several fast seeks in a row. | Playback resumes at the final requested spot. The timeline covers the full movie and the diagnostics show the delay to refill after a seek. |
| 3 | End-to-end reliability | Watch a 3–3½-hour local movie through the credits. During the run, pause and resume. Optionally repeat on an external drive or after normal sleep/wake. | Playback stays responsive and audio stays in sync. Record any stall, visible frame drop, wrong resume time, or sync issue. Record diagnostics before and after the problem when practical. |
| 4 | AirPods and route changes | Stream a compatible DTS-HD MA or TrueHD multichannel track in **Play MKV**. Check **Fixed** and **Head Tracked** in Control Centre while listening, then switch to speakers and back. | macOS offers the expected spatial mode, head movement changes the audible sound field in Head Tracked mode, and playback recovers on the new route. |
| 5 | Display HDR | Use short known HDR10, HDR10+ and Dolby Vision 8.1 samples on an HDR display. Compare Automatic, HDR10 Base where offered, and SDR (Tone Mapped). If a calibrated meter is available, record near-black and highlight levels from a reference pattern. | The app reports the requested path, scene changes and near-black steps behave as expected, and no unintended output switch or stall occurs. Treat measurements from the display as separate from decoded-buffer checks. |
| 6 | Other devices and missing formats | If available, use an older supported macOS Mac, a different output device, or a local MKV with a required PGS/ASS track, HLG or another Dolby Vision profile. | Record which app or helper starts and which feature you need. Note the format genuinely identified by the file or app. Unsupported features are still development work. |

For any failure, record macOS version, display or audio route, video/HDR format, audio codec, timestamp, what you did, and the diagnostics if relevant. A timestamp and format summary are enough to start. Keep full media paths, movie files and diagnostics containing personal information out of shared reports.

## Automated checks

- `make validate` runs the generated signed tests on the native app, including a malformed descriptor followed by a valid open, repeated seeks, a partial MKV, the sparse 100 GB offset, HDR, subtitles, chapters and multichannel audio.
- `swift test` runs the standalone CLI parser and planning tests, including helper output limits and timeouts.
- `make check-stream-audio-references` checks existing checksum-verified DTS-HD and TrueHD samples when they are present in `CineAdaptBuild`. It requires no downloading during the test.
- Playback **Diagnostics**, available under **Advanced Playback**, reports app-observed rebuffers, time to refill for the latest seek, and renderer-reported frame drops when macOS supplies metrics. It also reports whether Low Power Mode, thermal pressure or memory pressure is reducing background playback work. These readings are held in the current player session. They do not measure physical display output or A/V offset.


## Feature gaps to prioritize

| Area | Current gap |
|---|---|
| Playback QA | Complete high-bitrate UHD playback, sleep/wake, drive failures, active-output changes and combined app/helper resource limits need device runs. |
| HDR | Physical HDR10, HDR10+ and Dolby Vision 8.1 presentation need reference measurements. HLG and additional Dolby Vision profiles need separate implementation and fixtures. |
| Audio | TrueHD and DTS-HD supply multichannel PCM. Encoded Atmos and DTS:X output needs a verified route and implementation. |
| Subtitles | Embedded SubRip is available. PGS from Blu-ray, styled ASS/SSA, and external subtitle files need individually reviewed support. |
| Library | Folder selection, filtering, hover and pin are available. Finder drag-and-drop needs an interactive pass. Poster browsing and remembered collections need scope and retention decisions before implementation. |
| Distribution | The development bundle is locally signed. Universal builds contain both CPU architectures. Physical Intel and older macOS playback, dependency notices, release signing and notarization remain open. |

The universal build can be checked with `lipo -archs` and `codesign --verify --deep --strict`. Running the Intel executable under Rosetta checks the translated build and service wiring. Native Intel decoding and display behavior still need an Intel Mac.

- For intermittent video stutter, inspect **Advanced Playback → Playback Diagnostics** during uninterrupted playback. The renderer drop count is cumulative. Check how much it changes over a steady segment and record the rebuffer count separately. Compare fullscreen with the controls hidden to windowed playback at the same position and picture setting.

- On macOS, HDR10 Base can present full-resolution, hardware-decoded 10-bit PQ frames. The HDR10 reference check verifies the pixel values and static mastering and light-level metadata that reach the renderer. Check steady-state frame drops on the physical display as well. Automatic retains the selected HDR format during performance drops. Advanced Playback reports compatibility fallbacks when dynamic metadata fails validation or the system renderer rejects the format.

## On-screen playback check

From the project root, use a selected, complete UHD MKV in a macOS login session with the display unlocked. The check briefly opens a muted, screen-sized window and measures renderer drops and rebuffers over ten seconds after the seek settles. It fails if the chosen format is unavailable, any measured frame drops, or the renderer loses its visible window. Also run a native fullscreen check with the normal player controls to cover the full UI path.

```sh
CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt \
  --check-movie-display hdr10 1410 3 < "$selected_movie"
```

Use `hdr10` for an HDR10 base presentation or `dolby-vision` for a valid Profile 8.1 source on supported macOS. The number following the mode is the seek time in seconds. The optional final number is the one-based audio track number displayed in CineAdapt. Record the result alongside automated buffered-frame checks before claiming smooth presentation on a physical output.

On Nov 27, 2026, a ten-second visible check at 23:30 on the development MacBook Air exercised a selected 3840 × 2076 Dolby Vision 8.1 MKV from an external SSD with its TrueHD track selected. HDR10 Base recorded 0 of 241 dropped frames and 0 rebuffers. The earlier, combined Dolby Vision decode and display path supplied its RPU to the renderer and recorded 17 of 242 dropped frames and 0 rebuffers. The new, separate hardware decode path retained the RPU on its 10-bit PQ frames and recorded 0 of 240 drops and 0 rebuffers in each of two ten-second checks at 23:30 and 2:35:00. HDR10 Base recorded 0 of 240 drops after the later seek. The signed renderer fixture switched from Dolby Vision to HDR10 Base and SDR, then returned to Dolby Vision with its RPU. The check measures delivery to the system renderer and frame timing. Panel tone mapping and physical audio output require separate verification.

## Dolby Vision Profile 7

- On macOS 27.2.1 (Apple Silicon), an App Sandbox VideoToolbox probe decoded the generated HDR10 and Profile 8.1 controls in hardware and returned a 120-byte Dolby RPU for 8.1. With a synthetic Profile 7 configuration, wrapped HEVC slice and residual-enabled RPU, session creation returned `kVTVideoDecoderUnsupportedDataFormatErr` for the Dolby Vision `dvh1` and compatible `hvc1` forms. The `dvhe` form returned `kVTCouldNotFindVideoDecoderErr`. The same formats returned the same errors with a real UHD FEL sample and its original Matroska codec configuration, including the enhancement configuration. VideoToolbox hardware-decoded the 3840 × 2160 base and 1920 × 1080 enhancement frame when submitted as separate HEVC streams. CineAdapt now combines those aligned streams with Metal and attaches display-management metadata. Physical Dolby Vision display management remains unverified.
- `make check-stream-dolby7` uses a separate generated MKV to exercise the signed app and reader. Playback starts automatically on the supported base, even when the previous picture mode requested Dolby Vision. It submits 24 fps hardware-decoded 10-bit PQ frames with the original test patches and static mastering and light-level data. The fixture covers wrapped enhancement-unit removal, rejection of incompatible base signaling, switching to BT.709 SDR, seeking, and return to HDR10 Base.
- A user-selected Profile 7 MKV from an external SSD started in hardware HDR10 Base at 3840 × 2160 and 24000/1001 fps. The 35-track source exposed a demux limit and a timestamp issue on its laced TrueHD track. The reader now accepts up to 64 tracks and derives missing TrueHD access-unit times only within the same timestamped Matroska block. The test suite uses a generated TrueHD lace with audio track indices above 31.
- The signed `--check-profile7` verifies reconstructed residuals, 10-bit PQ surfaces with display metadata, source cadence and no rebuffers over short segments at startup and two late seeks on the selected UHD FEL MKV. The app validates matched layer picture order and falls back to HDR10 Base on a reconstruction failure. The `profile7` on-screen mode above can measure renderer drops separately. Long-duration playback, separate-layer MKVs and physical panel handling are validation gaps.

## Source cadence and TrueHD object extraction

- The signed universal build passed the 23.976 and 59.94 fps HEVC fixtures. The checks compared exact rational frame rates and presentation timestamps across keyframes. The visible ten-second windows recorded 240 and 602 frames respectively, with zero drops and zero rebuffers. The nominal source FPS shown in Advanced Playback is a container estimate. Frames keep their original media timestamps, including for sources with variable timing. Physical Intel and older macOS playback remain unverified.
- The separate upstream TrueHD probe recovered 24-bit PCM and object position records in three references and a short sample from a user-selected movie. Its 16-channel bed-only fixture matched the source PCM digest. The probe rejected truncated, empty and oversized input and a 192 kHz track without an object presentation. The selected movie sample contained seek preroll and was deleted after testing.
- The probe exercises object extraction and data bounds. The app uses channel PCM or its sandboxed object renderer, depending on the track and output route.
- To repeat the reference checks with the generated macOS probe cache, run `python3 Experimental/ObjectAudio/check-truehd-probe.py CineAdaptBuild/truehd-check.tijMna`. The toolchain and probe are in the generated directory and are removed by `make clean`.

## Object rendering and audio route evidence

- The signed app's read-only route check identified MacBook Air Speakers, internal audio, two device channels, and a 44.1 kHz device rate. The app shows the connection type and can read driver-advertised encoded formats on HDMI, DisplayPort and USB. An advertisement alone provides evidence of a driver capability. Actual encoded delivery needs a receiver test.
- The offline Apple spatial-renderer test moved a timed source from left to right with both the built-in speaker and headphone profiles. A second check verified that a labelled PCM bed contributes alongside the object output. The verified TrueHD reference supplied one labelled bed lane and 11 object lanes to the built-in speaker profile for 4,099 frames after initial pose synchronization.
- The native offline engine returned only front-pair energy for the 7.1 rear-object test on this machine. CineAdapt's experimental 7.1 mapping kept the unaffected front bed samples exact and carried the rear object into the rear channels. This fallback uses a horizontal 7.1 speaker layout.
- The offline headphone check held a source stationary and applied equal and opposite synthetic listener turns at a non-block-aligned sample frame. Both ears received identical pre-turn samples in the two runs and post-turn energy shifted in opposite directions. No physical output or motion sensors were used. Live head tracking and encoded receiver delivery require separate evidence.
- Run `make check-object-spatial` for the synthetic checks in a macOS login session with Apple's Audio Unit registry available. Set `CINEADAPT_TRUEHD_PROBE=CineAdaptBuild/truehd-check.tijMna` for the additional sandboxed decode-to-render reference check with the generated probe.

## Live TrueHD speaker mode

- In the signed app, select a compatible TrueHD Atmos track on confirmed built-in speakers and verify **Advanced Playback → Render objects on Mac speakers** enables automatically. Disable it and confirm channel PCM survives a route change. The stream helper renders at 48 kHz and sends two-channel Float32 PCM with sample timestamps on the video clock.
- Muted playback on the development Mac verified distinct stereo samples and advancing playback after forward and backward seeks on the selected UHD movie at 23:30 and 2:35:00 and on a separate TrueHD reference MKV. Returning to channel PCM passed on both files.
- With the object mode active, the visible Dolby Vision check at 23:30 reported 240 frames, zero drops, and zero rebuffers over ten seconds. The native Dolby Vision path stayed active throughout the check.
- The signed bundle contains separate Apple Silicon and Intel decoder slices. Live tests used Apple Silicon. Physical speaker listening, physical Intel testing, physical headphone listening and encoded receiver output remain separate checks.
- The muted developer checks read a user-selected regular file from stdin. Use `--check-speaker-playback 1410 3` to cover the seek and channel-PCM switch, or `--check-movie-display dolby-vision 1410 3 speaker-objects` to check the visible picture with speaker rendering active.


## Fixed TrueHD objects on Bluetooth headphones

- On a stereo Bluetooth route, select a supported 48 kHz TrueHD Atmos track in **Play MKV** and verify **Advanced Playback → Render headphone objects (Fixed)** enables automatically. Apple’s headphone renderer receives the decoded bed and positioned objects. The playback renderer receives the resulting stereo float PCM. System spatialization of that stereo stream is disabled to avoid rendering it twice.
- Turning the option off restores channel PCM, which remains eligible for macOS Fixed and Head Tracked Spatial Audio. The manual headphone override survives route changes within the movie session. Opening another movie restores automatic object rendering when eligible. A decoder or renderer failure falls back to channel PCM with a diagnostic.
- The bounded muted `--check-speaker-playback` check exercises both object outputs, route transitions and the PCM override. The signed universal app verified automatic Fixed rendering and the persistent session override with the selected Dune UHD MKV, TrueHD track 3, and a starting seek at 23:30. The headphone route is simulated in this check. Separately verify physical playback and A/V sync on the connected AirPods. Apple’s live head-pose capability is a separate integration. [Apple’s Head Pose entitlement](https://developer.apple.com/documentation/bundleresources/entitlements/com.apple.developer.coremotion.head-pose)


## AirPods Head Pose signing check

- On macOS 27.2.1, two offline test bundles contained the same mixer probe and enabled App Sandbox. The ad hoc signed control launched and returned true from the mixer setting. The other bundle added only Apple's Head Pose entitlement and was terminated at launch with AMFI error -424. Code-signature verification succeeded for both bundles before execution. The runtime signing decision prevents measuring AirPods motion with the current local signing setup.
- The active output during this check was MacBook Air Speakers. The probe did not start audio output or measure motion. Resume with a signing identity and provisioning profile that authorize Head Pose for the separate test bundle, then verify with actual AirPods.


## Native Dolby Digital Plus handoff

- A sandboxed, muted probe verified that Apple decoded a generated 48 kHz Dolby Digital Plus reference into six PCM channels. Apple's sample-buffer renderer accepted the original compressed packets both with the MP4 dec3 description and with a raw format description.
- The signed universal app automatically passed the original Dolby Digital Plus packets to macOS for a default-track fixture. The regular codec fixture verified track changes and chapter seeking with E-AC-3 selected. The codec check verifies compressed E-AC-3 and its dec3 description after a seek, then exercises the channel PCM fallback on a simulated rejection. The signed TrueHD and DTS-family PCM reference checks still pass.
- The native route requires a macOS E-AC-3 decoder, a seekable complete file and supported 48 kHz independent syncframes. It passes unmodified audio with validated JOC signaling when found in the admitted configuration and falls back to channel PCM for unsupported packets or rejection. Verification used a channel-only Dolby Digital Plus fixture. Validate a genuine JOC track and actual Atmos or head tracking on AirPods separately.
