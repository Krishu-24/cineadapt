import AVFoundation
import SwiftUI
import UIKit

struct StreamSurface: UIViewRepresentable {
    let layer: AVSampleBufferDisplayLayer
    let pictureOutput: StreamPictureOutput

    func makeUIView(context: Context) -> Surface { Surface(video: layer) }

    func updateUIView(_ view: Surface, context: Context) {
        guard view.pictureOutput != pictureOutput else { return }
        pictureOutput.apply(to: layer)
        view.pictureOutput = pictureOutput
    }

    final class Surface: UIView {
        var pictureOutput: StreamPictureOutput?
        private let video: AVSampleBufferDisplayLayer

        init(video: AVSampleBufferDisplayLayer) {
            self.video = video
            super.init(frame: .zero)
            backgroundColor = .black
            layer.addSublayer(video)
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { return nil }

        override func layoutSubviews() {
            super.layoutSubviews()
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            video.frame = bounds
            video.contentsScale = traitCollection.displayScale
            CATransaction.commit()
        }
    }
}

struct OutputMonitor: UIViewRepresentable {
    let changed: (OutputReading) -> Void

    func makeUIView(context: Context) -> Probe {
        let probe = Probe()
        probe.changed = changed
        return probe
    }

    func updateUIView(_ view: Probe, context: Context) { view.changed = changed }

    final class Probe: UIView {
        var changed: ((OutputReading) -> Void)?
        private var observers: [NSObjectProtocol] = []

        override func didMoveToWindow() {
            super.didMoveToWindow()
            let center = NotificationCenter.default
            observers.forEach(center.removeObserver)
            observers.removeAll()
            guard window != nil else { return }
            for event in [AVAudioSession.routeChangeNotification, AVAudioSession.spatialPlaybackCapabilitiesChangedNotification,
                          UIApplication.didBecomeActiveNotification, UIScreen.brightnessDidChangeNotification,
                          UIScreen.modeDidChangeNotification] {
                observers.append(center.addObserver(forName: event, object: nil, queue: .main) { [weak self] _ in
                    Task { @MainActor in self?.refresh() }
                })
            }
            Task { @MainActor in refresh() }
        }

        deinit { observers.forEach(NotificationCenter.default.removeObserver) }

        private func refresh() {
            guard let screen = window?.windowScene?.screen else { return }
            let session = AVAudioSession.sharedInstance()
            let outputs = session.currentRoute.outputs
            let route = outputs.first
            let connection: AudioConnection?
            switch route?.portType {
            case .builtInSpeaker, .builtInReceiver: connection = .internalAudio
            case .bluetoothA2DP, .bluetoothLE: connection = .bluetooth
            case .airPlay: connection = .airPlay
            case .HDMI: connection = .hdmi
            case .usbAudio: connection = .usb
            default: connection = nil
            }
            let headphones = connection == .bluetooth && outputs.count == 1
            let isBuiltIn = outputs.count == 1 && route?.portType == .builtInSpeaker
            changed?(OutputReading(display: "Current iPadOS display", current: screen.currentEDRHeadroom,
                potential: screen.potentialEDRHeadroom, audio: route?.portName,
                outputChannels: headphones ? route?.channels?.count ?? session.outputNumberOfChannels
                    : (session.outputNumberOfChannels > 0 ? session.outputNumberOfChannels : nil),
                nominalRate: session.sampleRate > 0 ? session.sampleRate : nil,
                pixelWidth: Int(screen.nativeBounds.width), pixelHeight: Int(screen.nativeBounds.height),
                maximumRefreshRate: screen.maximumFramesPerSecond, spatialAudioEnabled: route?.isSpatialAudioEnabled,
                audioConnection: outputs.count == 1 ? connection : nil, builtInSpeakers: isBuiltIn))
        }
    }
}
