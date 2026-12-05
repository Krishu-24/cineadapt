import SwiftUI
import UniformTypeIdentifiers
import AVFoundation
import AVKit

@main struct CineAdaptApp: App {
    var body: some Scene {
        WindowGroup { CinemaLibrary() }
    }
}

private struct CinemaLibrary: View {
    @State private var folder: FolderAccess?
    @State private var movies: [LibraryMovie] = []
    @State private var individual: SelectedMovie?
    @State private var selection: String?
    @State private var pinned: LibraryMovie?
    @State private var filter = ""
    @State private var message: String?
    @State private var scan: Task<Void, Never>?
    @State private var inspecting = false
    @State private var tracks: [SourceTrack] = []
    @State private var inspected: InspectionID?
    @State private var inspectionMessage: String?
    @State private var choosing = false
    @State private var selectingFolder = false
    @State private var player: PlaybackRequest?
    @State private var output = OutputReading()

    private struct PlaybackRequest: Identifiable {
        let id = UUID()
        let source: IPadMovie
        let tracks: [SourceTrack]
    }

    private var displayed: IPadMovie? {
        if let individual { return .file(individual) }
        guard let folder, let movie = pinned ?? movies.first(where: { $0.id == selection }) else { return nil }
        return .library(folder, movie)
    }

    private struct InspectionID: Hashable {
        let scope: ObjectIdentifier
        let name: String
    }

    private var inspectionID: InspectionID? {
        if let individual { return .init(scope: ObjectIdentifier(individual), name: individual.name) }
        guard let folder, let movie = pinned ?? movies.first(where: { $0.id == selection }) else { return nil }
        return .init(scope: ObjectIdentifier(folder), name: movie.id)
    }

    private var currentTracks: [SourceTrack] { inspected == inspectionID ? tracks : [] }

    private var filtered: [LibraryMovie] {
        filter.isEmpty ? movies : movies.filter { $0.name.localizedCaseInsensitiveContains(filter) }
    }

    var body: some View {
        NavigationSplitView {
            List(selection: $selection) {
                ForEach(filtered) { movie in
                    NavigationLink(value: movie.id) {
                        Label(movie.name, systemImage: "film").lineLimit(2)
                    }
                }
                if let message { Text(message).font(.callout).foregroundStyle(.secondary) }
                if message == nil, filtered.isEmpty {
                    Text(folder == nil ? "Choose a folder to browse movies." : "No matching movies.")
                        .font(.callout).foregroundStyle(.secondary)
                }
            }
            .searchable(text: $filter, prompt: "Filter movies")
            .navigationTitle(folder?.url.lastPathComponent ?? "Library")
            .toolbar { ToolbarItem { libraryMenu } }
        } detail: {
            Group {
                if let source = displayed { details(source) }
                else {
                    ContentUnavailableView {
                        Label("CineAdapt", systemImage: "film.stack")
                    } description: {
                        Text("Open a movie or browse a folder in Files.")
                    } actions: {
                        Button("Choose Folder…") { pick(folder: true) }.buttonStyle(.borderedProminent)
                        Button("Choose File…") { pick(folder: false) }.buttonStyle(.bordered)
                    }
                }
            }
            .navigationTitle("CineAdapt")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem { libraryMenu } }
        }
        .tint(CinemaPalette.highlight)
        .preferredColorScheme(.dark)
        .background(OutputMonitor { if output != $0 { output = $0 } }.frame(width: 0, height: 0))
        .fileImporter(isPresented: $choosing, allowedContentTypes: selectingFolder ? [.folder] : SelectedMovie.pickerTypes) { result in
            switch result {
            case .success(let url): _ = openSelection(url, folder: selectingFolder)
            case .failure: message = "Files couldn’t open the selection."
            }
        }
        .dropDestination(for: URL.self) { urls, _ in
            guard urls.count == 1, let url = urls.first, url.isFileURL else { return false }
            let folder = (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true
            return openSelection(url, folder: folder)
        }
        .task(id: inspectionID) {
            let request = inspectionID
            tracks = []
            inspected = nil
            inspectionMessage = nil
            guard let source = displayed, source.isMKV else { inspecting = false; return }
            inspecting = true
            do {
                let descriptor = try await source.open()
                try Task.checkCancellation()
                let result = try await IPadReader.inspect(descriptor)
                try Task.checkCancellation()
                tracks = result
            } catch {
                if !Task.isCancelled { inspectionMessage = "Track details are unavailable for this file." }
            }
            if !Task.isCancelled { inspected = request; inspecting = false }
        }
        .fullScreenCover(item: $player) { request in
            if request.source.isMKV {
                MKVPlayer(source: request.source, tracks: request.tracks)
            } else if case .file(let file) = request.source {
                NativePlayer(file: file)
            }
        }
    }

    private var libraryMenu: some View {
        Menu {
            Button("Choose Folder…", systemImage: "folder") { pick(folder: true) }
            Button("Choose File…", systemImage: "doc") { pick(folder: false) }
            if folder != nil || individual != nil {
                Button("Forget Collection", systemImage: "xmark.circle", action: clear)
            }
        } label: {
            Label("Library Options", systemImage: "ellipsis.circle")
        }
    }

    private func details(_ source: IPadMovie) -> some View {
        ScrollView {
            VStack(spacing: 24) {
                VStack(spacing: 13) {
                    Image(systemName: "film").font(.title).foregroundStyle(CinemaPalette.highlight)
                    Text(verbatim: source.name).font(.largeTitle.weight(.semibold))
                        .multilineTextAlignment(.center).lineLimit(3).accessibilityAddTraits(.isHeader)
                    HStack(spacing: 12) {
                        Button("Play", systemImage: "play.fill") {
                            player = PlaybackRequest(source: source, tracks: currentTracks)
                        }
                        .buttonStyle(.borderedProminent)
                        .disabled(source.isMKV && (inspecting || inspected != inspectionID))
                        if case .library(_, let movie) = source {
                            Button(pinned == nil ? "Pin Details" : "Unpin Details", systemImage: pinned == nil ? "pin" : "pin.slash") {
                                pinned = pinned == nil ? movie : nil
                            }.buttonStyle(.bordered)
                        }
                    }
                }
                .padding(25).frame(maxWidth: .infinity)
                .background(CinemaPalette.highlight.opacity(0.08), in: RoundedRectangle(cornerRadius: 20))
                if inspecting { ProgressView("Inspecting MKV…") }
                if let inspectionMessage { Text(inspectionMessage).foregroundStyle(.secondary) }
                if !currentTracks.isEmpty {
                    PlaybackPathView(tracks: currentTracks, output: output, delivered: nil)
                    AudioFormatLookup(sources: currentTracks.filter { $0.type == "audio" }, active: nil)
                    DisclosureGroup("Source and device details") {
                        VStack(alignment: .leading, spacing: 6) {
                            ForEach(currentTracks, id: \.index) { Text(verbatim: $0.summary) }
                            Text(output.displaySummary)
                            Text(output.audioSummary)
                        }.font(.caption).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
            }
            .frame(maxWidth: 850).padding(24).frame(maxWidth: .infinity)
        }
        .background(CinemaPalette.canvas)
    }

    private func pick(folder: Bool) {
        selectingFolder = folder
        choosing = true
    }

    private func clear() {
        scan?.cancel()
        scan = nil
        folder = nil
        movies = []
        individual = nil
        pinned = nil
        selection = nil
        filter = ""
        message = nil
    }

    private func openSelection(_ url: URL, folder selectingFolder: Bool) -> Bool {
        if selectingFolder {
            do {
                let access = try FolderAccess(url, adoptingGrant: false)
                clear()
                folder = access
                message = "Reading folder…"
                scan = Task {
                    let work = Task.detached(priority: .utility) {
                        try SelectedMovie.coordinate(access.url, read: Library.scan)
                    }
                    do {
                        let page = try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
                        try Task.checkCancellation()
                        movies = page.movies
                        selection = movies.first?.id
                        message = page.limitReached ? "Showing the first 5,000 movies."
                            : page.unreadable ? "Some folder entries could not be read." : nil
                    } catch {
                        if !Task.isCancelled { message = "Couldn’t read this folder." }
                    }
                }
                return true
            } catch { message = "Choose a readable movie folder."; return false }
        } else {
            do {
                let file = try SelectedMovie(url)
                clear()
                individual = file
                return true
            } catch { message = "Choose a readable MKV, MP4, or MOV file."; return false }
        }
    }
}

private struct MKVPlayer: View {
    let source: IPadMovie
    let tracks: [SourceTrack]
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @StateObject private var stream = StreamPlayback()
    @StateObject private var presentation = StreamPresentation()
    @State private var delivery: PlaybackDelivery?

    var body: some View {
        StreamWindow(openFile: { try await source.open() }, stream: stream, presentation: presentation,
            toggleFullScreen: { presentation.fullScreen.toggle() }, deliveryChanged: { delivery = $0 })
            .safeAreaInset(edge: .top, spacing: 0) {
                if !presentation.fullScreen {
                    HStack {
                        Button("Close", systemImage: "xmark") { dismiss() }
                        Spacer()
                        Text(verbatim: source.name).lineLimit(1).font(.headline)
                        Spacer()
                        Button("Playback Path", systemImage: "arrow.left.arrow.right") { showPath = true }
                    }
                    .padding().background(.black)
                }
            }
            .background(.black).persistentSystemOverlays(presentation.fullScreen ? .hidden : .visible)
            .sheet(isPresented: $showPath) {
                ScrollView {
                    VStack(spacing: 18) {
                        PlaybackPathView(tracks: tracks, output: delivery?.output ?? OutputReading(), delivered: delivery)
                        AudioFormatLookup(sources: tracks.filter { $0.type == "audio" }, active: delivery?.audio)
                    }.padding(24)
                }.presentationDragIndicator(.visible)
            }
            .onChange(of: phase) { _, value in
                if value == .background { stream.pause() }
            }
            .onReceive(NotificationCenter.default.publisher(for: AVAudioSession.interruptionNotification)) { event in
                if event.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt == AVAudioSession.InterruptionType.began.rawValue {
                    stream.pause()
                }
            }
            .onDisappear { stream.close() }
    }

    @State private var showPath = false
}

private struct NativePlayer: View {
    let file: SelectedMovie
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @State private var player: AVPlayer?
    @State private var error: String?

    var body: some View {
        NavigationStack {
            Group {
                if let player { VideoPlayer(player: player).background(.black) }
                else if let error { ContentUnavailableView("Playback unavailable", systemImage: "exclamationmark.triangle", description: Text(error)) }
                else { ProgressView("Opening movie…") }
            }
            .navigationTitle(file.name).navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() } } }
        }
        .task {
            do {
                let descriptor = try await IPadMovie.file(file).open()
                try descriptor.close()
                let asset = AVURLAsset(url: file.url, options: [
                    AVURLAssetReferenceRestrictionsKey: NSNumber(value: AVAssetReferenceRestrictions.forbidAll.rawValue)
                ])
                guard try await asset.load(.isPlayable) else { throw CocoaError(.fileReadCorruptFile) }
                try Task.checkCancellation()
                player = AVPlayer(playerItem: AVPlayerItem(asset: asset))
            } catch {
                if !Task.isCancelled { self.error = "Check that the movie is still available and uses a supported codec." }
            }
        }
        .onChange(of: phase) { _, value in if value == .background { player?.pause() } }
        .onDisappear { player?.pause(); player?.replaceCurrentItem(with: nil) }
    }
}
