# Testing strategy

## Current automated coverage

`swift test` validates:

- HDR10, mastering display, MaxCLL/MaxFALL, bit depth, chroma, and TrueHD parsing from ffprobe-shaped JSON.
- Dolby Vision Profile 7, RPU, base layer, and enhancement-layer flags.
- Conservative Profile 7 FEL planning in Maximum Fidelity mode.
- HDR-to-SDR fallback when no display reports EDR.

The fixtures deliberately use neutral filenames so metadata detection cannot depend on marketing labels.

## Security tests required before playback

- Paths containing spaces, quotes, leading dashes, Unicode, newlines, and shell metacharacters. They must remain a single process argument.
- Symlinks, unreadable files, directories, device nodes, FIFOs, and files removed during analysis.
- Truncated/corrupt MKV, nested attachments, huge metadata values, malformed fonts/subtitles, and parser fuzz corpora.
- Timeout and 16 MiB output-cap enforcement with a controlled fake helper.
- Helper signature/path substitution and user-writable binary rejection in release builds.
- XPC crash, hang, memory pressure, and repeated restart behavior.
- Private IPC permissions and rejection of `run`, `load-script`, arbitrary property writes, and unknown commands.

## Playback quality tests

Use legal reference/test clips with known metadata, plus locally owned REMUX samples. Record source hash, OS/build, app/backend versions, display connection/mode, brightness, power state, and audio route. Measure:

- frame drops, render time percentiles, A/V offset and seek recovery;
- source/output color tags, actual EDR headroom and tone-map path;
- 23.976/24/25/29.97/50/59.94 fps cadence;
- memory high-water mark, energy impact, temperature/thermal state;
- base-layer versus FEL and static versus dynamic metadata differences.

Never use visual preference alone to mark color accuracy or metadata use as verified.

## Incomplete MKV and seek deadline

`make check-stream-incomplete` truncates a generated MKV after its first clusters. It verifies that the signed player starts, pauses, resumes, seeks forward and backward, and reports the available end. The sandboxed helper follows declared cluster extents and checks their first 256 bytes for unscaled video keyframes in complete clusters. The scan inspects up to 32,768 headers, adds up to 8,192 index entries and observes the open deadline. The helper caps seeking at the last reliably indexed point, before the final indexed keyframe. For files without enough usable clusters, playback remains linear. The index is in memory for the selected file. [Matroska random-access points](https://www.rfc-editor.org/rfc/rfc9559.html#name-random-access-points)

## Native player window and startup

`make check-player-layout` exercises two content sizes in an offscreen AppKit window and checks native fullscreen eligibility, aspect-fit geometry, backing scale and renderer identity. For a live check, open **Play MKV**, enter and exit **Full Screen**, and confirm the playback position keeps advancing and the picture retains its proportions. Display cadence and physical tearing require a live display check.

The signed app executable also accepts `--check-movie-start` with a single read-only MKV redirected to stdin. This check runs muted for one second of playback with a startup deadline. It checks that the playback clock advances and both streams enqueue samples, then closes the session. It requests the HDR base path if available and prints the format seen at startup. It does not verify sustained throughput, HDR presentation or audio output on a physical device.

## Native HDR10 fixture

`make check-stream-hdr10` requires a macOS login session. It generates a 320 × 180 10-second grayscale pattern. The expected PQ patch values are approximately 64, 509, 636 and 723 in 10-bit limited range. The check validates static metadata propagation, a hardware-decoded PQ frame, BT.709 output buffers after switching mid-playback, seek recovery and return to the native HDR route. The test is muted and runs without a playback window or screen capture. `make check-stream-codecs` checks SDR regressions and rejection of HLG.

`make check-stream-hdr-shadows` uses four darker 10-bit PQ patches (64, 96, 140, 220) and checks that their BT.709 conversions are distinct and ordered with black at code 16. This measures decoded buffers before display presentation. The partial-file developer check also verifies that switching between HDR and tone-mapped SDR resumes within the indexed footage when the supplied MKV has HDR10.

A display validation run still needs a known EDR-capable or SDR display. Record the window's display, reference mode, headroom and brightness. Compare Automatic and forced SDR with this pattern and a known color reference. Keep the app's requested output and the display's observed response distinct. [Apple's HDR signaling specification](https://developer.apple.com/av-foundation/High-Dynamic-Range-Metadata-for-Apple-Devices.pdf)

## Native HDR10+ fixtures

`make check-stream-hdr10plus` builds short variants of the HDR10 pattern, one with registered T.35 SEI and one with Matroska BlockAdditions. Check exact bytes in Core Media and the preservation of static SEI from a mixed message. With SDR selected, verify the same grayscale patches as the HDR10 base. Check seek recovery in SDR and resumption of metadata delivery when returning to the native HDR path. These checks run muted without screen capture. Physical verification requires distinct scene metadata and display measurements. [Core Media HDR10+ attachment](https://developer.apple.com/documentation/coremedia/kcmsampleattachmentkey_hdr10plusperframedata)

## Dolby Vision Profile 8.1 fixture

`make check-stream-dolby81` generates a small synthetic Dolby Vision RPU using the existing pinned local FFmpeg source. The muted signed test verifies Profile 8.1 hardware decode with observable Dolby metadata on macOS 27.2.1, an independent HDR10 base decode, BT.709 SDR conversion and seeking. A second fixture tests a corrupted checksum. Other generated records test Profile 5 and 7 rejection. The decoder attachment check is a diagnostic for the tested OS and does not control playback. Physical display processing and color accuracy require separate measurement. [Apple's Profile 8.1 update](https://developer.apple.com/streaming/Whats-new-HLS.pdf)

## TrueHD and DTS streaming

`make check-stream-audio` generates short local TrueHD 5.1 and DTS-core fixtures. It checks source channel samples, multichannel renderer eligibility, changes between tracks, random-access seeks and explicit failure on damaged TrueHD. Playback remains muted during automation.

`make check-stream-audio-references` uses these files under the disposable `CineAdaptBuild` directory. The fixture script checks their SHA-256 before remuxing them with generated video. Sources are FFmpeg's regression corpus.

| Local name | Reference |
|---|---|
| `dts-hd-reference.dts` | [DTS-HD MA 7.1 wide](https://fate-suite.ffmpeg.org/dts/master_audio_7.1_24bit.dts) |
| `truehd-atmos-reference.thd` | [TrueHD Atmos 7.1](https://fate-suite.ffmpeg.org/truehd/atmos.thd) |
| `dts-hra-reference.dtshd` | [DTS-HD High Resolution 5.1](https://fate-suite.ffmpeg.org/dts/dcadec-suite/xbr_51_24_48_3840.dtshd) |
| `dts-192k-reference.dtshd` | [DTS-HD MA 5.1 at 192 kHz](https://fate-suite.ffmpeg.org/dts/dcadec-suite/xll_51_16_192_768_0.dtshd) |

The reference test compares the first DTS-HD MA PCM buffer against a separately decoded SHA-256 and checks speaker order, sample rates and the TrueHD Atmos source flag. For a live AirPods check, select a multichannel audio track in **Play MKV**, then inspect Spatial Audio in Control Centre while listening. PCM eligibility, head tracking and object-audio rendering are distinct checks. [Apple's spatialization eligibility API](https://developer.apple.com/documentation/avfoundation/avsamplebufferaudiorenderer/allowedaudiospatializationformats)

## Local verification commands

```sh
swift test
swift run cineadapt system
swift run cineadapt analyze "/path/to/reference.mkv"
swift run cineadapt plan "/path/to/reference.mkv" --mode maximum-fidelity
```
