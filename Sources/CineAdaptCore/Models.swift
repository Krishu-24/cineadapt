import Foundation

public enum EvidenceKind: String, Codable, Sendable {
    case measured
    case apiReported = "api-reported"
    case estimated
    case unavailable
}

public struct Evidence<Value: Codable & Sendable>: Codable, Sendable {
    public let value: Value?
    public let kind: EvidenceKind
    public let detail: String

    public init(_ value: Value?, kind: EvidenceKind, detail: String) {
        self.value = value
        self.kind = kind
        self.detail = detail
    }
}

public struct CodecCapability: Codable, Sendable, Equatable {
    public let codec: String
    public let hardwareDecode: Bool
    public let evidence: EvidenceKind

    public init(codec: String, hardwareDecode: Bool, evidence: EvidenceKind = .apiReported) {
        self.codec = codec
        self.hardwareDecode = hardwareDecode
        self.evidence = evidence
    }
}

public struct MetalDeviceProfile: Codable, Sendable, Equatable {
    public let name: String
    public let registryID: UInt64
    public let isLowPower: Bool
    public let isRemovable: Bool
    public let hasUnifiedMemory: Bool
    public let recommendedMaxWorkingSetBytes: UInt64
}

public struct DisplayProfile: Codable, Sendable, Equatable {
    public let name: String
    public let displayID: UInt32
    public let isBuiltIn: Bool
    public let pixelWidth: Int
    public let pixelHeight: Int
    public let physicalWidthMillimetres: Double
    public let physicalHeightMillimetres: Double
    public let refreshRateHz: Double?
    public let backingScaleFactor: Double
    public let colorSpaceName: String?
    public let currentEDRHeadroom: Double?
    public let potentialEDRHeadroom: Double?
    public let referenceEDRHeadroom: Double?
}

public struct SystemProfile: Codable, Sendable, Equatable {
    public let capturedAt: String
    public let cpuArchitecture: Evidence<String>
    public let physicalMemoryBytes: Evidence<UInt64>
    public let operatingSystem: Evidence<String>
    public let metalDevice: MetalDeviceProfile?
    public let hardwareDecoders: [CodecCapability]
    public let displays: [DisplayProfile]
    public let unavailableTelemetry: [String]
}

extension Evidence: Equatable where Value: Equatable {}

public enum HDRFormat: String, Codable, Sendable {
    case sdr
    case hdr10
    case hdr10Plus = "hdr10+"
    case hlg
    case dolbyVision = "dolby-vision"
    case unknownHDR = "unknown-hdr"
}

public struct DolbyVisionInfo: Codable, Sendable, Equatable {
    public let profile: Int?
    public let level: Int?
    public let rpuPresent: Bool?
    public let enhancementLayerPresent: Bool?
    public let baseLayerPresent: Bool?
}

public struct HDRMetadata: Codable, Sendable, Equatable {
    public let format: HDRFormat
    public let maxCLL: Int?
    public let maxFALL: Int?
    public let hasMasteringDisplayMetadata: Bool
    public let hasHDR10PlusMetadata: Bool
    public let dolbyVision: DolbyVisionInfo?
}

public struct MediaStreamInfo: Codable, Sendable, Equatable {
    public let index: Int
    public let type: String
    public let codec: String
    public let profile: String?
    public let width: Int?
    public let height: Int?
    public let frameRate: Double?
    public let bitDepth: Int?
    public let pixelFormat: String?
    public let chromaSubsampling: String?
    public let bitRate: Int64?
    public let colorPrimaries: String?
    public let colorTransfer: String?
    public let colorMatrix: String?
    public let colorRange: String?
    public let sampleRate: Int?
    public let channels: Int?
    public let channelLayout: String?
    public let language: String?
    public let title: String?
    public let hdr: HDRMetadata?
}

public struct MediaAnalysis: Codable, Sendable, Equatable {
    public let filePath: String
    public let container: String
    public let durationSeconds: Double?
    public let sizeBytes: Int64?
    public let overallBitRate: Int64?
    public let videoStreams: [MediaStreamInfo]
    public let audioStreams: [MediaStreamInfo]
    public let subtitleStreams: [MediaStreamInfo]
    public let chapterCount: Int
    public let analyzer: String

    public var primaryVideo: MediaStreamInfo? { videoStreams.first }
}

public enum PlaybackMode: String, Codable, CaseIterable, Sendable {
    case automatic
    case maximumFidelity = "maximum-fidelity"
    case efficiency
}

public enum DecodeStrategy: String, Codable, Sendable {
    case videoToolbox = "videotoolbox"
    case software
}

public enum HDRProcessingPath: String, Codable, Sendable {
    case nativeSDR = "native-sdr"
    case hdrMappedToEDR = "hdr-mapped-to-edr"
    case hdr10PlusMappedToEDR = "hdr10+-mapped-to-edr"
    case dolbyVisionMappedToEDR = "dolby-vision-mapped-to-edr"
    case toneMappedToSDR = "tone-mapped-to-sdr"
}

public struct PlaybackPlan: Codable, Sendable, Equatable {
    public let mode: PlaybackMode
    public let backend: String
    public let backendAvailable: Bool
    public let decodeStrategy: DecodeStrategy
    public let hdrPath: HDRProcessingPath
    public let audioPath: String
    public let mpvArguments: [String]
    public let fallbacks: [String]
    public let reasons: [String]
    public let verified: Bool
}
