# CineAdapt for iPadOS

The iPad target shares the desktop MKV reader, sample-buffer playback engine, adaptive buffering, format lookup and playback path. It targets arm64 iPadOS 26 or later. A signed run on a physical iPad is required to verify extension launch, renderer output and device behavior.

## Playback features

| Area | iPad port |
|---|---|
| Files and library | Pick one MKV, MP4, or MOV, or select a folder of MKVs. The library filters titles, pins details and shows the estimated source-to-device path. Files drag and drop uses the same file-selection checks. |
| MKV transport | The shared engine plays supported H.264 and HEVC tracks with read-ahead, bounded buffering, ±10-second jumps and seeking. It preserves picture aspect ratio and offers touch controls, an immersive view and external keyboard shortcuts. |
| Picture | HEVC Main 10 with applicable HDR10 and HDR10+ metadata, an HDR10 base option and VideoToolbox BT.709 SDR conversion use the shared playback path. The native Dolby Vision Profile 8.1 route is gated on iPadOS 27 or later. Its compatible HDR10 base is available on earlier versions. [Apple’s 2026 HDR capabilities](https://developer.apple.com/streaming/Whats-new-in-HLS-2026.pdf) |
| Sound | For eligible 48 kHz Dolby Digital Plus tracks, the reader sends the original compressed packets and validated JOC signaling to iPadOS when the system reports a decoder. The compatible fallback is channel PCM. On eligible built-in speaker or stereo Bluetooth routes, the bundled TrueHD decoder hands the decoded Atmos bed and object positions to Apple’s Fixed renderer automatically. AirPods users can choose the channel PCM override for iPadOS multichannel Spatial Audio. The app reports the active handoff separately from physical Atmos output. [Apple’s Spatial Audio route documentation](https://developer.apple.com/documentation/avfaudio/avaudiosessionportdescription/isspatialaudioenabled) |
| Advanced playback | Audio track changes, embedded SubRip, chapters, HDR/SDR selection, audio-format lookup, and renderer metrics use the same engine and controls as on desktop. The live playback path displays what was submitted to the system. |
| Native MP4/MOV | Compatible files use AVPlayer with external media references forbidden. [Apple’s media-reference restrictions](https://developer.apple.com/documentation/avfoundation/avassetreferencerestrictions) |

The external keyboard uses **Space** for play and pause, **← / →** for a 10-second jump, and **1–4** for forward jumps of 3 seconds, 10 seconds, 1 minute and 5 minutes. Hold **Shift** with a number to go backward. Tap the picture to reveal controls in immersive playback. The desktop converter-based short-preview workflow remains specific to macOS.

## Sandbox boundary

The app receives explicit Files access and opens a read-only descriptor. Its bundled **MatroskaReader** ExtensionFoundation extension runs in a separate process. Only this process links the pinned FFmpeg subset. The extension receives a descriptor through XPC. The host resolves only its own bundled extension, with no app group or network entitlement. Reader callbacks reject secondary paths and URLs. Header inspection, demuxing, audio decoding and the reader watchdog stay in the extension. The app validates messages, caps pending samples and reports interruption or timeout. Selected scopes and library metadata are session-only. [Apple’s app extension documentation](https://developer.apple.com/documentation/extensionfoundation/adding-support-for-app-extensions-to-your-app)

## Build the private IPA

From the repository root, after Xcode has completed setup:

```sh
/bin/bash iPadOS/build-ipa.sh
```

The script checks the pinned FFmpeg archive under `CineAdaptBuild/ffmpeg-source`, cross-compiles the reader offline, then builds and verifies the arm64 app and nested extension. The signed Mac app and source files remain in their own build paths. The unsigned IPA is replaced only after both components pass package checks. The archive is `CineAdaptBuild/iPadOS/CineAdapt-iPad-unsigned.ipa`. Remove `CineAdaptBuild/iPadOS` for a clean iPad build. The pinned source archive and desktop artifacts can be retained.

The TrueHD object renderer uses the existing reviewed project-local Rust 1.95.0 decoder cache. The iPad device build uses `aarch64-apple-ios`, and the arm64 Simulator build uses `aarch64-apple-ios-sim`. The approved standard-library archives were checked against Rust’s official release manifest before extracting the static build files. The reader build runs Cargo locked, offline and sandboxed. If the cache is absent, the package keeps the TrueHD channel PCM path. To reclaim iPad-only Rust space, remove those two target directories under `toolchain/lib/rustlib` and `target` in `CineAdaptBuild/truehd-check.tijMna`. The macOS target directories can be retained.

| Rust target | Verified archive SHA-256 |
|---|---|
| `aarch64-apple-ios` | `6fcc42d8dbba4910a128ffa32d62a730339a7e3882a90341a881f2edf66ff55a` |
| `aarch64-apple-ios-sim` | `4bfe5b0c74c10d121a8ac60f1833c7714b963f9130f6256ca313d94405267deb` |

The unsigned IPA requires signing for the iPad. The recommended path for your own device is Xcode, which signs and installs both the app and its extension.

For a local signing team that stays outside Git, create `iPadOS/Signing.local.xcconfig` with `DEVELOPMENT_TEAM = YOUR_TEAM_ID`. Both targets inherit it. For automated device builds, Xcode also accepts the team as a command-line build setting.

| Step | On your devices |
|---|---|
| 1 | Open `CineAdapt-iPad.xcodeproj` and sign in to your Apple Account in **Xcode → Settings → Apple Accounts**. A free Personal Team can install a local development build. Free provisioning profiles expire after seven days. [Apple’s Personal Team limits](https://developer.apple.com/help/account/basics/about-your-developer-account/) |
| 2 | Select the same signing team and **Automatically manage signing** for **CineAdapt-iPad** and **MatroskaReader**. Keep the app ID, reader ID and the extension-point host binding consistent when changing identifiers. |
| 3 | Connect the unlocked iPad by USB-C, accept the trust prompts and enable **Developer Mode** on the iPad. Select the iPad in the **CineAdapt-iPad** scheme and press **⌘R**. [Apple’s device setup](https://developer.apple.com/documentation/xcode/enabling-developer-mode-on-a-device) |
| 4 | To export a signed standalone IPA with an eligible team, use **Product → Archive**, then **Distribute App → Debugging** in Organizer. Install the exported IPA on the registered iPad. [Apple’s IPA export guide](https://developer.apple.com/documentation/xcode/distributing-your-app-to-registered-devices/) |

## Check on the M5 iPad Pro

| Test | Expected evidence |
|---|---|
| Small H.264 + FLAC MKV and truncated input | Valid file opens and seeks. Malformed input gives a recoverable message. The player can open the valid file again after a reader failure. |
| UHD HDR10, HDR10+ and applicable Dolby Vision 8.1 | The requested route and any fallback are reported. Confirm OLED presentation on the device, including automatic HDR to SDR switching and dark-scene detail. |
| Dolby Digital Plus 5.1 or JOC | Confirm the original compressed stream is submitted and playback resumes after seeking. Listen for Atmos and Head Tracked on a genuine JOC track with connected AirPods. |
| TrueHD Atmos object render | Verify the Fixed object route is selected automatically on built-in speakers or stereo Bluetooth. Disable it to confirm channel PCM playback. Check lip sync, route changes and restore the object render. Live head tracking of decoded TrueHD objects requires a separate capability and implementation. |
| Surround PCM with speakers and AirPods | Track and layout submitted to AVFoundation are accurate. Confirm Fixed and Head Tracked listening in Control Center while playing and during route changes. |
| 3–3½-hour movie on local storage or USB-C SSD | Early and late seeks work without copying the movie. Observe rebuffers, seek refill, frame drops and thermal behavior. Disconnect and reconnect the source drive during a short fixture test first. [Apple’s external storage guide](https://support.apple.com/guide/ipad/external-storage-devices-ipad75b7b23f/ipados) |
