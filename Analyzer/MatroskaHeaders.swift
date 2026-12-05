import Foundation

// Read bounded container metadata; never decode samples, attachments or subtitles.
struct MatroskaHeaders {
    enum Failure: Error { case invalid, limit }
    struct Element {
        let id: Int
        let body: Range<Int>
    }
    private let bytes: [UInt8]
    private var budget = 8192

    init(_ file: FileHandle) throws {
        var status = stat()
        guard fstat(file.fileDescriptor, &status) == 0, status.st_mode & S_IFMT == S_IFREG,
              fcntl(file.fileDescriptor, F_GETFL) & O_ACCMODE == O_RDONLY else { throw Failure.invalid }
        bytes = Array(try file.read(upToCount: 2 * 1024 * 1024) ?? Data())
    }

    static func vint(_ bytes: [UInt8], _ pos: inout Int, _ end: Int, id: Bool) throws -> (Int, Bool) {
        guard pos < end, bytes[pos] != 0 else { throw Failure.invalid }
        let width = bytes[pos].leadingZeroBitCount + 1
        guard width <= (id ? 4 : 8), width <= end - pos else { throw Failure.invalid }
        let mask = 1 << (8 - width)
        var value = Int(bytes[pos])
        if !id { value &= mask - 1 }
        pos += 1
        for _ in 1..<width { value = value << 8 | Int(bytes[pos]); pos += 1 }
        return (value, !id && value == (1 << (width * 7)) - 1)
    }

    // Read only top-level element headers. pread leaves the demuxer's descriptor offset alone.
    static func incompleteSegment(_ file: FileHandle) -> (start: Int, fileSize: Int)? {
        let fd = file.fileDescriptor
        var status = stat()
        let flags = fcntl(fd, F_GETFL)
        guard flags >= 0, flags & O_ACCMODE == O_RDONLY,
              fstat(fd, &status) == 0, status.st_mode & S_IFMT == S_IFREG, status.st_size > 0 else { return nil }
        let fileSize = Int(status.st_size)

        func element(at offset: Int) -> (id: Int, size: Int, unknown: Bool, body: Int)? {
            guard offset < fileSize else { return nil }
            var prefix = [UInt8](repeating: 0, count: min(12, fileSize - offset))
            let count = prefix.withUnsafeMutableBytes { pread(fd, $0.baseAddress, $0.count, off_t(offset)) }
            var cursor = 0
            guard let (id, _) = try? vint(prefix, &cursor, count, id: true),
                  let (size, unknown) = try? vint(prefix, &cursor, count, id: false) else { return nil }
            return (id, size, unknown, offset + cursor)
        }

        guard let header = element(at: 0), header.id == 0x1a45dfa3,
              !header.unknown, header.size <= fileSize - header.body else { return nil }
        var offset = header.body + header.size
        for _ in 0..<16 {
            guard let top = element(at: offset) else { break }
            if top.id == 0x18538067 {
                return !top.unknown && top.size > fileSize - top.body ? (top.body, fileSize) : nil
            }
            guard top.id == 0xec, !top.unknown, top.size <= fileSize - top.body else { break }
            offset = top.body + top.size
        }
        return nil
    }

    private mutating func next(_ pos: inout Int, _ end: Int) throws -> Element {
        guard budget > 0 else { throw Failure.limit }
        budget -= 1
        let (id, _) = try Self.vint(bytes, &pos, end, id: true)
        let (size, unknown) = try Self.vint(bytes, &pos, end, id: false)
        let start = pos
        if id == 0x18538067 {
            pos += unknown ? end - pos : min(size, end - pos)
        } else {
            guard !unknown, size <= end - pos else { throw Failure.limit }
            pos += size
        }
        return Element(id: id, body: start..<pos)
    }

    private mutating func children(_ element: Element) throws -> [Element] {
        var pos = element.body.lowerBound
        var result = [Element]()
        while pos < element.body.upperBound { result.append(try next(&pos, element.body.upperBound)) }
        return result
    }

    private func string(_ element: Element?) -> String? {
        guard let e = element, e.body.count <= 80 else { return nil }
        let text = bytes[e.body].prefix(while: { $0 != 0 })
        guard text.allSatisfy({ (32...126).contains($0) }) else { return nil }
        return String(bytes: text, encoding: .ascii)
    }

    private func uint(_ e: Element?) -> Int? {
        guard let e, (1...4).contains(e.body.count) else { return nil }
        return bytes[e.body].reduce(0) { $0 << 8 | Int($1) }
    }

    private func frequency(_ e: Element?) -> Int? {
        guard let e, [4, 8].contains(e.body.count) else { return nil }
        let bits = bytes[e.body].reduce(UInt64(0)) { $0 << 8 | UInt64($1) }
        let hz = e.body.count == 4 ? Double(Float(bitPattern: UInt32(bits))) : Double(bitPattern: bits)
        return hz >= 1 && hz <= 1_000_000 ? Int(hz) : nil
    }

    // A_FLAC CodecPrivate starts with the FLAC marker and a 34-byte STREAMINFO.
    private func flacBitDepth(_ element: Element?) -> Int? {
        guard let element, element.body.count >= 42 else { return nil }
        let p = element.body.lowerBound
        guard bytes[p..<(p + 4)].elementsEqual([0x66, 0x4c, 0x61, 0x43]),
              bytes[p + 4] & 0x7f == 0, bytes[p + 5] == 0,
              bytes[p + 6] == 0, bytes[p + 7] == 34 else { return nil }
        return (Int(bytes[p + 20] & 1) << 4 | Int(bytes[p + 21] >> 4)) + 1
    }

    private mutating func track(_ item: Element, index: Int) throws -> [String: Any]? {
        let fields = try children(item)
        func field(_ id: Int) -> Element? { fields.first { $0.id == id } }
        guard let type = uint(field(0x83)), let codec = string(field(0x86)) else { return nil }
        let names = ["V_MPEG4/ISO/AVC":"h264", "V_MPEGH/ISO/HEVC":"hevc", "V_AV1":"av1",
                     "A_FLAC":"flac", "A_TRUEHD":"truehd", "A_AC3":"ac3", "A_EAC3":"eac3", "A_AAC":"aac"]
        var row: [String: Any] = ["index": index, "codec": names[codec] ?? codec,
            "type": [1:"video", 2:"audio", 17:"subtitle"][type] ?? "other"]
        if let video = field(0xe0) {
            let v = try children(video)
            row["width"] = uint(v.first { $0.id == 0xb0 })
            row["height"] = uint(v.first { $0.id == 0xba })
            if let colour = v.first(where: { $0.id == 0x55b0 }) {
                let c = try children(colour)
                if let trc = uint(c.first { $0.id == 0x55ba }) {
                    row["transfer"] = [1:"BT.709", 16:"smpte2084", 18:"arib-std-b67"][trc]
                }
                if let primaries = uint(c.first { $0.id == 0x55bb }) {
                    row["primaries"] = [1:"BT.709", 9:"BT.2020"][primaries]
                }
                if let bitDepth = uint(c.first { $0.id == 0x55b2 }), (1...32).contains(bitDepth) {
                    row["bitDepth"] = bitDepth
                }
                row["maxCLL"] = uint(c.first { $0.id == 0x55bc })
                row["maxFALL"] = uint(c.first { $0.id == 0x55bd })
            }
        }
        if let audio = field(0xe1) {
            let a = try children(audio)
            row["channels"] = uint(a.first { $0.id == 0x9f })
            row["rate"] = frequency(a.first { $0.id == 0xb5 })
            if codec == "A_FLAC" { row["bitDepth"] = flacBitDepth(field(0x63a2)) }
        }
        for mapping in fields where mapping.id == 0x41e4 {
            let m = try children(mapping)
            let kind = uint(m.first { $0.id == 0x41e7 })
            guard kind == 0x64766343 || kind == 0x64767643,
                  let rec = m.first(where: { $0.id == 0x41ed }), rec.body.count >= 5 else { continue }
            let p = rec.body.lowerBound
            guard bytes[p] == 1 else { continue }
            row["dvProfile"] = Int(bytes[p+2] >> 1)
            row["enhancementLayer"] = bytes[p+3] & 2 != 0
            row["compatibility"] = Int(bytes[p+4] >> 4)
        }
        return row
    }

    // A recovery index must identify the same unscaled video timestamps as the demuxer.
    mutating func singleVideoTrackNumber() throws -> Int? {
        let tracks = try trackEntries()
        var videoNumber: Int?
        for entry in tracks {
            let fields = try children(entry)
            guard uint(fields.first { $0.id == 0x83 }) == 1 else { continue }
            guard videoNumber == nil, !fields.contains(where: { $0.id == 0x23314f }),
                  let number = uint(fields.first { $0.id == 0xd7 }), number > 0 else { return nil }
            if let delay = fields.first(where: { $0.id == 0x56aa }), uint(delay) != 0 { return nil }
            videoNumber = number
        }
        return videoNumber
    }

    private mutating func trackEntries() throws -> [Element] {
        var pos = 0
        let header = try next(&pos, bytes.count)
        guard header.id == 0x1a45dfa3 else { throw Failure.invalid }
        let headerFields = try children(header)
        guard string(headerFields.first { $0.id == 0x4282 }) == "matroska" else { throw Failure.invalid }
        while pos < bytes.count {
            let element = try next(&pos, bytes.count)
            guard element.id == 0x18538067 else { continue }
            var cursor = element.body.lowerBound
            while cursor < element.body.upperBound {
                let child = try next(&cursor, element.body.upperBound)
                guard child.id == 0x1654ae6b else { continue }
                let entries = try children(child).filter { $0.id == 0xae }
                guard (1...64).contains(entries.count) else { throw Failure.limit }
                return entries
            }
        }
        throw Failure.limit
    }

    mutating func report() throws -> Data {
        let entries = try trackEntries()
        var rows = [[String: Any]]()
        for (index, entry) in entries.enumerated() {
            if let row = try track(entry, index: index) { rows.append(row) }
        }
        guard !rows.isEmpty else { throw Failure.invalid }
        return try JSONSerialization.data(withJSONObject: rows)
    }
}
