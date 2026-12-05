import Foundation
#if os(macOS)
import AppKit
#endif

@objc(AnalyzerProtocol) protocol AnalyzerProtocol {
    @objc(inspect:reply:) func inspect(_ file: FileHandle, reply: @escaping (Data) -> Void)
}

struct SourceTrack: Decodable, Sendable {
    let index: Int
    let type, codec: String
    let width, height, channels, rate, dvProfile, compatibility: Int?
    let transfer: String?
    let primaries: String?
    let bitDepth, maxCLL, maxFALL: Int?
    let enhancementLayer: Bool?

    static func decode(_ data: Data) -> [SourceTrack]? {
        guard data.count <= 65_536,
              let rows = try? JSONDecoder().decode([SourceTrack].self, from: data),
              (1...64).contains(rows.count), Set(rows.map(\.index)).count == rows.count,
              rows.allSatisfy({ row in
                  (0..<64).contains(row.index) && row.codec.utf8.count <= 80
                    && row.codec.utf8.allSatisfy { (32...126).contains($0) }
                    && ["video", "audio", "subtitle", "other"].contains(row.type)
                    && [nil, "smpte2084", "arib-std-b67", "BT.709"].contains(row.transfer)
                    && [nil, "BT.709", "BT.2020"].contains(row.primaries)
                    && row.bitDepth.map { (1...32).contains($0) } != false
              }) else { return nil }
        return rows
    }

    var summary: String {
        var parts = ["Track \(index + 1)", audioFormatGuide?.name ?? codec.uppercased()]
        if let width, let height { parts.append("\(width) × \(height)") }
        if let bitDepth { parts.append("\(bitDepth)-bit") }
        if let dvProfile {
            parts.append("Dolby Vision P\(dvProfile)")
            if enhancementLayer == true { parts.append("EL signaled") }
            if let compatibility { parts.append("BL compatibility ID \(compatibility)") }
        }
        if let transfer {
            parts.append(["smpte2084": "PQ", "arib-std-b67": "HLG"][transfer] ?? transfer)
        }
        if let primaries { parts.append(primaries) }
        if let maxCLL, maxCLL > 0 { parts.append("MaxCLL \(maxCLL) nits") }
        if let maxFALL, maxFALL > 0 { parts.append("MaxFALL \(maxFALL) nits") }
        if let channels { parts.append("\(channels) channels") }
        if let rate { parts.append("\(rate) Hz") }
        return parts.joined(separator: " · ")
    }
}

enum SelectedFile {
    static func open(_ folder: URL, name: String) throws -> FileHandle {
        guard !name.contains("/"), !name.utf8.contains(0),
              (name as NSString).pathExtension.lowercased() == "mkv" else {
            throw CocoaError(.fileReadInvalidFileName)
        }
        let scoped = folder.startAccessingSecurityScopedResource()
        defer { if scoped { folder.stopAccessingSecurityScopedResource() } }
        let directory = Darwin.open(folder.path, O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW)
        guard directory >= 0 else { throw CocoaError(.fileReadNoPermission) }
        defer { Darwin.close(directory) }
        let fd = openat(directory, name, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        guard fd >= 0 else { throw CocoaError(.fileReadNoPermission) }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        var info = stat()
        guard fstat(fd, &info) == 0, (info.st_mode & S_IFMT) == S_IFREG else {
            throw CocoaError(.fileReadUnknown)
        }
        return file
    }
}

#if os(macOS)
@MainActor final class AnalyzerClient: ObservableObject {
    struct Request: Hashable {
        let folder: FolderAccess
        let movie: LibraryMovie

        static func == (lhs: Self, rhs: Self) -> Bool {
            lhs.folder === rhs.folder && lhs.movie == rhs.movie
        }

        func hash(into hasher: inout Hasher) {
            hasher.combine(ObjectIdentifier(folder))
            hasher.combine(movie)
        }
    }
    @Published private(set) var message = ""
    @Published private(set) var tracks: [SourceTrack] = []
    @Published private(set) var displayed: Request?
    private var wanted: Request?
    private var running: UUID?
    private var connection: NSXPCConnection?
    private var cache: [Request: [SourceTrack]] = [:]

    func reset() {
        wanted = nil
        running = nil
        connection?.invalidate()
        connection = nil
        cache.removeAll()
        displayed = nil
        tracks = []
        message = ""
    }

    func select(_ request: Request?) {
        wanted = request
        displayed = request
        tracks = []
        guard let request else { message = ""; return }
        message = "Inspecting container…"
        if let cached = cache[request] { tracks = cached; message = ""; return }
        if running == nil { start(request) }
    }

    private func start(_ request: Request) {
        let file: FileHandle
        do { file = try SelectedFile.open(request.folder.url, name: request.movie.id) }
        catch { message = "File is unavailable. Reopen the folder to refresh."; return }
        let id = UUID()
        running = id
        let link = NSXPCConnection(serviceName: "local.cineapt.library.analyzer")
        connection = link
        link.remoteObjectInterface = NSXPCInterface(with: AnalyzerProtocol.self)
        let finish: @Sendable (Data?) -> Void = { [weak self] data in
            Task { @MainActor in self?.finish(id, request: request, data: data) }
        }
        link.interruptionHandler = { finish(nil) }
        link.invalidationHandler = { finish(nil) }
        link.resume()
        let proxy = link.remoteObjectProxyWithErrorHandler { _ in finish(nil) } as? AnalyzerProtocol
        proxy?.inspect(file) { data in finish(data) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 7) { finish(nil) }
    }

    private func finish(_ id: UUID, request: Request, data: Data?) {
        guard running == id else { return }
        running = nil
        connection?.invalidate()
        connection = nil
        let decoded = data.flatMap(SourceTrack.decode)
        if let decoded {
            if cache.count >= 128 { cache.removeAll(keepingCapacity: true) }
            cache[request] = decoded
        }
        if wanted == request {
            tracks = decoded ?? []
            message = decoded == nil ? (data == nil ? "Analyzer unavailable or timed out." : "Container headers could not be read within limits.") : ""
        } else if let wanted, cache[wanted] == nil {
            start(wanted)
        }
    }
}

#endif
