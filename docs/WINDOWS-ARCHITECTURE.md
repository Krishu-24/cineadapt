# Windows implementation of CineAdapt's original idea

Preserve the existing app's design, user interaction and fidelity contract. Choose Windows mechanisms for the engine. A literal translation of Apple framework calls, or a generic player with a different UI, does not satisfy this goal.

## Interface contract

`App/LibraryView.swift`, `PlaybackPath.swift`, `AudioFormatLookup.swift` and `StreamWindow.swift` define the reference. The Windows WPF implementation uses the same palette, library empty state, 238-DIP sidebar, explicit title selection, centered movie card, separate Picture/Sound source → processing → device lanes, disclosure sections, compact player controls and Advanced Playback panel. Windows title bars, native file dialogs, keyboard conventions and accessibility remain platform-native.

The previous text-heavy WinForms library and dropdown toolbar have been removed. WinForms now supplies only the native video host/window; WPF supplies the library and transparent owned transport overlay. The isolated renderer's own borderless, non-activating top-level window is positioned over the video area; it is neither a child nor an owned window of the player. A cross-process child or owner joins the two processes' window management, so resize, show and minimize send synchronous messages that block the UI thread for as long as a hung helper takes to answer (measured: 4.2 s until the watchdog killed it; now about 21 ms). A worker positions the renderer beneath the player frame. During playback the native frame uses WS_EX_NOREDIRECTIONBITMAP so the renderer supplies the client image and Windows draws the title bar. The owned WPF transport stays above the movie in the normal window order, and activating a button cannot cover the video with the host background. Controls do not shrink the picture. Hardware-decoded surfaces stay in the isolated renderer process.

## Code boundaries

The .NET solution mirrors the project's architecture boundaries: `Core` (pure optimizer and snapshots, no OS calls) → `Devices` (read-only profilers) and `Sandbox` (AppContainer, job, pipe, runtime lock) → `Playback` (`MpvBackend`, isolated video surface, container probe) → `App` (UI). Dependencies point one way; the UI client carries no test or tooling entry points, which live in `tests/CineAdapt.Checks`. `IPlaybackBackend` (in `Core`) is the replaceable backend adapter from AGENTS.md: typed observed state (tracks, chapters, position, output formats), typed commands, and labelled raw readings for diagnostics. The UI, optimizer and diagnostics never see mpv property names or JSON; `Backends.Create()` is the single place that picks an implementation, and a different one (libmpv, native) needs its own isolation review. See `Windows/README.md`.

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
| Parsing | No-capability AppContainer, inherited selected-file handle, private IPC, watchdog and job; exploit mitigations (DEP, SEHOP, ASLR, CFG, strict handles, no extension points, no remote/low-label images) and job UI limits (no clipboard, system parameters, display settings, atoms, desktop, logoff, or foreign USER handles) | The UI has no in-process native media parser; the helper gets no media folder/path. Dynamic-code prohibition, Win32k lockdown and signature-only image loading are not applied: GPU drivers and the window surface need them |
| Runtime integrity | Pinned hashes, checked once per process; verified files stay open with write/rename/delete denied until exit. Optional ECDSA P-256 signature over `runtime-lock.json` (`runtime-lock.sig`), required when a publisher public key is pinned into the build (`build.ps1 -RuntimePublicKey`); the verified bytes are the held, parsed bytes | The signature stops a lock rewritten by anyone without the private key, if the key is kept off the machine. Development builds pin no key and enforce nothing. The install folder is still user-writable, so same-user code could replace the app itself: an admin-only install location (a packaging step) is still open, and the runtime reports whether the folder is writable by the current user |
| Sandbox grants | AppContainer read access to project-local runtime folders, written only when missing; `CineAdapt.exe --cleanup-sandbox` removes every grant and the container profiles | Reversible, not yet wired into an installer/uninstaller |

The current route is not assumed to have Apple's codec or spatial limitations. Windows-native passthrough, additional backend codecs and the Windows spatial API are evaluated independently. D3D12/Vulkan are not automatically better than a working D3D11 path; any replacement must justify copying, synchronization, HDR signaling and throughput with measurements.

## Remaining native work

The reviewed TrueHD object decoder already builds offline for Windows and passes positioned-object/input-rejection checks. Connecting it to a source-timed Windows spatial renderer still requires an isolated timestamped demux/decoder transport, complete bed/object scheduling, output-clock synchronization, seek cancellation and route-failure fallback. Dynamic object capacity can be zero on the current route; do not change user sound settings or claim objects reached the output.

Profile 7 FEL reconstruction needs a Windows implementation of the matched dual-layer decode and reconstruction contract, with HLSL/compute or an independently verified upstream path. Do not treat ordinary base-layer playback as preserved enhancement-layer output. HDR10+/Profile 8.1 references, incomplete-file seek limits and long UHD runs remain separate validation work. These missing paths are not completed by adding disabled UI controls or speculative capability badges.

Windows API references: [Microsoft Spatial Sound](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound), [ISpatialAudioClient](https://learn.microsoft.com/en-us/windows/win32/api/spatialaudioclient/nn-spatialaudioclient-ispatialaudioclient), [DirectX HDR](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range).
