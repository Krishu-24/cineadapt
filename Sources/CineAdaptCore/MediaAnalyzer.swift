import Foundation
import Darwin

public enum MediaAnalyzerError: LocalizedError, Equatable {
    case fileDoesNotExist
    case fileIsNotRegular
    case fileIsNotReadable
    case dependencyMissing(String)
    case toolTimedOut
    case outputLimitExceeded
    case toolFailed(Int32, String)
    case invalidOutput(String)

    public var errorDescription: String? {
        switch self {
        case .fileDoesNotExist: return "The selected media file does not exist."
        case .fileIsNotRegular: return "The selected path is not a regular file."
        case .fileIsNotReadable: return "The selected media file is not readable."
        case .dependencyMissing(let name): return "Required dependency not found: \(name)."
        case .toolTimedOut: return "Media analysis exceeded its time limit."
        case .outputLimitExceeded: return "Media analysis produced unexpectedly large output."
        case .toolFailed(let status, let message): return "ffprobe failed (\(status)): \(message)"
        case .invalidOutput(let message): return "Could not parse ffprobe output: \(message)"
        }
    }
}

public struct DependencyLocator {
    public init() {}

    public func ffprobe() -> URL? {
        locate(candidates: [
            "/opt/homebrew/bin/ffprobe",
            "/usr/local/bin/ffprobe",
            "/usr/bin/ffprobe",
        ])
    }

    public func mpv() -> URL? {
        locate(candidates: [
            "/opt/homebrew/bin/mpv",
            "/usr/local/bin/mpv",
            "/Applications/mpv.app/Contents/MacOS/mpv",
        ])
    }

    private func locate(candidates: [String]) -> URL? {
        for path in candidates {
            let url = URL(fileURLWithPath: path).resolvingSymlinksInPath()
            var isDirectory: ObjCBool = false
            guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory),
                  !isDirectory.boolValue,
                  FileManager.default.isExecutableFile(atPath: url.path) else { continue }
            return url
        }
        return nil
    }
}

public struct MediaAnalyzer {
    private let ffprobeURL: URL
    private let timeout: TimeInterval
    private let outputLimit: Int

    public init(
        ffprobeURL: URL? = DependencyLocator().ffprobe(),
        timeout: TimeInterval = 20,
        outputLimit: Int = 16 * 1_024 * 1_024
    ) throws {
        guard let ffprobeURL else { throw MediaAnalyzerError.dependencyMissing("ffprobe") }
        self.ffprobeURL = ffprobeURL
        self.timeout = timeout
        self.outputLimit = outputLimit
    }

    public func analyze(fileURL inputURL: URL) throws -> MediaAnalysis {
        let fileURL = inputURL.standardizedFileURL.resolvingSymlinksInPath()
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: fileURL.path, isDirectory: &isDirectory) else {
            throw MediaAnalyzerError.fileDoesNotExist
        }
        guard !isDirectory.boolValue,
              let type = try? fileURL.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile,
              type == true else {
            throw MediaAnalyzerError.fileIsNotRegular
        }
        guard FileManager.default.isReadableFile(atPath: fileURL.path) else {
            throw MediaAnalyzerError.fileIsNotReadable
        }

        let data = try runFFprobe(fileURL: fileURL)
        return try parse(data: data, fileURL: fileURL)
    }

    public func parse(data: Data, fileURL: URL) throws -> MediaAnalysis {
        let raw: FFprobeRoot
        do {
            raw = try JSONDecoder().decode(FFprobeRoot.self, from: data)
        } catch {
            throw MediaAnalyzerError.invalidOutput(error.localizedDescription)
        }

        let streams = raw.streams.map(Self.normalize)
        return MediaAnalysis(
            filePath: fileURL.path,
            container: raw.format?.formatName ?? "unknown",
            durationSeconds: Self.double(raw.format?.duration),
            sizeBytes: Self.int64(raw.format?.size),
            overallBitRate: Self.int64(raw.format?.bitRate),
            videoStreams: streams.filter { $0.type == "video" },
            audioStreams: streams.filter { $0.type == "audio" },
            subtitleStreams: streams.filter { $0.type == "subtitle" },
            chapterCount: raw.chapters?.count ?? 0,
            analyzer: "ffprobe"
        )
    }

    private func runFFprobe(fileURL: URL) throws -> Data {
        let process = Process()
        process.executableURL = ffprobeURL
        process.arguments = [
            "-v", "error",
            "-hide_banner",
            "-print_format", "json",
            "-show_format",
            "-show_streams",
            "-show_chapters",
            "-show_error",
            fileURL.path,
        ]
        process.currentDirectoryURL = URL(fileURLWithPath: "/")
        process.environment = [
            "LC_ALL": "C",
            "PATH": "/usr/bin:/bin:/usr/sbin:/sbin",
        ]
        process.standardInput = FileHandle.nullDevice

        let outputPipe = Pipe()
        let errorPipe = Pipe()
        process.standardOutput = outputPipe
        process.standardError = errorPipe

        let group = DispatchGroup()
        let lock = NSLock()
        var output = Data()
        var errorOutput = Data()
        var exceeded = false

        func stopHelper() {
            guard process.isRunning else { return }
            process.terminate()
            DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + 1) {
                guard process.isRunning else { return }
                Darwin.kill(process.processIdentifier, SIGKILL)
            }
        }

        func drain(_ handle: FileHandle, into target: @escaping (Data) -> Void) {
            group.enter()
            DispatchQueue.global(qos: .userInitiated).async {
                defer { group.leave() }
                while true {
                    let chunk = try? handle.read(upToCount: 64 * 1_024)
                    guard let chunk, !chunk.isEmpty else { break }
                    target(chunk)
                }
            }
        }

        do {
            try process.run()
        } catch {
            throw MediaAnalyzerError.toolFailed(-1, error.localizedDescription)
        }

        drain(outputPipe.fileHandleForReading) { chunk in
            lock.lock()
            let shouldStop = !exceeded && chunk.count > outputLimit - output.count
            if shouldStop { exceeded = true }
            if !exceeded { output.append(chunk) }
            lock.unlock()
            if shouldStop { stopHelper() }
        }
        drain(errorPipe.fileHandleForReading) { chunk in
            lock.lock()
            if errorOutput.count < 64 * 1_024 {
                errorOutput.append(chunk.prefix(max(0, 64 * 1_024 - errorOutput.count)))
            }
            lock.unlock()
        }

        let timer = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .userInitiated))
        var timedOut = false
        timer.schedule(deadline: .now() + timeout)
        timer.setEventHandler {
            lock.lock()
            timedOut = true
            lock.unlock()
            stopHelper()
        }
        timer.resume()
        process.waitUntilExit()
        timer.cancel()
        group.wait()

        lock.lock()
        let didTimeOut = timedOut
        let didExceed = exceeded
        let finalOutput = output
        let finalError = errorOutput
        lock.unlock()

        if didTimeOut { throw MediaAnalyzerError.toolTimedOut }
        if didExceed { throw MediaAnalyzerError.outputLimitExceeded }
        guard process.terminationStatus == 0 else {
            let message = String(data: finalError, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "unknown error"
            throw MediaAnalyzerError.toolFailed(process.terminationStatus, String(message.prefix(2_000)))
        }
        return finalOutput
    }

    private static func normalize(_ stream: FFprobeStream) -> MediaStreamInfo {
        let sideData = stream.sideDataList ?? []
        let dovi = sideData.first { item in
            let value = item.sideDataType?.lowercased() ?? ""
            return value.contains("dovi") || value.contains("dolby vision")
        }
        let hdr10Plus = sideData.contains { item in
            let value = item.sideDataType?.lowercased() ?? ""
            return value.contains("hdr10+") || value.contains("smpte2094-40") || value.contains("smpte 2094-40")
        }
        let contentLight = sideData.first { $0.sideDataType?.lowercased().contains("content light") == true }
        let mastering = sideData.contains { $0.sideDataType?.lowercased().contains("mastering display") == true }

        let hdr: HDRMetadata?
        if stream.codecType == "video" {
            let format: HDRFormat
            if dovi != nil {
                format = .dolbyVision
            } else if hdr10Plus {
                format = .hdr10Plus
            } else if stream.colorTransfer == "arib-std-b67" {
                format = .hlg
            } else if stream.colorTransfer == "smpte2084" {
                format = .hdr10
            } else if stream.colorPrimaries == "bt2020" {
                format = .unknownHDR
            } else {
                format = .sdr
            }
            hdr = HDRMetadata(
                format: format,
                maxCLL: contentLight?.maxContent,
                maxFALL: contentLight?.maxAverage,
                hasMasteringDisplayMetadata: mastering,
                hasHDR10PlusMetadata: hdr10Plus,
                dolbyVision: dovi.map {
                    DolbyVisionInfo(
                        profile: $0.dvProfile,
                        level: $0.dvLevel,
                        rpuPresent: Self.bool($0.rpuPresentFlag),
                        enhancementLayerPresent: Self.bool($0.elPresentFlag),
                        baseLayerPresent: Self.bool($0.blPresentFlag)
                    )
                }
            )
        } else {
            hdr = nil
        }

        return MediaStreamInfo(
            index: stream.index,
            type: stream.codecType ?? "unknown",
            codec: stream.codecName ?? "unknown",
            profile: stream.profile,
            width: stream.width,
            height: stream.height,
            frameRate: rational(stream.avgFrameRate ?? stream.rFrameRate),
            bitDepth: int(stream.bitsPerRawSample) ?? int(stream.bitsPerCodedSample) ?? bitDepth(pixelFormat: stream.pixelFormat),
            pixelFormat: stream.pixelFormat,
            chromaSubsampling: chroma(pixelFormat: stream.pixelFormat),
            bitRate: int64(stream.bitRate),
            colorPrimaries: stream.colorPrimaries,
            colorTransfer: stream.colorTransfer,
            colorMatrix: stream.colorSpace,
            colorRange: stream.colorRange,
            sampleRate: int(stream.sampleRate),
            channels: stream.channels,
            channelLayout: stream.channelLayout,
            language: stream.tags?["language"],
            title: stream.tags?["title"],
            hdr: hdr
        )
    }

    private static func rational(_ value: String?) -> Double? {
        guard let value else { return nil }
        let parts = value.split(separator: "/", maxSplits: 1).compactMap { Double($0) }
        guard parts.count == 2, parts[1] != 0 else { return Double(value) }
        return parts[0] / parts[1]
    }

    private static func int(_ value: String?) -> Int? { value.flatMap(Int.init) }
    private static func int64(_ value: String?) -> Int64? { value.flatMap(Int64.init) }
    private static func double(_ value: String?) -> Double? { value.flatMap(Double.init) }
    private static func bool(_ value: Int?) -> Bool? { value.map { $0 != 0 } }

    private static func bitDepth(pixelFormat: String?) -> Int? {
        guard let pixelFormat else { return nil }
        for depth in [16, 14, 12, 10, 9] where pixelFormat.contains("p\(depth)") { return depth }
        return pixelFormat.contains("yuv") || pixelFormat.contains("nv12") ? 8 : nil
    }

    private static func chroma(pixelFormat: String?) -> String? {
        guard let pixelFormat else { return nil }
        if pixelFormat.contains("420") || pixelFormat.contains("nv12") { return "4:2:0" }
        if pixelFormat.contains("422") { return "4:2:2" }
        if pixelFormat.contains("444") { return "4:4:4" }
        return nil
    }
}

private struct FFprobeRoot: Decodable {
    let streams: [FFprobeStream]
    let chapters: [FFprobeChapter]?
    let format: FFprobeFormat?
}

private struct FFprobeChapter: Decodable {
    let id: Int?
}

private struct FFprobeFormat: Decodable {
    let formatName: String?
    let duration: String?
    let size: String?
    let bitRate: String?

    enum CodingKeys: String, CodingKey {
        case formatName = "format_name"
        case duration, size
        case bitRate = "bit_rate"
    }
}

private struct FFprobeStream: Decodable {
    let index: Int
    let codecName: String?
    let profile: String?
    let codecType: String?
    let width: Int?
    let height: Int?
    let pixelFormat: String?
    let bitsPerRawSample: String?
    let bitsPerCodedSample: String?
    let avgFrameRate: String?
    let rFrameRate: String?
    let bitRate: String?
    let colorRange: String?
    let colorSpace: String?
    let colorTransfer: String?
    let colorPrimaries: String?
    let sampleRate: String?
    let channels: Int?
    let channelLayout: String?
    let tags: [String: String]?
    let sideDataList: [FFprobeSideData]?

    enum CodingKeys: String, CodingKey {
        case index, profile, width, height, channels, tags
        case codecName = "codec_name"
        case codecType = "codec_type"
        case pixelFormat = "pix_fmt"
        case bitsPerRawSample = "bits_per_raw_sample"
        case bitsPerCodedSample = "bits_per_coded_sample"
        case avgFrameRate = "avg_frame_rate"
        case rFrameRate = "r_frame_rate"
        case bitRate = "bit_rate"
        case colorRange = "color_range"
        case colorSpace = "color_space"
        case colorTransfer = "color_transfer"
        case colorPrimaries = "color_primaries"
        case sampleRate = "sample_rate"
        case channelLayout = "channel_layout"
        case sideDataList = "side_data_list"
    }
}

private struct FFprobeSideData: Decodable {
    let sideDataType: String?
    let maxContent: Int?
    let maxAverage: Int?
    let dvProfile: Int?
    let dvLevel: Int?
    let rpuPresentFlag: Int?
    let elPresentFlag: Int?
    let blPresentFlag: Int?

    enum CodingKeys: String, CodingKey {
        case sideDataType = "side_data_type"
        case maxContent = "max_content"
        case maxAverage = "max_average"
        case dvProfile = "dv_profile"
        case dvLevel = "dv_level"
        case rpuPresentFlag = "rpu_present_flag"
        case elPresentFlag = "el_present_flag"
        case blPresentFlag = "bl_present_flag"
    }
}
