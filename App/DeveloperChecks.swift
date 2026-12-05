import Foundation
import AppKit

@MainActor
enum DeveloperChecks {
    static func run(_ mode: String) {
        switch mode {
        case "--check-analyzer", "--check-analyzer-rejection":
            exit(checkAnalyzerConnection(expectTracks: mode == "--check-analyzer"))
        case "--check-audio-route":
            exit(OutputMonitor.Probe.checkAudioRoute())
        case "--check-player-layout":
            exit(StreamWindowController.checkLayout())
        case "--check-stream-hdr10", "--check-stream-hdr-shadows", "--check-stream-hdr10plus",
             "--check-stream-hdr10plus-container", "--check-stream-dolby7-base":
            runAsync {
                await StreamPlayback.checkHDR10(expectPlus: mode.hasPrefix("--check-stream-hdr10plus"),
                    inBand: mode == "--check-stream-hdr10plus", shadows: mode == "--check-stream-hdr-shadows",
                    expectProfile7: mode == "--check-stream-dolby7-base")
            }
        case "--check-stream-dolby81", "--check-stream-dolby81-fallback":
            runAsync { await StreamPlayback.checkDolbyVision(expectFallback: mode == "--check-stream-dolby81-fallback") }
        case "--check-stream-audio", "--check-stream-audio-reference", "--check-stream-audio-corrupt":
            runAsync {
                await StreamPlayback.checkLosslessAudio(reference: mode == "--check-stream-audio-reference",
                    corrupt: mode == "--check-stream-audio-corrupt")
            }
        case "--check-stream-recovery":
            runAsync { await StreamPlayback.checkRecovery() }
        case "--check-stream-incomplete", "--check-stream-incomplete-seek":
            runAsync { await StreamPlayback.checkIncompleteMovie(expectEnd: mode == "--check-stream-incomplete") }
        case "--check-movie-start":
            runAsync { await StreamPlayback.checkMovieStart() }
        case "--check-profile7":
            runAsync { await StreamPlayback.checkProfile7Playback() }
        case "--check-cadence-24", "--check-cadence-60":
            let rate = StreamFrameRate(numerator: mode == "--check-cadence-24" ? 24_000 : 60_000, denominator: 1_001)
            runAsync { await StreamPlayback.checkCadence(expected: rate) }
        case "--check-native-preview":
            runAsync { await PreviewClip.check() }
        case "--check-stream-codecs", "--check-stream-hdr-rejection":
            runAsync { await StreamPlayback.checkCodecs(expectRejection: mode == "--check-stream-hdr-rejection") }
        case "--check-stream", "--check-stream-scale", "--check-stream-throughput", "--check-stream-constrained":
            runAsync {
                let constrained = mode == "--check-stream-constrained"
                return await StreamPlayback.check(expectLarge: mode == "--check-stream-scale",
                    throughput: constrained || mode == "--check-stream-throughput", constrained: constrained)
            }
        case "--check-library-preview", "--check-library-preview-rejection", "--check-library-preview-cancel":
            runAsync { await PreviewPreparation.check(mode) }
        default:
            return
        }
    }

    static func runDisplay(_ options: [String]) -> Never {
        let pictures: [String: StreamPictureOutput] = [
            "sdr": .standardSource, "hdr10": .displayHDR, "dolby-vision": .displayDolbyVision,
            "profile7": .displayProfile7
        ]
        guard (2...4).contains(options.count), let picture = pictures[options[0]],
              let seconds = Double(options[1]), seconds.isFinite, seconds >= 0,
              options.count < 3 || Int(options[2]).map({ (1...StreamInfo.maximumTracks).contains($0) }) == true,
              options.count < 4 || options[3] == "speaker-objects" else {
            print("Usage: CineAdapt --check-movie-display <sdr|hdr10|dolby-vision|profile7> <seconds> [audio-track-number [speaker-objects]] < selected.mkv")
            exit(2)
        }
        let trackID = options.count >= 3 ? Int(options[2]).map { $0 - 1 } : nil
        let app = NSApplication.shared
        _ = app.setActivationPolicy(.accessory)
        Task { @MainActor in
            let watchdog = Task {
                do { try await Task.sleep(for: .seconds(35)) } catch { return }
                print("The on-screen display check timed out.")
                exit(1)
            }
            let result = await StreamPlayback.checkMovieDisplay(picture: picture, position: seconds, trackID: trackID,
                                                              speakerObjects: options.count == 4)
            watchdog.cancel()
            exit(result)
        }
        app.run()
        exit(1)
    }

    static func runSpeakerPlayback(_ options: [String]) -> Never {
        guard options.count == 2, let position = Double(options[0]), position.isFinite, position >= 0,
              let track = Int(options[1]), (1...StreamInfo.maximumTracks).contains(track) else {
            print("Usage: CineAdapt --check-speaker-playback <seconds> <audio-track-number> < selected.mkv")
            exit(2)
        }
        runAsync {
            let timeout = Task {
                do { try await Task.sleep(for: .seconds(35)) } catch { return }
                print("The speaker playback check timed out.")
                exit(1)
            }
            defer { timeout.cancel() }
            return await StreamPlayback.checkSpeakerPlayback(position: position, trackID: track - 1)
        }
    }

    private static func runAsync(_ check: @escaping @MainActor () async -> Int32) -> Never {
        Task { @MainActor in exit(await check()) }
        RunLoop.main.run()
        exit(1)
    }

    // Developer smoke test. stdin must be a read-only regular fixture file.
    private static func checkAnalyzerConnection(expectTracks: Bool) -> Int32 {
        let link = NSXPCConnection(serviceName: "local.cineapt.library.analyzer")
        link.remoteObjectInterface = NSXPCInterface(with: AnalyzerProtocol.self)
        link.resume()
        defer { link.invalidate() }
        let finished = DispatchSemaphore(value: 0)
        var passed = false
        let proxy = link.remoteObjectProxyWithErrorHandler { error in
            fputs("XPC: \(error.localizedDescription)\n", stderr)
            finished.signal()
        } as? AnalyzerProtocol
        proxy?.inspect(.standardInput) { bytes in
            if expectTracks {
                let tracks = SourceTrack.decode(bytes)
                passed = tracks?.contains { $0.codec == "h264" && $0.width == 96 } == true
                    && tracks?.contains { $0.codec == "flac" && $0.channels == 2 } == true
            } else {
                passed = bytes.isEmpty
            }
            finished.signal()
        }
        guard finished.wait(timeout: .now() + 8) == .success, passed else { return 1 }
        print(expectTracks ? "Signed XPC service returned both reference tracks."
                           : "Signed XPC service rejected the malformed fixture.")
        return 0
    }
}
