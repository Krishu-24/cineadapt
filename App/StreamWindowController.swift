import AppKit
import SwiftUI

@MainActor final class StreamWindowController: NSObject, ObservableObject, NSWindowDelegate {
    private let presentation = StreamPresentation()
    private var window: StreamPlayerWindow?
    private var request: LibraryPreviewRequest?
    private var playback: StreamPlayback?
    @Published private var reportedDelivery: PlaybackDelivery?

    func delivery(for inspection: AnalyzerClient.Request?) -> PlaybackDelivery? {
        guard let inspection, request?.folder === inspection.folder,
              request?.movie.id == inspection.movie.id else { return nil }
        return reportedDelivery
    }

    func open(_ request: LibraryPreviewRequest) {
        let window = self.window ?? makeWindow(on: NSApp.keyWindow?.screen)
        if playback?.isOpen != true || self.request?.folder.url != request.folder.url ||
            self.request?.movie.id != request.movie.id {
            playback?.close()
            reportedDelivery = nil
            self.request = request
            let stream = StreamPlayback()
            playback = stream
            presentation.showsAdvanced = false
            window.playback = stream
            window.title = request.movie.name
            let host = NSHostingView(rootView: StreamWindow(openFile: {
                try SelectedFile.open(request.folder.url, name: request.movie.id)
            }, stream: stream,
                presentation: presentation, toggleFullScreen: { [weak self] in self?.toggleFullScreen() },
                deliveryChanged: { [weak self, weak stream] delivery in
                    guard let self, let stream, self.playback === stream else { return }
                    self.reportedDelivery = delivery
                }))
            host.sizingOptions = []
            window.contentView = host
        }
        window.makeKeyAndOrderFront(nil)
    }

    private func makeWindow(on screen: NSScreen?) -> StreamPlayerWindow {
        let rect = Self.initialFrame(in: (screen ?? NSScreen.main)?.visibleFrame)
        let window = StreamPlayerWindow(contentRect: rect, styleMask: [.titled, .closable, .miniaturizable, .resizable],
                                        backing: .buffered, defer: false)
        window.presentation = presentation
        window.contentMinSize = NSSize(width: 480, height: 320)
        window.collectionBehavior.insert(.fullScreenPrimary)
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.delegate = self
        if screen != nil || NSScreen.main != nil {
            window.setFrameOrigin(rect.origin)
        } else {
            window.center()
        }
        self.window = window
        return window
    }

    static func initialFrame(in visible: NSRect?) -> NSRect {
        guard let visible else { return NSRect(x: 0, y: 0, width: 940, height: 610) }
        let width = min(940, visible.width)
        let height = min(610, max(320, visible.height - 44))
        return NSRect(x: visible.midX - width / 2, y: visible.midY - height / 2, width: width, height: height)
    }

    static func checkLayout() -> Int32 {
        _ = NSApplication.shared
        guard StreamPlayerWindow.checkShortcuts() else {
            print("Playback shortcut mapping failed.")
            return 1
        }
        let controller = StreamWindowController()
        let window = controller.makeWindow(on: NSScreen.main)
        defer { window.close() }
        let stream = StreamPlayback()
        let surface = StreamSurface.Surface(video: stream.video, pictureOutput: .standardSource)
        window.contentView = surface
        for size in [NSSize(width: 820, height: 500), NSSize(width: 1512, height: 982)] {
            window.setContentSize(size)
            surface.layoutSubtreeIfNeeded()
            guard window.collectionBehavior.contains(.fullScreenPrimary),
                  surface.bounds.size == size, stream.video.frame == surface.bounds,
                  stream.video.contentsScale == window.backingScaleFactor,
                  stream.video.videoGravity == .resizeAspect, stream.video.superlayer === surface.layer else {
                print("Player surface did not preserve aspect-fit backing geometry at \(size).")
                return 1
            }
        }
        print("Player window shortcut mapping, native fullscreen, and aspect-fit resizing passed.")
        return 0
    }

    private func toggleFullScreen() {
        guard !presentation.transitioning else { return }
        window?.toggleFullScreen(nil)
    }

    func windowWillEnterFullScreen(_ notification: Notification) { presentation.transitioning = true }
    func windowWillExitFullScreen(_ notification: Notification) { presentation.transitioning = true }

    func windowDidEnterFullScreen(_ notification: Notification) { updatePresentation() }
    func windowDidExitFullScreen(_ notification: Notification) { updatePresentation() }
    func windowDidFailToEnterFullScreen(_ window: NSWindow) { updatePresentation() }
    func windowDidFailToExitFullScreen(_ window: NSWindow) { updatePresentation() }

    private func updatePresentation() {
        presentation.fullScreen = window?.styleMask.contains(.fullScreen) == true
        presentation.transitioning = false
    }

    func windowWillClose(_ notification: Notification) {
        playback?.close()
        playback = nil
        reportedDelivery = nil
        request = nil
        window = nil
        presentation.showsAdvanced = false
        updatePresentation()
    }
}
