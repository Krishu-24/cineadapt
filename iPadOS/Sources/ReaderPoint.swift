import ExtensionFoundation
import Foundation

extension AppExtensionPoint {
    @Definition
    static var matroskaReader: AppExtensionPoint {
        Name("MatroskaReader")
    }
}

@MainActor enum IPadReader {
    static func launch() async throws -> AppExtensionProcess {
        let monitor = try await AppExtensionPoint.Monitor(appExtensionPoint: .matroskaReader)
        try Task.checkCancellation()
        guard let host = Bundle.main.bundleIdentifier,
              let identity = monitor.identities.first(where: { $0.bundleIdentifier == host + ".reader" }) else {
            throw CocoaError(.executableNotLoadable)
        }
        let process = try await AppExtensionProcess(configuration: .init(appExtensionIdentity: identity))
        if Task.isCancelled { process.invalidate(); throw CancellationError() }
        return process
    }

    static func inspect(_ file: FileHandle) async throws -> [SourceTrack] {
        let process = try await launch()
        defer { process.invalidate() }
        let connection = try process.makeXPCConnection()
        defer { connection.invalidate() }
        connection.remoteObjectInterface = NSXPCInterface(with: StreamProtocol.self)
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                let response = InspectionReply(continuation)
                let failed: @Sendable () -> Void = {
                    Task { @MainActor in response.finish(nil) }
                }
                connection.invalidationHandler = failed
                connection.interruptionHandler = failed
                connection.resume()
                guard let proxy = connection.remoteObjectProxyWithErrorHandler({ _ in failed() }) as? StreamProtocol else {
                    response.finish(nil)
                    return
                }
                proxy.inspect(file) { bytes in
                    Task { @MainActor in response.finish(bytes) }
                }
                response.timeout = Task { [weak response] in
                    do { try await Task.sleep(for: .seconds(6)) } catch { return }
                    response?.finish(nil)
                }
            }
        } onCancel: {
            Task { @MainActor in connection.invalidate() }
        }
    }

    private final class InspectionReply {
        private var continuation: CheckedContinuation<[SourceTrack], any Error>?
        var timeout: Task<Void, Never>?

        init(_ continuation: CheckedContinuation<[SourceTrack], any Error>) { self.continuation = continuation }

        func finish(_ bytes: Data?) {
            guard let continuation else { return }
            self.continuation = nil
            timeout?.cancel()
            if let bytes, let tracks = SourceTrack.decode(bytes) { continuation.resume(returning: tracks) }
            else { continuation.resume(throwing: CocoaError(.fileReadCorruptFile)) }
        }
    }
}
