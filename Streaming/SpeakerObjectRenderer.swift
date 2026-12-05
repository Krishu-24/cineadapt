#if CINEADAPT_OBJECTS
import AVFoundation

/// One instance per seek segment, accessed only on the streaming service's serial queue.
final class SpeakerObjectRenderer {
    enum Failure: Error {
        case decode, layout, timeline, renderer, decoderStatus(Int32)

        var code: Int32 {
            switch self {
            case .decode: return 4
            case .layout: return 5
            case .timeline: return 6
            case .renderer: return 7
            case .decoderStatus(let status): return status <= -10 ? -status : 4
            }
        }
    }
    private static let rate: Int64 = 48_000
    private static let bufferTarget = 480
    private let decoder: UnsafeMutableRawPointer
    private let output: StreamObjectOutput
    private var block = CAObjectBlock()
    private var layout: [UInt8]?
    private var planes: [[Int32]] = []
    private var events: [CAObjectEvent] = []
    private var start: UInt64?
    private var pts: Int64 = 0
    private var graph: Graph?

    init?(output: StreamObjectOutput) {
        guard output.rendersObjects, let decoder = ca_objects_create() else { return nil }
        self.decoder = decoder
        self.output = output
    }

    deinit { ca_objects_destroy(decoder) }

    func push(_ packet: CAPacket) throws -> StreamPacket? {
        guard ca_objects_push(decoder, packet.bytes, packet.size, packet.pts) == 0 else { throw Failure.decode }
        for _ in 0..<32 {
            switch ca_objects_pull(decoder, &block) {
            case 0:
                return planes.first.map { $0.count >= Self.bufferTarget } == true
                    ? try render(streamIndex: UInt8(packet.streamIndex)) : nil
            case 1: try collect()
            case 2: continue
            case let code: throw Failure.decoderStatus(code)
            }
        }
        throw Failure.decode
    }

    func finish(streamIndex: UInt8) throws -> StreamPacket? {
        guard let frames = planes.first?.count, frames > 0 else { return nil }
        return try render(streamIndex: streamIndex)
    }

    private func collect() throws {
        let count = Int(block.frames), lanes = Int(block.lanes), bed = Int(block.bed)
        guard (1...16).contains(lanes), (0..<lanes).contains(bed),
              (0...160).contains(count), Int(block.events) <= 128 else { throw Failure.layout }
        let labels = withUnsafeBytes(of: &block.speakers) { Array($0.prefix(bed)) }
        guard labels.allSatisfy({ Int($0) < Graph.labels.count }), Set(labels).count == bed else { throw Failure.layout }
        if layout == nil {
            layout = labels
            planes = Array(repeating: [], count: lanes)
        }
        guard labels == layout, planes.count == lanes, planes[0].count + count <= 2_048 else {
            throw Failure.layout
        }
        if let start {
            guard start + UInt64(planes[0].count) == block.start else { throw Failure.timeline }
        } else {
            if let graph, graph.nextSourceFrame != block.start { throw Failure.timeline }
            start = block.start
            pts = block.pts
        }
        withUnsafeBytes(of: &block.pcm) { bytes in
            let pcm = bytes.bindMemory(to: Int32.self)
            for sample in 0..<count {
                for lane in 0..<lanes { planes[lane].append(pcm[sample * 16 + lane]) }
            }
        }
        let countEvents = Int(block.events)
        let frameStart = block.start
        try withUnsafeBytes(of: &block.poses) { bytes in
            let poses = bytes.bindMemory(to: CAObjectEvent.self)
            guard events.count + countEvents <= 512 else { throw Failure.timeline }
            for event in poses.prefix(countEvents) {
                guard (bed..<lanes).contains(Int(event.lane)), (frameStart...frameStart + 4096).contains(event.frame),
                      event.ramp <= 2048, (-128...15).contains(event.gain),
                      [event.right, event.front, event.up].allSatisfy({ (-1...1).contains($0) }) else {
                    throw Failure.timeline
                }
                events.append(event)
            }
        }
    }

    private func render(streamIndex: UInt8) throws -> StreamPacket {
        guard let source = start, let layout, let count = planes.first?.count, count > 0 else { throw Failure.timeline }
        if graph == nil {
            var component = AudioComponentDescription(componentType: kAudioUnitType_Mixer,
                componentSubType: kAudioUnitSubType_SpatialMixer, componentManufacturer: kAudioUnitManufacturer_Apple,
                componentFlags: 0, componentFlagsMask: 0)
            guard AudioComponentFindNext(nil, &component) != nil else { throw Failure.renderer }
            graph = try Graph(bed: layout, lanes: planes.count, start: source, outputType: output)
        }
        guard let graph else { throw Failure.renderer }
        let end = source + UInt64(count)
        let active = events.filter { $0.frame < end }.sorted { $0.frame < $1.frame }
        let pcm = try graph.render(planes, at: source, events: active)
        let packet = StreamPacket(kind: 2, streamIndex: streamIndex, sync: true, frames: UInt32(count),
                                  pts: pts, dts: .min, duration: Int64(count) * 1_000_000 / Self.rate,
                                  bytes: pcm, hdr10Plus: nil, dolbyRPU: nil)
        for lane in planes.indices { planes[lane].removeAll(keepingCapacity: true) }
        events.removeAll { $0.frame < end }
        start = nil
        return packet
    }

    private final class Graph {
        static let labels = [
            kAudioChannelLabel_Left, kAudioChannelLabel_Right, kAudioChannelLabel_Center, kAudioChannelLabel_LFEScreen,
            kAudioChannelLabel_LeftSurround, kAudioChannelLabel_RightSurround,
            kAudioChannelLabel_RearSurroundLeft, kAudioChannelLabel_RearSurroundRight,
            kAudioChannelLabel_LeftTopFront, kAudioChannelLabel_RightTopFront,
            kAudioChannelLabel_LeftTopMiddle, kAudioChannelLabel_RightTopMiddle,
            kAudioChannelLabel_LeftTopRear, kAudioChannelLabel_RightTopRear,
            kAudioChannelLabel_LeftWide, kAudioChannelLabel_RightWide, kAudioChannelLabel_LFE2
        ]
        let engine = AVAudioEngine()
        private let spatializer = AVAudioEnvironmentNode()
        private var bed: (AVAudioPlayerNode, AVAudioFormat)?
        private var nodes: [AVAudioPlayerNode] = []
        private let mono: AVAudioFormat
        private let output: AVAudioPCMBuffer
        private var motion: [Motion]
        private var started = false
        private(set) var nextSourceFrame: UInt64

        init(bed labels: [UInt8], lanes: Int, start: UInt64, outputType: StreamObjectOutput) throws {
            let rate = Double(SpeakerObjectRenderer.rate)
            guard let mono = AVAudioFormat(standardFormatWithSampleRate: rate, channels: 1),
                  let stereo = AVAudioFormat(standardFormatWithSampleRate: rate, channels: 2),
                  let output = AVAudioPCMBuffer(pcmFormat: stereo, frameCapacity: 512) else { throw Failure.renderer }
            self.mono = mono
            self.output = output
            nextSourceFrame = start
            motion = Array(repeating: Motion(), count: lanes - labels.count)
            engine.attach(spatializer)
            spatializer.outputType = outputType == .headphones ? .headphones : .builtInSpeakers
            spatializer.reverbParameters.enable = false
            spatializer.distanceAttenuationParameters.rolloffFactor = 0
            engine.connect(spatializer, to: engine.mainMixerNode, format: stereo)
            if !labels.isEmpty {
                let layout = try Self.channelLayout(labels)
                let format = AVAudioFormat(standardFormatWithSampleRate: rate, channelLayout: layout)
                let player = AVAudioPlayerNode()
                engine.attach(player)
                engine.connect(player, to: spatializer, format: format)
                player.sourceMode = .ambienceBed
                player.renderingAlgorithm = .auto
                bed = (player, format)
            }
            for _ in motion.indices {
                let player = AVAudioPlayerNode()
                engine.attach(player)
                engine.connect(player, to: spatializer, format: mono)
                player.sourceMode = .pointSource
                player.renderingAlgorithm = .auto
                nodes.append(player)
            }
            try engine.enableManualRenderingMode(.offline, format: stereo, maximumFrameCount: output.frameCapacity)
            try engine.start()
        }

        deinit { engine.stop() }

        func render(_ planes: [[Int32]], at source: UInt64, events: [CAObjectEvent]) throws -> Data {
            guard source == nextSourceFrame, let count = planes.first?.count else { throw Failure.timeline }
            let bedCount = planes.count - nodes.count
            let capacity = AVAudioFrameCount(count)
            let timestamp = AVAudioTime(sampleTime: engine.manualRenderingSampleTime, atRate: mono.sampleRate)
            if let (player, format) = bed {
                guard let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: capacity),
                      let channels = buffer.floatChannelData else { throw Failure.renderer }
                buffer.frameLength = capacity
                for lane in 0..<bedCount {
                    for frame in 0..<count { channels[lane][frame] = Float(planes[lane][frame]) / 8_388_608 }
                }
                player.scheduleBuffer(buffer, at: timestamp, options: [])
            }
            for (index, player) in nodes.enumerated() {
                guard let buffer = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: capacity),
                      let channel = buffer.floatChannelData?[0] else { throw Failure.renderer }
                buffer.frameLength = capacity
                let lane = bedCount + index
                let updates = events.filter { Int($0.lane) == lane }
                var next = 0
                var gain = motion[index].gain
                for frame in 0..<count {
                    let absolute = source + UInt64(frame)
                    while next < updates.count, updates[next].frame == absolute {
                        let event = updates[next]
                        let value: Float = event.gain == -128 ? 0 : powf(10, Float(event.gain) / 20)
                        gain.set(value, at: absolute, ramp: event.ramp)
                        next += 1
                    }
                    channel[frame] = Float(planes[lane][frame]) / 8_388_608 * gain.value(at: absolute)
                }
                player.scheduleBuffer(buffer, at: timestamp, options: [])
            }
            if !started {
                for player in nodes { player.play() }
                bed?.0.play()
                started = true
            }

            var pcm: [Float] = []
            pcm.reserveCapacity(count * 2)
            var nextEvent = 0
            var cursor: UInt64 = source
            let end = source + UInt64(count)
            while cursor < end {
                while nextEvent < events.count, events[nextEvent].frame == cursor {
                    let event = events[nextEvent]
                    motion[Int(event.lane) - bedCount].set(event)
                    nextEvent += 1
                }
                var limit = min(end, cursor + UInt64(output.frameCapacity))
                if nextEvent < events.count { limit = min(limit, events[nextEvent].frame) }
                for (index, player) in nodes.enumerated() {
                    let pose = motion[index]
                    player.position = .init(x: pose.right.value(at: cursor), y: pose.up.value(at: cursor),
                                            z: -pose.front.value(at: cursor))
                    if pose.right.end > cursor { limit = min(limit, cursor + 32, pose.right.end) }
                }
                guard limit > cursor,
                      try engine.renderOffline(AVAudioFrameCount(limit - cursor), to: output) == .success,
                      output.frameLength == AVAudioFrameCount(limit - cursor), let channels = output.floatChannelData else {
                    throw Failure.renderer
                }
                for frame in 0..<Int(output.frameLength) {
                    let left = channels[0][frame], right = channels[1][frame]
                    guard left.isFinite, right.isFinite else { throw Failure.renderer }
                    pcm.append(left)
                    pcm.append(right)
                }
                cursor = limit
            }
            nextSourceFrame = end
            return pcm.withUnsafeBytes { Data($0) }
        }

        private static func channelLayout(_ codes: [UInt8]) throws -> AVAudioChannelLayout {
            guard let offset = MemoryLayout<AudioChannelLayout>.offset(of: \.mChannelDescriptions) else {
                throw Failure.layout
            }
            let size = offset + codes.count * MemoryLayout<AudioChannelDescription>.stride
            let buffer = UnsafeMutableRawPointer.allocate(byteCount: size,
                alignment: MemoryLayout<AudioChannelLayout>.alignment)
            defer { buffer.deallocate() }
            let initial = AudioChannelDescription(mChannelLabel: 0, mChannelFlags: [], mCoordinates: (0, 0, 0))
            buffer.storeBytes(of: AudioChannelLayout(mChannelLayoutTag: kAudioChannelLayoutTag_UseChannelDescriptions,
                mChannelBitmap: [], mNumberChannelDescriptions: UInt32(codes.count),
                mChannelDescriptions: initial), as: AudioChannelLayout.self)
            for (index, code) in codes.enumerated() {
                buffer.storeBytes(of: AudioChannelDescription(mChannelLabel: labels[Int(code)],
                    mChannelFlags: [], mCoordinates: (0, 0, 0)),
                    toByteOffset: offset + index * MemoryLayout<AudioChannelDescription>.stride,
                    as: AudioChannelDescription.self)
            }
            return AVAudioChannelLayout(layout: buffer.assumingMemoryBound(to: AudioChannelLayout.self))
        }
    }

    private struct Motion {
        var right = Ramp(), front = Ramp(to: 1), up = Ramp(), gain = Ramp()
        mutating func set(_ event: CAObjectEvent) {
            right.set(event.right, at: event.frame, ramp: event.ramp)
            front.set(event.front, at: event.frame, ramp: event.ramp)
            up.set(event.up, at: event.frame, ramp: event.ramp)
            gain.set(event.gain == -128 ? 0 : powf(10, Float(event.gain) / 20), at: event.frame, ramp: event.ramp)
        }
    }

    private struct Ramp {
        var from: Float = 0
        var to: Float = 0
        var start: UInt64 = 0
        var end: UInt64 = 0

        mutating func set(_ target: Float, at frame: UInt64, ramp: UInt16) {
            from = value(at: frame)
            to = target
            start = frame
            end = frame + UInt64(ramp)
        }

        func value(at frame: UInt64) -> Float {
            guard frame < end, frame >= start else { return to }
            return from + (to - from) * Float(frame - start) / Float(end - start)
        }
    }
}
#endif
