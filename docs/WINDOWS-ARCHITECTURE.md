# Windows implementation of CineAdapt's original idea

Preserve the existing app's design, user interaction and fidelity contract. Choose Windows mechanisms for the engine. A literal translation of Apple framework calls, or a generic player with a different UI, does not satisfy this goal.

## Interface contract

`App/LibraryView.swift`, `PlaybackPath.swift`, `AudioFormatLookup.swift` and `StreamWindow.swift` define the reference. The Windows WPF implementation uses the same palette, library empty state, 238-DIP sidebar, 220 ms hover inspection debounce, pinned-detail precedence, centered movie card, separate Picture/Sound source → processing → device lanes, disclosure sections, compact player controls and Advanced Playback panel. Windows title bars, native file dialogs, keyboard conventions and accessibility remain platform-native.

The previous text-heavy WinForms library and dropdown toolbar have been removed. WinForms now supplies only the native video host/window; WPF supplies the library and transparent owned transport overlay. Keeping the overlay in a separate owned layered window avoids WPF/foreign-HWND airspace problems while leaving the picture at full player resolution and aspect ratio. Controls do not shrink the video viewport when they appear. Hardware-decoded surfaces stay in the isolated renderer process.

## Windows paths

| Concern | Current Windows mechanism | Fidelity/evidence boundary |
|---|---|---|
| Codec coverage | Pinned external mpv/FFmpeg process | Decoder acceptance and observed format, not a library-support claim |
| GPU decode | D3D11VA automatic runtime selection and software fallback | Decoder/profile actually selected is reported; no model-name guesses |
| GPU picture processing | libplacebo GPU renderer on D3D11 | No forced CPU pixel upload or lossy video re-encode |
| Display state | DXGI output description and active color space | Active PQ/HDR, bit depth and renderer target remain separate observations |
| Color adaptation | Source metadata → measured target; SDR fallback for unknown/inactive HDR | HDR10+/Dolby metadata handling does not certify physical dynamic-HDR output |
| Audio | WASAPI, original compressed formats on eligible digital outputs, otherwise decoded PCM | Driver format acceptance, submitted format and receiver format remain separate |
| Spatial eligibility | Read-only `ISpatialAudioClient::GetMaxDynamicObjectCount` | API capacity is not actual object delivery or a licensed Dolby renderer |
| Resources | Hardware decode, automatic decoder threads, memory-based bounded read-ahead and job limit | Use available hardware without unbounded allocations or global power changes |
| Device changes | Debounced audio/display snapshots and source-position-preserving reopen | Display moves/HDR changes replan; performance drops do not silently select a lower picture mode |
| Parsing | No-capability AppContainer, inherited selected-file handle, private IPC, watchdog and job | The UI has no in-process native media parser; the helper gets no media folder/path |

The current route is not assumed to have Apple's codec or spatial limitations. Windows-native passthrough, additional backend codecs and the Windows spatial API are evaluated independently. D3D12/Vulkan are not automatically better than a working D3D11 path; any replacement must justify copying, synchronization, HDR signaling and throughput with measurements.

## Remaining native work

The reviewed TrueHD object decoder already builds offline for Windows and passes positioned-object/input-rejection checks. Connecting it to a source-timed Windows spatial renderer still requires an isolated timestamped demux/decoder transport, complete bed/object scheduling, output-clock synchronization, seek cancellation and route-failure fallback. Dynamic object capacity can be zero on the current route; do not change user sound settings or claim objects reached the output.

Profile 7 FEL reconstruction needs a Windows implementation of the matched dual-layer decode and reconstruction contract, with HLSL/compute or an independently verified upstream path. Do not treat ordinary base-layer playback as preserved enhancement-layer output. HDR10+/Profile 8.1 references, incomplete-file seek limits and long UHD runs remain separate validation work. These missing paths are not completed by adding disabled UI controls or speculative capability badges.

Windows API references: [Microsoft Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound), [ISpatialAudioClient](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudioclient/nn-spatialaudioclient-ispatialaudioclient), [DirectX HDR](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range).
