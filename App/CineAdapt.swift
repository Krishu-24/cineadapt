import SwiftUI
import AppKit

@main
enum CineAdaptEntry {
    @MainActor static func main() {
        let arguments = CommandLine.arguments
        if arguments.dropFirst().first == "--check-movie-display" {
            DeveloperChecks.runDisplay(Array(arguments.dropFirst(2)))
        }
        if arguments.dropFirst().first == "--check-speaker-playback" {
            DeveloperChecks.runSpeakerPlayback(Array(arguments.dropFirst(2)))
        }
        if arguments.count == 2 { DeveloperChecks.run(arguments[1]) }
        CineAdaptApp.main()
    }
}

struct CineAdaptApp: App {
    @StateObject private var player = StreamWindowController()

    var body: some Scene {
        Window("CineAdapt", id: "library") { LibraryView(player: player) }
            .defaultSize(width: 1080, height: 730)
    }
}
