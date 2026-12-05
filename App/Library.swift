import Foundation

// Own the folder's session grant. A scan or outstanding descriptor request
// can hold this lease briefly after the window forgets the collection.
final class FolderAccess: @unchecked Sendable {
    let url: URL
    private let endAccess: Bool

    init(_ url: URL, adoptingGrant: Bool) throws {
        let endAccess = adoptingGrant || url.startAccessingSecurityScopedResource()
        do {
            guard url.isFileURL else { throw CocoaError(.fileReadUnsupportedScheme) }
            let info = try url.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey,
                                                        .isAliasFileKey, .isPackageKey])
            guard info.isDirectory == true, info.isSymbolicLink != true,
                  info.isAliasFile != true, info.isPackage != true else {
                throw CocoaError(.fileReadInvalidFileName)
            }
        } catch {
            if endAccess { url.stopAccessingSecurityScopedResource() }
            throw error
        }
        self.url = url
        self.endAccess = endAccess
    }

    deinit {
        if endAccess { url.stopAccessingSecurityScopedResource() }
    }
}

struct LibraryMovie: Identifiable, Hashable, Sendable {
    let id: String
    let name: String
    let bytes: Int?
    let modified: Date?
}

enum Library {
    struct Page: Sendable {
        var movies: [LibraryMovie] = []
        var limitReached = false
        var unreadable = false
    }

    // The picker supplies the folder's read grant. Release it as soon as
    // enumeration finishes. The session index retains only display fields.
    static func scan(_ folder: URL) throws -> Page {
        let scoped = folder.startAccessingSecurityScopedResource()
        defer { if scoped { folder.stopAccessingSecurityScopedResource() } }
        let keys: Set<URLResourceKey> = [.isRegularFileKey, .isSymbolicLinkKey,
            .isAliasFileKey, .fileSizeKey, .contentModificationDateKey]
        var result = Page()
        guard let entries = FileManager.default.enumerator(at: folder,
            includingPropertiesForKeys: Array(keys),
            options: [.skipsSubdirectoryDescendants, .skipsHiddenFiles, .skipsPackageDescendants],
            errorHandler: { _, _ in result.unreadable = true; return false }) else {
            throw CocoaError(.fileReadNoPermission)
        }
        for case let url as URL in entries {
            try Task.checkCancellation()
            guard url.pathExtension.lowercased() == "mkv" else { continue }
            guard let info = try? url.resourceValues(forKeys: keys) else {
                result.unreadable = true
                continue
            }
            guard info.isRegularFile == true, info.isSymbolicLink == false,
                  info.isAliasFile != true else { continue }
            if result.movies.count == 5_000 {
                result.limitReached = true
                break
            }
            result.movies.append(LibraryMovie(id: url.lastPathComponent,
                name: url.deletingPathExtension().lastPathComponent,
                bytes: info.fileSize, modified: info.contentModificationDate))
        }
        result.movies.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        return result
    }
}
