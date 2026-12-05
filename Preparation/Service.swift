import Foundation
import Darwin

private final class Session: NSObject, PreparationProtocol {
    private let queue = DispatchQueue(label: "cineapt.preview-job")
    private var process: Process?
    private var stopped = false
    private var interruption: String?

    func prepare(_ input: FileHandle, output: FileHandle, reply: @escaping (String?, Int, Int) -> Void) {
        queue.async {
            guard !self.stopped, self.process == nil else {
                reply("A preview job is already active.", 0, 0)
                return
            }
            guard self.isRegular(input, access: O_RDONLY, empty: false),
                  self.isRegular(output, access: O_RDWR, empty: true) else {
                reply("Invalid preview file handles.", 0, 0)
                return
            }
            do {
                var reader = try MatroskaHeaders(input)
                let tracks = try JSONDecoder().decode([Track].self, from: reader.report())
                guard let video = tracks.first(where: { $0.type == "video" }),
                      video.codec == "h264", video.dvProfile == nil,
                      video.transfer != "smpte2084", video.transfer != "arib-std-b67",
                      video.primaries != "BT.2020",
                      let width = video.width, let height = video.height,
                      (1...3840).contains(width), (1...2160).contains(height),
                      let audio = tracks.first(where: { $0.type == "audio" }),
                      audio.codec == "flac", let depth = audio.bitDepth, (4...24).contains(depth),
                      let channels = audio.channels,
                      [2, 6, 8].contains(channels), let rate = audio.rate,
                      (8_000...96_000).contains(rate) else {
                    reply("Preview requires H.264 up to 3840 × 2160 and a first FLAC audio track with 2, 6, or 8 channels at up to 24 bits. HDR-tagged input is excluded.", 0, 0)
                    return
                }
                try input.seek(toOffset: 0)
                try self.launch(input: input, output: output) { issue in
                    reply(issue, channels, rate)
                }
            } catch {
                reply("CineAdapt couldn’t read or start preparing this MKV.", 0, 0)
            }
        }
    }

    private struct Track: Decodable {
        let type, codec: String
        let width, height, channels, rate, dvProfile, bitDepth: Int?
        let transfer, primaries: String?
    }

    private func isRegular(_ handle: FileHandle, access: Int32, empty: Bool) -> Bool {
        let fd = handle.fileDescriptor
        var info = stat()
        let flags = fcntl(fd, F_GETFL)
        return flags >= 0 && flags & O_ACCMODE == access && flags & O_APPEND == 0 &&
            fstat(fd, &info) == 0 && info.st_mode & S_IFMT == S_IFREG &&
            (empty ? info.st_size == 0 : info.st_size > 0)
    }

    private func launch(input: FileHandle, output: FileHandle,
                        reply: @escaping (String?) -> Void) throws {
        guard let executable = Bundle.main.executableURL?.deletingLastPathComponent()
            .appendingPathComponent("converter") else { throw CocoaError(.fileNoSuchFile) }
        let task = Process()
        task.executableURL = executable
        task.environment = ["PATH": "/usr/bin:/bin", "LC_ALL": "C"]
        task.currentDirectoryURL = URL(fileURLWithPath: "/", isDirectory: true)
        task.arguments = ["-hide_banner", "-nostdin", "-loglevel", "error",
                          "-max_error_rate", "0", "-abort_on", "empty_output+empty_output_stream",
                          "-max_alloc", "33554432", "-filter_threads", "1", "-threads", "1",
                          "-protocol_whitelist", "fd", "-max_streams", "32",
                          "-probesize", "4194304", "-analyzeduration", "2000000",
                          "-f", "matroska", "-fd", "0", "-i", "fd:",
                          "-map", "0:v:0", "-map", "0:a:0",
                          "-map_metadata", "-1", "-map_metadata:s:v:0", "-1",
                          "-map_metadata:s:a:0", "-1", "-map_chapters", "-1",
                          "-c:v", "copy", "-c:a", "pcm_s24le", "-t", "30",
                          "-f", "mov", "-fd", "1", "fd:"]
        task.standardInput = input
        task.standardOutput = output
        task.standardError = FileHandle.nullDevice
        task.terminationHandler = { [weak self] task in
            self?.queue.async { [weak self] in
                guard let self, self.process === task else { return }
                self.process = nil
                self.stopped = true
                if let reason = self.interruption { reply(reason) }
                else if task.terminationReason == .exit && task.terminationStatus == 0 { reply(nil) }
                else { reply("Preview preparation failed or exceeded its 128 MB output limit.") }
            }
        }
        try task.run()
        process = task
        queue.asyncAfter(deadline: .now() + 25) { [weak self, weak task] in
            guard let self, let task, self.process === task else { return }
            self.stop("Preview preparation timed out.")
        }
    }

    func invalidate() {
        queue.async { self.stop("Preparation canceled.") }
    }

    private func stop(_ reason: String) {
        stopped = true
        guard let process, process.isRunning, interruption == nil else { return }
        interruption = reason
        process.terminate()
        queue.asyncAfter(deadline: .now() + 1) { [weak self, weak process] in
            guard let self, let process, self.process === process, process.isRunning else { return }
            kill(process.processIdentifier, SIGKILL)
        }
    }
}

private final class Listener: NSObject, NSXPCListenerDelegate {
    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection link: NSXPCConnection) -> Bool {
        let session = Session()
        link.exportedInterface = NSXPCInterface(with: PreparationProtocol.self)
        link.exportedObject = session
        link.invalidationHandler = { session.invalidate() }
        link.interruptionHandler = { session.invalidate() }
        link.resume()
        return true
    }
}

@main private enum PreparationService {
    static func main() {
        let maximum = rlim_t(128 * 1024 * 1024)
        var limit = rlimit(rlim_cur: maximum, rlim_max: maximum)
        guard setrlimit(RLIMIT_FSIZE, &limit) == 0 else { exit(1) }
        let delegate = Listener()
        let listener = NSXPCListener.service()
        listener.delegate = delegate
        withExtendedLifetime(delegate) { listener.resume() }
    }
}
