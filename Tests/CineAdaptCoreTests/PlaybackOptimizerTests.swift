import XCTest
@testable import CineAdaptCore

final class PlaybackOptimizerTests: XCTestCase {
    func testMaximumFidelityTreatsDolbyVisionFELAsUnverified() {
        let system = makeSystem(edr: 2.0, hevc: true)
        let media = makeMedia(format: .dolbyVision, fel: true)
        let plan = PlaybackOptimizer().plan(system: system, media: media, mode: .maximumFidelity, mpvURL: nil)

        XCTAssertEqual(plan.decodeStrategy, .software)
        XCTAssertEqual(plan.hdrPath, .dolbyVisionMappedToEDR)
        XCTAssertFalse(plan.backendAvailable)
        XCTAssertFalse(plan.verified)
        XCTAssertTrue(plan.reasons.contains { $0.contains("does not claim certified") })
    }

    func testHDRFallsBackToSDRWhenEDRIsUnavailable() {
        let plan = PlaybackOptimizer().plan(
            system: makeSystem(edr: 1.0, hevc: true),
            media: makeMedia(format: .hdr10, fel: false),
            mpvURL: nil
        )
        XCTAssertEqual(plan.hdrPath, .toneMappedToSDR)
        XCTAssertEqual(plan.decodeStrategy, .videoToolbox)
    }

    private func makeSystem(edr: Double, hevc: Bool) -> SystemProfile {
        SystemProfile(
            capturedAt: "test",
            cpuArchitecture: Evidence("arm64", kind: .measured, detail: "test"),
            physicalMemoryBytes: Evidence(8, kind: .apiReported, detail: "test"),
            operatingSystem: Evidence("test", kind: .apiReported, detail: "test"),
            metalDevice: nil,
            hardwareDecoders: [CodecCapability(codec: "hevc", hardwareDecode: hevc)],
            displays: [DisplayProfile(name: "test", displayID: 1, isBuiltIn: true, pixelWidth: 1, pixelHeight: 1, physicalWidthMillimetres: 1, physicalHeightMillimetres: 1, refreshRateHz: 60, backingScaleFactor: 2, colorSpaceName: "test", currentEDRHeadroom: edr, potentialEDRHeadroom: edr, referenceEDRHeadroom: edr)],
            unavailableTelemetry: []
        )
    }

    private func makeMedia(format: HDRFormat, fel: Bool) -> MediaAnalysis {
        let dovi = format == .dolbyVision ? DolbyVisionInfo(profile: 7, level: 6, rpuPresent: true, enhancementLayerPresent: fel, baseLayerPresent: true) : nil
        let video = MediaStreamInfo(index: 0, type: "video", codec: "hevc", profile: "Main 10", width: 3840, height: 2160, frameRate: 24, bitDepth: 10, pixelFormat: "yuv420p10le", chromaSubsampling: "4:2:0", bitRate: nil, colorPrimaries: "bt2020", colorTransfer: "smpte2084", colorMatrix: "bt2020nc", colorRange: "tv", sampleRate: nil, channels: nil, channelLayout: nil, language: nil, title: nil, hdr: HDRMetadata(format: format, maxCLL: nil, maxFALL: nil, hasMasteringDisplayMetadata: true, hasHDR10PlusMetadata: false, dolbyVision: dovi))
        return MediaAnalysis(filePath: "/tmp/test.mkv", container: "matroska", durationSeconds: nil, sizeBytes: nil, overallBitRate: nil, videoStreams: [video], audioStreams: [], subtitleStreams: [], chapterCount: 0, analyzer: "test")
    }
}
