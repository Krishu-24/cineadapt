# Architecture

## Recommendation

Use a staged hybrid architecture. Swift owns policy, UI, Apple capability discovery, lifecycle, and diagnostics. A sandboxed parser service owns untrusted media inspection. An interchangeable backend owns playback. Begin with an external mpv process because crashes and licensing boundaries are clearer; evaluate libmpv only after the sandboxed pipeline works; use native Metal/AVFoundation selectively where experiments show a real quality or reliability advantage.

```text
Sandboxed SwiftUI app
  ├─ System / display / audio snapshots (Apple APIs)
  ├─ Capability registry (facts + evidence + verification)
  ├─ Pure playback optimizer
  ├─ Diagnostics state (requested ≠ observed)
  ├─ XPC media analyzer (read-only scoped file → normalized metadata)
  └─ Playback backend protocol
       ├─ external mpv adapter (first)
       ├─ libmpv adapter (later evaluation)
       └─ native AVFoundation/Metal experiment (targeted fallback)
```

## Why this split

- AVFoundation and VideoToolbox integrate well with EDR and hardware decode, but Matroska and enthusiast codec/metadata coverage are not sufficient as the only demux/playback path.
- FFmpeg offers broad parsing and decoding, but placing it in the UI process makes malformed files a much larger risk.
- mpv provides mature timing, tracks, subtitles, FFmpeg demux/decode, VideoToolbox, and libplacebo rendering. It also has a large attack surface and an explicitly insecure JSON IPC protocol, so process isolation matters.
- libplacebo is the strongest reusable color/tone-mapping candidate. It can consume HDR10+, Dolby Vision metadata, and—at current versions—Profile 7 enhancement layers. Capability is not proof of correct macOS output.
- A native Metal EDR renderer offers the most control but would require us to own frame scheduling, color transforms, subtitles/compositing, and many fallbacks. It should remain an experiment until it beats the mature backend measurably.

## Data contracts

`SystemProfile` and `MediaAnalysis` are immutable facts. Every host fact carries or implies an evidence source. `PlaybackPlan` is a request and must always begin unverified. Runtime telemetry later produces `ObservedPlaybackState`; only their comparison may drive a verified diagnostic badge.

The optimizer is pure: identical inputs must generate identical output. It may propose ordered fallbacks but never launches a process or mutates system state.

## Display and HDR semantics

- `potentialEDRHeadroom > 1`: the display can support EDR, not that it currently does.
- `currentEDRHeadroom > 1`: EDR values may currently be usable; it is dynamic and must be queried near rendering.
- Dolby Vision RPU parsing: metadata processing capability only.
- Dolby Vision mapped to EDR: our renderer interprets metadata and produces extended-range pixels.
- Certified Dolby Vision output: must remain false unless a licensed, end-to-end signaled path is independently proven.

## Backend lifecycle

The future mpv adapter gets a user-selected read-only URL, a generated option allowlist, and a private IPC endpoint. It cannot inherit user config, load scripts, run ytdl, browse folders, or accept network URLs. A watchdog owns it and can terminate/restart it without taking down the UI. The app never sends raw user strings as mpv commands.
