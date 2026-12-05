import AVFoundation
import SwiftUI

struct LibraryPreviewRequest: Identifiable {
    let id = UUID()
    let folder: FolderAccess
    let movie: LibraryMovie
}

@MainActor final class PreviewPreparation: ObservableObject {
    struct ReadyPreview {
        let item: AVPlayerItem
        let channels: Int
        let rate: Int
    }

    enum Phase {
        case preparing
        case failed(String)
        case ready(ReadyPreview)
    }

    @Published private(set) var phase: Phase = .preparing
    private(set) var directory: URL?
    private var token: UUID?
    private var link: NSXPCConnection?

    static var isAvailable: Bool {
        let executable = Bundle.main.bundleURL
            .appendingPathComponent("Contents/XPCServices/Preparation.xpc/Contents/MacOS/Preparation")
        return FileManager.default.isExecutableFile(atPath: executable.path)
    }

    func start(_ file: FileHandle) {
        cancel()
        phase = .preparing
        do {
            let token = UUID()
            let folder = FileManager.default.temporaryDirectory
                .appendingPathComponent("cineadapt-preview-\(token.uuidString)", isDirectory: true)
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false,
                                                   attributes: [.posixPermissions: 0o700])
            directory = folder
            self.token = token
            let movie = folder.appendingPathComponent("preview.mov")
            let fd = Darwin.open(movie.path, O_RDWR | O_CREAT | O_EXCL | O_NOFOLLOW | O_CLOEXEC, 0o600)
            guard fd >= 0 else { throw CocoaError(.fileWriteUnknown) }
            let target = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
            let link = NSXPCConnection(serviceName: "local.cineapt.library.preparation")
            self.link = link
            link.remoteObjectInterface = NSXPCInterface(with: PreparationProtocol.self)
            let failed: @Sendable () -> Void = { [weak self] in
                Task { @MainActor in self?.fail(token, "The sandboxed converter is unavailable.") }
            }
            link.interruptionHandler = failed
            link.invalidationHandler = failed
            link.resume()
            guard let proxy = link.remoteObjectProxyWithErrorHandler({ _ in failed() }) as? PreparationProtocol else {
                throw CocoaError(.fileReadUnknown)
            }
            proxy.prepare(file, output: target) { [weak self] error, channels, rate in
                Task { @MainActor in await self?.finish(token, movie, error, channels, rate) }
            }
            Task { @MainActor [weak self] in
                try? await Task.sleep(for: .seconds(32))
                guard let self, case .preparing = self.phase else { return }
                self.fail(token, "Preview preparation timed out.")
            }
        } catch {
            cancel()
            phase = .failed("CineAdapt couldn’t create a private preview file.")
        }
    }

    func cancel() {
        token = nil
        closeLink()
        if let directory {
            try? FileManager.default.removeItem(at: directory)
            self.directory = nil
        }
    }

    private func closeLink() {
        link?.interruptionHandler = nil
        link?.invalidationHandler = nil
        link?.invalidate()
        link = nil
    }

    private func fail(_ token: UUID, _ reason: String) {
        guard self.token == token else { return }
        cancel()
        phase = .failed(reason)
    }

    private func finish(_ token: UUID, _ movie: URL, _ reason: String?, _ channels: Int, _ rate: Int) async {
        guard self.token == token else { return }
        if let reason {
            fail(token, reason)
            return
        }
        closeLink()
        let asset = AVURLAsset(url: movie)
        guard let duration = try? await asset.load(.duration), duration.seconds > 0, duration.seconds <= 31,
              let picture = try? await asset.loadTracks(withMediaType: .video).first,
              let size = try? await picture.load(.naturalSize),
              size.width > 0, size.height > 0, size.width <= 3840, size.height <= 2160,
              let pictureFormats = try? await picture.load(.formatDescriptions),
              let pictureFormat = pictureFormats.first,
              CMFormatDescriptionGetMediaSubType(pictureFormat) == kCMVideoCodecType_H264,
              let audio = try? await asset.loadTracks(withMediaType: .audio).first,
              let descriptions = try? await audio.load(.formatDescriptions),
              let format = descriptions.first,
              let info = CMAudioFormatDescriptionGetStreamBasicDescription(format),
              [2, 6, 8].contains(channels),
              info.pointee.mChannelsPerFrame == UInt32(channels),
              info.pointee.mSampleRate == Double(rate),
              info.pointee.mFormatID == kAudioFormatLinearPCM,
              channels == 2 || CMAudioFormatDescriptionGetChannelLayout(format, sizeOut: nil) != nil else {
            fail(token, "The prepared preview couldn’t verify the original audio or video layout.")
            return
        }
        guard self.token == token else { return }
        let item = AVPlayerItem(asset: asset)
        item.allowedAudioSpatializationFormats = channels > 2 ? .multichannel : .monoAndStereo
        phase = .ready(ReadyPreview(item: item, channels: channels, rate: rate))
    }

    static func check(_ mode: String) async -> Int32 {
        let prep = PreviewPreparation()
        prep.start(.standardInput)
        defer { prep.cancel() }
        guard let directory = prep.directory else { return 1 }
        if mode == "--check-library-preview-cancel" {
            try? await Task.sleep(for: .milliseconds(10))
            prep.cancel()
            guard !FileManager.default.fileExists(atPath: directory.path) else { return 1 }
            print("Preview cancellation removed its temporary directory.")
            return 0
        }
        for _ in 0..<340 {
            switch prep.phase {
            case .preparing: try? await Task.sleep(for: .milliseconds(100))
            case .failed(let reason):
                print(reason)
                guard mode == "--check-library-preview-rejection",
                      !FileManager.default.fileExists(atPath: directory.path) else { return 1 }
                print("Preview rejected the fixture and removed its temporary directory.")
                return 0
            case .ready(let result):
                guard mode == "--check-library-preview", result.channels == 6, result.rate == 48_000 else { return 1 }
                let player = AVPlayer(playerItem: result.item)
                player.isMuted = true
                player.play()
                for _ in 0..<40 {
                    try? await Task.sleep(for: .milliseconds(100))
                    let seconds = player.currentTime().seconds
                    if result.item.status == .failed { break }
                    if seconds.isFinite && seconds >= 0.1 {
                        player.pause()
                        player.replaceCurrentItem(with: nil)
                        prep.cancel()
                        guard !FileManager.default.fileExists(atPath: directory.path) else { return 1 }
                        print("Library MKV: verified 5.1 PCM at 48 kHz, muted playback, pause, and cleanup.")
                        return 0
                    }
                }
                player.pause()
                return 1
            }
        }
        return 1
    }
}

struct LibraryPreview: View {
    let request: LibraryPreviewRequest
    @Environment(\.dismiss) private var dismiss
    @StateObject private var preparation = PreviewPreparation()
    @State private var player = AVPlayer()
    @State private var openError: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text(request.movie.name).font(.title2.weight(.semibold)).lineLimit(1)
                Spacer()
                Button(isPreparing ? "Cancel" : "Done") { dismiss() }.keyboardShortcut(.cancelAction)
            }
            if let openError {
                Text(openError)
            } else {
                switch preparation.phase {
                case .preparing:
                    ProgressView("Preparing up to the first 30 seconds…")
                case .failed(let message):
                    Text(message)
                case .ready(let result):
                    PreviewSurface(player: player)
                        .frame(height: 270)
                        .onAppear { player.replaceCurrentItem(with: result.item) }
                    Text("Source preview · H.264 copied · \(result.channels)-channel PCM at \(result.rate.formatted()) Hz")
                }
            }
        }
        .frame(width: 535, alignment: .leading).padding(24)
        .onAppear {
            do { preparation.start(try SelectedFile.open(request.folder.url, name: request.movie.id)) }
            catch { openError = "CineAdapt couldn’t open the selected movie." }
        }
        .onDisappear {
            player.pause()
            player.replaceCurrentItem(with: nil)
            preparation.cancel()
        }
    }

    private var isPreparing: Bool {
        if case .preparing = preparation.phase { return openError == nil }
        return false
    }
}
