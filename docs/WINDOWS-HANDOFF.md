# CineAdapt Windows handoff

The first Windows milestone is a measured playback baseline on the Lenovo Legion, Sony HT-A9 and Mi TV. The macOS and iPadOS apps remain separate native targets. This repository carries the fidelity rules, playback decision model, diagnostics and tests. The Swift package and applications currently rely on Apple frameworks. Use the existing behavior as the reference for the Windows backend.

## Start on the Legion

1. Clone the private repository to a local Windows drive and open the checkout as a local Codex project. Start the Windows work on a `windows-port` branch. Use native Windows for HDMI and GPU verification.
2. Connect Legion HDMI → HT-A9 HDMI IN → Mi TV. Select HDMI on the HT-A9. Measure the Windows display mode, HDR availability and the audio formats exposed by the HDMI output. The Portronics hub's 4K30 limit applied to the Mac test. The Legion path remains to be measured.
3. Establish a short playback baseline with an approved, pinned player build. Compare hardware HEVC decoding and HDR10 output with the source files. Compare Windows HDMI compressed audio passthrough against multichannel PCM. Confirm what the Sony actually receives and what the TV reports.
4. Build the Windows player around the verified paths, then bring over the local library browser, format selection, seek controls and source-to-output diagnostics. Keep device detection and playback policy separate from the UI. Compare D3D11/DXGI for video with the existing native macOS approach and use WASAPI for Windows audio.
5. Run short fixture checks for the format and fallback matrix, including unplug/reconnect. Then measure source cadence, dropped frames, memory use, audio sync and early/late seeking with representative 3–3½-hour, large MKVs. Keep fixtures and user-selected media local.

## Fidelity and security

| Area | What to verify |
|---|---|
| HDMI audio | Check TrueHD Atmos, Dolby Digital Plus Atmos, DTS:X and multichannel PCM independently. Offer bitstream when the selected HDMI route and receiver accept it. Label fallback PCM and object limits accurately. Keep requested, submitted and receiver-confirmed formats distinct. |
| Picture | Check bit depth, source cadence and HDR10 before claiming the end-to-end route. Treat Dolby Vision, enhancement layers and HDR10+ separately and verify each with evidence. Preserve native resolution and cadence where the render and output route can sustain them. |
| Local files | Use explicit read-only selection, bounded buffers, isolated parsing, and private local IPC. Avoid scripts and external media references. Keep diagnostics local and bounded. |
| Dependencies | Review source, license, version and checksums before adding a dependency. Use removable project-local build outputs and make dependency setup explicit. |

Start with [project policy](../AGENTS.md), [architecture](ARCHITECTURE.md), [capability status](CAPABILITIES.md), and [the validation checklist](VALIDATION-CHECKLIST.md). The Microsoft [HDMI audio formats](https://learn.microsoft.com/en-us/windows/win32/coreaudio/representing-formats-for-iec-61937-transmissions), [DirectX HDR guidance](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range), and [mpv manual](https://mpv.io/manual/stable/) document potential Windows backend paths.
