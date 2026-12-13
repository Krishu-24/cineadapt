# Windows playback baseline

The user subsequently prioritized native laptop playback and Windows feature parity over the external chain. See [Windows implementation and measured status](../Windows/README.md). The initial snapshot below is historical; the receiver/TV checks remain optional output verification, not a UI blocker.

## Initial host check — 5 December 2026

Status: **incomplete; physical HDMI route and playback not verified**. Windows UI work has not started. Branch: `windows-port`.

Read-only evidence came from `Win32_ComputerSystem`, `Win32_OperatingSystem`, `Win32_VideoController`, `Win32_SoundDevice` and present Monitor/AudioEndpoint PnP devices. The sandbox could not access CIM; the read-only host query succeeded outside it. No dependencies were installed or system settings changed.

| Item | API-reported observation |
|---|---|
| Host | Lenovo model 83M0 |
| OS | Windows 11 Home Single Language, 10.0.26300, build 26300 |
| Integrated GPU | AMD Radeon 780M; driver 32.0.21030.13004 |
| Discrete GPU | NVIDIA GeForce RTX 5060 Laptop GPU; driver 32.0.15.8205; active mode unavailable in this query |
| Display | Integrated Monitor NE153WUM-NY1; video-controller mode 1920 × 1200 at integer-reported 165 Hz |
| External route | No external monitor or HDMI audio endpoint appeared among present devices |
| Audio endpoints | Realtek speakers and Steam virtual speakers; default render endpoint not measured |
| Player tools | `mpv`, `ffprobe` and `ffmpeg` not found on PATH; other locations not searched |

The reported 32 bits per pixel is a desktop framebuffer value, **not evidence of HDMI component bit depth or HDR**. GPU names and installed HDMI audio drivers do not prove hardware HEVC decoding, connected receiver support, or encoded delivery. The requested Legion → HT-A9 → Mi TV wiring has not been physically confirmed.

## Resume the physical baseline

**Recorder (added 6 December 2026):** `.\Windows\scripts\hdmi-baseline.ps1` writes `WindowsBuild\hdmi-baseline.md` (plus a timestamped copy). It is read-only and fills in steps 1–2 for every active output and endpoint, with API readings and what the display advertises in its EDID kept apart:

- per display: DXGI colour space, bits per colour, desktop mode and refresh, the output technology (HDMI, DisplayPort, internal), Windows' advanced-colour flags with the derived mode (HDR on, automatic colour management that is SDR, or off), SDR white level, and the EDID (identity, preferred timing, advertised HDR static metadata and peak/min nits, colourimetry, Dolby Vision/HDR10+ blocks, HDMI/HDMI Forum TMDS limits, advertised audio formats and speaker allocation; serial numbers are not read);
- per audio endpoint: form factor, mix and device formats, spatial-audio capacity, the exclusive-mode PCM matrix (2/6/8 channels, 44.1–192 kHz, 16/24/32 bit) and which IEC 61937 transports (AC-3, DTS, E-AC-3, DTS-HD, TrueHD/MAT) the driver accepts.

The file ends with the manual observation and playback-run tables below. Exit code 3 means the record was written but no HDMI/DisplayPort route exists yet. A driver or EDID advertisement is not delivery; the Sony and TV signal screens remain the evidence for step 5.

**First laptop-only record (6 December 2026, no external route connected):** internal NE153WUM-NY1 at 1920 × 1200, 165 Hz, 8-bit RGB. Windows reports advanced colour enabled with wide colour enforced (automatic colour management, SDR) and DXGI reports an SDR colour space, so HDR is off. The Realtek speakers accept 2/6-channel PCM up to 192 kHz and no encoded transport. The Mi TV HDMI endpoint is known to Windows but not present. The route is not connected, so every HDMI item below is still open.

1. Connect Legion HDMI → HT-A9 HDMI IN → Mi TV and select HDMI on the HT-A9. Repeat the present-device snapshot. Record the TV model, connected input and receiver/TV signal screens without guessing from device names.
2. Record Windows Advanced display resolution, exact refresh rate, active signal mode, bit depth, color format/space, and HDR availability/current state. Record the selected HDMI audio endpoint and its advertised encoded formats and PCM channel layouts. Advertised support remains separate from delivered output.
3. Obtain explicit approval for a specific project-local player build before dependency setup. Review its source, license, exact version and checksum. No build has been selected or approved yet. Use isolated configuration, disabled scripts and network access, bounded helpers and private local IPC when implementing the runner.
4. Use explicitly selected local samples with known source metadata. Compare a short HEVC Main 10 HDR10 sample with actual hardware-decode and renderer telemetry, the Windows signal mode and the TV signal report. Record source cadence, playback duration, frame-drop deltas and A/V sync observations separately.
5. Test TrueHD Atmos, E-AC-3 Atmos and DTS:X bitstream independently, then compare multichannel PCM. For every run record source codec/layout/object evidence, requested mode, backend-submitted format, receiver-reported format, fallback and any loss. Receiver confirmation must come from the Sony's signal information; a source badge is insufficient. PCM does not establish preserved audio objects.
6. Repeat a short playback check after HDMI unplug/reconnect. Record route loss, recovery and fallback. Only then choose the Windows backend paths and begin UI work. Large-file early/late seeks and a complete 3–3½-hour soak follow the short baseline.

## Run record (one per source and output mode)

| Evidence | Result |
|---|---|
| Local source identifier and metadata (avoid private full paths) | Pending user selection |
| Player version, checksum and isolated launch options | Pending approval |
| Windows display and selected audio endpoint | Pending connected route |
| Requested video/audio mode | Not run |
| Observed decoder, renderer, audio submission and fallback | Not run |
| Sony received format / TV signal information | Not observed |
| Duration, cadence, dropped-frame delta, sync, seek and reconnect | Not run |

HDR10+, Dolby Vision and enhancement-layer handling require separate checks; no Windows capability is verified by this host snapshot. Keep diagnostics local and bounded, and keep user media read-only.
