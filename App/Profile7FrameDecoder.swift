#if os(macOS)
import AVFoundation
import Metal
import VideoToolbox

// One packet pair, one GPU command buffer at a time. A seek discards both decoder
// histories together. The stream reader checks picture order before pairing.
final class Profile7FrameDecoder: @unchecked Sendable {
    private let queue = DispatchQueue(label: "cineapt.profile7", qos: .userInitiated)
    private var baseSession: VTDecompressionSession?
    private var enhancementSession: VTDecompressionSession?
    private var composer: Composer?

    static var isSupported: Bool {
        #if arch(arm64)
        if #available(macOS 27, *) { return VTIsHardwareDecodeSupported(kCMVideoCodecType_HEVC) }
        #endif
        return false
    }

    func reset() {
        queue.async { [self] in
            if let baseSession { VTDecompressionSessionInvalidate(baseSession) }
            if let enhancementSession { VTDecompressionSessionInvalidate(enhancementSession) }
            baseSession = nil
            enhancementSession = nil
            composer = nil
        }
    }

    static func enhancementFormat(_ config: Data, baseWidth: Int, baseHeight: Int) -> CMVideoFormatDescription? {
        guard (23...65_536).contains(config.count), config[0] == 1, config[21] & 3 == 3,
              baseWidth > 1920, baseWidth.isMultiple(of: 4), baseHeight.isMultiple(of: 4) else { return nil }
        let extensions = [kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms as String: ["hvcC": config]]
        var format: CMVideoFormatDescription?
        guard CMVideoFormatDescriptionCreate(allocator: nil, codecType: kCMVideoCodecType_HEVC,
            width: Int32(baseWidth / 2), height: Int32(baseHeight / 2),
            extensions: extensions as CFDictionary, formatDescriptionOut: &format) == noErr else { return nil }
        return format
    }

    // This header and float count match the validated, little-endian packet from Profile7.c.
    private static let parameters = 594 * MemoryLayout<Float>.size
    private static let pixel = kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange
    private static let rpuKey = "DolbyVisionRPUData" as CFString
    private static let compatibilityKey = "DolbyCompatibilityID" as CFString

    func decode(_ sample: CMSampleBuffer, enhancementFormat: CMVideoFormatDescription, payload: Data,
                hdr: StreamHDR10, reply: @escaping (CMSampleBuffer?, Bool) -> Void) {
        queue.async { [self] in
            guard let baseFormat = CMSampleBufferGetFormatDescription(sample),
                  (StreamPacket.minimumEnhancementBytes...StreamPacket.maximumEnhancementBytes).contains(payload.count)
            else { reply(nil, false); return }
            let metadataStart = 3 + Self.parameters
            let metadataLength = Int(payload[0]) * 256 + Int(payload[1])
            let layerStart = metadataStart + metadataLength
            guard (6...4094).contains(metadataLength), layerStart + 5 <= payload.count,
                  payload[2] <= 1, payload[metadataStart] == 25 else { reply(nil, false); return }
            if baseSession == nil { baseSession = Self.session(baseFormat) }
            if enhancementSession == nil { enhancementSession = Self.session(enhancementFormat) }
            guard let baseSession, let enhancementSession,
                  let enhancement = Self.enhancementSample(payload, from: layerStart, format: enhancementFormat, like: sample),
                  let base = Self.decodeFrame(sample, in: baseSession),
                  let layer = Self.decodeFrame(enhancement, in: enhancementSession),
                  StreamFrameDecoder.Output.hdr10(hdr).verify(base),
                  CVPixelBufferGetPixelFormatType(layer) == Self.pixel,
                  CVPixelBufferGetWidth(base) <= 3840, CVPixelBufferGetHeight(base) <= 2160,
                  CVPixelBufferGetWidth(layer) * 2 == CVPixelBufferGetWidth(base),
                  CVPixelBufferGetHeight(layer) * 2 == CVPixelBufferGetHeight(base) else { reply(nil, false); return }
            if composer == nil { composer = Composer(base: base, enhancement: layer) }
            guard let output = composer?.compose(base: base, enhancement: layer,
                                                 payload: payload) else { reply(nil, false); return }
            CVBufferPropagateAttachments(base, output)
            CVBufferSetAttachment(output, Self.rpuKey, payload.subdata(in: metadataStart..<layerStart) as CFData, .shouldPropagate)
            CVBufferSetAttachment(output, Self.compatibilityKey, "1" as CFString, .shouldPropagate)
            var outputFormat: CMVideoFormatDescription?
            guard CMVideoFormatDescriptionCreateForImageBuffer(allocator: nil, imageBuffer: output,
                formatDescriptionOut: &outputFormat) == noErr, let outputFormat else { reply(nil, false); return }
            var timing = CMSampleTimingInfo(duration: CMSampleBufferGetDuration(sample),
                presentationTimeStamp: CMSampleBufferGetPresentationTimeStamp(sample), decodeTimeStamp: .invalid)
            var result: CMSampleBuffer?
            let status = CMSampleBufferCreateReadyWithImageBuffer(allocator: nil, imageBuffer: output,
                formatDescription: outputFormat, sampleTiming: &timing, sampleBufferOut: &result)
            reply(status == noErr ? result : nil, payload[2] == 1)
        }
    }

    private static func session(_ format: CMVideoFormatDescription) -> VTDecompressionSession? {
        let requirements = [kVTVideoDecoderSpecification_RequireHardwareAcceleratedVideoDecoder: true] as CFDictionary
        let attributes: [String: Any] = [
            kCVPixelBufferPixelFormatTypeKey as String: pixel,
            kCVPixelBufferIOSurfacePropertiesKey as String: [:],
            kCVPixelBufferMetalCompatibilityKey as String: true
        ]
        var result: VTDecompressionSession?
        guard VTDecompressionSessionCreate(allocator: nil, formatDescription: format, decoderSpecification: requirements,
            imageBufferAttributes: attributes as CFDictionary, outputCallback: nil,
            decompressionSessionOut: &result) == noErr else { return nil }
        return result
    }

    private static func decodeFrame(_ sample: CMSampleBuffer, in session: VTDecompressionSession) -> CVPixelBuffer? {
        let lock = NSLock()
        var decoded: CVPixelBuffer?
        let timestamp = CMSampleBufferGetPresentationTimeStamp(sample)
        let submitted = VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [], infoFlagsOut: nil) {
            status, _, image, pts, _ in
            if status == noErr, pts == timestamp { lock.withLock { decoded = image } }
        }
        guard submitted == noErr else { return nil }
        // No asynchronous or temporal-processing flag. The callback completes with this submission.
        return lock.withLock { decoded }
    }

    private static func enhancementSample(_ payload: Data, from offset: Int, format: CMVideoFormatDescription,
                                          like sample: CMSampleBuffer) -> CMSampleBuffer? {
        var size = payload.count - offset
        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil,
            blockLength: size, blockAllocator: kCFAllocatorDefault, customBlockSource: nil,
            offsetToData: 0, dataLength: size, flags: kCMBlockBufferAssureMemoryNowFlag,
            blockBufferOut: &block) == noErr, let block,
            payload.withUnsafeBytes({ bytes in
                CMBlockBufferReplaceDataBytes(with: bytes.baseAddress!.advanced(by: offset), blockBuffer: block,
                                              offsetIntoDestination: 0, dataLength: size)
            }) == noErr else { return nil }
        var timing = CMSampleTimingInfo(duration: CMSampleBufferGetDuration(sample),
            presentationTimeStamp: CMSampleBufferGetPresentationTimeStamp(sample),
            decodeTimeStamp: CMSampleBufferGetDecodeTimeStamp(sample))
        var result: CMSampleBuffer?
        guard CMSampleBufferCreateReady(allocator: nil, dataBuffer: block, formatDescription: format,
            sampleCount: 1, sampleTimingEntryCount: 1, sampleTimingArray: &timing,
            sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &result) == noErr else { return nil }
        return result
    }

    private final class Composer {
        private let commands: MTLCommandQueue
        private let textureCache: CVMetalTextureCache
        private let pool: CVPixelBufferPool
        private let verticalPipeline, lumaPipeline, chromaPipeline: MTLComputePipelineState
        private let intermediate: [MTLTexture]
        private var frame: UInt32 = 0

        init?(base: CVPixelBuffer, enhancement: CVPixelBuffer) {
            guard let device = MTLCreateSystemDefaultDevice(), let commands = device.makeCommandQueue() else { return nil }
            let options = MTLCompileOptions()
            options.fastMathEnabled = false
            guard let library = try? device.makeLibrary(source: Self.shader, options: options),
                  let vertical = library.makeFunction(name: "vertical"),
                  let luma = library.makeFunction(name: "luma"),
                  let chroma = library.makeFunction(name: "chroma"),
                  let verticalPipeline = try? device.makeComputePipelineState(function: vertical),
                  let lumaPipeline = try? device.makeComputePipelineState(function: luma),
                  let chromaPipeline = try? device.makeComputePipelineState(function: chroma) else { return nil }
            var cache: CVMetalTextureCache?
            guard CVMetalTextureCacheCreate(nil, nil, device, nil, &cache) == kCVReturnSuccess, let cache else { return nil }
            let attributes: [String: Any] = [
                kCVPixelBufferWidthKey as String: CVPixelBufferGetWidth(base),
                kCVPixelBufferHeightKey as String: CVPixelBufferGetHeight(base),
                kCVPixelBufferPixelFormatTypeKey as String: Profile7FrameDecoder.pixel,
                kCVPixelBufferIOSurfacePropertiesKey as String: [:],
                kCVPixelBufferMetalCompatibilityKey as String: true
            ]
            var pool: CVPixelBufferPool?
            guard CVPixelBufferPoolCreate(nil, nil, attributes as CFDictionary, &pool) == kCVReturnSuccess, let pool else { return nil }
            var intermediate: [MTLTexture] = []
            for plane in 0..<2 {
                let descriptor = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: plane == 0 ? .r16Uint : .rg16Uint,
                    width: CVPixelBufferGetWidthOfPlane(enhancement, plane),
                    height: CVPixelBufferGetHeightOfPlane(base, plane), mipmapped: false)
                descriptor.storageMode = .private
                descriptor.usage = [.shaderRead, .shaderWrite]
                guard let texture = device.makeTexture(descriptor: descriptor) else { return nil }
                intermediate.append(texture)
            }
            self.commands = commands
            self.textureCache = cache
            self.pool = pool
            self.verticalPipeline = verticalPipeline
            self.lumaPipeline = lumaPipeline
            self.chromaPipeline = chromaPipeline
            self.intermediate = intermediate
        }

        private func planes(_ image: CVPixelBuffer) -> [CVMetalTexture]? {
            guard CVPixelBufferGetPlaneCount(image) == 2 else { return nil }
            var result: [CVMetalTexture] = []
            for plane in 0..<2 {
                var wrapper: CVMetalTexture?
                let width = CVPixelBufferGetWidthOfPlane(image, plane), height = CVPixelBufferGetHeightOfPlane(image, plane)
                guard width > 0, height > 0, CVMetalTextureCacheCreateTextureFromImage(nil, textureCache, image, nil,
                    plane == 0 ? .r16Uint : .rg16Uint, width, height, plane, &wrapper) == kCVReturnSuccess,
                    let wrapper else { return nil }
                result.append(wrapper)
            }
            return result
        }

        func compose(base: CVPixelBuffer, enhancement: CVPixelBuffer, payload: Data) -> CVPixelBuffer? {
            let limit = [kCVPixelBufferPoolAllocationThresholdKey as String: 18] as CFDictionary
            var output: CVPixelBuffer?
            guard CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(nil, pool, limit, &output) == kCVReturnSuccess,
                  let output, let basePlanes = planes(base), let enhancementPlanes = planes(enhancement),
                  let outputPlanes = planes(output), let command = commands.makeCommandBuffer() else { return nil }
            let wrappers = basePlanes + enhancementPlanes + outputPlanes
            let textures = wrappers.compactMap(CVMetalTextureGetTexture)
            guard textures.count == 6, let vertical = command.makeComputeCommandEncoder() else { return nil }
            vertical.setComputePipelineState(verticalPipeline)
            for channel in 0..<2 {
                var kind = UInt32(channel)
                vertical.setTexture(textures[2 + channel], index: 0)
                vertical.setTexture(intermediate[channel], index: 1)
                vertical.setBytes(&kind, length: 4, index: 0)
                dispatch(vertical, using: verticalPipeline, size: intermediate[channel])
            }
            vertical.endEncoding()
            guard let compose = command.makeComputeCommandEncoder() else { return nil }
            for channel in 0..<2 {
                let pipeline = channel == 0 ? lumaPipeline : chromaPipeline
                compose.setComputePipelineState(pipeline)
                compose.setTexture(textures[0], index: 0)
                compose.setTexture(textures[1], index: 1)
                compose.setTexture(intermediate[channel], index: 2)
                compose.setTexture(textures[4 + channel], index: 3)
                payload.withUnsafeBytes {
                    compose.setBytes($0.baseAddress!.advanced(by: 3), length: Profile7FrameDecoder.parameters, index: 0)
                }
                compose.setBytes(&frame, length: 4, index: 1)
                dispatch(compose, using: pipeline, size: textures[4 + channel])
            }
            compose.endEncoding()
            frame &+= 1
            withExtendedLifetime((wrappers, base, enhancement)) {
                command.commit()
                command.waitUntilCompleted()
            }
            if frame % 24 == 0 { CVMetalTextureCacheFlush(textureCache, 0) }
            return command.status == .completed ? output : nil
        }

        private func dispatch(_ encoder: MTLComputeCommandEncoder, using pipeline: MTLComputePipelineState,
                              size: MTLTexture) {
            let width = pipeline.threadExecutionWidth
            let height = max(1, min(8, pipeline.maxTotalThreadsPerThreadgroup / width))
            encoder.dispatchThreads(MTLSize(width: size.width, height: size.height, depth: 1),
                                    threadsPerThreadgroup: MTLSize(width: width, height: height, depth: 1))
        }

        // Independent implementation of ETSI GS CCM 001 sections 5.4 and B.3.
        // Decode surfaces are P010. Keep the residual and reshaping at 12-bit
        // precision before ordered dithering to the system's P010 display path.
        private static let shader = """
        #include <metal_stdlib>
        using namespace metal;

        int2 source(texture2d<ushort, access::read> input, int x, int y) {
            uint2 p = uint2(clamp(x, 0, int(input.get_width()) - 1), clamp(y, 0, int(input.get_height()) - 1));
            return int2(input.read(p).xy >> 6);
        }

        kernel void vertical(texture2d<ushort, access::read> input [[texture(0)]],
                             texture2d<ushort, access::write> output [[texture(1)]],
                             constant uint &kind [[buffer(0)]], uint2 p [[thread_position_in_grid]]) {
            if (p.x >= output.get_width() || p.y >= output.get_height()) return;
            int x = int(p.x), n = int(p.y) / 2;
            int2 middle = source(input, x, n);
            int2 value;
            if (kind == 1) {
                int2 adjacent = source(input, x, n + ((p.y & 1) ? 1 : -1));
                value = (192 * middle + 64 * adjacent + 128) >> 8;
            } else if (p.y & 1) {
                value = (-9 * source(input, x, n-1) + 111 * middle +
                         29 * source(input, x, n+1) - 3 * source(input, x, n+2) + 64) >> 7;
            } else {
                value = (-3 * source(input, x, n-2) + 29 * source(input, x, n-1) +
                         111 * middle - 9 * source(input, x, n+1) + 64) >> 7;
            }
            output.write(ushort4(ushort2(clamp(value, int2(0), int2(1023))) << 6, 0, 0), p);
        }

        int2 upsample(texture2d<ushort, access::read> input, uint2 at) {
            int x = int(at.x / 2), y = int(at.y);
            if (!(at.x & 1)) return source(input, x, y);
            int2 value = 22 * (source(input, x-3, y) + source(input, x+4, y))
                       + 94 * (source(input, x-2, y) + source(input, x+3, y))
                      - 524 * (source(input, x-1, y) + source(input, x+2, y))
                     + 2456 * (source(input, x, y) + source(input, x+1, y));
            return clamp((value + 2048) >> 12, int2(0), int2(1023));
        }

        float prediction(constant float *all, float3 codes, uint component) {
            constant float *curve = all + 198 * component;
            uint count = uint(clamp(curve[0], 2.0f, 9.0f));
            float s = clamp(codes[component], curve[1], curve[count]);
            uint piece = 0;
            for (uint i = 1; i + 1 < count; i++) if (s >= curve[i+1]) piece = i;
            constant float *p = curve + 14 + 23 * piece;
            uint order = uint(clamp(p[0], 0.0f, 3.0f));
            if (order == 0) {
                float x = s / 1024.0f;
                return p[1] + x * (p[2] + x * p[3]);
            }
            float3 x;
            for (uint i = 0; i < 3; i++) {
                constant float *c = all + 198 * i;
                uint n = uint(clamp(c[0], 2.0f, 9.0f));
                x[i] = clamp(codes[i], c[1], c[n]) / 1024.0f;
            }
            float terms[7] = {x.x, x.y, x.z, x.x*x.y, x.x*x.z, x.y*x.z, x.x*x.y*x.z};
            float power[7] = {terms[0],terms[1],terms[2],terms[3],terms[4],terms[5],terms[6]};
            float value = p[1];
            for (uint level = 0; level < order; level++) {
                for (uint i = 0; i < 7; i++) {
                    value += p[2 + 7*level + i] * power[i];
                    power[i] *= terms[i];
                }
            }
            return value;
        }

        ushort combine(constant float *all, float3 base, uint component, int enhancement, uint2 p, uint tick) {
            constant float *c = all + 198 * component;
            float delta = float(enhancement) - c[10];
            float correction = 0;
            if (delta != 0) {
                float magnitude = min(c[11], max(0.0f, (fabs(delta)-0.5f) * c[12] + c[13]));
                correction = copysign(magnitude, delta);
            }
            int predicted = int(clamp(floor(prediction(all, base, component) * 65536.0f), 0.0f, 65535.0f));
            int residual = int(clamp(floor(correction * 65536.0f), -65536.0f, 65536.0f));
            uint code = uint(clamp((predicted + residual + 8) >> 4, 0, 4095));
            uint x = (p.x + component) & 1, y = (p.y + tick) & 1;
            uint phase = 2 * (x ^ y) + y;
            uint rounded = (code >> 2) + ((code & 3) > phase ? 1 : 0);
            return ushort(clamp(rounded, 64u, component == 0 ? 940u : 960u) << 6);
        }

        kernel void luma(texture2d<ushort, access::read> y [[texture(0)]],
                         texture2d<ushort, access::read> uv [[texture(1)]],
                         texture2d<ushort, access::read> el [[texture(2)]],
                         texture2d<ushort, access::write> out [[texture(3)]],
                         constant float *all [[buffer(0)]], constant uint &tick [[buffer(1)]],
                         uint2 p [[thread_position_in_grid]]) {
            if (p.x >= out.get_width() || p.y >= out.get_height()) return;
            float3 codes = float3(float(y.read(p).x >> 6), float2(uv.read(p / 2).xy >> 6));
            out.write(ushort4(combine(all, codes, 0, upsample(el, p).x, p, tick), 0, 0, 0), p);
        }

        kernel void chroma(texture2d<ushort, access::read> y [[texture(0)]],
                           texture2d<ushort, access::read> uv [[texture(1)]],
                           texture2d<ushort, access::read> el [[texture(2)]],
                           texture2d<ushort, access::write> out [[texture(3)]],
                           constant float *all [[buffer(0)]], constant uint &tick [[buffer(1)]],
                           uint2 p [[thread_position_in_grid]]) {
            if (p.x >= out.get_width() || p.y >= out.get_height()) return;
            int x = int(p.x * 2), n = int(p.y * 2);
            int top = (source(y,x-1,n).x + 2*source(y,x,n).x + source(y,x+1,n).x + 2) >> 2;
            int next = (source(y,x-1,n+1).x + 2*source(y,x,n+1).x + source(y,x+1,n+1).x + 2) >> 2;
            float3 codes = float3(float((top+next+1) >> 1), float2(uv.read(p).xy >> 6));
            int2 residual = upsample(el, p);
            out.write(ushort4(combine(all,codes,1,residual.x,p,tick), combine(all,codes,2,residual.y,p,tick),0,0), p);
        }
        """
    }
}
#endif
