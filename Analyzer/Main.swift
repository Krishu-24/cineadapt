import Foundation

@objc(AnalyzerProtocol) protocol AnalyzerProtocol {
    @objc(inspect:reply:) func inspect(_ file: FileHandle, reply: @escaping (Data) -> Void)
}

final class Service: NSObject, NSXPCListenerDelegate, AnalyzerProtocol {
    private let serial = DispatchQueue(label: "cineapt.header-reader")

    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection connection: NSXPCConnection) -> Bool {
        connection.exportedInterface = NSXPCInterface(with: AnalyzerProtocol.self)
        connection.exportedObject = self
        connection.resume()
        return true
    }

    func inspect(_ file: FileHandle, reply: @escaping (Data) -> Void) {
        serial.async {
            alarm(5)
            defer { alarm(0); try? file.close() }
            do { var reader = try MatroskaHeaders(file); reply(try reader.report()) }
            catch { reply(Data()) }
        }
    }
}

@main enum AnalyzerMain {
    static func main() {
        #if ANALYZER_CHECK
        do {
            let file = try FileHandle(forReadingFrom: URL(fileURLWithPath: CommandLine.arguments[1]))
            var reader = try MatroskaHeaders(file)
            FileHandle.standardOutput.write(try reader.report())
        } catch { exit(1) }
        #else
        signal(SIGALRM, SIG_DFL)
        let service = Service()
        let listener = NSXPCListener.service()
        listener.delegate = service
        withExtendedLifetime(service) { listener.resume() }
        #endif
    }
}
