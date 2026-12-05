import AVFoundation

/// An in-memory renderer check. The audio engine runs in manual mode and has no device I/O.
enum SystemSpatialRenderer {
    enum Profile {
        case builtInSpeaker
        case headphones
        case external71

        var outputType: AVAudioEnvironmentOutputType {
            switch self {
            case .builtInSpeaker: return .builtInSpeakers
            case .headphones: return .headphones
            case .external71: return .externalSpeakers
            }
        }
    }

    struct Point: Decodable {
        let frame: Int
        let right, front, up: Float
        let gainDB: Float
        let rampFrames: Int

        init(frame: Int, right: Float, front: Float, up: Float, gainDB: Float, rampFrames: Int = 0) {
            self.frame = frame
            self.right = right
            self.front = front
            self.up = up
            self.gainDB = gainDB
            self.rampFrames = rampFrames
        }

        var linearGain: Float { gainDB == -128 ? 0 : powf(10, gainDB / 20) }

        var position: AVAudio3DPoint { .init(x: right, y: up, z: -front) }

        func valid(for frames: Int) -> Bool {
            (0..<frames).contains(frame) &&
                [right, front, up].allSatisfy { (-1...1).contains($0) } &&
                (-128...15).contains(gainDB) && (0...2_048).contains(rampFrames)
        }
    }

    struct Object: Decodable {
        let pcm: [Int32]
        let points: [Point]
    }

    struct Bed: Decodable {
        let labels: [Int]
        let pcm: [[Int32]]
    }

    struct Clip: Decodable {
        let rate: Int
        let objects: [Object]
        let bed: Bed?

        init(rate: Int, objects: [Object], bed: Bed? = nil) {
            self.rate = rate
            self.objects = objects
            self.bed = bed
        }
    }

    struct RenderedPCM {
        let planes: [[Float]]
        var left: [Float] { planes[0] }
        var right: [Float] { planes[1] }
    }

    enum Failure: Error {
        case invalidSource, bufferUnavailable, rendererRejected
    }

    struct ListenerTurn {
        let frame: Int
        let yaw: Float
    }

    static func render(_ clip: Clip, for profile: Profile, listenerTurn: ListenerTurn? = nil) throws -> RenderedPCM {
        guard [48_000, 96_000, 192_000].contains(clip.rate),
              (1...16).contains(clip.objects.count),
              let frames = clip.objects.first?.pcm.count, (1...48_000).contains(frames) else {
            throw Failure.invalidSource
        }
        if let turn = listenerTurn {
            guard profile == .headphones, (0..<frames).contains(turn.frame),
                  (-180...180).contains(turn.yaw) else { throw Failure.invalidSource }
        }
        for object in clip.objects {
            guard object.pcm.count == frames,
                  object.pcm.allSatisfy({ (-8_388_608...8_388_607).contains($0) }),
                  (1...256).contains(object.points.count), object.points.first?.frame == 0 else {
                throw Failure.invalidSource
            }
            var previous = -1
            for point in object.points {
                guard point.frame > previous, point.valid(for: frames) else { throw Failure.invalidSource }
                previous = point.frame
            }
        }

        if let bed = clip.bed {
            guard !bed.labels.isEmpty, bed.labels.count + clip.objects.count <= 16,
                  Set(bed.labels).count == bed.labels.count,
                  bed.labels.count == bed.pcm.count,
                  bed.pcm.allSatisfy({ lane in
                      lane.count == frames && lane.allSatisfy { (-8_388_608...8_388_607).contains($0) }
                  }) else { throw Failure.invalidSource }
        }

        if profile == .external71 { return try renderSurround(clip, frames: frames) }

        let sampleRate = Double(clip.rate)
        guard let mono = AVAudioFormat(standardFormatWithSampleRate: sampleRate, channels: 1),
              let destination = AVAudioFormat(standardFormatWithSampleRate: sampleRate, channels: 2),
              let output = AVAudioPCMBuffer(pcmFormat: destination, frameCapacity: 512) else {
            throw Failure.bufferUnavailable
        }
        var component = AudioComponentDescription(componentType: kAudioUnitType_Mixer,
            componentSubType: kAudioUnitSubType_SpatialMixer, componentManufacturer: kAudioUnitManufacturer_Apple,
            componentFlags: 0, componentFlagsMask: 0)
        guard AudioComponentFindNext(nil, &component) != nil else { throw Failure.rendererRejected }

        let clock = AVAudioEngine()
        let spatializer = AVAudioEnvironmentNode()
        clock.attach(spatializer)
        spatializer.outputType = profile.outputType
        spatializer.reverbParameters.enable = false
        spatializer.distanceAttenuationParameters.rolloffFactor = 0
        clock.connect(spatializer, to: clock.mainMixerNode, format: destination)

        var players: [AVAudioPlayerNode] = []
        var inputBuffers: [AVAudioPCMBuffer] = []
        for object in clip.objects {
            let player = AVAudioPlayerNode()
            clock.attach(player)
            clock.connect(player, to: spatializer, format: mono)
            player.sourceMode = .pointSource
            player.renderingAlgorithm = .auto
            guard let buffer = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: AVAudioFrameCount(frames)),
                  let samples = buffer.floatChannelData?[0] else { throw Failure.bufferUnavailable }
            buffer.frameLength = AVAudioFrameCount(frames)
            var gain = Transition(initial: object.points[0].linearGain)
            var next = 1
            for (index, value) in object.pcm.enumerated() {
                if next < object.points.count, object.points[next].frame == index {
                    let point = object.points[next]
                    gain.change(to: point.linearGain, at: index, over: point.rampFrames)
                    next += 1
                }
                // Unity gain preserves every signed 24-bit value exactly at this scale.
                samples[index] = Float(value) / 8_388_608 * gain.value(at: index)
            }
            inputBuffers.append(buffer)
            players.append(player)
        }

        let bedSource = try clip.bed.map { try connectBed($0, frames: frames, rate: sampleRate,
                                                          to: spatializer, in: clock) }
        try clock.enableManualRenderingMode(.offline, format: destination, maximumFrameCount: output.frameCapacity)
        try clock.start()
        defer { clock.stop() }
        for (player, buffer) in zip(players, inputBuffers) {
            player.scheduleBuffer(buffer)
            player.play()
        }

        if let (player, buffer) = bedSource {
            player.scheduleBuffer(buffer)
            player.play()
        }

        var planes = Array(repeating: [Float](), count: Int(destination.channelCount))
        for index in planes.indices { planes[index].reserveCapacity(frames) }
        var motion = clip.objects.map { object in
            let initial = object.points[0].position
            return [Transition(initial: initial.x), Transition(initial: initial.y), Transition(initial: initial.z)]
        }
        var nextPoint = Array(repeating: 1, count: players.count)
        var cursor = 0
        while cursor < frames {
            var end = min(frames, cursor + Int(output.frameCapacity))
            if let turn = listenerTurn {
                if cursor == turn.frame {
                    spatializer.listenerAngularOrientation = .init(yaw: turn.yaw, pitch: 0, roll: 0)
                } else if cursor < turn.frame {
                    end = min(end, turn.frame)
                }
            }
            for (index, player) in players.enumerated() {
                let points = clip.objects[index].points
                if nextPoint[index] < points.count, points[nextPoint[index]].frame == cursor {
                    let point = points[nextPoint[index]]
                    let target = point.position
                    for (axis, coordinate) in [target.x, target.y, target.z].enumerated() {
                        motion[index][axis].change(to: coordinate, at: cursor, over: point.rampFrames)
                    }
                    nextPoint[index] += 1
                }
                let position = motion[index].map { $0.value(at: cursor) }
                player.position = .init(x: position[0], y: position[1], z: position[2])
                let rampEnd = motion[index][0].end
                if cursor < rampEnd { end = min(end, cursor + 32, rampEnd) }
                if nextPoint[index] < points.count { end = min(end, points[nextPoint[index]].frame) }
            }
            let count = AVAudioFrameCount(end - cursor)
            guard try clock.renderOffline(count, to: output) == .success,
                  output.frameLength == count, let channel = output.floatChannelData else {
                throw Failure.rendererRejected
            }
            for index in planes.indices {
                planes[index].append(contentsOf: UnsafeBufferPointer(start: channel[index], count: Int(count)))
            }
            cursor = end
        }
        return RenderedPCM(planes: planes)
    }

    // Canonical WAVE 7.1 order. Objects are mapped in the horizontal plane of this layout.
    private static func renderSurround(_ clip: Clip, frames: Int) throws -> RenderedPCM {
        let channelForBed = [0, 1, 2, 3, 6, 7, 4, 5]
        let speakers: [(angle: Float, channel: Int)] = [
            (-150, 4), (-90, 6), (-30, 0), (0, 2), (30, 1), (90, 7), (150, 5), (210, 4)
        ]
        var output = Array(repeating: Array(repeating: Float.zero, count: frames), count: 8)
        if let bed = clip.bed {
            for (source, label) in bed.labels.enumerated() {
                guard channelForBed.indices.contains(label) else { throw Failure.invalidSource }
                output[channelForBed[label]] = bed.pcm[source].map { Float($0) / 8_388_608 }
            }
        }

        for object in clip.objects {
            var right = Transition(initial: object.points[0].right)
            var front = Transition(initial: object.points[0].front)
            var gain = Transition(initial: object.points[0].linearGain)
            var next = 1
            for (frame, sample) in object.pcm.enumerated() {
                if next < object.points.count, object.points[next].frame == frame {
                    let point = object.points[next]
                    right.change(to: point.right, at: frame, over: point.rampFrames)
                    front.change(to: point.front, at: frame, over: point.rampFrames)
                    gain.change(to: point.linearGain, at: frame, over: point.rampFrames)
                    next += 1
                }
                let level = Float(sample) / 8_388_608 * gain.value(at: frame)
                if level == 0 { continue }
                var azimuth = atan2f(right.value(at: frame), front.value(at: frame)) * 180 / .pi
                if azimuth < speakers[0].angle { azimuth += 360 }
                guard let upper = speakers.firstIndex(where: { azimuth < $0.angle }), upper > 0 else {
                    throw Failure.rendererRejected
                }
                let start = speakers[upper - 1]
                let end = speakers[upper]
                let ratio = (azimuth - start.angle) / (end.angle - start.angle)
                output[start.channel][frame] += level * cosf(ratio * .pi / 2)
                output[end.channel][frame] += level * sinf(ratio * .pi / 2)
            }
        }
        return RenderedPCM(planes: output)
    }

    private static let speakerLabels = [
        kAudioChannelLabel_Left, kAudioChannelLabel_Right, kAudioChannelLabel_Center, kAudioChannelLabel_LFEScreen,
        kAudioChannelLabel_LeftSurround, kAudioChannelLabel_RightSurround,
        kAudioChannelLabel_RearSurroundLeft, kAudioChannelLabel_RearSurroundRight,
        kAudioChannelLabel_LeftTopFront, kAudioChannelLabel_RightTopFront,
        kAudioChannelLabel_LeftTopMiddle, kAudioChannelLabel_RightTopMiddle,
        kAudioChannelLabel_LeftTopRear, kAudioChannelLabel_RightTopRear,
        kAudioChannelLabel_LeftWide, kAudioChannelLabel_RightWide, kAudioChannelLabel_LFE2
    ]

    private static func connectBed(_ bed: Bed, frames: Int, rate: Double,
                                   to spatializer: AVAudioEnvironmentNode, in engine: AVAudioEngine)
        throws -> (AVAudioPlayerNode, AVAudioPCMBuffer) {
        guard bed.labels.allSatisfy({ speakerLabels.indices.contains($0) }),
              let descriptions = MemoryLayout<AudioChannelLayout>.offset(of: \.mChannelDescriptions) else {
            throw Failure.invalidSource
        }

        let bufferSize = descriptions + bed.labels.count * MemoryLayout<AudioChannelDescription>.stride
        let layoutBytes = UnsafeMutableRawPointer.allocate(byteCount: bufferSize,
            alignment: MemoryLayout<AudioChannelLayout>.alignment)
        defer { layoutBytes.deallocate() }
        let empty = AudioChannelDescription(mChannelLabel: 0, mChannelFlags: [], mCoordinates: (0, 0, 0))
        layoutBytes.storeBytes(of: AudioChannelLayout(mChannelLayoutTag: kAudioChannelLayoutTag_UseChannelDescriptions,
            mChannelBitmap: [], mNumberChannelDescriptions: UInt32(bed.labels.count),
            mChannelDescriptions: empty), as: AudioChannelLayout.self)
        for (index, code) in bed.labels.enumerated() {
            let channel = AudioChannelDescription(mChannelLabel: speakerLabels[code],
                mChannelFlags: [], mCoordinates: (0, 0, 0))
            layoutBytes.storeBytes(of: channel, toByteOffset: descriptions + index * MemoryLayout<AudioChannelDescription>.stride,
                                   as: AudioChannelDescription.self)
        }
        let layout = AVAudioChannelLayout(layout: layoutBytes.assumingMemoryBound(to: AudioChannelLayout.self))
        let format = AVAudioFormat(standardFormatWithSampleRate: rate, channelLayout: layout)
        guard let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(frames)),
              let planes = buffer.floatChannelData else { throw Failure.bufferUnavailable }
        buffer.frameLength = AVAudioFrameCount(frames)
        for (channel, lane) in bed.pcm.enumerated() {
            for (index, value) in lane.enumerated() { planes[channel][index] = Float(value) / 8_388_608 }
        }

        let player = AVAudioPlayerNode()
        engine.attach(player)
        engine.connect(player, to: spatializer, format: format)
        player.sourceMode = .ambienceBed
        player.renderingAlgorithm = .auto
        return (player, buffer)
    }

    private struct Transition {
        private var from, to: Float
        private var start = 0
        private(set) var end = 0

        init(initial: Float) {
            from = initial
            to = initial
        }

        mutating func change(to target: Float, at start: Int, over frames: Int) {
            from = value(at: start)
            to = target
            self.start = start
            end = start + frames
        }

        func value(at frame: Int) -> Float {
            guard frame < end else { return to }
            let fraction = Float(frame - start) / Float(end - start)
            return from + (to - from) * fraction
        }
    }

}
