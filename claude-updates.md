# claude-updates.md

A running record of every change or addition Claude has made to this repository, with the reason for each. Newest entries are at the bottom of each section. Evidence (check counts, measurements) is as recorded at the time; see the commit for the code. Unknown stays unknown: where something was not verified, the entry says so.

Scope: the Windows port on branch `windows-port`. The Mac and iPad targets were not changed.

## How to read an entry

`commit` · what changed · **why** · verification

---

## 1. Windows baseline and player (commits `fe2ab83`, `fe85d1e`)

- **Established the baseline and Windows handoff** (`fe2ab83`) · imported the existing repo state and the ChatGPT-built Windows port onto `windows-port`. **Why:** to have a reviewable starting point before changing anything.
- **Windows player** (`fe85d1e`) · WPF library, isolated mpv backend, device handling. **Why:** commit the previously uncommitted port so later hardening could be diffed against it. Verified baseline: 57 checks → 65 PASS by the end of hardening.

## 2. Sandbox hardening (commits `d6df254`, `acb5447`, `e3f604e`)

- **Helper exploit mitigations and job UI limits** (`d6df254`) · process mitigation policy (DEP, SEHOP, heap terminate, ASLR, strict handles, extension points off, CFG, no remote/low-label images) and job UI restrictions (no clipboard, system parameters, display settings, atoms, desktop, logoff). Deliberately *not* applied: dynamic-code prohibition, Win32k lockdown, signature-only images (GPU drivers and the window surface need them). **Why:** AGENTS.md requires the helper to be bounded and contained; the previous AppContainer had no exploit mitigations. Read back from inside the helper by `IsolationProbe`.
- **Isolated video window no longer shares the UI's window tree** (`acb5447`) · removed `SetParent` child/owner relations; independent popup moved by a worker thread; transport overlay is topmost while visible. **Why:** a cross-process child/owner joins both processes' message queues, so a hung helper blocked the UI thread (measured 4.2 s until the watchdog killed it; now about 21 ms).
- **Verify-then-hold runtime files, reversible sandbox grants** (`e3f604e`) · runtime files are hash-checked once and held open with write/rename/delete denied; AppContainer folder grants are written only when missing and `--cleanup-sandbox` removes them and the profiles; removed the ACL edits/TOCTOU in the runtime check. **Why:** close the gap between verification and launch, and make the ACL changes reversible. Does **not** make the lock a trust root (see section 7).

## 3. .NET 10 restructure (commit `800ef81`)

- **SDK-style solution** · `Windows/CineAdapt.Windows.slnx` with `Core`, `Devices`, `Sandbox`, `Playback`, `App` and `tests/CineAdapt.Checks`. **Why:** AGENTS.md says UI types, mpv strings and JSON must not cross domain boundaries; one csc invocation of one folder could not enforce that. The shipped client no longer carries check or tool entry points.
- **Pinned project-local SDK** · `setup-dotnet.ps1 -Approved` (SDK 10.0.404, SHA-512 verified, no installer, no PATH/registry change), `dotnet.ps1`, `nuget.config` with all sources cleared (zero NuGet). **Why:** AGENTS.md safety rule 1: no installs or system changes without approval. The approval was the user's "Do .NET restructure".
- **App-relative apphost** · `Directory.Build.targets` rewrites the built apphost with the SDK's own task. **Why:** the SDK embeds `AppHostRelativeDotNet` only on publish, so the built exe looked for a system .NET and showed Microsoft's "install .NET" dialog. Confirmed from the host trace and fixed; runs with no system .NET and no `DOTNET_ROOT`.
- **`System.Text.Json` replaces `JavaScriptSerializer`** · same 2 MB / depth-48 bounds and value shapes. **Why:** the old serializer does not exist on .NET 10.
- **First-run race fix** · `SandboxedProcess.Start` now serializes AppContainer profile creation and first grants (`profileGate`). **Why:** the library inspector and the player started helpers together on first run and failed with HRESULT `8007000a`. Reproduced after a cleanup; fixed; playback verified.
- Updated `build.ps1`, `check-scale.ps1`, README, DEPENDENCIES.md, WINDOWS-ARCHITECTURE.md, `.gitignore`. Verified: 65/65, isolation probe, sparse-file scale check, sandbox cleanup, visual check.

## 4. `IPlaybackBackend` (commit `a3ce1b8`)

- **Typed backend contract in Core** · observed state (tracks, chapters, position, output formats), typed commands, window placement. `MpvBackend` is the only code that knows mpv property names, option strings and IPC JSON; `Backends.Create()` is the single selection point. `SourcePresentation` and `Diagnostics` moved to Core and read only the contract. **Why:** AGENTS.md names `PlaybackBackend` a replaceable adapter ("external mpv first, libmpv or native later"). A different backend now needs a new implementation and its own isolation review, not UI changes.
- 3 new checks (68/68); player renders identically.

## 5. Formatting (commit `129fbf8`)

- **`.editorconfig` + `dotnet format whitespace`** · one statement per line. **Why:** the sandbox, IPC and playback code were dense one-line chains that cannot be reviewed. No behaviour change: 68/68 and an identical screenshot. About 56 lines over 220 characters remain (long single expressions and tables).

## 6. Hardware baseline recorder (commit `491d33f`)

- **`Windows/hdmi-baseline.ps1` / `CineAdapt.Checks.exe baseline`** · read-only record of every attached display (DXGI, DisplayConfig, EDID) and every active audio endpoint (formats, spatial capacity, exclusive-mode PCM matrix, IEC 61937 acceptance) plus blank manual rows. EDID parser (`Core/Edid.cs`) is pure; serial numbers are never read. **Why:** the user asked for the real-hardware HDMI baseline; the route is not connected, so the tool makes it one command once it is. API readings, sink advertisements and manual observations stay separate (AGENTS.md rules 5 and 10).
- **Honest HDR reading** · Windows' advanced-colour flags are interpreted (enabled + wide-colour-enforced is automatic colour management, not HDR). **Why:** the first laptop-only run would otherwise have read as "HDR on".
- 7 new checks (75/75). The HDMI baseline itself is **not** taken: the Mi TV endpoint is known to Windows but not present.

---

## 7. Signed runtime lock (this update)

- **`claude-updates.md`** (this file) · created at the repo root. **Why:** the user asked for a maintained record of every change and its reason.
- **`Sandbox/RuntimeTrust.cs`** · optional ECDSA P-256 / SHA-256 signature over `runtime-lock.json` (`runtime-lock.sig`, base64 IEEE P1363). When a publisher public key is pinned into the build (`AssemblyMetadata CineAdapt.RuntimePublicKey`, set with `build.ps1 -RuntimePublicKey`), `Runtime.Verify` refuses a missing or non-matching signature before trusting any file. **Why:** the previous lock could be rewritten by anyone who could write the runtime folder, so it detected accidents, not tampering. Development builds pin no key and enforce nothing, and say so.
- **`Runtime.Verify` now parses the same bytes it verifies** · it reads the held lock stream once into a buffer for both. **Why:** avoids a verify-then-reparse gap.
- **`WritableByStandardUsers` / `RuntimeTrust.Describe`** · reports whether the runtime folder is writable by the current user or a broad group. **Why:** honest diagnostics; signing does not help if same-user code can replace the app, and the report keeps that visible (deny rules are not evaluated, so it can overstate).
- **Tools** · `CineAdapt.Checks.exe new-runtime-key <dir>` (private key written with an ACL for the current user only, never overwritten) and `sign-runtime <key.pem>`. The private key stays outside the repository.
- **Verification** · 4 new checks (79/79): sign/verify round trip; tamper, wrong key, malformed signature and malformed key rejected; enforcement through `Runtime.Verify` against the real lock (unsigned refused, forged refused, correct accepted); writable-folder report. End to end with a real pinned key: unsigned build aborted at the first helper start (29 checks ran), signed passed 79/79. The test key and signature were removed and the build restored to the development state.
- **Not done** · admin-only install location (needs an installer and the user's packaging decision); key custody (user's decision); the installed `mpv`/`FFmpeg` are still third-party builds, not rebuilt.

## 8. What remains and why it was not done

| Item | Blocker |
|---|---|
| HDMI baseline on real hardware | Route not connected; needs the user to wire Legion → HT-A9 → Mi TV and fill the TV/receiver rows. Tool is ready (`hdmi-baseline.ps1`). |
| Admin-only install location | Packaging/installer decision; not a code-only change. |
| Minimal mpv/FFmpeg build | Needs approval to download source and toolchains (AGENTS.md safety rule 1); large separate effort. |
| Sandboxing the UI broker | Architectural change (the broker enumerates folders and opens the selected file with the user's rights by design); needs a design review. |
| Windows TrueHD object renderer, Profile 7 FEL | Research-scale work; the object decoder builds offline but a source-timed spatial renderer and a dual-layer reconstruction path are not started. |
