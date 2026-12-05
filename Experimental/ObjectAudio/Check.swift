import Foundation

@main
enum ObjectAudioCheck {
    static func main() {
        let bed = DecodedObjectAudioBlock.Plane(lane: .bed(.left), samples: [0, 1])
        let object = DecodedObjectAudioBlock.Plane(lane: .object(7), samples: [Int32.min, Int32.max])
        let update = DecodedObjectAudioBlock.Update(frame: 1, payload: Data([1, 42, 255]))
        func block(at start: Int64 = 0, rate: Int = 48_000,
                   frames: Int = 2, planes: [DecodedObjectAudioBlock.Plane] = [bed, object],
                   updates: [DecodedObjectAudioBlock.Update] = [update]) -> DecodedObjectAudioBlock? {
            DecodedObjectAudioBlock(startFrame: start, sampleRate: rate, frameCount: frames,
                                    planes: planes, updates: updates)
        }

        guard let first = block(), let next = block(at: 2), let distant = block(at: 604_800_000),
              let newRate = block(at: 2, rate: 96_000) else {
            fatalError("Valid fixtures were rejected")
        }
        precondition(first.planes[1].samples == object.samples && first.updates[0].payload == update.payload)
        precondition(block(at: -1) == nil && block(at: .max) == nil)
        precondition(block(rate: .max) == nil && block(frames: .max) == nil)
        precondition(block(planes: [bed]) == nil && block(planes: [object, object]) == nil)
        precondition(block(planes: [object, bed, bed]) == nil)
        precondition(block(planes: [.init(lane: .object(8), samples: [0])]) == nil)
        precondition(block(planes: (0...32).map { .init(lane: .object($0), samples: [0, 0]) }) == nil)
        precondition(block(updates: [.init(frame: 2, payload: update.payload)]) == nil)
        precondition(block(updates: [.init(frame: -1, payload: update.payload)]) == nil)
        precondition(block(updates: [.init(frame: 0, payload: Data())]) == nil)
        precondition(block(updates: [update, .init(frame: 0, payload: update.payload)]) == nil)
        precondition(block(updates: [update, update]) != nil)
        precondition(block(updates: Array(repeating: update, count: 65)) == nil)
        let large = DecodedObjectAudioBlock.Update(frame: 1, payload: Data(count: 64 * 1_024))
        precondition(block(updates: [large]) != nil && block(updates: [large, update]) == nil)

        var timeline = ObjectAudioTimeline()
        let priorGeneration = timeline.generation
        precondition(timeline.accept(first, generation: priorGeneration))
        precondition(!timeline.accept(first, generation: priorGeneration))
        precondition(!timeline.accept(distant, generation: priorGeneration))
        precondition(!timeline.accept(newRate, generation: priorGeneration))
        precondition(timeline.accept(next, generation: priorGeneration))
        timeline.reset()
        precondition(!timeline.accept(next, generation: priorGeneration))
        precondition(timeline.accept(distant, generation: timeline.generation))
        print("Object audio accepted exact PCM and timed metadata, rejected out-of-bounds blocks, and isolated seek generations.")
    }
}
