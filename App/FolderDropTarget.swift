import SwiftUI
import AppKit

struct FolderDropTarget: View {
    let received: ([URL]) -> Void
    @State private var highlighted = false

    var body: some View {
        Label("Drop a movie folder here", systemImage: "folder.badge.plus")
            .font(.callout)
            .foregroundStyle(highlighted ? Color.accentColor : Color.secondary)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 11)
            .background {
                RoundedRectangle(cornerRadius: 8)
                    .fill(highlighted ? Color.accentColor.opacity(0.15) : Color.secondary.opacity(0.06))
            }
            .overlay {
                Destination(received: received, highlight: { highlighted = $0 })
            }
    }

    private struct Destination: NSViewRepresentable {
        let received: ([URL]) -> Void
        let highlight: (Bool) -> Void

        func makeNSView(context: Context) -> DropView {
            let view = DropView()
            view.registerForDraggedTypes([.fileURL])
            updateNSView(view, context: context)
            return view
        }

        func updateNSView(_ view: DropView, context: Context) {
            view.received = received
            view.highlight = highlight
        }
    }

    private final class DropView: NSView {
        var received: (([URL]) -> Void)?
        var highlight: ((Bool) -> Void)?

        override func draggingEntered(_ sender: any NSDraggingInfo) -> NSDragOperation {
            let accepts = sender.draggingSourceOperationMask.contains(.copy)
            highlight?(accepts)
            return accepts ? .copy : []
        }

        override func draggingExited(_ sender: (any NSDraggingInfo)?) {
            highlight?(false)
        }

        override func draggingEnded(_ sender: any NSDraggingInfo) {
            highlight?(false)
        }

        override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
            highlight?(false)
            let pasteboard = sender.draggingPasteboard
            // Read Finder's URL objects while the drag session still exists.
            // Recreating a URL from a path may lose the drag's sandbox grant.
            let urls = pasteboard.readObjects(forClasses: [NSURL.self],
                options: [.urlReadingFileURLsOnly: true])?.compactMap { $0 as? URL } ?? []
            received?(urls)
            return true
        }
    }
}
