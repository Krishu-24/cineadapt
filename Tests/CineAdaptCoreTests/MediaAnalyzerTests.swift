import XCTest
@testable import CineAdaptCore

final class MediaAnalyzerTests: XCTestCase {
    func testParsesHDR10MetadataWithoutUsingFilename() throws {
        let data = try fixture("hdr10")
        let analyzer = try MediaAnalyzer(ffprobeURL: URL(fileURLWithPath: "/usr/bin/true"))
        let result = try analyzer.parse(data: data, fileURL: URL(fileURLWithPath: "/tmp/not-marketing.mkv"))

        XCTAssertEqual(result.container, "matroska,webm")
        XCTAssertEqual(result.primaryVideo?.hdr?.format, .hdr10)
        XCTAssertEqual(result.primaryVideo?.hdr?.maxCLL, 1000)
        XCTAssertEqual(result.primaryVideo?.bitDepth, 10)
        XCTAssertEqual(result.primaryVideo?.chromaSubsampling, "4:2:0")
        XCTAssertEqual(result.audioStreams.first?.codec, "truehd")
    }

    func testParsesDolbyVisionProfileAndEnhancementLayer() throws {
        let data = try fixture("dolby-vision")
        let analyzer = try MediaAnalyzer(ffprobeURL: URL(fileURLWithPath: "/usr/bin/true"))
        let result = try analyzer.parse(data: data, fileURL: URL(fileURLWithPath: "/tmp/plain.mkv"))

        XCTAssertEqual(result.primaryVideo?.hdr?.format, .dolbyVision)
        XCTAssertEqual(result.primaryVideo?.hdr?.dolbyVision?.profile, 7)
        XCTAssertEqual(result.primaryVideo?.hdr?.dolbyVision?.enhancementLayerPresent, true)
    }

    func testRejectsHelperOutputAboveLimit() throws {
        try withHelper("exec /bin/dd if=/dev/zero bs=1024 count=64 2>/dev/null") { helper, input in
            let analyzer = try MediaAnalyzer(ffprobeURL: helper, outputLimit: 4096)
            XCTAssertThrowsError(try analyzer.analyze(fileURL: input)) {
                XCTAssertEqual($0 as? MediaAnalyzerError, .outputLimitExceeded)
            }
        }
    }

    func testStopsHelperAfterDeadline() throws {
        try withHelper("exec /bin/sleep 10") { helper, input in
            let analyzer = try MediaAnalyzer(ffprobeURL: helper, timeout: 0.1)
            let started = ProcessInfo.processInfo.systemUptime
            XCTAssertThrowsError(try analyzer.analyze(fileURL: input)) {
                XCTAssertEqual($0 as? MediaAnalyzerError, .toolTimedOut)
            }
            XCTAssertLessThan(ProcessInfo.processInfo.systemUptime - started, 4)
        }
    }

    private func withHelper(_ command: String, check: (URL, URL) throws -> Void) throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: folder) }
        let helper = folder.appendingPathComponent("fixture-helper")
        let input = folder.appendingPathComponent("fixture.mkv")
        try Data("#!/bin/sh\n\(command)\n".utf8).write(to: helper)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: helper.path)
        try Data([0]).write(to: input)
        try check(helper, input)
    }

    private func fixture(_ name: String) throws -> Data {
        let url = try XCTUnwrap(Bundle.module.url(forResource: name, withExtension: "json", subdirectory: "Fixtures"))
        return try Data(contentsOf: url)
    }
}
