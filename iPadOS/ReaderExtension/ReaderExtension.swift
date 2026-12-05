import ExtensionFoundation
import Foundation

@main struct ReaderExtension: AppExtension {
    @AppExtensionPoint.Bind
    var boundExtensionPoint: AppExtensionPoint {
        AppExtensionPoint.Identifier(host: "local.cineapt.ipad", name: "MatroskaReader")
    }

    var configuration: some AppExtensionConfiguration {
        ConnectionHandler(onConnection: { connection in
            signal(SIGALRM, SIG_DFL)
            let session = StreamReaderSession()
            connection.exportedObject = session
            connection.exportedInterface = NSXPCInterface(with: StreamProtocol.self)
            connection.invalidationHandler = { session.invalidate() }
            connection.interruptionHandler = { session.invalidate() }
            connection.resume()
            return true
        })
    }
}
