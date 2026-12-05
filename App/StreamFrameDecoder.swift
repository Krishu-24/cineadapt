import AVFoundation
import VideoToolbox

// VideoToolbox state stays on this queue. The caller submits at most one frame at a time.
final class StreamFrameDecoder: @unchecked Sendable {
    enum Output {
        case sdr
        case hdr10(StreamHDR10)
        case dolbyVision(StreamHDR10)
        case profile7(StreamHDR10)

        // A decoder observation. If the OS changes this key, keep Dolby Vision on the compressed path.
        private static let dolbyRPUAttachment = "DolbyVisionRPUData" as CFString

        nonisolated static func hasDolbyRPU(_ image: CVPixelBuffer) -> Bool {
            let data = CVBufferCopyAttachment(image, dolbyRPUAttachment, nil) as? Data
            return data?.isEmpty == false
        }

        var pixelFormat: OSType {
            switch self {
            case .sdr: return kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
            case .hdr10(let hdr), .dolbyVision(let hdr), .profile7(let hdr):
                return hdr.fullRange ? kCVPixelFormatType_420YpCbCr10BiPlanarFullRange
                    : kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange
            }
        }

        func verify(_ image: CVPixelBuffer) -> Bool {
            guard CVPixelBufferGetPixelFormatType(image) == pixelFormat else { return false }
            switch self {
            case .sdr:
                return matches(image, kCVImageBufferTransferFunctionKey, kCVImageBufferTransferFunction_ITU_R_709_2)
                    && matches(image, kCVImageBufferColorPrimariesKey, kCVImageBufferColorPrimaries_ITU_R_709_2)
                    && matches(image, kCVImageBufferYCbCrMatrixKey, kCVImageBufferYCbCrMatrix_ITU_R_709_2)
            case .hdr10(let hdr), .dolbyVision(let hdr), .profile7(let hdr):
                guard matches(image, kCVImageBufferTransferFunctionKey, kCVImageBufferTransferFunction_SMPTE_ST_2084_PQ),
                      matches(image, kCVImageBufferColorPrimariesKey, kCVImageBufferColorPrimaries_ITU_R_2020),
                      matches(image, kCVImageBufferYCbCrMatrixKey, kCVImageBufferYCbCrMatrix_ITU_R_2020) else { return false }
                if let mastering = hdr.mastering {
                    CVBufferSetAttachment(image, kCVImageBufferMasteringDisplayColorVolumeKey, mastering as CFData, .shouldPropagate)
                }
                if let lightLevels = hdr.lightLevels {
                    CVBufferSetAttachment(image, kCVImageBufferContentLightLevelInfoKey, lightLevels as CFData, .shouldPropagate)
                }
                return true
            }
        }

        private func matches(_ image: CVPixelBuffer, _ key: CFString, _ expected: CFString) -> Bool {
            CVBufferCopyAttachment(image, key, nil) as? String == expected as String
        }
    }

    private let queue = DispatchQueue(label: "cineapt.hardware-video", qos: .userInitiated)
    private var session: VTDecompressionSession?

    func reset() {
        queue.async { [self] in
            if let session { VTDecompressionSessionInvalidate(session) }
            session = nil
        }
    }

    func decode(_ input: CMSampleBuffer, output: Output, carriesDolbyRPU: Bool,
                reply: @escaping (CMSampleBuffer?) -> Void) {
        queue.async { [self] in
            guard let format = CMSampleBufferGetFormatDescription(input) else { reply(nil); return }
            if session == nil { session = Self.makeSession(format, output: output) }
            guard let session else { reply(nil); return }

            let dimensions = CMVideoFormatDescriptionGetDimensions(format)
            let timestamp = CMSampleBufferGetPresentationTimeStamp(input)
            let frameDuration = CMSampleBufferGetDuration(input)
            let status = VTDecompressionSessionDecodeFrame(session, sampleBuffer: input, flags: [], infoFlagsOut: nil) {
                status, _, image, _, _ in
                guard status == noErr, let image,
                      CVPixelBufferGetWidth(image) == Int(dimensions.width),
                      CVPixelBufferGetHeight(image) == Int(dimensions.height), output.verify(image),
                      !carriesDolbyRPU || Output.hasDolbyRPU(image) else { reply(nil); return }
                var format: CMVideoFormatDescription?
                guard CMVideoFormatDescriptionCreateForImageBuffer(allocator: kCFAllocatorDefault,
                        imageBuffer: image, formatDescriptionOut: &format) == noErr,
                      let format else { reply(nil); return }
                var timing = CMSampleTimingInfo(duration: frameDuration, presentationTimeStamp: timestamp, decodeTimeStamp: .invalid)
                var result: CMSampleBuffer?
                let made = CMSampleBufferCreateReadyWithImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: image,
                    formatDescription: format, sampleTiming: &timing, sampleBufferOut: &result)
                reply(made == noErr ? result : nil)
            }
            // A synchronous decode either delivers its callback or returns a submission error.
            if status != noErr { reply(nil) }
        }
    }

    private static func makeSession(_ format: CMVideoFormatDescription, output: Output) -> VTDecompressionSession? {
        let specification: CFDictionary?
        if case .sdr = output {
            specification = nil
        } else {
            specification = [kVTVideoDecoderSpecification_RequireHardwareAcceleratedVideoDecoder: true] as CFDictionary
        }
        let attributes: [String: Any] = [
            kCVPixelBufferPixelFormatTypeKey as String: output.pixelFormat,
            kCVPixelBufferIOSurfacePropertiesKey as String: [:]
        ]
        var session: VTDecompressionSession?
        guard VTDecompressionSessionCreate(allocator: kCFAllocatorDefault, formatDescription: format,
                decoderSpecification: specification, imageBufferAttributes: attributes as CFDictionary,
                outputCallback: nil, decompressionSessionOut: &session) == noErr,
              let session else { return nil }
        if case .dolbyVision = output {
            // Require the platform to carry source metadata forward. Never synthesize replacement metadata.
            guard VTSessionSetProperty(session, key: kVTDecompressionPropertyKey_PropagatePerFrameHDRDisplayMetadata,
                                       value: kCFBooleanTrue) == noErr else {
                VTDecompressionSessionInvalidate(session)
                return nil
            }
        }
        guard case .sdr = output else { return session }
        let settings = [
            kVTPixelTransferPropertyKey_DestinationColorPrimaries: kCVImageBufferColorPrimaries_ITU_R_709_2,
            kVTPixelTransferPropertyKey_DestinationTransferFunction: kCVImageBufferTransferFunction_ITU_R_709_2,
            kVTPixelTransferPropertyKey_DestinationYCbCrMatrix: kCVImageBufferYCbCrMatrix_ITU_R_709_2
        ] as CFDictionary
        guard VTSessionSetProperty(session, key: kVTDecompressionPropertyKey_PixelTransferProperties,
                                  value: settings) == noErr else {
            VTDecompressionSessionInvalidate(session)
            return nil
        }
        return session
    }
}
