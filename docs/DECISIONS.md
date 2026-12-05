# Architecture decision record

## Native library analyzer · November 2026

- A signed integration test exposed a Team ID mismatch for locally ad-hoc signed Homebrew dylibs under hardened library validation. The GUI uses a bounded Swift reader for Matroska track headers in its XPC service. This keeps Apple's validation enabled and the local build small. The standalone CLI retains ffprobe for comparison.
- The analyzer is a metadata reader. Future codec rendering and frame-level metadata handling belong to the playback backend. Design references: [Matroska element specification](https://www.matroska.org/technical/elements.html) and [EBML variable-length integers](https://www.rfc-editor.org/rfc/rfc8794.html).

## ADR-001 — Swift domain core, replaceable playback backend

**Decision:** Keep host profiling, normalized metadata, optimization, and diagnostics in Swift with backend protocols.

**Reason:** Apple APIs and native UI fit Swift; playback engines will evolve. Policy must remain testable without decoding video.

## ADR-002 — external ffprobe now, XPC parser next

**Decision:** The CLI uses direct `Process` execution with no shell, a fixed executable search list, a minimal environment, a closed stdin handle, a 20-second timeout, a 16 MiB stdout cap, and a 64 KiB stderr cap. The GUI will move parsing to XPC.

**Reason:** FFmpeg parsing breadth is valuable, but malformed media must not share the UI failure domain.

## ADR-003 — external mpv before libmpv

**Decision:** First playback uses a separately supervised mpv process. libmpv remains an evaluation target.

**Reason:** It provides broad MKV/timing/render support while preserving crash and integration boundaries. Embedding can improve UX later but expands ABI, packaging, and licensing coupling.

## ADR-004 — no playback claim without observation

**Decision:** Plans start `verified: false`; future diagnostics keep requested and observed states separate.

**Reason:** Metadata support, decoder support, renderer support, OS composition, and display signaling are different layers. Conflating them produces false HDR/Dolby/audio claims.

## ADR-005 — EDR mapping is the initial macOS HDR description

**Decision:** Describe mpv/native extended-range output as HDR/Dolby metadata mapped to macOS EDR unless end-to-end native signaling is measured.

**Reason:** This matches the observable Apple rendering model and avoids calling metadata processing “certified Dolby Vision.”

## ADR-006 — local files only and no inherited mpv customization

**Decision:** The planned backend starts with `--no-config`, `--load-scripts=no`, `--ytdl=no`, and `--use-filedir-conf=no`. Networking, plugins, arbitrary shaders, and user scripts are outside the initial scope.

**Reason:** mpv configuration and scripting are powerful code-execution surfaces unrelated to local cinema playback.

## ADR-007 — decoded PCM is the honest audio baseline

**Decision:** Plan for compatible PCM output before any encoded passthrough claim.

**Reason:** Codec metadata does not prove that macOS, CoreAudio, the connection, receiver, and selected route can bitstream Atmos, DTS:X, TrueHD, or DTS-HD MA.
