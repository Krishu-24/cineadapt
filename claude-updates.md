# claude-updates.md

A running record of every change or addition Claude has made to this repository, with the reason for each. Newest entries are at the bottom of each section. Evidence (check counts, measurements) is as recorded at the time; see the commit for the code. Unknown stays unknown: where something was not verified, the entry says so.

Scope: the Windows port on branch `windows-port`. The Mac and iPad targets were not changed.

## How to read an entry

`commit` Â· what changed Â· **why** Â· verification

---

## 1. Windows baseline and player (commits `fe2ab83`, `fe85d1e`)

- **Established the baseline and Windows handoff** (`fe2ab83`) Â· imported the existing repo state and the ChatGPT-built Windows port onto `windows-port`. **Why:** to have a reviewable starting point before changing anything.
- **Windows player** (`fe85d1e`) Â· WPF library, isolated mpv backend, device handling. **Why:** commit the previously uncommitted port so later hardening could be diffed against it. Verified baseline: 57 checks â†’ 65 PASS by the end of hardening.

## 2. Sandbox hardening (commits `d6df254`, `acb5447`, `e3f604e`)

- **Helper exploit mitigations and job UI limits** (`d6df254`) Â· process mitigation policy (DEP, SEHOP, heap terminate, ASLR, strict handles, extension points off, CFG, no remote/low-label images) and job UI restrictions (no clipboard, system parameters, display settings, atoms, desktop, logoff). Deliberately *not* applied: dynamic-code prohibition, Win32k lockdown, signature-only images (GPU drivers and the window surface need them). **Why:** AGENTS.md requires the helper to be bounded and contained; the previous AppContainer had no exploit mitigations. Read back from inside the helper by `IsolationProbe`.
- **Isolated video window no longer shares the UI's window tree** (`acb5447`) Â· removed `SetParent` child/owner relations; independent popup moved by a worker thread; transport overlay is topmost while visible. **Why:** a cross-process child/owner joins both processes' message queues, so a hung helper blocked the UI thread (measured 4.2 s until the watchdog killed it; now about 21 ms).
- **Verify-then-hold runtime files, reversible sandbox grants** (`e3f604e`) Â· runtime files are hash-checked once and held open with write/rename/delete denied; AppContainer folder grants are written only when missing and `--cleanup-sandbox` removes them and the profiles; removed the ACL edits/TOCTOU in the runtime check. **Why:** close the gap between verification and launch, and make the ACL changes reversible. Does **not** make the lock a trust root (see section 7).

## 3. .NET 10 restructure (commit `800ef81`)

- **SDK-style solution** Â· `Windows/CineAdapt.Windows.slnx` with `Core`, `Devices`, `Sandbox`, `Playback`, `App` and `tests/CineAdapt.Checks`. **Why:** AGENTS.md says UI types, mpv strings and JSON must not cross domain boundaries; one csc invocation of one folder could not enforce that. The shipped client no longer carries check or tool entry points.
- **Pinned project-local SDK** Â· `setup-dotnet.ps1 -Approved` (SDK 10.0.404, SHA-512 verified, no installer, no PATH/registry change), `dotnet.ps1`, `nuget.config` with all sources cleared (zero NuGet). **Why:** AGENTS.md safety rule 1: no installs or system changes without approval. The approval was the user's "Do .NET restructure".
- **App-relative apphost** Â· `Directory.Build.targets` rewrites the built apphost with the SDK's own task. **Why:** the SDK embeds `AppHostRelativeDotNet` only on publish, so the built exe looked for a system .NET and showed Microsoft's "install .NET" dialog. Confirmed from the host trace and fixed; runs with no system .NET and no `DOTNET_ROOT`.
- **`System.Text.Json` replaces `JavaScriptSerializer`** Â· same 2 MB / depth-48 bounds and value shapes. **Why:** the old serializer does not exist on .NET 10.
- **First-run race fix** Â· `SandboxedProcess.Start` now serializes AppContainer profile creation and first grants (`profileGate`). **Why:** the library inspector and the player started helpers together on first run and failed with HRESULT `8007000a`. Reproduced after a cleanup; fixed; playback verified.
- Updated `build.ps1`, `check-scale.ps1`, README, DEPENDENCIES.md, WINDOWS-ARCHITECTURE.md, `.gitignore`. Verified: 65/65, isolation probe, sparse-file scale check, sandbox cleanup, visual check.

## 4. `IPlaybackBackend` (commit `a3ce1b8`)

- **Typed backend contract in Core** Â· observed state (tracks, chapters, position, output formats), typed commands, window placement. `MpvBackend` is the only code that knows mpv property names, option strings and IPC JSON; `Backends.Create()` is the single selection point. `SourcePresentation` and `Diagnostics` moved to Core and read only the contract. **Why:** AGENTS.md names `PlaybackBackend` a replaceable adapter ("external mpv first, libmpv or native later"). A different backend now needs a new implementation and its own isolation review, not UI changes.
- 3 new checks (68/68); player renders identically.

## 5. Formatting (commit `129fbf8`)

- **`.editorconfig` + `dotnet format whitespace`** Â· one statement per line. **Why:** the sandbox, IPC and playback code were dense one-line chains that cannot be reviewed. No behaviour change: 68/68 and an identical screenshot. About 56 lines over 220 characters remain (long single expressions and tables).

## 6. Hardware baseline recorder (commit `491d33f`)

- **`Windows/hdmi-baseline.ps1` / `CineAdapt.Checks.exe baseline`** Â· read-only record of every attached display (DXGI, DisplayConfig, EDID) and every active audio endpoint (formats, spatial capacity, exclusive-mode PCM matrix, IEC 61937 acceptance) plus blank manual rows. EDID parser (`Core/Edid.cs`) is pure; serial numbers are never read. **Why:** the user asked for the real-hardware HDMI baseline; the route is not connected, so the tool makes it one command once it is. API readings, sink advertisements and manual observations stay separate (AGENTS.md rules 5 and 10).
- **Honest HDR reading** Â· Windows' advanced-colour flags are interpreted (enabled + wide-colour-enforced is automatic colour management, not HDR). **Why:** the first laptop-only run would otherwise have read as "HDR on".
- 7 new checks (75/75). The HDMI baseline itself is **not** taken: the Mi TV endpoint is known to Windows but not present.

---

## 7. Signed runtime lock (commit `ea909cf`)

- **`claude-updates.md`** (this file) Â· created at the repo root. **Why:** the user asked for a maintained record of every change and its reason.
- **`Sandbox/RuntimeTrust.cs`** Â· optional ECDSA P-256 / SHA-256 signature over `runtime-lock.json` (`runtime-lock.sig`, base64 IEEE P1363). When a publisher public key is pinned into the build (`AssemblyMetadata CineAdapt.RuntimePublicKey`, set with `build.ps1 -RuntimePublicKey`), `Runtime.Verify` refuses a missing or non-matching signature before trusting any file. **Why:** the previous lock could be rewritten by anyone who could write the runtime folder, so it detected accidents, not tampering. Development builds pin no key and enforce nothing, and say so.
- **`Runtime.Verify` now parses the same bytes it verifies** Â· it reads the held lock stream once into a buffer for both. **Why:** avoids a verify-then-reparse gap.
- **`WritableByStandardUsers` / `RuntimeTrust.Describe`** Â· reports whether the runtime folder is writable by the current user or a broad group. **Why:** honest diagnostics; signing does not help if same-user code can replace the app, and the report keeps that visible (deny rules are not evaluated, so it can overstate).
- **Tools** Â· `CineAdapt.Checks.exe new-runtime-key <dir>` (private key written with an ACL for the current user only, never overwritten) and `sign-runtime <key.pem>`. The private key stays outside the repository.
- **Verification** Â· 4 new checks (79/79): sign/verify round trip; tamper, wrong key, malformed signature and malformed key rejected; enforcement through `Runtime.Verify` against the real lock (unsigned refused, forged refused, correct accepted); writable-folder report. End to end with a real pinned key: unsigned build aborted at the first helper start (29 checks ran), signed passed 79/79. The test key and signature were removed and the build restored to the development state.
- **Not done** Â· admin-only install location (needs an installer and the user's packaging decision); key custody (user's decision); the installed `mpv`/`FFmpeg` are still third-party builds, not rebuilt.

## 8. TrueHD object renderer, offline (this update)

- **`Core/ObjectRenderer.cs`** Â· pure, platform-neutral renderer: `ObjectBlocks.Parse` (bounds-checks the helper's fixed-size 13,352-byte records exactly as the Mac `collect()` does: lane/bed/frame/event counts, unique speaker labels, event lane/frame window/ramp/gain/finite-position ranges), and `ObjectRenderer` (bed fold to stereo with ITU-style coefficients, LFE omitted; constant-power pan per object from `(right, front, up)`; âˆ’3 dB rear level; optional parametric interaural delay for headphones; linear gain and pose ramps; pending-event queue; contiguity and layout checks). **Why:** the Mac renderer hands objects to Apple's spatial mixer, which Windows lacks. The Windows Spatial Audio API reports 0 dynamic objects on the only endpoint present and enabling it is a system sound setting, which AGENTS.md safety rule 1 forbids without approval. A pure renderer is testable, deterministic and needs no system change.
- **`ObjectDecoderProbe.cpp --blocks`** Â· the sandboxed helper can now write decoded blocks to stdout (64 MiB cap, `static_assert` on the record size) instead of a summary. **Why:** untrusted TrueHD is still parsed only inside the AppContainer; the host receives validated numbers. The probe was rebuilt with `build-object-probe.ps1`.
- **`Playback/ObjectDecode.cs`** Â· launches the helper with the descriptor-only media handle, an 8 s deadline and the output cap, then parses blocks.
- **`ObjectRenderCheck.cs`** Â· 14 new checks (93/93): bed fold, height fold, LFE omitted, constant-power pan, silent-until-gain-event, âˆ’128 dB off, linear gain ramp, headphone ITD (20-sample delay measured by impulse), no delay on speakers, output identical across different block sizes, gap and layout-change rejection, parser rejection of NaN poses, far-future events, events on bed lanes, duplicate speakers and partial records. The `objects` command now also decodes both Atmos fixtures in the AppContainer and renders each for speakers and headphones (5 consecutive runs passed).
- **Test hardening** Â· the existing fallback check read `audio-params` before a 0.1 s fixture produced it and failed about 1 run in 4; it now retries for up to 2 s.
- **Fidelity statement updated** Â· the in-app limits text, README and `docs/CAPABILITIES.md` now say the renderer exists and is checked offline but is **not connected to playback**.
- **What the evidence does not show.** Both Atmos conformance fixtures are essentially silent (raw peaks 16 and 0 of 8,388,608; the bed is a lone LFE lane), so rendered *loudness and spatial quality are unverified*; only structure, finiteness, timing, state continuity and "silent in, silent out" are proven. It is not Dolby's renderer and not HRTF binaural (no elevation cue; front/back is a level change). Windows' `ObjectOutput.Speakers` is a stereo fold, not a multichannel speaker render.
- **Not done, and why.** (1) Playback integration: there is no Windows TrueHD packet demuxer (the container probe reads headers only), so objects cannot be taken from an MKV, and the rendered audio would need its own clock-locked WASAPI output with mpv's audio disabled; both are separate designs that need a decision, not a patch. (2) Dolby Vision Profile 7 FEL: see section 9.

## 9. Player controls and Dolby Vision reporting (this update)

User report: no Dolby Vision choice like the Mac's for a Dolby Vision movie, and the player UI looked stretched, scattered and unlike the Mac.

- **Why there is no "Dolby Vision" choice on Windows (kept honest, not faked).** On the Mac the choice sends the picture and its Dolby Vision metadata to the system display layer, which does the Dolby Vision output. A Windows mpv player has no equivalent: it can only output HDR10 or SDR, and the "HDR10 Base" choice passes `dolbyvision=no` to mpv. Also, this laptop's panel is SDR (see the baseline), so nothing could produce Dolby Vision here. Adding a picker entry that did nothing would break the fidelity rule (never claim DV from metadata alone), so none was added.
- **What was added instead: detection and an explicit statement.** `MediaTrack.DolbyVisionProfile/Level` are read from mpv's track list (`dolby-vision-profile` / `-level`; the strings exist in the bundled mpv 0.42, but **no Dolby Vision file was available to confirm a live reading**). When a source declares Dolby Vision, the picture line shows `Dolby Vision P<n>` and the Advanced Playback panel says: this player outputs HDR10 or SDR; Automatic lets the renderer use the metadata (unverified); HDR10 Base ignores it. Profile 7 additionally says the enhancement layer is not reconstructed, in the loss colour. 3 new checks (96/96).
- **Controls were hard to read.** The transport bar was 10 % opaque, so on bright video the time, slider and icons washed out (seen in a screenshot of the colour-bar fixture). It is now about 84 % opaque dark with a light edge.
- **The Advanced panel overlapped the bar.** It was anchored to the settings button with a fixed offset, so it sat on top of the bar and was clipped. It is now anchored to the bar, right-aligned and above it, so the panel and bar never overlap; a spacing row was added for the new note.
- **Checked by screenshot** (fullscreen on the 1920×1200 display at 125 % scaling): bar readable, panel above and right-aligned, no overlap, controls structured as on the Mac. Library page checked too and unchanged.
- **Not verified.** I do not have the user's Dolby Vision test movie (movie A), so I could not reproduce "stretched" with that exact movie; the fixes above address what the screenshots showed. If the problem persists with a specific file or window size, a screenshot of it is the fastest way to pin it down.

### 9a. Library names (from the user's screenshot of movie A)

- The movie A library page already shows `Dolby Vision P8` on the source card, so the new detection works on a real file (the page is built from the same header read; this is the source label only, not an output claim).
- Sidebar rows now use middle truncation (`Cinema.Middle`, 34 characters; full name in the tooltip) and the hero title is capped at three lines with an ellipsis, as the Mac does (`lineLimit(1)` / `lineLimit(3)` with middle truncation). **Why:** scene-release names such as the movie A one are over 100 characters; end-truncation hid the resolution/audio tags. WPF cannot truncate in the middle by width, so the cut is by character count and approximate.
- The first screenshot (empty library with the title bar and left margin clipped) could not be reproduced: launching and maximizing the empty library here renders normally (window rect −9,−9 to 1929,1149 on the 1920×1200 display). Unknown cause; if it recurs, note what was done just before (maximize, snap, monitor change).

### 9b. "Still no Dolby Vision" (screenshot of the Picture menu on movie A)

- The menu offered Automatic / HDR10 Base / SDR only, which is correct for this player: there is no Dolby Vision output path on Windows (section 9). Rather than leave the row silently missing where the Mac shows it, a **disabled** row, "Dolby Vision (not available on Windows)", now appears when the source declares Dolby Vision. It cannot be selected and does nothing; it exists so the reason is visible in the menu itself.
- **Not verified visually:** the only Dolby Vision file is the user's 55 GB movie, which the review fixtures do not use; the build and 96/96 checks pass, but the row has not been seen on screen.

## 9c. Sound and Dolby Vision tests on this laptop (user approved the settings change)

**Sound.** Baseline recorded before any change (`hdmi-baseline.ps1`): only the Realtek speakers, 0 dynamic objects, no encoded transports; no HDMI route. Dolby Access (Store app, installed) shows that **Dolby Atmos for Headphones is not licensed** on this PC: its only options are a 7-day trial or a paid licence (about ₹1,299; ₹974.25 offered). **Nothing was changed, started or bought**: a trial/purchase is an account/licence action the approval for "settings changes" did not cover, so the after-recording was not taken. The Dolby Atmos for Home Theater route (free) needs an HDMI receiver endpoint, which is not connected. Result: the Windows Spatial Audio route to a real Atmos output remains untested.

**Dolby Vision.** New read-only probe `CineAdapt.Checks.exe dolby-vision <file>` (writes `dolby-vision-check.txt`). Run on the movie A file through the isolated backend, once in Automatic and once in HDR10 Base:
- demuxer: HEVC Main 10, 3840×2076, `dolby-vision-profile = 8`, level 6; decoder d3d11va; gpu-next.
- **Automatic:** the stream's colour matrix is read as `dolbyvision` and libplacebo's pass list contains **"color decoding, reshaping"**, i.e. the Dolby Vision metadata is applied in the renderer, followed by tone mapping (212 → 86 nits) to SDR because the panel is SDR.
- **HDR10 Base:** colour matrix `bt.2020-ncl`, no reshaping pass.
- So "Automatic" is a real software Dolby Vision (P8) path producing HDR10/SDR, verified from the renderer's pass list. What the display then shows is not verified, and this is **not Dolby Vision output**.
- The panel itself: BOE NE153WUM-NY1, 154 nits max, no HDR static metadata, no CTA-861 block, driven by the AMD Radeon 780M; Windows colour mode is automatic colour management (SDR). It is not a Dolby Vision display. Dolby Access still shows a Dolby Vision tab (Bright/Dark/Vivid, left at Bright) because the component is installed; its presence is not evidence of a capable panel.
- The in-app note now states the observed reshaping for Profile 8.

**How Dolby Vision output could work (research, web sources are mostly forum posts; treat as leads, not facts).** (1) A 2021 Kodi developer said Windows exposes no Dolby Vision API to apps; (2) community Kodi builds are reported to play Dolby Vision on Windows with NVIDIA graphics, i.e. a driver-specific route; this laptop has an NVIDIA GPU and Kodi installed; (3) Dell's KB says the Dolby Vision display option disappears while Windows auto colour management is on; (4) microsoft-pipeline apps (Netflix, Movies & TV) are the supported route. The user's display chain (Legion HDMI → HT-A9 → Mi TV) was not connected, so whether that chain accepts Dolby Vision is unknown; the baseline tool will record the TV's EDID Dolby Vision block once connected.

## 9d. First real HDMI baseline (route connected by the user)

Record: `WindowsBuild/hdmi-baseline-connected.md` (git-ignored, kept locally). Read-only; nothing was changed. The Atmos for Headphones trial was dropped (see below).

- **Route found:** NVIDIA GeForce RTX 5060 Laptop GPU → "Mi TV" over HDMI (the internal panel is on the AMD iGPU). The only sink Windows sees is the Mi TV (EDID: SNY 0x05D1, 2020, 144×81 cm). The Sony HT-A9 does not appear as a sink; as far as I know it has no HDMI input, so it would be fed from the TV by eARC. That chain is unverified.
- **Picture, as Windows reports it:** 3840×2160 at **30 Hz**, RGB **8-bit**; Windows HDR is **on** (advanced colour on, not wide-colour-enforced), DXGI colour space PQ/BT.2020, SDR white 244 nits, panel peak 1499 nits (min 0.01). The EDID lists HDMI VSDB max TMDS 300 MHz, which is consistent with the 4K30 mode: 4K60 and 10-bit would need the TV input in its enhanced/HDMI 2.0 mode (to be checked on the TV; a manual row exists).
- **Dolby Vision: the TV does not advertise it** (EDID Dolby Vision block: no; HDR10+ block: no; HDR10 PQ: yes). So Dolby Vision output is not possible on this chain as it stands, regardless of software. It may only appear in enhanced HDMI mode (unverified).
- **Audio:** the default render endpoint is now "Mi TV (NVIDIA High Definition Audio)": 8-channel mix, **20 dynamic objects** reported by the Spatial Audio API (which spatial format is active was not checked), and the driver accepts **ac3, dts, eac3, dts-hd and truehd** IEC 61937 transports. The default device format is an IEC 61937 transport GUID that matches Dolby MLP (TrueHD) at 8 ch / 192 kHz, i.e. encoded passthrough appears already configured in Windows. The sink's EDID declares LPCM up to 8 ch, AC-3, E-AC-3 (8 ch), MAT/TrueHD (8 ch), DTS, DTS-HD. These are advertisements and driver acceptance; what the soundbar actually decodes is a manual observation not yet taken.
- **Dolby Vision probe on the TV** (muted, window on DISPLAY6): HDR is available to the plan; Automatic shows the libplacebo "reshaping" pass and tone mapping 1499 → 1499 nits (peak matched, i.e. HDR output of the Dolby Vision-processed picture); HDR10 Base shows no reshaping. Still not Dolby Vision output.
- **Why the headphones trial was dropped:** it was only a test bench for Windows spatial objects on a laptop with no HDMI route. With the HDMI endpoint now reporting 20 dynamic objects and TrueHD acceptance, the real Atmos routes can be tested directly.
- `dolby-vision` probe gained an optional display argument (`CineAdapt.Checks.exe dolby-vision <file> [\.\DISPLAYn]`).

## 9e. Laptop → HT-A9 → Mi TV chain: Atmos submission probe and audio labels

**Correction to 9d.** I wrote that the HT-A9 "has no HDMI input". That was wrong: the user confirmed the wiring is Laptop (NVIDIA RTX 5060, HDMI) → Sony HT-A9 HDMI IN → HT-A9 HDMI OUT (eARC) → Mi TV. The "Mi TV" EDID Windows reads is therefore the soundbar's merged/pass-through view of the TV, so the 4K30 / 300 MHz TMDS / no-Dolby-Vision findings describe the whole chain, not the TV alone.

- **New probe** `CineAdapt.Checks.exe audio-passthrough <file> [seconds] [codec]` (`AudioPassthroughCheck.cs`): builds the plan the app would build with Sound = Bitstream on the current display/audio profile, opens the file unmuted (starts at 900 s because a post-open seek fails under exclusive bitstream output), optionally selects the first track with the given codec, waits, then records `current-ao`, decoder, `audio-params`, `audio-out-params`, `audio-exclusive`, A/V sync, dropped frames and helper log to `WindowsBuild/audio-passthrough-check.txt` (git-ignored). Audible: it plays about 20 s.
- **Observed on the movie A file (what was *submitted*):** default track 1 (Hindi E-AC-3 5.1, the file's default flag) → `spdif-eac3`, 192 kHz. Track 2 (English TrueHD, profile "Dolby TrueHD + Dolby Atmos", 8 ch) → `spdif-truehd`, 192 kHz, 7.1, WASAPI exclusive, A/V sync ≈ 1e-5 s, 0 dropped frames. So the unchanged TrueHD/Atmos stream reaches the HDMI endpoint.
- **Not observed:** what the HT-A9 decodes (needs the soundbar's display while track 2 plays). Until the user reports that, this is "submitted", not "receiver-confirmed".
- **Finding:** with default settings the app plays the file's default track (Hindi DD+), not the Atmos track. Picking tracks is the user's call (language), so I did not change policy. Instead the Audio menu now labels tracks with the object format and layout (`TrackLabel`: e.g. "Track 2 · TrueHD Atmos · 7.1 · en"; Atmos/DTS:X read from the codec profile, layout from the channel count only, odd counts shown as "N ch"). A check covers it (self-test 97/97).
- **Picture, unchanged and user-side:** the chain is at 4K30 8-bit RGB HDR10. 4K60/10-bit needs the HDMI 2.0 "enhanced" signal format enabled for the HT-A9 input and the Mi TV port; I cannot and did not change device menus. After the user does so, re-run `hdmi-baseline.ps1` to see whether new modes or a Dolby Vision block appear. Nothing here claims Dolby Vision output.

## 9f. Passthrough sweep with the HT-A9 display open (submission side)

`audio-passthrough` gained an optional start offset (`<file> [seconds] [codec] [startSeconds]`, default 900) because opening a high-bitrate remux 900 s in exceeded the five-second restart limit. Each run is audible (about 25 s). What mpv *submitted* to the Mi TV / HT-A9 endpoint (WASAPI exclusive):

| Source | Submitted | Notes |
|---|---|---|
| movie A track 3, AC-3 5.1 | `spdif-ac3`, 48 kHz | |
| movie A track 1, E-AC-3 5.1 | `spdif-eac3`, 192 kHz | |
| movie A track 2, TrueHD + Atmos 7.1 | `spdif-truehd`, 192 kHz, 8 ch | first attempt failed with "seek did not restart playback within five seconds"; retry passed (intermittent, cause not isolated) |
| The Odyssey, DTS-HD MA 5.1 | `spdif-dtshd`, 192 kHz, 8 ch | needed start offset 120 s |
| Top Gun Maverick, E-AC-3 5.1 | `spdif-eac3`, 192 kHz | mpv reports profile "Dolby Digital Plus + Dolby Atmos" once the track is decoding (my earlier note that it reported none was wrong: the probe listed tracks before decode, when E-AC-3 profiles are not yet known) |

Not covered: plain DTS core and PCM (Sound = PCM). **Receiver side:** the user read the HT-A9 display during the sweep and reported that it registered every format correctly (their statement; not independently observable by the app). The five rows above are therefore submitted *and* user-confirmed.

## 9g. Fixes for the problems met during the sweep

| Problem | Cause found | Fix |
|---|---|---|
| "Seek did not restart playback within five seconds" (TrueHD track switch; The Odyssey at 900 s) | Fixed 5 s wait too short for a cold read on a USB SSD and for reopening an exclusive bitstream device. *The Odyssey* is also a truncated download (20.3 GB on disk, 88.2 GB declared, 2,369 s indexed); the app already flags it and limits seeking. | `MpvBackend.Seek` waits up to 20 s (still bounded); the error text now says so. The Odyssey now opens at 900 s. |
| "Container header check ... exceeded three seconds" | Same cold USB drive plus the incomplete-file tail scan. | Sandboxed header probe deadline raised to 10 s (still bounded and killed on expiry). |
| A PCM run was reported as a passthrough success | Windows' default output had moved to Realtek speakers (the HDMI endpoint was inactive), so the app correctly chose PCM and said so, but the probe still played and exited 0. | `audio-passthrough` now refuses to run without an encoded route (exit 3, "NOT RUN"). |
| Fallback reasons invisible in the helper log | mpv log was warn-only. | mpv `ao`, `ad`, `cplayer` modules log at info, so the real decoder/output negotiation is recorded in the helper log. |
| Probe could not show container state on failure | Report skipped it. | Report adds container summary, file size, declared end and indexed seconds. |

Not fixed (not a code fault): the HDMI audio endpoint "Mi TV (NVIDIA High Definition Audio)" is currently inactive in Windows (the app is correctly using channel PCM on the laptop speakers), and the Odyssey file is truncated. The seek fixes above were verified on the Odyssey without the HDMI route; the TrueHD track-switch retry has not been re-verified since the endpoint went inactive.

## 9h. UI redesign: design system, transport bar, format badges

User feedback: the seek bar was hard to grab, the pill was stretched, text had no hierarchy and was crammed, and format names should be logos.

**Root cause of "I have to drag the seek bar":** two bugs. (1) The slider template drew a 3 px line and only that line took clicks. (2) WPF's slider marks a click as handled after moving the handle, so the code that committed the seek (`PreviewMouseLeftButtonDown/Up` with plain `+=`) never ran; a click moved the handle but never seeked. Both fixed; verified by clicking 11 px off the line on a real file (seeked to 1:38:46 at mid-bar).

| Area | Change |
|---|---|
| Rules (header of `Styles.xaml`) | 44 px minimum targets (seek hit area 32 px); one type scale (display 30 / title 22 / headline 15 / body 13 / caption 12 / overline 11); contrast ≥ 4.5:1 (Muted lightened to `#A2A2A9`); hover, pressed, disabled and a visible 2 px keyboard-focus ring on every control; colour is never the only signal; every badge has a tooltip and automation name. |
| Transport bar | Full-width bottom scrim instead of a floating stretched pill. Layout: status chip (only when needed), seek row (fixed-width times so nothing shifts), then controls: format badges left, back/play/forward centred (play is one dominant 56 px filled button), settings and full screen right. Hover over the bar shows the time under the pointer. Bar height is read after layout (the old code placed it from a stale height). |
| Seek bar | Rail 4 px growing to 8 px on hover, 12 to 16 px handle, focus ring, click anywhere to seek. |
| Settings panel | Header, then a summary card (picture badges, sound source badges to output badge, one quiet caption each), then labelled sections (picture mode, audio output, audio track, subtitles, chapters), then preferences. The long Dolby Vision explanation is one sentence with the full text in a tooltip. Channel PCM objects-omitted warning only when it applies. |
| Badges (`Badges.cs`, `FormatBadges.cs`) | Dolby Digital, Digital Plus, TrueHD, Atmos, Vision; DTS, DTS-HD MA/HRA, DTS:X; HDR10, HLG; plain outlined labels for the rest (4K, SDR, FLAC, PCM...). Used in the player bar, settings panel, audio track menu, library hero, playback-path stages and the audio-format lookup table. Atmos/Vision/HDR10 badges are shown only from container/decoder evidence. Bar badges drop least-informative first when the bar is narrow. |
| Audio and subtitle menus | Audio rows: badges, then language name and layout. Subtitle rows: authored title (SDH, regional) or language, plus format. |
| Library | Single-voice hero (title, size, badge row, one Play pill), type scale applied, playback-path stages show badge, main fact, one muted detail; empty stages no longer leave gaps; empty state has a one-line explanation. |
| Dev aid | `CineAdapt.exe --review-movie <file>` opens a movie directly (same path as Open Movie). |

**Logos: honest limit.** The marks are CineAdapt's own vector approximations (double-D from two half discs, outlined type). They are not the official Dolby or DTS artwork, which is licensed and which I did not download. Licensed artwork placed at `<runtime>adges\<key>.png` (for example `dolby-atmos.png`; keys are in `FormatBadges`) is used instead of the drawn mark (size-capped, decode failure falls back to the drawn mark).

Tests: self-test 103/103 (six new checks: badge mapping incl. Atmos only from an explicit profile, picture badges, language names, subtitle/audio labels, badge names). Visual checks on `--review-movie` (4K Dolby Vision file), the sample library and the empty library. Not done: a screen-reader pass, and a full-screen/ultra-wide layout review.

## 9i. Icons and official Dolby logos

User feedback: the icons were wrong, and the drawn Dolby mark was "a bad mimic".

- **Icons:** every icon now uses the Windows icon font (Segoe Fluent Icons), the glyphs Windows itself uses: filled play/pause, rewind/forward with the "10", gear, full screen / exit full screen (switches with state), folder, search, pin (filled when pinned), speaker, display, film, more. Falls back to the earlier outline paths only if the font is missing.
- **Official Dolby logos:** with the user's approval I downloaded four PNG renderings from Wikimedia Commons into `WindowsBuildadges` (Dolby Atmos, Dolby Digital Plus, Dolby TrueHD, Dolby Vision 2021 logo; 11-18 KB each). They are black on transparent, so the app draws them as a white silhouette through the image's own alpha; the files are not modified. Sources: Commons pages `File:Logo_Dolby_Atmos.svg` (marked public domain), `File:Dolby-Digital-Plus.svg`, `File:Dolby_TrueHD.svg` (page marks it as a possibly trademark-protected logo), `File:Dolby_Vision_2021_logo.svg` (licence not checked). These are trademarks: the files are **not committed** (`WindowsBuild` is git-ignored), so each machine needs its own `badges` folder.
- **Size:** every badge, drawn or official, is now exactly 24 px tall everywhere (`Badges.Height`; sizes passed by callers are ignored), so the bar, panel, menus and library match. Official logos were first drawn 1.3x and at different heights per screen; that was too large and inconsistent.
- **More official marks (user asked for DTS and any others):** from Wikimedia Commons, same kind of source as above: `File:DTS_(2020).svg` (DTS), `File:DTS-HD-MA.svg` (DTS-HD Master Audio, page marks it public domain), `File:DTS_X_B&W.png` (DTS:X; it has an opaque white background, so I made a derived copy whose alpha comes from darkness, the original was discarded), `File:Dolby-Digital.svg` (Dolby Digital). All local in `WindowsBuildadges`, not committed. Licences of the DTS (2020) and Dolby Digital pages were not checked.
- **Size, revised:** official marks are fitted into one 100 x 28 box (not forced to one height), so wide Dolby lock-ups and squarer DTS/Vision marks carry the same visual weight; text badges stay 24 px.
- **Still drawn, not official:** DTS-HD High Resolution Audio (no logo found), and HDR10, HLG and the plain labels (4K, SDR, PCM...). No Commons logo was found for HDR10, HDR10+ or HLG; the HDR10+ probe returned nothing. The official artwork for those would need to come from the Dolby/DTS/HDR10+ brand portals or from you (`hdr10.png`, `hlg.png`, `dts-hd-hra.png`).

## 9j. Playback froze after a restart (movie B on the TV)

| | |
|---|---|
| Symptom | Playback stopped (clock frozen, no error) on the TV through the HT-A9. Plain playback and a manual audio-track switch were fine. |
| Reproduced | `CineAdapt.Checks.exe player-freeze <file> bitstream\|pcm` drives the real `PlayerWindow`: after any `Restart` (Sound or Picture change, or the automatic restart on a display or audio-route change, which happens when the TV switches into HDR) the clock stayed at the same position with `pause=true`, `Failure` empty, nothing shown. Even channel PCM froze, so it was not the HT-A9 or exclusive bitstream. |
| Cause | `Restart` re-applies the audio track with `SelectAudio`. That read `pause` from the observed-property cache, which right after open still held the initial `--pause=yes`, so it "restored" a paused state. A failed or timed-out seek inside `SelectAudio` would also have left the player paused. |
| Fix | `SelectAudio` reads `pause` and `time-pos` from the player (not the cache) and restores the pause state in a `finally`. `Restart` switches tracks only when they differ from the player's own choice (no needless seek) and always sets the pause state explicitly, so a restart resumes exactly as it was. |
| Verified | Same scenarios on the movie B remux after the fix: PCM and bitstream restarts keep the clock moving for 30 s (0 repeated samples, 0 dropped frames); `audio-restart truehd` keeps TrueHD 7.1 `spdif-truehd` at 192 kHz, keeps track 2, and plays on. Self-test 103/103. |
| Not covered | Restart while paused was not run on hardware (the code path sets the same explicit state); the UI never shows an error for a failed Act (it only goes to the fallback line). |

## 9k. Skip marked scenes

| | |
|---|---|
| Where | Library card under Play: **Skip marked scenes** checkbox (applies to every movie), **Edit marked scenes…**, and a status line (`2 marked scenes · 4 s · skipped`, gold while active). In playback: the gear (Playback settings) has a **MARKED SCENES** section with the same checkbox, the status and **Edit marked scenes…**; the transport bar shows a pill (`Skipping N scenes` gold / `Skip off` grey; selecting it switches the setting) and the ranges as marks on the seek bar (red while skipped, faint while off; hovering a marked spot says "marked, skipped"). After each jump the status line says `Skipped marked scene 0:10 – 0:15` for 4 s. |
| Editor | One `start - end` per line (`00:12:30 - 00:13:48`, `mm:ss`, up to 3 decimals; en/em dash accepted; `#` lines ignored). Errors name the line and reason and disable Save; overlapping or touching ranges are merged on save (the summary says how many). **Clear all** asks for confirmation and removes only this movie's ranges. Keyboard/remote: Up/Down leave the text box at its first/last line, Left/Right cycle Save · Clear all · Cancel, Enter activates, Esc or Back cancels, Ctrl+S / Ctrl+Enter saves. Verified with real key presses (focus order logged). |
| Storage | `%LOCALAPPDATA%\CineAdapt\marked-scenes.json`: the setting plus, per movie, the merged ranges under SHA-256(lower-case file name + size). No path, title or playback history is stored. Bounded (1 MiB, 5000 movies, 500 ranges each), written atomically; a damaged file reads as empty. Deleting: Clear all in the editor, or delete the file. Turning skipping off keeps the ranges. |
| Enforcement | In `MpvBackend`, not in the UI. mpv's `end` property is armed 2 ms before the next range, so mpv itself stops audio and video there (`keep-open-pause=no` while skipping keeps the pause state); a backend guard loop then seeks exactly to the range end. Every seek (seek bar, chapters, ±10 buttons, arrow keys, mpv key bindings, media FF/rewind keys and `WM_APPCOMMAND` from remotes) goes through one rule: forward landing inside a range → its end; backward landing inside → 2 s before its start (never into the previous range; a range at 0 → its end); safe destinations unchanged; paused seeks stay paused. Ranges are handed to every new backend before `Open`, so restarts after picture, sound or route changes never show a range; a start inside a range opens at its end; a range reaching the end finishes the movie (replay from the end goes back to 0 or the first safe point). More than 12 jumps in 3 s stops skipping and reports a fault (seek-loop guard). |
| Verified (fixture) | `CineAdapt.Checks.exe skip` (58 checks, also in the self-test). Fixture `fixtures\skip-timecode.mkv` encodes the frame number in pixel colour and the millisecond in the audio sample; the sandboxed mpv writes its real output frames (`--vo=image`) and samples (`--ao=pcm`) to a check-only folder. Ranges 0–3, 10–15, 20–22.5, 36–40 (end): presented video 3.000–9.958, 15.000–19.958, 22.500–35.958 with **0 marked frames**; audio 2.999–9.997, 15.000–19.997, 22.499–35.997, **2 samples from inside a range, both from the last millisecond before a range end** (see the limit below). Paused seeks forward/backward/inside/raw-IPC show only safe frames and no audio. Real-time run: highest position before 20 s was 19.917, lowest after was 22.500. Disable plays the range, re-enable leaves it at once, reopen inside a range starts at its end, ranges at the start and end, replay. Real `PlayerWindow`: ranges survive a `Restart`, the setting applies to the running movie, ranges are kept. Full self-test 161 PASS. |
| Measured limits | After each jump mpv aligns audio to the first video frame and can emit **one audio sample (≈0.02 ms)** from the last millisecond before the range end; the check allows at most 1 such sample per jump and none from deeper inside. Playback stops up to 2 ms early before each range. |
| Not verified | The Xiaomi remote itself (its seek keys arrive as arrows or media keys, which go through the clamped path; no remote here). Boundary behaviour with HDMI bitstream passthrough to the HT-A9 (a jump in an encoded stream can only cut at a codec frame; not measured on the receiver). On the real GPU/WASAPI output the jump was checked by playback position (the `PlayerWindow` check); the frame- and sample-exact numbers come from mpv's own output in the sandbox. |

## 9l. Speed, hangs, cleanup, layout, Family mode (13 December 2026)

Requested: fix opening/seeking hangs and glitches, remove dead/redundant code, a shareable folder layout, aligned and subtler visuals, a structured editor, and (later) rename "Skip marked scenes" to **Family mode**.

| | |
|---|---|
| Main cause of the hangs on the user's movies | **The SanDisk Extreme external SSD (E:, exFAT) is failing reads, not the app.** The Windows System log has disk event 51 ("error … during a paging operation" on `\Device\Harddisk1\DR1`) 849 times on 8 Dec, 736 on 9 Dec, 707 on 13 Dec, plus USB events 196/205 (power draw while idle, re-enumeration after low power). Today every read of a movie on E: fails with "Access denied" even outside CineAdapt (PowerShell `File.OpenRead`, `head`), while listing folders works. The sandboxed header reader failed 20/20 on movie C (first attempt 10.1 s); the same reader passed on fixtures on C:. The app now reads the first 64 KiB itself before starting any helper and reports "Windows could not read this file: the drive reported a read error. Reconnect the drive (or copy the movie to the internal disk)…" instead of a parser error. Not changed: USB selective suspend or any power setting (system settings need the user's approval). |
| Seek queue | `IPlaybackBackend.Seek` no longer stacks: presses while a seek runs only move the destination (`PendingSeek`), one pump task runs the latest target. The time label and seek bar show the destination at once. Releasing Space/Tab on the seek bar no longer re-seeks. |
| Open path | Library launches reuse the device readings taken moments earlier (skips ~0.6 s of profiling; same display, < 30 s old, no errors); the runtime hash check runs in the background when the library opens (~0.3–0.45 s); the 18 mpv key bindings are sent together instead of one round trip each. |
| Glitch fixed | During a Family mode jump the backend armed the next scene before mpv cleared the old stop, so for an instant the stale stop paired with a scene at the end read as **end of movie** (check log: "end at 22.500 s, jumps 2"). In the app this could flip the play button to replay, and pressing it restarted the movie from 0. A stop now counts only at the armed boundary. Found by the self-test under load; the standalone check passed before and after. |
| Check harness | The checks' windows now keep their message loop 2 s after closing, so a device read in flight cannot crash the check process after every check passed (measured: exit 0xE0434352 "Invoke or BeginInvoke … before the window handle has been created"). The app is unaffected: its WPF loop outlives player windows. |
| Measured (`CineAdapt.Checks.exe responsiveness <file>`, generated 10-min 1080p H.264 + FLAC, 1.4 GB on C:) | Open 2.0 s (mpv start in the sandbox ~0.95 s of it); single +10 s 76 ms; five +10 s presses 150 ms apart coalesced, at destination 0.81 s after the first; seek bar to 50 % 316 ms, back to 20 % 307 ms; paused seek 283 ms and stays paused; UI stall max 49 ms; 0 drops, 0 rebuffers. **Not measured:** 4K HEVC remuxes on the user's drive (unreadable today). |
| Removed | Unused WinForms `Theme` helpers, `Cinema.Symbol`, `MpvBackend.Snapshot()`, `SkipStore.FilePath`, unused `using` directives (now reported by the build via `.editorconfig` IDE0005). |
| Layout | `Windows/scripts/` (setup, fixtures, measurement scripts), `Windows/native/` (C++ probes), feature folders inside each project (App: `Library/`, `Player/`, `FamilyMode/`, `Design/`; Core: `Playback/`, `Media/`, `Devices/`, `Audio/`, `FamilyMode/`, `Common/`; checks grouped the same way). `MacLibrary.cs` → `Library/LibraryWindow.cs`; one main type per file (`TransportOverlay`, `Cinema`, `SkipStore`, `FamilyModeStatus` split out). The tree is in `Windows/README.md`. `Windows/dolby-vision-sample.txt` moved to `docs/measurements/windows-dolby-vision-sample.txt`. |
| Visual | Focus rings 1.5 px at 60 % accent (dark ink on accent buttons), check box tick centred with a halo for keyboard focus, sizes under 1 GB shown in MB. Family mode editor is now a table: #, Start, End, Length, remove; checked per row as you type (red field and reason; overlaps say which rows join); Add scene; centred title, summary, setting and buttons; pasting `start - end` lines fills rows. Keyboard/remote: Up/Down by row, Left/Right between fields at the caret edge, Enter moves on (adds a row at the end), Delete on × removes, Esc/Back cancels, Ctrl+S saves. Checked by screenshots; the remote itself is still unverified. |
| Family mode | User-visible name of the feature: the setting is **Family mode**, the per-movie list is **Scenes to skip**; pill `Family mode · N scenes` / `Family mode off`. Storage file name kept (`marked-scenes.json`) so saved scenes carry over; internal mechanism names (`SkipRanges`, `SkipStore`) unchanged. |
| Verified | `build.ps1 -Test`: 161 PASS (Family mode checks 58 PASS, run alone twice with exit 0). |

## 9m. Public release preparation (13 December 2026)

User decisions: MIT license; fast-forward `main` to `windows-port`; v0.1.0 source-only pre-release; keep this log but replace the user's movie titles with "movie A–D" (older commits still contain them).

| | |
|---|---|
| Audit before publishing | Full history (26 commits, both branches) scanned: no keys, tokens, passwords or private keys; Dolby/DTS logo files were never committed; commit metadata carries the author's name and email (normal for GitHub). Test paths renamed from a real title to `Example.mkv`; `docs/measurements/windows-dolby-vision-avatar.txt` → `windows-dolby-vision-sample.txt`. |
| Front page | New root `README.md` (what it is, why, comparison, features with screenshots of generated test patterns only, quick start, architecture, status, FAQ). The previous Mac-focused README moved to `docs/MAC.md`. Screenshots cropped to the window so nothing behind it shows. |
| New docs | `docs/COMPARISON.md` (research with sources: forum requests for scene skipping and HDR confusion; VidAngel, Clean Media Player/Studio, ParentFilter, Kodi/MPlayer EDL, sensible-cinema, family-safe-player), `docs/FAMILY-MODE.md` (user guide), `LICENSE`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `SECURITY.md`, `CHANGELOG.md`, issue forms, pull request template, `windows.yml` CI (build only; the playback checks need the downloaded runtime and a desktop session). |
| Build | Native helpers now find MSVC through `vswhere` (`Windows/scripts/msvc.ps1`): any Visual Studio 2022+ edition or Build Tools, instead of a hard-coded VS 18 Community path. Rebuilt and verified here. |
| Not verified | Competitor details come from their own pages and forum posts (not tested). The CI workflow's first run is checked after the push. |

## 9n. See-through player after a picture change, Play/Pause key, remote OK (14 December 2026)

User report: the player "went transparent" after switching Picture from Automatic to HDR10 on movie B, froze for about 3 s two seconds in, and asked whether remote control still works.

| | |
|---|---|
| See-through player | Reproduced on every fixture with a new check (`picture-switch <file>`): a magenta window behind the player, the player's centre sampled from the screen. After any picture switch the new renderer window sat at the screen corner, 166 × 47, instead of over the player: mpv resized its own window when its first frame arrived, after CineAdapt had placed it (on a restart the first frame comes later, because playback resumes mid-movie). Fixes: `--auto-window-resize=no` (supported by the bundled mpv 0.42); the video surface now re-places the window whenever it drifts (checked every 50 ms for the first 5 s, then every 500 ms; reading another process's window rectangle sends it no message); the black backdrop stays until the new renderer has shown a frame (`PictureReady`). Now PASS on `hdr10`, `codecs` and `seek-1080p-10min` for Automatic → HDR10 Base → SDR → Automatic, with the window exactly on the player and the position kept. |
| Play/Pause media key | Did nothing: the key was handled as a key press and again as the `WM_APPCOMMAND` Windows makes from it, so it paused and resumed at once. Now left to `WM_APPCOMMAND` only (the same message remotes send). |
| Remote | New check (`remote <folder>`) with real key presses and remote commands: library Down/Up, **OK (Enter) now plays the selected movie** (it did nothing before, so a remote could not start a movie from the list), player Left/Right, number keys, Space, Play/Pause key, remote fast-forward / rewind / play-pause, all again after a picture switch. All passed when the PC was idle; the check stops sending keys if another window comes to the front. |
| Freeze at 2 s | Not reproduced: on the fixtures the clock never stops for more than 42 ms in the first 5 s, and the responsiveness check shows a 1.6 s open, 0 drops and 0 rebuffers. Movie B is on the external drive that logged thousands of read errors (disk event 51) and is now disconnected, so it could not be played here; a read stall there matches a multi-second freeze. Unknown until it is replayed from a healthy disk. |
| Tests | `build.ps1 -Test` 161 PASS; `skip` exit 0; `responsiveness`, `picture-switch` (3 fixtures) and `remote` as above. |

## 10. What remains and why it was not done

| Item | Blocker |
|---|---|
| Receiver-confirmed Atmos / enhanced HDMI mode | Submission of TrueHD Atmos is verified (9e); the HT-A9 decode readout and enabling the enhanced HDMI format on the HT-A9 input and TV port are user-side observations/settings. Then re-run `hdmi-baseline.ps1`. |
| Admin-only install location | Packaging/installer decision; not a code-only change. |
| Minimal mpv/FFmpeg build | Needs approval to download source and toolchains (AGENTS.md safety rule 1); large separate effort. |
| Sandboxing the UI broker | Architectural change (the broker enumerates folders and opens the selected file with the user's rights by design); needs a design review. |
| Object renderer in playback | Renderer exists and is verified offline (section 8). Needs a TrueHD packet demuxer for MKV, a clock-locked WASAPI output with mpv audio off, and a loud, real Atmos sample to judge quality. |
| Profile 7 FEL reconstruction | Not started. Needs FFmpeg development libraries with internal `ff_dovi_*` RPU parsing (download/build approval), two HEVC decodes, an HLSL compose stage and HDR10 swap chain inside a sandboxed helper, and an FEL sample to verify against; none exists locally. Multi-week; must not be claimed until then. |
