# Capability matrix

## Windows target — 5 December 2026

The new native Windows broker and isolated mpv backend are separate from the Apple implementation below. Short local checks reported D3D11VA for H.264 and P010 HEVC Main 10, GPU rendering, WASAPI submission, six-codec channel PCM, track switching, embedded subtitle/chapter selection and late seeking. Visible playback/fullscreen was checked with a generated pattern. The current display reports 1920 × 1200, 8 bits per color and inactive PQ HDR; the Realtek default mix is stereo at 48 kHz. Physical output and long UHD movies remain unverified.

A separately built Windows TrueHD object bridge passed positioned references and input rejection checks. A software stereo object renderer (bed fold, constant-power pan, parametric headphone delay) is built on top and verified against synthetic blocks and the decoded fixtures; it is not connected to playback, and the fixtures are near-silent, so audible quality is unverified. Profile 7 FEL reconstruction is not ported. See the [Windows parity matrix](../Windows/README.md#feature-parity-status) for implemented, theoretical and pending paths; no Mac verification result transfers automatically to Windows.

The library and compact playback controls now follow the Mac design using WPF. Native endpoint/display/power notifications and adaptive bounded caching are implemented. The Windows notification registration/release check passed. A generated 3½-hour sparse MKV passed seeking beyond the 100 GB offset and back near the start, with about 17 MiB physically allocated. This is not a sustained UHD or full-length soak result. Decoder-reported TrueHD Atmos profiles are labeled as source evidence separately from PCM delivery.

## Apple targets

Status meanings: **implemented** means code exists; **verified** means observed on a named setup with diagnostics; **theoretical** is an upstream/API claim only.

| Capability | Theoretical basis | Implemented | Verified | Notes |
|---|---|---:|---:|---|
| CPU architecture / RAM / OS | Foundation + `uname` | Yes | Yes, development checks | arm64, 8 GiB, baseline macOS 26.5 and Dolby Vision checks on 27.2.1 |
| Metal device snapshot | Metal | Yes | No | Restricted process returned no device; correctly unavailable |
| Display pixels / physical size / refresh | AppKit/CoreGraphics | Yes | No | GUI-context run still required |
| Current/potential/reference EDR headroom | `NSScreen` | Yes | No | Dynamic; never infer from model name |
| H.264/HEVC hardware-decode query | VideoToolbox | Yes | Yes, API-reported | Codec-level only; profile path unverified |
| VP9/AV1 hardware-decode query | VideoToolbox | Yes | Yes, API-reported false | Result is host/API-specific |
| MKV container/stream analysis | ffprobe | Yes | Fixture-tested | Real REMUX corpus pending |
| Bit depth/chroma/color tags | ffprobe | Yes | Fixture-tested | Missing tags remain unknown |
| HDR10 static metadata | ffprobe and native Core Media | Yes | Fixture-tested | Mastering display and content light data reached the format description |
| HDR10 10-bit PQ decode | VideoToolbox and AVFoundation | Yes | Hardware-decoded fixture | Physical HDR display output pending |
| HDR10-to-SDR streaming | VideoToolbox pixel transfer | Yes | Four converted luma patches and seek verified | 8-bit BT.709 buffers queued to Apple renderer. UHD throughput pending. |
| HDR10+ metadata delivery | Sandboxed HEVC/Matroska reader and Core Media sample attachments | Yes | Exact in-band and Matroska fixture payloads checked | Physical dynamic tone mapping pending. SDR uses the HDR10 base. |
| Dolby Vision profile/RPU/BL/EL detection | ffprobe | Yes | Fixture-tested | Marketing filenames are ignored |
| Dolby Vision Profile 8.1 native decode | Sandboxed RPU validation, Core Media and VideoToolbox | Yes | Hardware fixture on macOS 27.2.1 returned Dolby Vision metadata | Single-layer uncompressed RPU case. Physical output pending. |
| Dolby Vision Profile 8.1 HDR10 and SDR base | Bounded HEVC demux and VideoToolbox | Yes | Signed CRC rejection, base decode and SDR seek checked | Independent of native Dolby Vision output |
| Dolby Vision Profile 7 HDR10 Base | Sandboxed HEVC demux and VideoToolbox | Yes | Signed single-track fixture retained 10-bit PQ patches, 24 fps and static HDR10 metadata | Automatic HDR10 Base or SDR, with the active path shown in the player controls. Short read-only 3840 × 2160 playback verified on a user-selected MKV. |
| Dolby Vision Profile 7 FEL render | Matched dual HEVC hardware decode and Metal reconstruction | Yes | Signed sample checks on M2 and macOS 27.2.1 | Single-track, aligned UHD layers at up to 30 fps. Internal 12-bit reconstruction, dithered 10-bit PQ and display metadata sent to macOS. Physical metadata consumption remains unverified. |
| HDR10 presentation requested from macOS | AVSampleBufferDisplayLayer and NSScreen EDR | Yes | Output selection fixture-tested | Physical luminance and color accuracy pending |
| Hardware/software decode selection | optimizer | Yes | Unit-tested | Runtime fallback telemetry pending |
| Scaling-mode selection | optimizer | Yes | Unit-tested | Visual/throughput validation pending |
| Audio stream analysis | ffprobe | Yes | Fixture-tested | TrueHD parsed in fixture |
| Multichannel PCM preview | AVFoundation | Yes | Bundled 5.1 confirmed with AirPods Pro 3 | User observed Spatial Audio and audible head tracking on AAC and MKV-derived PCM fixtures |
| Selected MKV conversion preview | Sandboxed XPC + static FFmpeg + AVFoundation | Yes | Signed fixture tests and user confirmation | Bounded 30-second H.264 and FLAC preview |
| Native MKV streaming | Sandboxed XPC + AVFoundation sample buffers | Yes | Signed H.264 and HEVC Main 10 fixtures | VideoToolbox hardware-decode probe verified a short HEVC frame. UHD performance and real multi-hour soak are pending. |
| Streamed multichannel PCM and track switching | AVFoundation audio renderer | Yes | Muted tests resumed on stereo AAC, 7.1 FLAC and 5.1 E-AC-3 after default 5.1 AC-3 | Live output mode and route changes pending |
| Embedded subtitles and chapters | Matroska + plain text overlay | Yes | Signed fixture tested SubRip selection, two named chapters and cue timing | Bitmap subtitles and styling pending |
| Native Dolby Digital Plus (E-AC-3) | Sandboxed frame validation + AVSampleBufferAudioRenderer | Yes | Muted 48 kHz 5.1 generated fixture on macOS 27.2.1 | Preserves original compressed packets. Eligible single independent syncframes carry a dec3 description. Physical JOC/Atmos and head tracking remain unverified. |
| TrueHD channel PCM | Sandbox FFmpeg TrueHD + AVFoundation | Yes | Sample-exact 5.1, 7.1 Atmos-source PCM, seek and corruption fixtures | Atmos source evidence and actual playback mode are distinct |
| TrueHD object rendering | Sandboxed object extraction + Apple's spatial mixer | Yes | Both renders verified in muted playback on a selected MKV. Headphone positioning checked in memory. | Built-in speakers use objects automatically. Eligible stereo Bluetooth defaults to Fixed headphone rendering. The Head Tracked mode is available through the channel PCM override. |
| DTS-family channel PCM | Sandbox FFmpeg DCA + AVFoundation | Yes | DTS core, DTS-HD HRA, DTS-HD MA 7.1 wide and DTS-HD MA at 192 kHz | Checked channel order and DTS-HD MA reference PCM |
| Encoded Atmos/DTS:X passthrough | Route-dependent | No | No | Must not be advertised |
| Sandboxed GUI | App Sandbox | Yes | Signed folder and playback UI checked | Finder drop and additional device validation pending |
| Parser XPC isolation | XPC | Yes | Signed host/service smoke test | Read-only descriptor, sandbox-only service entitlement. Broader denial tests pending |
| External mpv playback | mpv JSON IPC | No | No | Candidate rejected by Gatekeeper and never run |
| Dropped-frame/A-V diagnostics | mpv properties | No | No | Requested vs observed model planned |

## Evidence policy

- **Measured:** value observed directly (for example pixel dimensions).
- **API-reported:** supported Apple API reports a capability.
- **Estimated:** derived inference; use sparingly and visibly.
- **Unavailable:** API/process context did not provide the value.

No estimated value may silently replace an unavailable measurement.
