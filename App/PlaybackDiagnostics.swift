import Foundation

struct PlaybackDiagnostics {
    struct Renderer {
        let frames: Int
        let dropped: Int
    }

    let rebuffers: Int
    let lastSeekDelay: TimeInterval?
    let renderer: Renderer?
    let resources: String

    var summary: String {
        let seeks = lastSeekDelay.map { "Last seek \($0.formatted(.number.precision(.fractionLength(2)))) s" }
            ?? "Last seek unavailable"
        let frames = renderer.map { "Renderer dropped \($0.dropped) of \($0.frames) frames" }
            ?? "Renderer frame metrics unavailable"
        return "Rebuffers \(rebuffers) · \(seeks) · \(frames)"
    }
}
