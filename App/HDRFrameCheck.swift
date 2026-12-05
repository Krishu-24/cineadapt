// Fixture-only measurement. No screen, window or capture API is used.
import AVFoundation
import VideoToolbox

@MainActor
final class HDRFrameCheck {
    struct PixelReading {
        let pixelFormat: OSType
        let transfer: String?
        let patches: [UInt16]
        let hasDolbyVisionRPU: Bool
    }

    private(set) var result: PixelReading?
    private(set) var failure: OSStatus?

    init(sample: CMSampleBuffer) {
        guard let format = CMSampleBufferGetFormatDescription(sample) else { return }
        let pixelFormat = kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange
        let hardware = [kVTVideoDecoderSpecification_RequireHardwareAcceleratedVideoDecoder: true] as CFDictionary
        let attributes = [kCVPixelBufferPixelFormatTypeKey: pixelFormat] as CFDictionary
        var session: VTDecompressionSession?
        let made = VTDecompressionSessionCreate(allocator: kCFAllocatorDefault, formatDescription: format,
            decoderSpecification: hardware, imageBufferAttributes: attributes, outputCallback: nil,
            decompressionSessionOut: &session)
        guard made == noErr, let session else { failure = made; return }
        defer { VTDecompressionSessionInvalidate(session) }
        let decoded = VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [], infoFlagsOut: nil) {
            [weak self] status, _, buffer, _, _ in
            let result = buffer.flatMap(Self.measure)
            Task { @MainActor in
                self?.failure = status
                self?.result = result
            }
        }
        if decoded != noErr { failure = decoded }
        VTDecompressionSessionWaitForAsynchronousFrames(session)
    }

    static func metadata(_ sample: CMSampleBuffer) -> Data? {
        guard let array = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: false),
              CFArrayGetCount(array) > 0 else { return nil }
        let dictionary = unsafeBitCast(CFArrayGetValueAtIndex(array, 0), to: CFDictionary.self)
        let key = Unmanaged.passUnretained(kCMSampleAttachmentKey_HDR10PlusPerFrameData).toOpaque()
        guard let raw = CFDictionaryGetValue(dictionary, key) else { return nil }
        return Unmanaged<CFData>.fromOpaque(raw).takeUnretainedValue() as Data
    }

    static func sampleBytes(_ sample: CMSampleBuffer) -> Data? {
        guard let buffer = CMSampleBufferGetDataBuffer(sample) else { return nil }
        let length = CMBlockBufferGetDataLength(buffer)
        guard (1...65_536).contains(length) else { return nil }
        var data = Data(count: length)
        let status = data.withUnsafeMutableBytes { bytes in
            CMBlockBufferCopyDataBytes(buffer, atOffset: 0, dataLength: length, destination: bytes.baseAddress!)
        }
        return status == noErr ? data : nil
    }

    nonisolated static func measure(_ buffer: CVPixelBuffer) -> PixelReading? {
        let format = CVPixelBufferGetPixelFormatType(buffer)
        let transfer = CVBufferCopyAttachment(buffer, kCVImageBufferTransferFunctionKey, nil) as? String
        guard CVPixelBufferLockBaseAddress(buffer, .readOnly) == kCVReturnSuccess else { return nil }
        defer { CVPixelBufferUnlockBaseAddress(buffer, .readOnly) }
        guard CVPixelBufferGetPlaneCount(buffer) == 2,
              let base = CVPixelBufferGetBaseAddressOfPlane(buffer, 0) else { return nil }
        let width = CVPixelBufferGetWidthOfPlane(buffer, 0)
        let height = CVPixelBufferGetHeightOfPlane(buffer, 0)
        let stride = CVPixelBufferGetBytesPerRowOfPlane(buffer, 0)
        let row = base.advanced(by: stride * (height / 2))
        let patches: [UInt16] = (0..<4).map { i in
            let x = width * (2 * i + 1) / 8
            if format == kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange {
                return row.load(fromByteOffset: x * 2, as: UInt16.self) >> 6
            }
            return UInt16(row.load(fromByteOffset: x, as: UInt8.self))
        }
        return PixelReading(pixelFormat: format, transfer: transfer, patches: patches,
                            hasDolbyVisionRPU: StreamFrameDecoder.Output.hasDolbyRPU(buffer))
    }
}
