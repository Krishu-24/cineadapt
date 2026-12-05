# Research notes

Research checked on 2026-11-24. Primary/official sources are preferred; project claims are treated as leads until CineAdapt verifies them.

## Recommended baseline

The most practical first backend is mpv 0.42.0 as a separate process, built with a compatible FFmpeg and libplacebo 7.387.0. mpv recommends `gpu-next`; its 0.42.0 release adds Dolby Vision Profile 7 enhancement-layer support and requires FFmpeg 6.1+ plus libplacebo 7.387.0+. libplacebo 7.387.0 adds Profile 7 FEL structures and substantial color/HDR changes. These features remain experimentally unverified on this Mac.

- [mpv 0.42.0 release](https://github.com/mpv-player/mpv/releases/tag/v0.42.0)
- [mpv video output manual (`gpu-next`)](https://github.com/mpv-player/mpv/blob/master/DOCS/man/vo.rst)
- [mpv video filter metadata/FEL controls](https://github.com/mpv-player/mpv/blob/master/DOCS/man/vf.rst)
- [libplacebo 7.387.0 release](https://github.com/haasn/libplacebo/releases/tag/v7.387.0)
- [libplacebo color/HDR metadata API](https://github.com/haasn/libplacebo/blob/master/src/include/libplacebo/colorspace.h)

## macOS HDR and EDR

Apple says potential EDR capability and current EDR availability are different values. Current headroom changes with brightness and other conditions, and display-change notifications must trigger reevaluation. A custom Metal path requires an extended linear color space, EDR enabled on the layer, and a floating-point pixel format; values must be mapped to current headroom.

- [Apple: determining support for EDR values](https://developer.apple.com/documentation/metal/determining-support-for-edr-values)
- [Apple: performing your own tone mapping](https://developer.apple.com/documentation/metal/performing-your-own-tone-mapping)
- [WWDC21: Explore HDR rendering with EDR](https://developer.apple.com/videos/play/wwdc2021/10161/)
- [Apple: `maximumExtendedDynamicRangeColorComponentValue`](https://developer.apple.com/documentation/appkit/nsscreen/maximumextendeddynamicrangecolorcomponentvalue)

VideoToolbox's `VTIsHardwareDecodeSupported` is appropriate for codec-level hardware availability. It does not prove support for every profile, level, bit depth, chroma layout, metadata side channel, or zero-copy rendering path.

- [Apple: `VTIsHardwareDecodeSupported`](https://developer.apple.com/documentation/videotoolbox/vtishardwaredecodesupported(_:))

## HDR10+ and Dolby Vision limits

libplacebo models HDR10+ and Dolby Vision metadata. mpv can use dynamic metadata while mapping, and current Profile 7 support can combine an enhancement layer. None of that means an attached television receives native HDR10+ or Dolby Vision signaling. mpv's own manual warns that colorspace hints do not transmit complete HDR10+/Dolby Vision metadata and that platform/compositor behavior varies. On macOS, EDR mapping is the honest initial description.

Apple's current media documentation discusses Dolby Vision in Apple-supported container/streaming workflows; it does not establish full MKV Profile 7 FEL playback. Do not transpose HLS/AVFoundation support claims onto Matroska.

- [Apple: incorporating HDR video with Dolby Vision](https://developer.apple.com/av-foundation/Incorporating-HDR-video-with-Dolby-Vision-into-your-apps.pdf)
- [mpv stable manual](https://mpv.io/manual/stable/)
- [`dovi_tool` / `libdovi`](https://github.com/quietvoid/dovi_tool) — useful MIT-licensed diagnostic/reference code; not needed in the first milestone.

## Comparable open-source applications

- [IINA](https://github.com/iina/iina) proves the viability of a native Swift macOS UI around mpv/libmpv. Its controller and packaging are useful architectural references, but code must not be copied without license review.
- [MPVKit](https://github.com/zinoio/MPVKit) explores Swift bindings and Metal EDR/libmpv pipelines. It is a comparison target, not an initial dependency.
- [Swiftfin player architecture](https://github.com/jellyfin/Swiftfin/blob/main/Documentation/players.md) shows the operational value of interchangeable AVPlayer and mpv engines.
- [mpv libmpv embedding guide](https://github.com/mpv-player/mpv/blob/master/DOCS/man/libmpv.rst) confirms libmpv as the intended embedded API, which remains a later option.

## Security findings

Apple's App Sandbox should restrict the GUI to files the person explicitly selects, using read-only access and balanced security-scope lifetimes. XPC gives parser crash containment and a separate, more restrictive sandbox. Apple explicitly recommends XPC for stability and privilege separation with untrusted data.

mpv warns that JSON IPC has no authentication or encryption and exposes commands such as `run`; it is not a secure protocol. Therefore CineAdapt must use a private local endpoint, typed command allowlists, and process ownership checks. A public socket in `/tmp` is unacceptable.

- [Apple: accessing files from App Sandbox](https://developer.apple.com/documentation/security/accessing-files-from-the-macos-app-sandbox)
- [Apple: App Sandbox](https://developer.apple.com/documentation/security/app-sandbox)
- [Apple: XPC services, stability and privilege separation](https://developer.apple.com/library/archive/documentation/MacOSX/Conceptual/BPSystemStartup/Chapters/CreatingXPCServices.html)
- [mpv JSON IPC warning](https://github.com/mpv-player/mpv/blob/master/DOCS/man/ipc.rst)
- [mpv configuration warning](https://github.com/mpv-player/mpv/blob/master/DOCS/man/options.rst)

## Licensing

mpv is GPLv2+ by default and can be built in an LGPLv2.1+ mode with important caveats; linked FFmpeg and optional libraries affect the result. An external process reduces code coupling but does not remove redistribution obligations if bundled. Before distributing, freeze the complete build graph, preserve licenses/source offers as required, produce an SBOM, and obtain legal review for the intended distribution model.

- [mpv copyright and licensing modes](https://github.com/mpv-player/mpv/blob/master/Copyright)
- [FFmpeg legal information](https://ffmpeg.org/legal.html)

## Live AirPods orientation with TrueHD objects

Checked on 2026-11-28.

- Apple's AVAudioEnvironmentNode can apply compatible AirPods orientation through Head Pose on macOS 15 and later. AUSpatialMixer and PHASE also expose Head Pose interfaces. Prefer having Apple's renderer consume the orientation directly. Reading the sensors through Core Motion instead would require an app motion-use declaration and would expose motion samples to app code. [Head Pose capability](https://developer.apple.com/documentation/bundleresources/entitlements/com.apple.developer.coremotion.head-pose) · [AVAudioEnvironmentNode](https://developer.apple.com/documentation/avfaudio/avaudioenvironmentnode/islistenerheadtrackingenabled) · [Headphone Motion Manager](https://developer.apple.com/documentation/coremotion/cmheadphonemotionmanager)
- On macOS 27.2.1, the local ad hoc signed, sandbox-only control launched. The otherwise identical app claiming Head Pose was terminated at launch. Apple Mobile File Integrity logged error -424 for a restricted entitlement on ad hoc signed code. The control could set and read the mixer flag, so a true readback provides no evidence of live motion. A properly provisioned test build and a connected AirPods run are required. [Apple's provisioning profile guide](https://developer.apple.com/documentation/technotes/tn3125-inside-code-signing-provisioning-profiles)
- The current signed UI and streaming helper lack the Head Pose entitlement. The helper renders objects ahead of playback in an offline engine and sends stereo PCM to the sample-buffer renderer. By then the original object signals and positions are already combined, so enabling head tracking on the stereo renderer cannot provide live per-object orientation. [Apple's offline rendering model](https://developer.apple.com/documentation/avfaudio/performing-offline-audio-processing)
- Apple's platform APAC encoder accepts channel-based audio and Ambisonics up to third order. Those inputs would require remapping the TrueHD scene and re-encoding. The platform encoder does not provide a verified handoff for the original separate TrueHD objects. [Apple Positional Audio Codec specification](https://developer.apple.com/av-foundation/Apple-Positional-Audio-Codec.pdf)
- For a live prototype, keep TrueHD decoding in the existing read-only sandbox and move only bounded, validated PCM lanes and timed positions into the render graph. Keep objects independent through output-time mixing. Verify entitlement and route eligibility, Bluetooth delay, seek and pause behavior, A/V synchronization, underrun recovery and return to the Fixed object renderer. Keep motion data within Apple's renderer and require no personalized-profile access.

## Open experiments

1. Compare mpv `gpu-next` EDR behavior against AVPlayer/Apple reference clips and measured test patterns.
2. Determine whether VideoToolbox preserves the required RPU/EL data in the chosen mpv build.
3. Measure Profile 7 FEL software/GPU cost and fallback thresholds on multiple Macs.
4. Verify whether external HDR displays receive HDR signaling or an EDR-composited signal; label the path exactly.
5. Probe actual CoreAudio formats for each route; do not assume HDMI encoded passthrough.
