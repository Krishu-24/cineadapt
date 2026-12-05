import SwiftUI
#if os(macOS)
import CoreAudio
#endif
import CoreGraphics

enum AudioConnection: String {
    case internalAudio = "Internal audio"
    case bluetooth = "Bluetooth"
    case airPlay = "AirPlay"
    case hdmi = "HDMI"
    case displayPort = "DisplayPort"
    case usb = "USB"
}

struct OutputReading: Equatable {
    var display: String?
    var current: CGFloat?
    var potential: CGFloat?
    var audio: String?
    var outputChannels: Int?
    var nominalRate: Double?
    var pixelWidth: Int?
    var pixelHeight: Int?
    var maximumRefreshRate: Int?
    var spatialAudioEnabled: Bool?
    var audioConnection: AudioConnection?
    var advertisedEncodedAudio: [String]?
    var builtInSpeakers = false

    var stereoBluetooth: Bool { audioConnection == .bluetooth && outputChannels == 2 }

    var displayPathDetail: String? {
        var items: [String] = []
        if let pixelWidth, let pixelHeight { items.append("Mode \(pixelWidth) × \(pixelHeight)") }
        if let maximumRefreshRate { items.append("Up to \(maximumRefreshRate) Hz") }
        if let potential, potential.isFinite, potential >= 1 {
            items.append(potential > 1 ? "EDR capable" : "SDR")
        }
        return items.isEmpty ? nil : items.joined(separator: " · ")
    }

    var audioPathDetail: String? {
        var items: [String] = []
        if let audioConnection { items.append(audioConnection.rawValue) }
        if let outputChannels { items.append("\(outputChannels) device channels") }
        if let nominalRate {
            items.append("\((nominalRate / 1_000).formatted(.number.precision(.fractionLength(0...3)))) kHz device rate")
        }
        if spatialAudioEnabled == true { items.append("Spatial Audio permitted") }
        return items.isEmpty ? nil : items.joined(separator: " · ")
    }

    var displaySummary: String {
        var parts = [display ?? "Display unavailable"]
        if let current, let potential, current.isFinite, potential.isFinite {
            let format = FloatingPointFormatStyle<Double>.number.precision(.fractionLength(0...2))
            parts.append("EDR \(Double(current).formatted(format))× current / \(Double(potential).formatted(format))× potential")
        }
        return parts.joined(separator: " · ")
    }

    var audioSummary: String {
        var parts = ["Default audio: \(audio ?? "Unavailable")"]
        if let audioConnection { parts.append(audioConnection.rawValue) }
        if let outputChannels { parts.append("\(outputChannels) device channels") }
        if let nominalRate {
            parts.append("\((nominalRate / 1_000).formatted(.number.precision(.fractionLength(0...3)))) kHz device rate")
        }
        if spatialAudioEnabled == true { parts.append("Spatial Audio permitted by route") }
        return parts.joined(separator: " · ")
    }
}

#if os(macOS)
struct OutputMonitor: NSViewRepresentable {
    let changed: (OutputReading) -> Void

    func makeNSView(context: Context) -> Probe {
        let view = Probe()
        view.changed = changed
        return view
    }
    func updateNSView(_ view: Probe, context: Context) { view.changed = changed }

    final class Probe: NSView {
        var changed: ((OutputReading) -> Void)?
        private var observers: [NSObjectProtocol] = []
        private var routeListener: AudioObjectPropertyListenerBlock?
        private var monitoredDevice: AudioObjectID?
        private var deviceListener: AudioObjectPropertyListenerBlock?
        private var deviceKeys: [AudioObjectPropertyAddress] = []
        private var routeKey = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        private let system = AudioObjectID(kAudioObjectSystemObject)

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            let center = NotificationCenter.default
            observers.forEach(center.removeObserver)
            observers.removeAll()
            if let listener = routeListener {
                AudioObjectRemovePropertyListenerBlock(system, &routeKey, .main, listener)
                routeListener = nil
            }
            monitor(nil)
            guard let window else { return }
            for (name, sender) in [(NSWindow.didChangeScreenNotification, window as AnyObject?),
                                   (NSApplication.didChangeScreenParametersNotification, nil)] {
                observers.append(center.addObserver(forName: name, object: sender, queue: .main) { [weak self] _ in
                    Task { @MainActor in self?.refresh() }
                })
            }
            let listener: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
                Task { @MainActor in self?.refresh() }
            }
            if AudioObjectAddPropertyListenerBlock(system, &routeKey, .main, listener) == noErr {
                routeListener = listener
            }
            DispatchQueue.main.async { [weak self] in self?.refresh() }
        }

        private func refresh() {
            guard let window else { return }
            let screen = window.screen
            let device = defaultDevice()
            monitor(device)
            let displayID = (screen?.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value
            let mode = displayID.flatMap { CGDisplayCopyDisplayMode($0) }
            var output = readAudio(device)
            output.display = screen?.localizedName
            output.current = screen?.maximumExtendedDynamicRangeColorComponentValue
            output.potential = screen?.maximumPotentialExtendedDynamicRangeColorComponentValue
            output.pixelWidth = mode?.pixelWidth
            output.pixelHeight = mode?.pixelHeight
            output.maximumRefreshRate = screen?.maximumFramesPerSecond
            changed?(output)
        }

        static func checkAudioRoute() -> Int32 {
            let probe = Probe()
            let output = probe.readAudio(probe.defaultDevice())
            guard output.audio != nil, output.outputChannels != nil else {
                print("Core Audio did not return the active output route.")
                return 1
            }
            print(output.audioSummary)
            print("Internal speaker route confirmed:", output.builtInSpeakers)
            if let encoded = output.advertisedEncodedAudio {
                print("Driver-advertised encoded formats:", encoded)
            }
            return 0
        }

        private func readAudio(_ device: AudioDeviceID?) -> OutputReading {
            let connection = device.flatMap(audioConnection)
            return OutputReading(audio: device.flatMap(audioName),
                                 outputChannels: device.flatMap(outputChannels),
                                 nominalRate: device.flatMap(nominalRate),
                                 audioConnection: connection,
                                 advertisedEncodedAudio: device.flatMap { advertisedEncodedAudio($0, connection: connection) },
                                 builtInSpeakers: connection == .internalAudio && device.map(isInternalSpeaker) == true)
        }

        private func defaultDevice() -> AudioObjectID? {
            var device = AudioObjectID(kAudioObjectUnknown)
            var size = UInt32(MemoryLayout.size(ofValue: device))
            guard AudioObjectGetPropertyData(system, &routeKey, 0, nil, &size, &device) == noErr,
                  device != kAudioObjectUnknown else { return nil }
            return device
        }

        private func audioName(_ device: AudioObjectID) -> String? {
            var nameKey = AudioObjectPropertyAddress(mSelector: kAudioObjectPropertyName,
                mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
            var value: Unmanaged<CFString>?
            var size = UInt32(MemoryLayout.size(ofValue: value))
            guard AudioObjectGetPropertyData(device, &nameKey, 0, nil, &size, &value) == noErr else { return nil }
            return value?.takeRetainedValue() as String?
        }

        private func isInternalSpeaker(_ device: AudioDeviceID) -> Bool {
            var key = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyDataSource,
                mScope: kAudioObjectPropertyScopeOutput, mElement: kAudioObjectPropertyElementMain)
            var source: UInt32 = 0
            var size = UInt32(MemoryLayout<UInt32>.size)
            if AudioObjectGetPropertyData(device, &key, 0, nil, &size, &source) == noErr {
                return source == 0x6973706b // Core Audio's documented 'ispk' selector.
            }
            guard let outputs: [AudioStreamID] = properties(device, selector: kAudioDevicePropertyStreams,
                    scope: kAudioObjectPropertyScopeOutput, limit: 32), !outputs.isEmpty else { return false }
            return outputs.allSatisfy { stream in
                var terminal = AudioObjectPropertyAddress(mSelector: kAudioStreamPropertyTerminalType,
                    mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
                var type: UInt32 = 0
                var size = UInt32(MemoryLayout<UInt32>.size)
                return AudioObjectGetPropertyData(stream, &terminal, 0, nil, &size, &type) == noErr
                    && [kAudioStreamTerminalTypeSpeaker, kAudioStreamTerminalTypeLFESpeaker].contains(type)
            }
        }

        private func audioConnection(_ device: AudioDeviceID) -> AudioConnection? {
            var key = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyTransportType,
                mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
            var transport: UInt32 = 0
            var size = UInt32(MemoryLayout<UInt32>.size)
            guard AudioObjectGetPropertyData(device, &key, 0, nil, &size, &transport) == noErr else { return nil }
            switch transport {
            case kAudioDeviceTransportTypeBuiltIn: return .internalAudio
            case kAudioDeviceTransportTypeBluetooth, kAudioDeviceTransportTypeBluetoothLE: return .bluetooth
            case kAudioDeviceTransportTypeAirPlay: return .airPlay
            case kAudioDeviceTransportTypeHDMI: return .hdmi
            case kAudioDeviceTransportTypeDisplayPort: return .displayPort
            case kAudioDeviceTransportTypeUSB: return .usb
            default: return nil
            }
        }

        private func advertisedEncodedAudio(_ device: AudioDeviceID, connection: AudioConnection?) -> [String]? {
            guard connection == .hdmi || connection == .displayPort || connection == .usb,
                  let streams: [AudioStreamID] = properties(device, selector: kAudioDevicePropertyStreams,
                    scope: kAudioObjectPropertyScopeOutput, limit: 32), !streams.isEmpty else { return nil }

            var formats = Set<String>()
            for stream in streams {
                guard let descriptions: [AudioStreamRangedDescription] = properties(stream,
                    selector: kAudioStreamPropertyAvailablePhysicalFormats, scope: kAudioObjectPropertyScopeGlobal,
                    limit: 128) else { return nil }
                for entry in descriptions {
                    let format = entry.mFormat.mFormatID
                    guard format != kAudioFormatLinearPCM else { continue }
                    let bytes = [24, 16, 8, 0].map { UInt8(truncatingIfNeeded: format >> $0) }
                    if bytes.allSatisfy({ (32...126).contains($0) }) {
                        formats.insert(String(decoding: bytes, as: UTF8.self))
                    }
                }
            }
            return formats.sorted()
        }

        // Core Audio can change the format list as an external connection is reconfigured.
        private func properties<Element>(_ object: AudioObjectID, selector: AudioObjectPropertySelector,
                                         scope: AudioObjectPropertyScope, limit: Int) -> [Element]? {
            var key = AudioObjectPropertyAddress(mSelector: selector, mScope: scope,
                mElement: kAudioObjectPropertyElementMain)
            let stride = MemoryLayout<Element>.stride
            var size: UInt32 = 0
            guard AudioObjectGetPropertyDataSize(object, &key, 0, nil, &size) == noErr,
                  Int(size) <= limit * stride, Int(size) % stride == 0 else { return nil }
            guard size > 0 else { return [] }
            let capacity = size
            let bytes = UnsafeMutableRawPointer.allocate(byteCount: Int(capacity),
                alignment: MemoryLayout<Element>.alignment)
            defer { bytes.deallocate() }
            guard AudioObjectGetPropertyData(object, &key, 0, nil, &size, bytes) == noErr,
                  size <= capacity, Int(size) % stride == 0 else { return nil }
            return (0..<(Int(size) / stride)).map { bytes.load(fromByteOffset: $0 * stride, as: Element.self) }
        }

        private static let rateKey = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyNominalSampleRate,
            mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        private static let streamsKey = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreams,
            mScope: kAudioObjectPropertyScopeOutput, mElement: kAudioObjectPropertyElementMain)
        private static let channelsKey = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreamConfiguration,
            mScope: kAudioObjectPropertyScopeOutput, mElement: kAudioObjectPropertyElementMain)

        private func monitor(_ device: AudioObjectID?) {
            guard monitoredDevice != device else { return }
            if let previous = monitoredDevice, let listener = deviceListener {
                for var key in deviceKeys {
                    AudioObjectRemovePropertyListenerBlock(previous, &key, .main, listener)
                }
            }
            monitoredDevice = device
            deviceKeys.removeAll()
            deviceListener = nil
            guard let device else { return }
            let listener: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
                Task { @MainActor in self?.refresh() }
            }
            deviceListener = listener
            for var key in [Self.rateKey, Self.channelsKey, Self.streamsKey,
                AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyDataSource,
                    mScope: kAudioObjectPropertyScopeOutput, mElement: kAudioObjectPropertyElementMain)] {
                if AudioObjectAddPropertyListenerBlock(device, &key, .main, listener) == noErr {
                    deviceKeys.append(key)
                }
            }
        }

        private func nominalRate(_ device: AudioObjectID) -> Double? {
            var key = Self.rateKey
            var rate: Double = 0
            var size = UInt32(MemoryLayout.size(ofValue: rate))
            guard AudioObjectGetPropertyData(device, &key, 0, nil, &size, &rate) == noErr,
                  rate.isFinite, rate > 0 else { return nil }
            return rate
        }

        private func outputChannels(_ device: AudioObjectID) -> Int? {
            var key = Self.channelsKey
            let header = MemoryLayout<AudioBufferList>.offset(of: \.mBuffers) ?? MemoryLayout<AudioBufferList>.size
            let stride = MemoryLayout<AudioBuffer>.stride
            var size: UInt32 = 0
            guard AudioObjectGetPropertyDataSize(device, &key, 0, nil, &size) == noErr,
                  size >= header, size <= 65_536 else { return nil }
            let capacity = size
            let buffer = UnsafeMutableRawPointer.allocate(byteCount: Int(capacity),
                alignment: MemoryLayout<AudioBufferList>.alignment)
            defer { buffer.deallocate() }
            guard AudioObjectGetPropertyData(device, &key, 0, nil, &size, buffer) == noErr,
                  size >= header, size <= capacity else { return nil }
            let count = Int(buffer.load(as: UInt32.self))
            guard count <= (Int(size) - header) / stride else { return nil }
            let channels = (0..<count).reduce(0) { total, index in
                total + Int(buffer.load(fromByteOffset: header + stride * index, as: AudioBuffer.self).mNumberChannels)
            }
            return channels > 0 ? channels : nil
        }
    }
}

#endif
