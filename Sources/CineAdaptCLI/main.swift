import CineAdaptCore
import Foundation

@main
struct CineAdaptCLI {
    @MainActor
    static func main() {
        do {
            let arguments = Array(CommandLine.arguments.dropFirst())
            guard let command = arguments.first else {
                printUsage()
                Foundation.exit(64)
            }

            switch command {
            case "system":
                try printJSON(SystemProfiler().profile())
            case "analyze":
                guard arguments.count == 2 else { throw CLIError.usage("analyze requires one media file path") }
                let analysis = try MediaAnalyzer().analyze(fileURL: URL(fileURLWithPath: arguments[1]))
                try printJSON(analysis)
            case "plan":
                guard arguments.count >= 2 else { throw CLIError.usage("plan requires one media file path") }
                let mode = try parseMode(arguments: arguments)
                let system = SystemProfiler().profile()
                let analysis = try MediaAnalyzer().analyze(fileURL: URL(fileURLWithPath: arguments[1]))
                try printJSON(PlaybackOptimizer().plan(system: system, media: analysis, mode: mode))
            case "help", "--help", "-h":
                printUsage()
            default:
                throw CLIError.usage("unknown command: \(command)")
            }
        } catch {
            FileHandle.standardError.write(Data("cineadapt: \(error.localizedDescription)\n".utf8))
            Foundation.exit(1)
        }
    }

    private static func parseMode(arguments: [String]) throws -> PlaybackMode {
        guard let index = arguments.firstIndex(of: "--mode") else { return .automatic }
        guard arguments.indices.contains(index + 1), let mode = PlaybackMode(rawValue: arguments[index + 1]) else {
            throw CLIError.usage("--mode must be automatic, maximum-fidelity, or efficiency")
        }
        return mode
    }

    private static func printJSON<T: Encodable>(_ value: T) throws {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let data = try encoder.encode(value)
        FileHandle.standardOutput.write(data)
        FileHandle.standardOutput.write(Data("\n".utf8))
    }

    private static func printUsage() {
        print("""
        CineAdapt phase-0/1 proof of concept

        Usage:
          cineadapt system
          cineadapt analyze <media-file>
          cineadapt plan <media-file> [--mode automatic|maximum-fidelity|efficiency]

        This build analyzes and plans only. It does not launch playback or modify system settings.
        """)
    }
}

private enum CLIError: LocalizedError {
    case usage(String)
    var errorDescription: String? {
        switch self { case .usage(let message): return message }
    }
}
