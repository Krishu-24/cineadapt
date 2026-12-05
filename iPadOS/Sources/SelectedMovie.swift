import Foundation
import UniformTypeIdentifiers

final class SelectedMovie: @unchecked Sendable {
    static let matroska = UTType(filenameExtension: "mkv", conformingTo: .movie)
        ?? UTType(importedAs: "org.matroska.mkv", conformingTo: .movie)
    static let pickerTypes: [UTType] = [.mpeg4Movie, .quickTimeMovie, matroska]

    let url: URL
    var name: String { url.deletingPathExtension().lastPathComponent }
    var isMKV: Bool { url.pathExtension.lowercased() == "mkv" }

    init(_ url: URL) throws {
        guard url.isFileURL, ["mkv", "mp4", "mov"].contains(url.pathExtension.lowercased()),
              url.startAccessingSecurityScopedResource() else { throw CocoaError(.fileReadNoPermission) }
        self.url = url
    }

    deinit { url.stopAccessingSecurityScopedResource() }

    func open() throws -> FileHandle {
        try Self.coordinate(url) { file in
            let descriptor = file.withUnsafeFileSystemRepresentation { path in
                path.map { Darwin.open($0, O_RDONLY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC) } ?? -1
            }
            guard descriptor >= 0 else { throw CocoaError(.fileReadNoPermission) }
            let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
            var info = stat()
            guard fstat(descriptor, &info) == 0, info.st_mode & S_IFMT == S_IFREG else {
                throw CocoaError(.fileReadInvalidFileName)
            }
            return handle
        }
    }

    static func coordinate<Value>(_ url: URL, read: (URL) throws -> Value) throws -> Value {
        var coordinationError: NSError?
        var result: Result<Value, Error>?
        NSFileCoordinator().coordinate(readingItemAt: url, options: [], error: &coordinationError) { file in
            result = Result { try read(file) }
        }
        if let coordinationError { throw coordinationError }
        guard let result else { throw CocoaError(.fileReadUnknown) }
        return try result.get()
    }
}

enum IPadMovie: Sendable {
    case file(SelectedMovie)
    case library(FolderAccess, LibraryMovie)

    var name: String {
        switch self {
        case .file(let file): return file.name
        case .library(_, let movie): return movie.name
        }
    }

    var isMKV: Bool {
        if case .file(let file) = self { return file.isMKV }
        return true
    }

    func open() async throws -> FileHandle {
        let job = Task.detached(priority: .userInitiated) {
            switch self {
            case .file(let source): return try source.open()
            case .library(let folder, let movie):
                let url = folder.url.appendingPathComponent(movie.id, isDirectory: false)
                return try SelectedMovie.coordinate(url) { selected in
                    guard selected.standardizedFileURL == url.standardizedFileURL else {
                        throw CocoaError(.fileReadInvalidFileName)
                    }
                    return try SelectedFile.open(folder.url, name: movie.id)
                }
            }
        }
        return try await withTaskCancellationHandler { try await job.value } onCancel: { job.cancel() }
    }
}
