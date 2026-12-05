import Foundation

/// Owned PCM and metadata between a candidate decoder and an object-audio adapter.
struct DecodedObjectAudioBlock {
    enum Speaker: Hashable {
        case left, right, center, lfe, sideLeft, sideRight, rearLeft, rearRight
        case topFrontLeft, topFrontRight, topRearLeft, topRearRight
    }

    enum Lane: Hashable {
        case bed(Speaker)
        case object(UInt8)
    }

    struct Plane {
        let lane: Lane
        let samples: [Int32]
    }

    struct Update {
        /// Offset from the start of the block, in samples per channel.
        let frame: Int
        /// Source metadata retained verbatim. The renderer adapter must validate its semantics.
        let payload: Data
    }

    static let maximumFrames = 2_048
    static let maximumPlanes = 32
    static let maximumUpdates = 64
    static let maximumMetadataBytes = 64 * 1_024

    let startFrame: Int64
    let endFrame: Int64
    let sampleRate: Int
    let planes: [Plane]
    let updates: [Update]

    init?(startFrame: Int64, sampleRate: Int, frameCount: Int, planes: [Plane], updates: [Update]) {
        guard [48_000, 96_000, 192_000].contains(sampleRate),
              (1...Self.maximumFrames).contains(frameCount),
              (0...(Int64(sampleRate) * 86_400 - Int64(frameCount))).contains(startFrame),
              (1...Self.maximumPlanes).contains(planes.count),
              updates.count <= Self.maximumUpdates else { return nil }

        var seen = Set<Lane>()
        var objectPresent = false
        for plane in planes {
            guard plane.samples.count == frameCount, seen.insert(plane.lane).inserted else { return nil }
            if case .object = plane.lane { objectPresent = true }
        }
        guard objectPresent else { return nil }

        var totalMetadata = 0
        var previousOffset = 0
        for update in updates {
            guard (previousOffset..<frameCount).contains(update.frame),
                  !update.payload.isEmpty,
                  update.payload.count <= Self.maximumMetadataBytes - totalMetadata else { return nil }
            previousOffset = update.frame
            totalMetadata += update.payload.count
        }

        self.startFrame = startFrame
        self.endFrame = startFrame + Int64(frameCount)
        self.sampleRate = sampleRate
        self.planes = planes
        self.updates = updates
    }
}

/// Tracks one contiguous render segment. Change the generation on each seek or track switch.
struct ObjectAudioTimeline {
    private(set) var generation = UUID()
    private var nextFrame: Int64?
    private var sampleRate: Int?

    mutating func accept(_ block: DecodedObjectAudioBlock, generation: UUID) -> Bool {
        guard self.generation == generation,
              nextFrame == nil || (nextFrame == block.startFrame && sampleRate == block.sampleRate) else { return false }
        nextFrame = block.endFrame
        sampleRate = block.sampleRate
        return true
    }

    mutating func reset() {
        self = Self()
    }
}
