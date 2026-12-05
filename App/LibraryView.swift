import SwiftUI
import AppKit

struct LibraryView: View {
    @ObservedObject var player: StreamWindowController
    @State private var folderName: String?
    @State private var movies: [LibraryMovie] = []
    @State private var selected: String?
    @State private var hovered: String?
    @State private var pinned: LibraryMovie?
    @State private var search = ""
    @State private var status = ""
    @State private var demo = false
    @State private var scan: Task<Void, Never>?
    @State private var folder: FolderAccess?
    @State private var folderNotice = ""
    @State private var output = OutputReading()
    @State private var showingPreview = false
    @State private var moviePreview: LibraryPreviewRequest?
    @StateObject private var analyzer = AnalyzerClient()

    var request: AnalyzerClient.Request? {
        guard let folder, let inspected, !demo else { return nil }
        return .init(folder: folder, movie: inspected)
    }

    var visible: [LibraryMovie] {
        search.isEmpty ? movies : movies.filter { $0.name.localizedCaseInsensitiveContains(search) }
    }
    var inspected: LibraryMovie? {
        pinned ?? visible.first { $0.id == (hovered ?? selected) }
    }

    var body: some View {
        VStack(spacing: 0) {
            header
            if folderName == nil {
                emptyLibrary
            } else {
                Rectangle().fill(CinemaPalette.edge).frame(height: 1)
                HStack(spacing: 0) {
                    sidebar.frame(width: 238)
                    Rectangle().fill(CinemaPalette.edge).frame(width: 1)
                    ScrollView {
                        if let movie = inspected {
                            details(movie)
                        } else {
                            Text("Select a movie").font(.title2).foregroundStyle(.secondary)
                                .padding(.top, 70).frame(maxWidth: .infinity)
                        }
                    }
                }
            }
        }
        .background(CinemaPalette.canvas)
        .preferredColorScheme(.dark)
        .frame(minWidth: 760, minHeight: 500)
        .sheet(isPresented: $showingPreview) { NativePreview() }
        .sheet(item: $moviePreview) { LibraryPreview(request: $0) }
        .background(OutputMonitor { reading in
            if reading != output { output = reading }
        }.frame(width: 0, height: 0))
        .onChange(of: search) { _ in hovered = nil }
        .task(id: request) {
            let target = request
            do { try await Task.sleep(nanoseconds: 220_000_000) } catch { return }
            guard !Task.isCancelled, target == request else { return }
            analyzer.select(target)
        }
        .onExitCommand { pinned = nil }
        .onDisappear { clear() }
    }

    private var header: some View {
        ZStack {
            Text("Library").font(.subheadline.weight(.semibold)).foregroundStyle(.secondary)
                .accessibilityAddTraits(.isHeader)
            HStack(spacing: 9) {
                Image(systemName: "film").font(.system(size: 18, weight: .medium))
                    .foregroundStyle(CinemaPalette.highlight)
                Text("CineAdapt").font(.headline)
                Spacer()
                if folderName != nil {
                    Button(action: chooseFolder) { Label("Choose Folder…", systemImage: "folder") }
                        .keyboardShortcut("o")
                }
                Menu {
                    Button("Playback Preview…") { showingPreview = true }
                    if folderName != nil { Button("Forget Collection", action: clear) }
                } label: {
                    Label("Library Options", systemImage: "ellipsis.circle").labelStyle(.iconOnly)
                }
                .menuIndicator(.hidden).menuStyle(.borderlessButton).fixedSize()
            }
        }
        .padding(.horizontal, 24).padding(.vertical, 16)
    }

    private var emptyLibrary: some View {
        VStack(spacing: 16) {
            librarySymbol("film.stack")
            Text("Your movie library")
                .font(.system(size: 38, weight: .semibold))
                .accessibilityAddTraits(.isHeader)
            Button(action: chooseFolder) {
                actionLabel("Choose Folder…", symbol: "folder")
            }
            .buttonStyle(.plain).keyboardShortcut("o")
            FolderDropTarget(received: dropFolder).frame(maxWidth: 310)
            Button("Explore sample details", action: loadDemo).buttonStyle(.plain)
                .foregroundStyle(.secondary).font(.callout)
            if !folderNotice.isEmpty { Text(folderNotice).font(.callout).foregroundStyle(.secondary) }
            if !status.isEmpty { Text(status).font(.callout).foregroundStyle(.secondary) }
        }
        .multilineTextAlignment(.center)
        .padding(28)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background {
            RadialGradient(colors: [CinemaPalette.highlight.opacity(0.11), .clear],
                           center: .center, startRadius: 5, endRadius: 320)
        }
    }

    private func librarySymbol(_ name: String) -> some View {
        Image(systemName: name).font(.system(size: 23, weight: .light))
            .foregroundStyle(CinemaPalette.highlight)
            .frame(width: 51, height: 51)
            .background(CinemaPalette.highlight.opacity(0.10), in: RoundedRectangle(cornerRadius: 14))
            .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(CinemaPalette.highlight.opacity(0.2)) }
            .accessibilityHidden(true)
    }

    private func actionLabel(_ title: String, symbol: String) -> some View {
        Label(title, systemImage: symbol)
            .font(.subheadline.weight(.semibold))
            .foregroundStyle(.black)
            .padding(.horizontal, 21).padding(.vertical, 10)
            .background(CinemaPalette.highlight, in: Capsule())
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(folderName ?? "Movies").font(.headline).lineLimit(2)
                .padding(.horizontal, 16).padding(.top, 18)
                .accessibilityAddTraits(.isHeader)
            HStack(spacing: 8) {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                TextField("Filter movies", text: $search).textFieldStyle(.plain)
                Text(visible.count.formatted()).font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                    .accessibilityLabel("\(visible.count) movies")
            }
            .padding(8).background(.white.opacity(0.055), in: RoundedRectangle(cornerRadius: 7))
            .padding(.horizontal, 14)

            if visible.isEmpty {
                Text(status.isEmpty ? (search.isEmpty ? "No MKVs in this folder." : "No matching movies.") : status)
                    .font(.callout).foregroundStyle(.secondary).padding(16)
                Spacer()
            } else {
                List(visible, selection: $selected) { movie in
                    HStack(spacing: 9) {
                        Image(systemName: "film")
                            .foregroundStyle(selected == movie.id ? CinemaPalette.highlight : .secondary)
                        Text(movie.name)
                            .font(.callout.weight(selected == movie.id ? .semibold : .regular))
                            .lineLimit(1).truncationMode(.middle)
                    }
                    .padding(.vertical, 6)
                    .contentShape(Rectangle())
                    .onHover { inside in
                        if inside { hovered = movie.id }
                        else if hovered == movie.id { hovered = nil }
                    }
                    .tag(movie.id)
                    .listRowBackground(selected == movie.id ? CinemaPalette.highlight.opacity(0.09) : Color.clear)
                }
                .listStyle(.sidebar).scrollContentBackground(.hidden)
                .onChange(of: selected) { _ in hovered = nil }
                if !status.isEmpty { Text(status).font(.caption).padding(.horizontal, 16) }
            }
            if !folderNotice.isEmpty {
                Text(folderNotice).font(.caption).foregroundStyle(.secondary).padding(.horizontal, 16)
            }
            FolderDropTarget(received: dropFolder)
                .padding(.horizontal, 14).padding(.bottom, 14)
        }
        .frame(maxHeight: .infinity, alignment: .topLeading)
        .background(CinemaPalette.sidebar)
    }

    private func details(_ movie: LibraryMovie) -> some View {
        let tracks = demo ? sampleTracks(for: movie) : analyzer.displayed == request ? analyzer.tracks : []
        let delivery = demo ? nil : player.delivery(for: request)
        return VStack(spacing: 23) {
            movieHero(movie, playing: delivery != nil)
            if tracks.isEmpty && delivery == nil {
                Text(analyzer.displayed == request && !analyzer.message.isEmpty
                     ? analyzer.message : "Inspecting container…")
                    .font(.callout).foregroundStyle(.secondary)
            } else {
                PlaybackPathView(tracks: tracks, output: output, delivered: delivery)
            }
            AudioFormatLookup(sources: tracks.filter { $0.type == "audio" }, active: delivery?.audio)
            if !demo, let folder {
                DisclosureGroup("Source and device details") {
                    VStack(alignment: .leading, spacing: 7) {
                        ForEach(tracks, id: \.index) { track in
                            Text(track.summary)
                        }
                        Text((delivery?.output ?? output).displaySummary)
                        Text((delivery?.output ?? output).audioSummary)
                        if let date = movie.modified { Text("Modified \(date.formatted())") }
                        Button("Preview selected MKV") { moviePreview = .init(folder: folder, movie: movie) }
                            .disabled(!PreviewPreparation.isAvailable)
                    }
                    .font(.caption).foregroundStyle(.secondary).padding(.top, 7)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .font(.subheadline.weight(.medium))
            }
        }
        .frame(maxWidth: 830)
        .padding(28)
        .frame(maxWidth: .infinity)
    }

    private func movieHero(_ movie: LibraryMovie, playing: Bool) -> some View {
        VStack(spacing: 13) {
            librarySymbol(playing ? "speaker.wave.2" : "film")
            Text(movie.name)
                .font(.system(size: 34, weight: .semibold))
                .multilineTextAlignment(.center)
                .lineLimit(3).truncationMode(.middle)
                .accessibilityAddTraits(.isHeader)
            if let size = movie.bytes {
                Text("MKV · \(ByteCountFormatter.string(fromByteCount: Int64(size), countStyle: .file))")
                    .font(.callout.monospacedDigit()).foregroundStyle(.secondary)
            }
            HStack(spacing: 11) {
                if let folder, !demo {
                    Button {
                        player.open(.init(folder: folder, movie: movie))
                    } label: {
                        actionLabel(playing ? "Show Player" : "Play MKV", symbol: playing ? "macwindow" : "play.fill")
                            .opacity(StreamPlayback.isAvailable ? 1 : 0.4)
                    }
                    .buttonStyle(.plain)
                    .disabled(!StreamPlayback.isAvailable)
                    .help(StreamPlayback.isAvailable ? "Open the player for this movie" : "The streaming helper is unavailable.")
                }
                Button {
                    pinned = pinned == nil ? movie : nil
                } label: {
                    Label(pinned == nil ? "Pin Details" : "Unpin Details",
                          systemImage: pinned == nil ? "pin" : "pin.slash")
                        .labelStyle(.iconOnly)
                        .font(.callout.weight(.medium))
                        .frame(width: 36, height: 36)
                        .background(.white.opacity(0.07), in: Circle())
                }
                .buttonStyle(.plain)
                .help(pinned == nil ? "Pin Details" : "Unpin Details")
            }
        }
        .padding(.horizontal, 22).padding(.vertical, 25)
        .frame(maxWidth: .infinity)
        .background {
            RoundedRectangle(cornerRadius: 19).fill(
                RadialGradient(colors: [CinemaPalette.highlight.opacity(0.145), CinemaPalette.sidebar.opacity(0.65)],
                               center: .top, startRadius: 0, endRadius: 450))
        }
        .overlay {
            RoundedRectangle(cornerRadius: 19).strokeBorder(CinemaPalette.edge)
                .allowsHitTesting(false)
        }
    }

    private func sampleTracks(for movie: LibraryMovie) -> [SourceTrack] {
        let dolby = movie.id == "sample-dv" ? ",\"dvProfile\":7,\"enhancementLayer\":true" : ""
        let metadata = """
        [{"index":0,"type":"video","codec":"hevc","width":3840,"height":2160,"bitDepth":10,"transfer":"smpte2084"\(dolby)},
         {"index":1,"type":"audio","codec":"truehd","channels":8,"rate":48000}]
        """
        return SourceTrack.decode(Data(metadata.utf8)) ?? []
    }

    func clear() {
        folderNotice = ""
        folder = nil
        analyzer.reset()
        scan?.cancel()
        scan = nil
        folderName = nil
        movies = []
        pinned = nil
        selected = nil
        hovered = nil
        search = ""
        status = ""
        demo = false
    }

    func loadDemo() {
        clear()
        folderName = "Sample collection"
        demo = true
        movies = [LibraryMovie(id: "sample-hdr", name: "HDR10 reference", bytes: nil, modified: nil),
                  LibraryMovie(id: "sample-dv", name: "Dolby Vision reference", bytes: nil, modified: nil)]
        selected = movies.first?.id
    }

    func chooseFolder() {
        folderNotice = ""
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.resolvesAliases = false
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = false
        panel.prompt = "Choose Folder"
        panel.begin { response in
            if response == .OK, let url = panel.url { openFolder(url, adoptingGrant: true) }
        }
    }

    func dropFolder(_ urls: [URL]) {
        guard urls.count == 1, let url = urls.first else {
            folderNotice = "Drop one movie folder from Finder."
            return
        }
        do {
            showFolder(try FolderAccess(url, adoptingGrant: false), fromDrop: true)
        } catch let error as CocoaError where error.code == .fileReadInvalidFileName {
            folderNotice = "Drop the folder containing the MKVs."
        } catch {
            folderNotice = "CineAdapt couldn’t read the dropped folder. Try Choose Folder."
        }
    }

    func openFolder(_ url: URL, adoptingGrant: Bool) {
        do { showFolder(try FolderAccess(url, adoptingGrant: adoptingGrant)) }
        catch { status = "Could not open that folder. Choose a readable movie folder." }
    }

    func showFolder(_ access: FolderAccess, fromDrop: Bool = false) {
        clear()
        folder = access
        folderName = access.url.lastPathComponent
        status = "Reading folder…"
        scan = Task { @MainActor in
            let worker = Task.detached(priority: .utility) { try Library.scan(access.url) }
            do {
                let page = try await withTaskCancellationHandler {
                    try await worker.value
                } onCancel: { worker.cancel() }
                try Task.checkCancellation()
                movies = page.movies
                selected = movies.first?.id
                status = [page.limitReached ? "Showing the first 5,000 movies." : "",
                          page.unreadable ? "Some entries could not be read." : ""]
                    .filter { !$0.isEmpty }.joined(separator: " ")
                if fromDrop && !page.unreadable { folderNotice = "Opened \(access.url.lastPathComponent) from Finder." }
            } catch {
                if !Task.isCancelled { status = "Could not read this folder. Choose it again to retry." }
            }
        }
    }
}
