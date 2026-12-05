import AVFoundation
import VideoToolbox

enum StreamVideoFormat {
    static func hasSystemDecoder(for format: CMVideoFormatDescription) -> Bool {
        var session: VTDecompressionSession?
        let status = VTDecompressionSessionCreate(allocator: kCFAllocatorDefault,
            formatDescription: format, decoderSpecification: nil, imageBufferAttributes: nil,
            outputCallback: nil, decompressionSessionOut: &session)
        guard status == noErr, let session else { return false }
        VTDecompressionSessionInvalidate(session)
        return true
    }

    static func make(_ info: StreamInfo, codec: CMVideoCodecType, dolby: Bool = false) -> CMVideoFormatDescription? {
        let atom = info.codec == .hevc ? "hvcC" : "avcC"
        var atoms = [atom: info.videoConfig]
        if dolby, let configuration = info.dolbyConfig { atoms["dvvC"] = configuration }
        var extensions: [String: Any] = [
            kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms as String: atoms
        ]
        if let hdr = info.hdr10 {
            extensions[kCMFormatDescriptionExtension_ColorPrimaries as String] = kCMFormatDescriptionColorPrimaries_ITU_R_2020
            extensions[kCMFormatDescriptionExtension_TransferFunction as String] = kCMFormatDescriptionTransferFunction_SMPTE_ST_2084_PQ
            extensions[kCMFormatDescriptionExtension_YCbCrMatrix as String] = kCMFormatDescriptionYCbCrMatrix_ITU_R_2020
            extensions[kCMFormatDescriptionExtension_BitsPerComponent as String] = 10
            extensions[kCMFormatDescriptionExtension_FullRangeVideo as String] = hdr.fullRange
            extensions[kCMFormatDescriptionExtension_MasteringDisplayColorVolume as String] = hdr.mastering
            extensions[kCMFormatDescriptionExtension_ContentLightLevelInfo as String] = hdr.lightLevels
        }
        var result: CMVideoFormatDescription?
        guard CMVideoFormatDescriptionCreate(allocator: kCFAllocatorDefault, codecType: codec,
                width: Int32(info.width), height: Int32(info.height), extensions: extensions as CFDictionary,
                formatDescriptionOut: &result) == noErr else { return nil }
        return result
    }
}

enum StreamPictureOutput: Equatable {
    case standardSource
    case displayHDR
    case displayDolbyVision
    case displayProfile7
    case toneMapToSDR

    static func resolve(hdr: Bool, potentialHeadroom: CGFloat?, forceSDR: Bool, dolby: Bool = false,
                        profile7: Bool = false) -> Self {
        guard hdr else { return .standardSource }
        if !forceSDR, let potentialHeadroom, potentialHeadroom.isFinite, potentialHeadroom > 1 {
            if profile7 { return .displayProfile7 }
            return dolby ? .displayDolbyVision : .displayHDR
        }
        return .toneMapToSDR
    }

    var summary: String? {
        switch self {
        case .standardSource: return nil
        case .displayDolbyVision: return "Dolby Vision 8.1 · Native output requested"
        case .displayProfile7: return "Dolby Vision Profile 7 · Dual-layer reconstruction requested"
        case .displayHDR: return "HDR10 source · HDR output requested from the system"
        case .toneMapToSDR: return "HDR10 source · SDR conversion requested from VideoToolbox"
        }
    }

    private var extended: Bool { self == .displayHDR || self == .displayDolbyVision || self == .displayProfile7 }

    func apply(to layer: AVSampleBufferDisplayLayer) {
        if #available(macOS 15, iOS 18, *) {
            layer.toneMapMode = extended ? .ifSupported : .automatic
        }
        if #available(macOS 26, iOS 26, *) {
            layer.preferredDynamicRange = extended ? .high : .standard
        } else if #available(macOS 14, iOS 17, *) {
            layer.wantsExtendedDynamicRangeContent = extended
        }
    }
}
