import Foundation

@main
enum SpatialRendererCheck {
    static func main() {
        do {
            try check()
        } catch {
            print("Spatial renderer check failed: \(error)")
            exit(1)
        }
    }

    private static func check() throws {
        let sampleCount = 8_192
        let switchFrame = sampleCount / 2
        let samples = (0..<sampleCount).map { Int32(96_000 * sin(Double($0) * 0.089)) }
        let position = { (frame: Int, right: Float) in
            SystemSpatialRenderer.Point(frame: frame, right: right, front: 0.5, up: 0, gainDB: 0, rampFrames: frame == 0 ? 0 : 512)
        }
        let clip = SystemSpatialRenderer.Clip(rate: 48_000, objects: [
            .init(pcm: samples, points: [position(0, -1), position(switchFrame, 1)])
        ])

        func energy(_ samples: [Float], window: Range<Int>) -> Float {
            samples[window].reduce(0) { $0 + $1 * $1 }
        }
        for profile: SystemSpatialRenderer.Profile in [.builtInSpeaker, .headphones] {
            let result = try SystemSpatialRenderer.render(clip, for: profile)
            let before = 1_024..<switchFrame
            let after = (switchFrame + 1_024)..<sampleCount
            let leftBefore = energy(result.left, window: before)
            let rightBefore = energy(result.right, window: before)
            let leftAfter = energy(result.left, window: after)
            let rightAfter = energy(result.right, window: after)
            guard leftBefore.isFinite, rightBefore.isFinite, leftAfter.isFinite, rightAfter.isFinite,
                  leftBefore > rightBefore, rightAfter > leftAfter else {
                print("No verified move in \(profile): \(leftBefore), \(rightBefore), \(leftAfter), \(rightAfter)")
                throw SystemSpatialRenderer.Failure.rendererRejected
            }
            print("\(profile): timed left-to-right object moved across the stereo render.")
        }

        let stationaryObject = SystemSpatialRenderer.Point(frame: 0, right: 0, front: 1, up: 0, gainDB: 0)
        let stationary = SystemSpatialRenderer.Clip(rate: 48_000, objects: [
            .init(pcm: samples, points: [stationaryObject])
        ])
        // Use a non-block-aligned timestamp and equal, opposite turns.
        let turnFrame = switchFrame + 17
        let turnLeft = try SystemSpatialRenderer.render(stationary, for: .headphones,
            listenerTurn: .init(frame: turnFrame, yaw: -65))
        let turnRight = try SystemSpatialRenderer.render(stationary, for: .headphones,
            listenerTurn: .init(frame: turnFrame, yaw: 65))
        let afterTurn = (turnFrame + 1_024)..<sampleCount
        let leftBalance = energy(turnLeft.left, window: afterTurn) - energy(turnLeft.right, window: afterTurn)
        let rightBalance = energy(turnRight.left, window: afterTurn) - energy(turnRight.right, window: afterTurn)
        guard turnLeft.left[..<turnFrame].elementsEqual(turnRight.left[..<turnFrame]),
              turnLeft.right[..<turnFrame].elementsEqual(turnRight.right[..<turnFrame]),
              leftBalance.isFinite, rightBalance.isFinite, leftBalance * rightBalance < 0 else {
            throw SystemSpatialRenderer.Failure.rendererRejected
        }
        print("Opposite synthetic listener turns shifted a stationary object to opposite ears without changing the pre-turn audio.")

        let withBed = SystemSpatialRenderer.Clip(rate: clip.rate, objects: clip.objects,
            bed: .init(labels: [0], pcm: [samples]))
        let combined = try SystemSpatialRenderer.render(withBed, for: .builtInSpeaker)
        let objectsOnly = try SystemSpatialRenderer.render(clip, for: .builtInSpeaker)
        let bedEnergy = zip(combined.left, objectsOnly.left).reduce(Float.zero) { energy, pair in
            let delta = pair.0 - pair.1
            return energy + delta * delta
        }
        guard bedEnergy.isFinite, bedEnergy > 0.01 else { throw SystemSpatialRenderer.Failure.rendererRejected }
        print("A labelled PCM bed contributes alongside the moving sources.")

        let rearPoint = SystemSpatialRenderer.Point(frame: 0, right: -0.5, front: -1, up: 0, gainDB: 0)
        let surround = SystemSpatialRenderer.Clip(rate: clip.rate, objects: [.init(pcm: samples, points: [rearPoint])],
            bed: .init(labels: [0], pcm: [samples]))
        let speakers71 = try SystemSpatialRenderer.render(surround, for: .external71)
        let window = 1_024..<sampleCount
        guard speakers71.planes.count == 8,
              speakers71.left == samples.map({ Float($0) / 8_388_608 }),
              energy(speakers71.planes[4], window: window) > 0.01,
              energy(speakers71.planes[7], window: window) == 0 else {
            throw SystemSpatialRenderer.Failure.rendererRejected
        }
        print("The 7.1 render kept a front bed channel and carried the rear object in the surround output.")

        if CommandLine.arguments.dropFirst().first == "--decoded-fixture" {
            let readLimit = 1_048_576
            let input = FileHandle.standardInput.readData(ofLength: readLimit + 1)
            guard !input.isEmpty, input.count <= readLimit else {
                throw SystemSpatialRenderer.Failure.invalidSource
            }
            let decoded = try JSONDecoder().decode(SystemSpatialRenderer.Clip.self, from: input)
            guard let bed = decoded.bed, !bed.labels.isEmpty, decoded.objects.count > 1 else {
                throw SystemSpatialRenderer.Failure.invalidSource
            }
            let speakers = try SystemSpatialRenderer.render(decoded, for: .builtInSpeaker)
            guard speakers.left.allSatisfy(\.isFinite), speakers.right.allSatisfy(\.isFinite),
                  speakers.left.contains(where: { $0 != 0 }), speakers.right.contains(where: { $0 != 0 }),
                  speakers.left != speakers.right else {
                throw SystemSpatialRenderer.Failure.rendererRejected
            }
            print("Built-in speaker render accepted decoded TrueHD bed PCM, object PCM, and timed positions for \(speakers.left.count) frames.")
        }
    }
}
