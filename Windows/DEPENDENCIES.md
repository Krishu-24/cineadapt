# Windows development dependencies

## Optional object decoder inputs

The user separately approved local Rust tools and the reviewed object decoder on 5 December 2026. `setup-object-tools.py` pins Rust 1.95.0 to official manifest SHA-256 `821ff14e4c4a1cbe1e8915f35aff0a3fbbdf8d293ad48ab8f31e3b0440c581f9` and verifies each component archive before extracting its bin/lib files. It runs no installers. Rust uses the MIT/Apache-2.0 licenses; retain bundled third-party notices.

| Official Windows component | Archive SHA-256 |
|---|---|
| cargo | `cab2606cb2d0aa31c55d50512fe07a9f15e893227566fbeb448306760cd0d2bf` |
| rustc | `4cb1f3b578adc6541cbe13a6f85f1fd8c0ce643d90b506a36dee24c680864c67` |
| rust-std | `7c659bdc88646e7e1befa370881bd311be87b26f006933a28b40dcab2f7cc832` |

The source is the existing reviewed Apache-2.0 upstream `truehdd` revision `1f626f03c565b2fe71dab4a683c6fea61165cd03`, exact GitHub archive SHA-256 `ca0e034cb3b22263238f04acb2878b2fe9fd748663ce1809361cabda55d75b4b`. Its 12 selected registry archives are verified against the upstream lock; their names, versions and digests are recorded in `object-registry-lock.json`. The decoder's Rust source is unchanged. Its local manifest omits unused optional Evolution-protection dependencies, matching the earlier Mac experiment. The CineAdapt FFI bridge is copied from `Streaming/TrueHDObjects.rs`.

The four build scripts in anyhow, proc-macro2, quote and thiserror contain compiler probes/generated output; thiserror-impl is a build-time procedural macro. Those execute only in the separate offline build AppContainer, not in the UI or download step. Existing source review is described in `docs/SECURITY.md`; no new vulnerability-audit or certified rendering claim is made. The installed Microsoft linker/import libraries are copied locally for that build, not redistributed as a player dependency. Decoder output remains a separate development probe, not an enabled audio renderer.

## Playback runtime

The Windows shell targets .NET 10 (LTS). `setup-dotnet.ps1 -Approved` downloads the pinned SDK 10.0.404 zip (`dotnet-sdk-10.0.404-win-x64.zip`) from Microsoft's build CDN, verifies it against the SHA-512 published in Microsoft's [release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json) (the digest is pinned in the script), rejects unsafe archive members and extracts it into ignored `WindowsBuild/dotnet`. It runs no installer and changes no PATH, registry or system setting; delete `WindowsBuild/dotnet` to remove it. The built executables locate that runtime through an app-relative apphost. There are no NuGet packages (`nuget.config` clears all package sources). The native probes still use the installed Visual Studio C++ tools. Build outputs and downloaded tools stay in ignored `WindowsBuild/`.

A release build would instead bundle the runtime (self-contained publish) or require the installed .NET Desktop Runtime; that decision belongs to packaging and is not made here.

The user approved project-local mpv and FFmpeg downloads on 5 December 2026. `setup-runtime.ps1 -Approved` pins the following archives from the build provider linked by [mpv's installation page](https://mpv.io/installation/). These are third-party builds, not Microsoft or CineAdapt certified binaries.

| Component | Build | Archive SHA-256 |
|---|---|---|
| mpv x86-64 | 20261204 / 97f1d50712 | `6c80424a11a5efd1f08b2a444af4111eec2d480ee5eef0992c2103d5058a9325` |
| FFmpeg x86-64 | 2c28a8c9a / release 20261204 | `278030494ce1a7d95ad7858f11f67fe7297a3a80b888c8efd5c13a8e9cc9bfac` |

Digests were read from the [provider's GitHub release API](https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/tags/20261204). Archive integrity is checked before extraction; executable and DLL hashes are retained in a local runtime lock and checked before launch. Keep the accompanying copyright/license notices. mpv and this FFmpeg distribution include GPL components; redistribution requires complying with the exact bundled licenses and corresponding-source obligations. This development download is not a release packaging or full transitive source/security audit.

Runtime design references: [mpv manual](https://mpv.io/manual/stable/), [Windows AppContainer isolation](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation), [process attributes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute). Upstream codec or renderer support is not evidence of physical output fidelity.
