import Foundation

@objc(StreamProtocol) protocol StreamProtocol {
    @objc(inspect:reply:) func inspect(_ file: FileHandle, reply: @escaping (Data?) -> Void)
    @objc(open:reply:) func open(_ file: FileHandle, reply: @escaping (Data?, Int32) -> Void)
    @objc(readWithReply:) func read(reply: @escaping (Data?, Bool, Bool, Bool, Int32) -> Void)
    @objc(seek:audioIndex:objectOutput:profile7:reply:) func seek(_ microseconds: Int64, audioIndex: Int32,
        objectOutput: Int32, profile7: Bool, reply: @escaping (Bool, Bool, Bool) -> Void)
}

enum StreamObjectOutput: Int32 {
    case channels
    case speakers
    case headphones
    case nativeDolby

    var rendersObjects: Bool { self == .speakers || self == .headphones }

    var title: String {
        switch self {
        case .channels: return "Channel PCM"
        case .speakers: return "Apple speaker render"
        case .headphones: return "Apple headphone render (Fixed)"
        case .nativeDolby:
            #if os(iOS)
            return "Original Dolby Digital Plus to iPadOS"
            #else
            return "Original Dolby Digital Plus to macOS"
            #endif
        }
    }
}

enum StreamVideoCodec: String, Codable {
    case h264 = "H.264"
    case hevc = "HEVC"
}

enum StreamAudioCodec: String, Codable {
    case flac = "FLAC"
    case aac = "AAC"
    case ac3 = "AC-3"
    case eac3 = "E-AC-3"
    case trueHD = "TrueHD"
    case dts = "DTS"
    case dtsHDMA = "DTS-HD Master Audio"
    case dtsHDHRA = "DTS-HD High Resolution"

    var maximumRate: Int {
        switch self {
        case .trueHD, .dts, .dtsHDMA, .dtsHDHRA: return 192_000
        default: return 96_000
        }
    }
}

enum StreamAudioLayout: String, Codable {
    case mono, stereo, surround51, surround51Back, surround71, surround71WideBack, surround71WideSide

    var channels: Int {
        switch self {
        case .mono: return 1
        case .stereo: return 2
        case .surround51, .surround51Back: return 6
        case .surround71, .surround71WideBack, .surround71WideSide: return 8
        }
    }

    var name: String {
        switch self {
        case .mono: return "Mono"
        case .stereo: return "Stereo"
        case .surround51, .surround51Back: return "5.1"
        case .surround71: return "7.1"
        case .surround71WideBack, .surround71WideSide: return "7.1 Wide"
        }
    }
}

enum StreamObjectAudio: String, Codable {
    case atmos = "Dolby Atmos"
    case dtsX = "DTS:X"
}

struct StreamAudioTrack: Codable, Equatable, Identifiable {
    let id, rate: Int
    let codec: StreamAudioCodec
    let layout: StreamAudioLayout
    let sourceObjects: StreamObjectAudio?
    let language: String?

    var channels: Int { layout.channels }
    var supportsNativeDolby: Bool { codec == .eac3 && rate == 48_000 }
    var supportsSpeakerObjects: Bool { codec == .trueHD && sourceObjects == .atmos && rate == 48_000 }
    var layoutName: String { layout.name }
}

struct StreamSubtitleTrack: Codable, Identifiable {
    let id: Int
    let language: String?
}

struct StreamChapter: Codable, Identifiable {
    let id: Int
    let start: Int64
    let title: String?
}

enum StreamReadFailure: Int32 { case media = 1, audio = 2, objects = 3, nativeDolby = 8 }

enum StreamOpenFailure: Int32 {
    case unreadable = 1
    case unsupportedHDR = 2
    case incompleteFile = 3
}

struct StreamHDR10: Codable {
    let mastering: Data?
    let lightLevels: Data?
    let fullRange: Bool
    let reorderFrames: Int
    let hasHDR10Plus: Bool

    var isValid: Bool {
        (mastering?.count ?? 24) == 24 && (lightLevels?.count ?? 4) == 4 && (0...16).contains(reorderFrames)
    }
}

struct StreamFrameRate: Codable, Equatable {
    let numerator, denominator: Int

    var nominalFPS: Double? {
        guard numerator > 0, denominator > 0 else { return nil }
        let fps = Double(numerator) / Double(denominator)
        return fps <= 1_000 ? fps : nil
    }
}

struct StreamInfo: Codable {
    static let maximumTracks = 64
    let codec: StreamVideoCodec
    let width, height, audioIndex: Int
    let duration: Int64
    let isIncomplete: Bool
    let seekLimit: Int64
    let videoConfig: Data
    let frameRate: StreamFrameRate?
    let hdr10: StreamHDR10?
    let dolbyConfig: Data?
    let profile7Base: Bool
    let enhancementConfig: Data?
    let speakerObjectsAvailable: Bool
    let audioTracks: [StreamAudioTrack]
    let subtitles: [StreamSubtitleTrack]
    let chapters: [StreamChapter]
}

struct StreamPacket {
    let kind, streamIndex: UInt8
    let sync: Bool
    let frames: UInt32
    let pts, dts, duration: Int64
    let bytes: Data
    let hdr10Plus: Data?
    let dolbyRPU: Data?
    var enhancement: Data? = nil

    static let headerBytes = 43
    static let maximumDolbyRPUBytes = 4096
    static let maximumHDR10PlusBytes = 913
    static let maximumBytes = 8 * 1024 * 1024
    static let maximumEnhancementBytes = 2 * 1024 * 1024 + 6500
    static let minimumEnhancementBytes = 3 + 2376 + 6 + 5
    var size: Int { bytes.count + (hdr10Plus?.count ?? 0) + (dolbyRPU?.count ?? 0) + (enhancement?.count ?? 0) }
    static let maximumBatchBytes = maximumBytes + 8192
    static let maximumBatchPackets = 24

    func append(to batch: inout Data) {
        batch.append(kind)
        batch.append(streamIndex)
        batch.append(sync ? 1 : 0)
        batch.appendLE(frames)
        batch.appendLE(pts)
        batch.appendLE(dts)
        batch.appendLE(duration)
        batch.appendLE(UInt32(bytes.count))
        batch.appendLE(UInt16(hdr10Plus?.count ?? 0))
        batch.appendLE(UInt16(dolbyRPU?.count ?? 0))
        batch.appendLE(UInt32(enhancement?.count ?? 0))
        batch.append(bytes)
        if let hdr10Plus { batch.append(hdr10Plus) }
        if let dolbyRPU { batch.append(dolbyRPU) }
        if let enhancement { batch.append(enhancement) }
    }

    static func decode(_ batch: Data) -> [Self]? {
        guard batch.count <= maximumBatchBytes else { return nil }
        var offset = 0
        var result: [Self] = []
        while offset < batch.count {
            guard batch.count - offset >= headerBytes, result.count < maximumBatchPackets else { return nil }
            let kind = batch[offset]
            let streamIndex = batch[offset + 1]
            let sync = batch[offset + 2]
            offset += 3
            guard (1...3).contains(kind) || kind == 5, Int(streamIndex) < StreamInfo.maximumTracks, sync <= 1,
                  let frames: UInt32 = batch.readLE(&offset),
                  let pts: Int64 = batch.readLE(&offset),
                  let dts: Int64 = batch.readLE(&offset),
                  let duration: Int64 = batch.readLE(&offset),
                  let count: UInt32 = batch.readLE(&offset),
                  let metadataCount: UInt16 = batch.readLE(&offset),
                  let rpuCount: UInt16 = batch.readLE(&offset),
                  let enhancementCount: UInt32 = batch.readLE(&offset),
                  enhancementCount == 0 || (kind == 1 && rpuCount == 0 &&
                    (minimumEnhancementBytes...maximumEnhancementBytes).contains(Int(enhancementCount))),
                  count > 0, count <= maximumBytes,
                  Int(count) + Int(metadataCount) + Int(rpuCount) + Int(enhancementCount) <= batch.count - offset,
                  rpuCount == 0 || (kind == 1 && (8...maximumDolbyRPUBytes).contains(Int(rpuCount))),
                  metadataCount == 0 || (kind == 1 && (7...maximumHDR10PlusBytes).contains(Int(metadataCount))),
                  (1...65536).contains(frames), duration >= 0,
                  duration <= (kind == 3 ? 30_000_000 : 10_000_000),
                  kind != 3 || (count <= 4096 && frames == 1),
                  kind != 5 || ((21...4111).contains(count) && frames == 1536 && duration == 32_000),
                  (-60_000_000...172_800_000_000).contains(pts),
                  dts == .min || (-60_000_000...172_800_000_000).contains(dts)
            else { return nil }
            let end = offset + Int(count)
            let metadataEnd = end + Int(metadataCount)
            let rpuEnd = metadataEnd + Int(rpuCount)
            let frameEnd = rpuEnd + Int(enhancementCount)
            let metadata = metadataCount == 0 ? nil : batch.subdata(in: end..<metadataEnd)
            if let metadata, !metadata.starts(with: [0xb5, 0, 0x3c, 0, 1, 4, 1]) { return nil }
            let rpu = rpuCount == 0 ? nil : batch.subdata(in: metadataEnd..<rpuEnd)
            let enhancement = enhancementCount == 0 ? nil : batch.subdata(in: rpuEnd..<frameEnd)
            if let rpu, !rpu.starts(with: [0x7c, 1, 25]) { return nil }
            result.append(Self(kind: kind, streamIndex: streamIndex, sync: sync == 1, frames: frames, pts: pts,
                               dts: dts, duration: duration, bytes: batch.subdata(in: offset..<end), hdr10Plus: metadata,
                               dolbyRPU: rpu, enhancement: enhancement))
            offset = frameEnd
        }
        return result
    }
}

private extension Data {
    mutating func appendLE<T: FixedWidthInteger>(_ value: T) {
        var encoded = value.littleEndian
        Swift.withUnsafeBytes(of: &encoded) { append(contentsOf: $0) }
    }
    func readLE<T: FixedWidthInteger>(_ offset: inout Int) -> T? {
        let width = MemoryLayout<T>.size
        guard count - offset >= width else { return nil }
        let value: T = withUnsafeBytes { $0.loadUnaligned(fromByteOffset: offset, as: T.self) }
        offset += width
        return T(littleEndian: value)
    }
}
