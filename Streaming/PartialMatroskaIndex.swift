import Foundation

// Follow declared element extents. Inspect just the start of each complete Cluster.
enum PartialMatroskaIndex {
    static func scan(_ file: FileHandle, start: Int, fileSize: Int, deadline: UInt64) -> [CAPartialSeekPoint] {
        guard var headers = try? MatroskaHeaders(file),
              let track = try? headers.singleVideoTrackNumber() else { return [] }
        let fd = file.fileDescriptor
        var offset = start
        var prefix = [UInt8](repeating: 0, count: 256)
        var result: [CAPartialSeekPoint] = []
        for _ in 0..<32_768 {
            if offset >= fileSize || result.count == 8192 || DispatchTime.now().uptimeNanoseconds >= deadline { break }
            let count = prefix.withUnsafeMutableBytes {
                pread(fd, $0.baseAddress, min($0.count, fileSize - offset), off_t(offset))
            }
            var cursor = 0
            guard let (id, size) = element(prefix, &cursor, count),
                  size <= fileSize - offset - cursor else { break }
            if id == 0x1f43b675,
               let timestamp = keyframe(in: prefix, at: cursor, until: min(count, cursor + size), track: track) {
                result.append(CAPartialSeekPoint(timestamp: timestamp, clusterOffset: Int64(offset)))
            }
            offset += cursor + size
        }
        return result
    }

    private static func element(_ bytes: [UInt8], _ cursor: inout Int, _ end: Int) -> (Int, Int)? {
        guard let (id, _) = try? MatroskaHeaders.vint(bytes, &cursor, end, id: true),
              let (size, unknown) = try? MatroskaHeaders.vint(bytes, &cursor, end, id: false),
              !unknown else { return nil }
        return (id, size)
    }

    private static func keyframe(in bytes: [UInt8], at start: Int, until end: Int, track: Int) -> Int64? {
        var cursor = start
        var clusterTime: Int64?
        while cursor < end, let (id, size) = element(bytes, &cursor, end) {
            if id == 0xe7, (1...7).contains(size), size <= end - cursor {
                clusterTime = bytes[cursor..<(cursor + size)].reduce(Int64(0)) { ($0 << 8) | Int64($1) }
            }
            if id == 0xa3 {
                var block = cursor
                let stop = cursor + min(size, end - cursor)
                if let (number, _) = try? MatroskaHeaders.vint(bytes, &block, stop, id: false), number == track {
                    guard stop - block >= 4, bytes[block + 2] & 0x86 == 0x80, let clusterTime else { return nil }
                    let relative = Int16(bitPattern: UInt16(bytes[block]) << 8 | UInt16(bytes[block + 1]))
                    return clusterTime + Int64(relative)
                }
            }
            cursor += size
        }
        return nil
    }
}
