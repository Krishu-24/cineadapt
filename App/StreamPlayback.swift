import AVFoundation
import SwiftUI
import VideoToolbox
#if os(macOS)
import AppKit
#endif
#if os(iOS)
import ExtensionFoundation
#endif

@MainActor final class StreamPlayback: ObservableObject {
    @Published private(set) var status = "Opening movie…"
    @Published private(set) var elapsed = 0.0
    @Published private(set) var duration = 0.0
    @Published private(set) var isIncomplete = false
    @Published private(set) var seekLimit = 0.0
    @Published private(set) var videoCodec: StreamVideoCodec?
    @Published private(set) var sourceFrameRate: StreamFrameRate?
    @Published private(set) var hdr10: StreamHDR10?
    @Published private(set) var dolbyVisionSource = false
    @Published private(set) var profile7Base = false
    @Published private(set) var profile7Available = false
    @Published private(set) var profile7ResidualSubmitted = false
    @Published private(set) var profile7FallbackReason: String?
    @Published private(set) var dolbyVisionAvailable = false
    @Published private(set) var dolbyVisionSupplied = false
    @Published private(set) var hardwareDolbyVisionSubmitted = false
    @Published private(set) var hdr10PlusSeen = false
    @Published private(set) var hdr10PlusSupplied = false
    @Published private(set) var hdr10PlusFallback = false
    @Published private(set) var sdrConverted = false
    @Published private(set) var hardwareHDR10Submitted = false
    @Published private(set) var dolbyFallbackReason: String?
    private var hardwareHDR10Rejected = false
    private var separatedDolbyVisionRejected = false
    @Published private(set) var audioTracks: [StreamAudioTrack] = []
    @Published private(set) var subtitles: [StreamSubtitleTrack] = []
    @Published private(set) var chapters: [StreamChapter] = []
    @Published private(set) var subtitleID = -1
    @Published private(set) var caption: String?
    @Published private(set) var audioTrack: StreamAudioTrack?
    @Published private(set) var speakerObjectsAvailable = false
    @Published private(set) var requestedObjectOutput: StreamObjectOutput = .channels
    @Published private(set) var activeObjectOutput: StreamObjectOutput = .channels
    @Published private(set) var speakerObjectsReason: String?
    @Published private(set) var headphoneObjectsEnabled = true
    private var renderingObjectOutput: StreamObjectOutput = .channels
    private var usesBuiltInSpeakers = false
    private var usesStereoBluetooth = false
    private var speakerObjectsEnabled = true
    private var objectFailures: [StreamObjectOutput: [Int: String]] = [:]
    var channels: Int { renderingObjectOutput.rendersObjects ? 2 : audioTrack?.channels ?? 0 }
    @Published private(set) var wantsPlay = true
    @Published private(set) var hasSubmittedMedia = false

    let video = AVSampleBufferDisplayLayer()
    var videoDimensions: CMVideoDimensions? { videoFormat.map(CMVideoFormatDescriptionGetDimensions) }
    private var audio = AVSampleBufferAudioRenderer()
    private let clock = AVSampleBufferRenderSynchronizer()
    private let hardware: PlaybackHardware
    private var videoFormat: CMVideoFormatDescription?
    private var dolbyVideoFormat: CMVideoFormatDescription?
    #if os(macOS)
    private var enhancementFormat: CMVideoFormatDescription?
    private let profile7Decoder = Profile7FrameDecoder()
    #endif
    private var hevcLengthBytes = 4
    private var isUsingDolbyVision: Bool { hdrOutput == .displayDolbyVision && dolbyVisionAvailable }
    private var audioFormat: CMAudioFormatDescription?
    private var nativeDolbyCookie: Data?
    private var rate: Int32 = 0
    private var defaultAudioID: Int?
    private var link: NSXPCConnection?
    private var sourceFile: FileHandle?
    #if os(iOS)
    private var helper: AppExtensionProcess?
    private var ownsAudioSession = false
    private var launchingHelper: Task<Void, Never>?
    #endif
    private var session: UUID?
    private var timer: Timer?
    private var waitingForVideoRenderer = false
    private var firstPrerollReady: TimeInterval?
    private var resources = PlaybackResources.read()
    private var memoryPressure: PlaybackResources.Pressure = .normal
    private var pressureSource: DispatchSourceMemoryPressure?
    private var resourceObservers: [NSObjectProtocol] = []
    private struct Caption {
        let start, end: Int64
        let text: String
    }
    private var captions: [Int: [Caption]] = [:]
    private var pendingVideo: [StreamPacket] = []
    private var pendingAudio: [StreamPacket] = []
    private var reading = false
    private var flushingVideo = false
    private var activeSeek: SeekRequest?
    private var seeking: Bool { activeSeek != nil }
    private struct SeekRequest {
        let target: Int64
        let audio: StreamAudioTrack?
    }
    private var seekRequest: SeekRequest?
    private var seekTarget: Int64 = 0
    private var videoEnd: Int64 = 0
    private var audioEnd: Int64 = 0
    private var eof = false
    private var lastProgress = ProcessInfo.processInfo.systemUptime
    private var lastClock: Int64 = 0
    private var audioAnchor: Int64?
    private var audioFrames: Int64 = 0
    private var audioFlush: NSObjectProtocol?
    private var lastRecovery = -100.0
    private var lastVideoRecovery = -100.0
    private var rebuffers = 0
    private var seekBegan: TimeInterval?
    private var lastSeekDelay: TimeInterval?
    private var checkAudioSample: ((CMSampleBuffer) -> Void)?
    private var checkVideoSample: ((CMSampleBuffer) -> Void)?
    private var checkSDRSample: ((CMSampleBuffer) -> Void)?
    private var checkHDR10Sample: ((CMSampleBuffer) -> Void)?
    private var checkDolbyVisionSample: ((CMSampleBuffer) -> Void)?
    private var checkProfile7Sample: ((CMSampleBuffer) -> Void)?
    @Published private(set) var hdrOutput: StreamPictureOutput = .toneMapToSDR
    private let frameDecoder = StreamFrameDecoder()
    private var videoGeneration = UUID()
    private var decodedPending = false
    private struct DecodedFrame {
        let sample: CMSampleBuffer
        let pts, end: Int64
        let carriesDolbyRPU: Bool
        let profile7Residual: Bool
    }
    private var decodedReorder: [DecodedFrame] = []
    private var decodedQueuedUntil: [Int64] = []
    private var decodedLastPTS: Int64 = .min
    private static let decodedQueueLimit = 8
    private var isConvertingToSDR: Bool { hdr10 != nil && hdrOutput == .toneMapToSDR }

    private var decoderOutput: StreamFrameDecoder.Output? {
        if isConvertingToSDR { return .sdr }
        #if os(macOS)
        if let hdr10, !isIncomplete, hdr10.reorderFrames <= Self.decodedQueueLimit - 2 {
            if hdrOutput == .displayProfile7, profile7Available { return .profile7(hdr10) }
            if isUsingDolbyVision, !separatedDolbyVisionRejected { return .dolbyVision(hdr10) }
            if hdrOutput == .displayHDR, !hardwareHDR10Rejected,
               !hdr10PlusSeen || hdr10PlusFallback || dolbyVisionSource {
                return .hdr10(hdr10)
            }
        }
        #endif
        return nil
    }

    private var usesHardwareHDR10: Bool {
        if case .hdr10 = decoderOutput { return true }
        return false
    }

    static var isAvailable: Bool {
        #if os(macOS)
        let tool = Bundle.main.bundleURL.appendingPathComponent("Contents/XPCServices/Streaming.xpc/Contents/MacOS/Streaming")
        return FileManager.default.isExecutableFile(atPath: tool.path)
        #else
        let url = Bundle.main.bundleURL.appendingPathComponent("Extensions/MatroskaReader.appex")
        return FileManager.default.fileExists(atPath: url.path)
        #endif
    }
    var isOpen: Bool { session != nil }
    var canControl: Bool { isOpen && duration > 0 && status != Self.partialEnd }
    var canSeek: Bool { isOpen && seekLimit > 0 }
    var canChangePictureOutput: Bool { canControl && canSeek && (!isIncomplete || elapsed < seekLimit) }

    init(hardware: PlaybackHardware = .local) {
        self.hardware = hardware
        video.videoGravity = .resizeAspect
        if #available(macOS 14.4, iOS 17.4, *) {
            clock.addRenderer(video.sampleBufferRenderer)
        } else {
            clock.addRenderer(video)
        }
        clock.addRenderer(audio)
        clock.delaysRateChangeUntilHasSufficientMediaData = false
    }

    func open(_ file: FileHandle, muted: Bool = false) {
        close()
        refreshFailedAudioRenderer()
        wantsPlay = true
        duration = 0
        isIncomplete = false
        seekLimit = 0
        elapsed = 0
        videoCodec = nil
        sourceFrameRate = nil
        hdr10 = nil
        dolbyVisionSource = false
        profile7Base = false
        profile7Available = false
        profile7FallbackReason = nil
        dolbyVisionAvailable = false
        dolbyFallbackReason = nil
        hardwareHDR10Rejected = false
        separatedDolbyVisionRejected = false
        hdr10PlusSeen = false
        hdr10PlusFallback = false
        audioTracks = []
        subtitles = []
        chapters = []
        subtitleID = -1
        audioTrack = nil
        defaultAudioID = nil
        speakerObjectsEnabled = true
        headphoneObjectsEnabled = true
        objectFailures.removeAll()
        requestedObjectOutput = .channels
        activeObjectOutput = .channels
        speakerObjectsAvailable = false
        speakerObjectsReason = nil
        renderingObjectOutput = .channels
        status = "Opening movie…"
        audio.volume = muted ? 0 : 1
        lastRecovery = -100
        lastVideoRecovery = -100
        rebuffers = 0
        lastSeekDelay = nil
        let token = UUID()
        session = token
        sourceFile = file
        #if os(macOS)
        attach(NSXPCConnection(serviceName: "local.cineapt.library.streaming"), file: file, token: token)
        #else
        launchingHelper = Task { [weak self] in
            do {
                let worker = try await IPadReader.launch()
                guard let self, self.session == token, !Task.isCancelled else { worker.invalidate(); return }
                self.helper = worker
                self.attach(try worker.makeXPCConnection(), file: file, token: token)
            } catch {
                guard let self, self.session == token else { return }
                self.fail("The MKV reader couldn’t start. Check the app and reader extension signing.")
            }
        }
        #endif
        guard isOpen else { return }
        startResourceMonitoring()
        updatePumpTimer()
        observeAudioFlush()
    }

    private func observeAudioFlush() {
        if let audioFlush { NotificationCenter.default.removeObserver(audioFlush) }
        audioFlush = NotificationCenter.default.addObserver(
            forName: .AVSampleBufferAudioRendererWasFlushedAutomatically, object: audio, queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.recoverAudio() }
        }
    }

    private func refreshFailedAudioRenderer() {
        guard audio.status == .failed else { return }
        let previous = audio
        clock.removeRenderer(previous, at: .invalid, completionHandler: nil)
        audio = AVSampleBufferAudioRenderer()
        audio.volume = previous.volume
        clock.addRenderer(audio)
        if isOpen { observeAudioFlush() }
    }

    private func attach(_ connection: NSXPCConnection, file: FileHandle, token: UUID) {
        link = connection
        connection.remoteObjectInterface = NSXPCInterface(with: StreamProtocol.self)
        let fail: @Sendable () -> Void = { [weak self] in
            Task { @MainActor in
                guard let self, self.session == token else { return }
                self.handleHelperInterruption()
            }
        }
        connection.invalidationHandler = fail
        connection.interruptionHandler = fail
        connection.resume()
        guard let proxy = connection.remoteObjectProxyWithErrorHandler({ _ in fail() }) as? StreamProtocol else {
            self.fail("The playback helper is unavailable.")
            return
        }
        proxy.open(file) { [weak self] data, error in
            Task { @MainActor in
                guard let self, self.session == token else { return }
                self.opened(data, error: StreamOpenFailure(rawValue: error))
            }
        }
    }

    private func handleHelperInterruption() {
        let dualLayer = hdrOutput == .displayProfile7
        guard dualLayer || renderingObjectOutput != .channels || requestedObjectOutput != .channels, canSeek,
              let sourceFile, let track = activeSeek?.audio ?? audioTrack else {
            fail("The playback helper stopped responding.")
            return
        }
        let position = Int64(min(elapsed, max(0, duration - 0.05), seekLimit) * 1_000_000)
        let resume = position == 0 && track.id == defaultAudioID && !hasSubmittedMedia
            ? nil : SeekRequest(target: position, audio: track)
        if dualLayer {
            restartAfterHelperFailure(file: sourceFile, resume: resume,
                pictureFailure: "The dual-layer reader stopped. Restarted with HDR10 Base.")
        } else {
            let output = renderingObjectOutput == .channels ? requestedObjectOutput : renderingObjectOutput
            restartInChannelPCM(file: sourceFile, track: track, output: output, resume: resume,
                                reason: "The selected audio path stopped. Restarted with channel PCM.")
        }
    }

    private func restartInChannelPCM(file: FileHandle, track: StreamAudioTrack, output: StreamObjectOutput,
                                     resume: SeekRequest?, reason: String) {
        restartAfterHelperFailure(file: file, resume: resume, audioFailure: (output, track.id, reason))
    }

    private func restartAfterHelperFailure(file: FileHandle, resume: SeekRequest?, pictureFailure: String? = nil,
                                           audioFailure: (StreamObjectOutput, Int, String)? = nil) {
        let wasPlaying = wantsPlay
        let muted = audio.volume == 0
        let objectsEnabled = speakerObjectsEnabled
        let headphoneObjects = headphoneObjectsEnabled
        let failures = objectFailures
        let previousPictureFailure = profile7FallbackReason
        if pictureFailure != nil { hdrOutput = .displayHDR }
        open(file, muted: muted)
        wantsPlay = wasPlaying
        speakerObjectsEnabled = objectsEnabled
        headphoneObjectsEnabled = headphoneObjects
        objectFailures = failures
        if let (output, track, reason) = audioFailure { objectFailures[output, default: [:]][track] = reason }
        profile7FallbackReason = pictureFailure ?? previousPictureFailure
        seekRequest = resume
    }

    private func startResourceMonitoring() {
        resources = .read()
        let source = DispatchSource.makeMemoryPressureSource(eventMask: [.normal, .warning, .critical], queue: .main)
        pressureSource = source
        source.setEventHandler { [weak self] in
            MainActor.assumeIsolated {
                guard let self, let events = self.pressureSource?.data else { return }
                if events.contains(.critical) { self.memoryPressure = .critical }
                else if events.contains(.warning) { self.memoryPressure = .warning }
                else if events.contains(.normal) { self.memoryPressure = .normal }
                self.refreshResources()
            }
        }
        source.activate()
        for name in [ProcessInfo.thermalStateDidChangeNotification, .NSProcessInfoPowerStateDidChange] {
            resourceObservers.append(NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) {
                [weak self] _ in Task { @MainActor in self?.refreshResources() }
            })
        }
    }

    private func refreshResources() {
        guard isOpen else { return }
        resources = .read(pressure: memoryPressure)
        updatePumpTimer()
    }

    private func updatePumpTimer() {
        guard isOpen else { return }
        let busy = wantsPlay || videoFormat == nil || seekRequest != nil || seeking || reading || flushingVideo || decodedPending
        let interval = resources.pumpInterval(working: busy, clockRunning: clock.rate > 0)
        guard timer?.timeInterval != interval else { return }
        timer?.invalidate()
        let update = Timer(timeInterval: interval, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.pump() }
        }
        update.tolerance = interval * 0.16
        timer = update
        RunLoop.main.add(update, forMode: .common)
    }

    private static let partialEnd = "Reached the end of the available footage."

    private func opened(_ data: Data?, error: StreamOpenFailure?) {
        if error == .incompleteFile {
            fail("This MKV is incomplete and doesn’t contain enough readable data to start playback.")
            return
        }
        if error == .unsupportedHDR {
            fail("This video uses unsupported color or HDR signaling. Try an HDR10 or SDR version.")
            return
        }
        guard let data, data.count <= 220_000,
              let info = try? JSONDecoder().decode(StreamInfo.self, from: data),
              (1...3840).contains(info.width), (1...2160).contains(info.height),
              info.duration > 0, info.duration <= 86_400_000_000,
              (0...info.duration).contains(info.seekLimit),
              ((info.codec == .hevc ? 23 : 7)...65_536).contains(info.videoConfig.count),
              info.hdr10 == nil || (info.codec == .hevc && info.hdr10?.isValid == true),
              !info.profile7Base || (info.hdr10 != nil && info.dolbyConfig == nil),
              info.enhancementConfig == nil || (info.profile7Base &&
                (23...65_536).contains(info.enhancementConfig?.count ?? 0)),
              info.dolbyConfig == nil || (info.hdr10 != nil && info.dolbyConfig?.count == 24 &&
                  info.dolbyConfig?.starts(with: [1, 0, 16]) == true),
              !info.audioTracks.isEmpty, info.audioTracks.count <= StreamInfo.maximumTracks,
              Set(info.audioTracks.map(\.id)).count == info.audioTracks.count,
              info.audioTracks.allSatisfy({ track in
                  (0..<StreamInfo.maximumTracks).contains(track.id) && (8_000...track.codec.maximumRate).contains(track.rate) &&
                  (track.language?.utf8.allSatisfy { (97...122).contains($0) } ?? true) &&
                  (track.language?.utf8.count ?? 0) <= 3
              }),
              info.subtitles.count <= StreamInfo.maximumTracks,
              Set(info.subtitles.map(\.id)).count == info.subtitles.count,
              info.subtitles.allSatisfy({ (0..<StreamInfo.maximumTracks).contains($0.id) && ($0.language?.utf8.count ?? 0) <= 3 }),
              info.chapters.count <= 128,
              Set(info.chapters.map(\.id)).count == info.chapters.count,
              info.chapters.allSatisfy({ $0.start >= 0 && $0.start < info.duration && ($0.title?.utf8.count ?? 0) < 128 }),
              let selected = info.audioTracks.first(where: { $0.id == info.audioIndex }) else {
            fail("This MKV needs supported H.264 or HEVC video and an AAC, FLAC, AC-3, E-AC-3, TrueHD or DTS track with a supported layout.")
            return
        }
        let codecType = info.codec == .hevc ? kCMVideoCodecType_HEVC : kCMVideoCodecType_H264
        guard let format = StreamVideoFormat.make(info, codec: codecType) else {
            fail("The system couldn’t open the \(info.codec.rawValue) track.")
            return
        }
        if info.codec == .hevc, !hardware.hevc, !StreamVideoFormat.hasSystemDecoder(for: format) {
            fail("The system couldn’t open a decoder for this HEVC track.")
            return
        }
        videoFormat = format
        if info.codec == .hevc { hevcLengthBytes = Int(info.videoConfig[21] & 3) + 1 }
        if #available(macOS 27, iOS 27, *), info.dolbyConfig != nil {
            dolbyVideoFormat = StreamVideoFormat.make(info, codec: codecType, dolby: true)
        }
        #if os(iOS)
        do {
            let session = AVAudioSession.sharedInstance()
            try session.setCategory(.playback, mode: .moviePlayback)
            try session.setActive(true)
            ownsAudioSession = true
        } catch {
            fail("iPadOS couldn’t activate movie audio. Close other playback and retry.")
            return
        }
        #endif
        guard configureAudio(selected) else {
            fail("The system couldn’t open the source audio layout.")
            return
        }
        videoCodec = info.codec
        sourceFrameRate = info.frameRate
        hdr10 = info.hdr10
        profile7Base = info.profile7Base
        #if os(macOS)
        if let config = info.enhancementConfig, Profile7FrameDecoder.isSupported, profile7FallbackReason == nil,
           !info.isIncomplete, let hdr = info.hdr10, !hdr.fullRange,
           hdr.reorderFrames <= Self.decodedQueueLimit - 2,
           let fps = info.frameRate?.nominalFPS, (1...30.01).contains(fps) {
            enhancementFormat = Profile7FrameDecoder.enhancementFormat(config, baseWidth: info.width, baseHeight: info.height)
            profile7Available = enhancementFormat != nil
        }
        #endif
        dolbyVisionSource = profile7Base || info.dolbyConfig != nil
        dolbyVisionAvailable = dolbyVideoFormat != nil
        hdr10PlusSeen = info.hdr10?.hasHDR10Plus ?? false
        speakerObjectsAvailable = info.speakerObjectsAvailable
        audioTracks = info.audioTracks
        defaultAudioID = info.audioIndex
        subtitles = info.subtitles
        chapters = info.chapters.sorted { ($0.start, $0.id) < ($1.start, $1.id) }.map { chapter in
            StreamChapter(id: chapter.id, start: chapter.start, title: chapter.title.flatMap(Self.safeText))
        }
        isIncomplete = info.isIncomplete
        duration = Double(info.duration) / 1_000_000
        seekLimit = Double(info.seekLimit) / 1_000_000
        if profile7Base {
            // A reused player can enter open with the previous movie's requested mode.
            switch hdrOutput {
            case .displayDolbyVision: hdrOutput = .displayHDR
            case .displayProfile7:
                if !profile7Available { hdrOutput = .displayHDR }
            case .standardSource: hdrOutput = .toneMapToSDR
            case .displayHDR, .toneMapToSDR: break
            }
        }
        status = "Buffering…"
        lastProgress = ProcessInfo.processInfo.systemUptime
        if hdrOutput == .displayProfile7, profile7Available, seekRequest == nil {
            requestSeek(to: 0, audio: nil)
        } else {
            synchronizeSpeakerOutput()
        }
        updatePumpTimer()
    }

    private func configureAudio(_ track: StreamAudioTrack, objectOutput: StreamObjectOutput = .channels) -> Bool {
        if audioTrack == track, audioFormat != nil, renderingObjectOutput == objectOutput { return true }
        let rendersObjects = objectOutput.rendersObjects
        guard let format = rendersObjects ? StreamAudioFormat.speakerStereo() : StreamAudioFormat.make(track) else {
            return false
        }
        renderingObjectOutput = objectOutput
        audioFormat = format
        rate = Int32(track.rate)
        audio.allowedAudioSpatializationFormats = rendersObjects ? [] : (track.channels > 2 ? .multichannel : .monoAndStereo)
        #if os(iOS)
        try? AVAudioSession.sharedInstance().setSupportsMultichannelContent(!rendersObjects && track.channels > 2)
        #endif
        audioTrack = track
        return true
    }

    func setHDRPictureOutput(_ output: StreamPictureOutput) {
        guard hdrOutput != output,
              !profile7Base || output == .displayHDR || output == .toneMapToSDR ||
                (output == .displayProfile7 && profile7Available) else { return }
        let position = seekRequest.map { Double($0.target) / 1_000_000 } ?? clock.currentTime().seconds
        if hdr10 != nil {
            guard canChangePictureOutput, position.isFinite else { return }
        }
        hdrOutput = output
        if hdr10 != nil { seek(to: position) }
    }

    func toggle() {
        guard canControl else { return }
        if eof, elapsed >= duration - 0.05 {
            wantsPlay = true
            seek(to: 0)
            return
        }
        if wantsPlay { pause(); return }
        wantsPlay = true
        lastProgress = ProcessInfo.processInfo.systemUptime
        pump()
    }

    func pause() {
        guard isOpen, wantsPlay else { return }
        wantsPlay = false
        clock.rate = 0
        if canControl { status = "Paused" }
        lastProgress = ProcessInfo.processInfo.systemUptime
        pump()
    }

    func seek(to seconds: Double) {
        guard canSeek, seconds.isFinite else { return }
        if status == Self.partialEnd { wantsPlay = true }
        requestSeek(to: seconds, audio: seekRequest?.audio)
    }

    func seek(by seconds: Double) {
        guard canSeek, seconds.isFinite, seconds != 0 else { return }
        // Build on the latest seek target when an earlier keypress is still being processed.
        let position = seekRequest.map { Double($0.target) / 1_000_000 } ?? elapsed
        let end = min(seekLimit, max(0, duration - 0.05))
        if (seconds < 0 && position <= 0) || (seconds > 0 && position >= end) { return }
        seek(to: position + seconds)
    }

    func selectSubtitle(_ id: Int) {
        guard canControl, id == -1 || subtitles.contains(where: { $0.id == id }) else { return }
        subtitleID = id
        updateCaption(at: lastClock)
    }

    func selectAudio(_ id: Int) {
        guard canSeek, !isIncomplete, !seeking, id != audioTrack?.id,
              let track = audioTracks.first(where: { $0.id == id }) else { return }
        requestSeek(to: clock.currentTime().seconds, audio: track)
    }

    func updateSpeakerOutput(isBuiltIn: Bool, isStereoBluetooth: Bool = false) {
        guard usesBuiltInSpeakers != isBuiltIn || usesStereoBluetooth != isStereoBluetooth else { return }
        usesBuiltInSpeakers = isBuiltIn
        usesStereoBluetooth = isStereoBluetooth
        synchronizeSpeakerOutput()
    }

    func setHeadphoneObjects(_ enabled: Bool) {
        guard canSeek, usesStereoBluetooth, speakerObjectsAvailable,
              let track = seekRequest?.audio ?? activeSeek?.audio ?? audioTrack, track.supportsSpeakerObjects else { return }
        headphoneObjectsEnabled = enabled
        if enabled { objectFailures[.headphones]?.removeValue(forKey: track.id) }
        synchronizeSpeakerOutput()
    }

    func setSpeakerObjects(_ enabled: Bool) {
        guard canSeek, speakerObjectsAvailable, usesBuiltInSpeakers,
              let track = seekRequest?.audio ?? activeSeek?.audio ?? audioTrack, track.supportsSpeakerObjects else { return }
        speakerObjectsEnabled = enabled
        if enabled { objectFailures[.speakers]?.removeValue(forKey: track.id) }
        synchronizeSpeakerOutput()
    }

    private func updateSpeakerPlan(for track: StreamAudioTrack) {
        var output = StreamObjectOutput.channels
        if speakerObjectsAvailable, track.supportsSpeakerObjects {
            if usesBuiltInSpeakers, speakerObjectsEnabled { output = .speakers }
            if usesStereoBluetooth, headphoneObjectsEnabled { output = .headphones }
        }
        if !isIncomplete, track.supportsNativeDolby, StreamAudioFormat.hasNativeDolbyDecoder {
            output = .nativeDolby
        }
        let reason = objectFailures[output]?[track.id]
        let requested: StreamObjectOutput = reason == nil ? output : .channels
        if requestedObjectOutput != requested { requestedObjectOutput = requested }
        if speakerObjectsReason != reason { speakerObjectsReason = reason }
    }

    private func synchronizeSpeakerOutput() {
        guard canSeek, !seeking, status != "Finished", let track = seekRequest?.audio ?? audioTrack else { return }
        updateSpeakerPlan(for: track)
        if seekRequest == nil, requestedObjectOutput != renderingObjectOutput {
            requestSeek(to: elapsed, audio: nil)
        }
    }

    private func recoverNativeDolby(_ reason: String) {
        guard renderingObjectOutput == .nativeDolby, canSeek, let audioTrack else {
            fail(reason)
            return
        }
        objectFailures[.nativeDolby, default: [:]][audioTrack.id] = reason + " Using channel PCM."
        clock.rate = 0
        refreshFailedAudioRenderer()
        requestSeek(to: elapsed, audio: nil)
    }

    private func recoverObjectAudio(_ code: Int32) {
        guard renderingObjectOutput.rendersObjects, canSeek, let track = audioTrack else {
            fail("The object audio path stopped.")
            return
        }
        let reason: String
        switch code {
        case 6, 13: reason = "Object audio timing diverged from the movie."
        case 5, 12, 14, 16: reason = "The spatial renderer couldn’t use this object presentation."
        case 7: reason = "Apple’s spatial renderer rejected the audio."
        default: reason = "The TrueHD object stream couldn’t continue."
        }
        objectFailures[renderingObjectOutput, default: [:]][track.id] = reason + " Using channel PCM."
        requestSeek(to: elapsed, audio: nil)
    }

    private func requestSeek(to seconds: Double, audio: StreamAudioTrack?) {
        guard canSeek, seconds.isFinite else { return }
        let target = Int64(min(max(seconds, 0), seekLimit, max(0, duration - 0.05)) * 1_000_000)
        seekRequest = SeekRequest(target: target, audio: audio)
        status = "Seeking…"
        clock.rate = 0
        let now = ProcessInfo.processInfo.systemUptime
        seekBegan = now
        lastProgress = now
        pump()
    }

    func close() {
        session = nil
        timer?.invalidate()
        timer = nil
        pressureSource?.cancel()
        pressureSource = nil
        resourceObservers.forEach(NotificationCenter.default.removeObserver)
        resourceObservers.removeAll()
        memoryPressure = .normal
        if let audioFlush { NotificationCenter.default.removeObserver(audioFlush) }
        audioFlush = nil
        link?.invalidate()
        link = nil
        sourceFile = nil
        #if os(iOS)
        launchingHelper?.cancel()
        launchingHelper = nil
        helper?.invalidate()
        helper = nil
        #endif
        videoFormat = nil
        dolbyVideoFormat = nil
        #if os(macOS)
        enhancementFormat = nil
        #endif
        audioFormat = nil
        reading = false
        activeSeek = nil
        seekRequest = nil
        seekBegan = nil
        resetQueues(at: 0)
        #if os(iOS)
        if ownsAudioSession {
            let session = AVAudioSession.sharedInstance()
            try? session.setSupportsMultichannelContent(false)
            try? session.setActive(false, options: .notifyOthersOnDeactivation)
            ownsAudioSession = false
        }
        #endif
    }

    private func recoverAudio() {
        guard canControl, !seeking, seekRequest == nil, status != "Finished" else { return }
        if isIncomplete {
            // Continue from the next queued packet after an output change.
            audio.flush()
            return
        }
        let now = ProcessInfo.processInfo.systemUptime
        guard now - lastRecovery > 2 else {
            fail("The audio device repeatedly reset playback. Try reopening the file.")
            return
        }
        lastRecovery = now
        seek(to: clock.currentTime().seconds)
    }

    private func fail(_ detail: String) {
        close()
        status = detail
    }

    private func resetQueues(at target: Int64) {
        stopVideoWakeup()
        firstPrerollReady = nil
        if hasSubmittedMedia { hasSubmittedMedia = false }
        if profile7ResidualSubmitted { profile7ResidualSubmitted = false }
        #if os(macOS)
        profile7Decoder.reset()
        #endif
        if activeObjectOutput != .channels { activeObjectOutput = .channels }
        videoGeneration = UUID()
        decodedPending = false
        decodedQueuedUntil = []
        decodedReorder = []
        decodedLastPTS = .min
        if hdr10 != nil || sdrConverted || hardwareHDR10Submitted { frameDecoder.reset() }
        sdrConverted = false
        hardwareHDR10Submitted = false
        hardwareDolbyVisionSubmitted = false
        hdr10PlusSupplied = false
        dolbyVisionSupplied = false
        captions = [:]
        caption = nil
        pendingVideo = []
        pendingAudio = []
        audioAnchor = nil
        nativeDolbyCookie = nil
        audioFrames = 0
        videoEnd = target
        audioEnd = target
        eof = false
        seekTarget = target
        lastClock = target
        lastProgress = ProcessInfo.processInfo.systemUptime
        clock.setRate(0, time: time(target))
        if #available(macOS 14.4, iOS 17.4, *) {
            flushingVideo = true
            let generation = videoGeneration
            video.sampleBufferRenderer.flush(removingDisplayedImage: true) { [weak self] in
                Task { @MainActor in
                    guard let self, self.videoGeneration == generation else { return }
                    self.flushingVideo = false
                    self.pump()
                }
            }
        } else {
            video.flushAndRemoveImage()
        }
        audio.flush()
    }

    private func fallBackFromDolbyVision(reason: String) {
        guard dolbyVisionAvailable else { return }
        let wasUsingDolby = isUsingDolbyVision
        dolbyFallbackReason = reason
        dolbyVisionAvailable = false
        if wasUsingDolby { setHDRPictureOutput(.displayHDR) }
    }

    private func fallBackFromProfile7(_ reason: String, to position: Double? = nil) {
        guard profile7Available else { return }
        profile7Available = false
        profile7FallbackReason = reason
        hdrOutput = .displayHDR
        requestSeek(to: position ?? elapsed, audio: seekRequest?.audio)
    }

    private func retryCompressedDolbyVision() {
        separatedDolbyVisionRejected = true
        seek(to: clock.currentTime().seconds)
    }

    private func pump() {
        guard let token = session else { return }
        defer { updatePumpTimer() }
        if ProcessInfo.processInfo.systemUptime - lastProgress > 9, wantsPlay || seeking || reading || duration == 0 {
            if hdrOutput == .displayProfile7, canSeek, !reading, !seeking {
                fallBackFromProfile7("Dual-layer playback timed out. Using HDR10 Base.")
                return
            }
            fail(status == "Seeking…" ? "Seek timed out waiting for media at the requested position."
                : "Playback timed out waiting for media. Check the source drive or try the short preview.")
            return
        }
        guard let link, videoFormat != nil, !seeking, !flushingVideo else { return }
        if let request = seekRequest {
            guard !reading else { return }
            seekRequest = nil
            let target = request.target
            let starting = target == 0 && request.audio == nil && !hasSubmittedMedia
            resetQueues(at: target)
            elapsed = Double(target) / 1_000_000
            activeSeek = request
            let track = request.audio ?? audioTrack
            if let track { updateSpeakerPlan(for: track) }
            let proxy = link.remoteObjectProxy as? StreamProtocol
            let objectOutput = requestedObjectOutput
            let dualLayer = hdrOutput == .displayProfile7 && profile7Available
            proxy?.seek(target, audioIndex: Int32(request.audio?.id ?? -1), objectOutput: objectOutput.rawValue,
                        profile7: dualLayer) { [weak self] success, active, reconstruct in
                Task { @MainActor in
                    guard let self, self.session == token else { return }
                    self.activeSeek = nil
                    guard success else {
                        if self.seekRequest != nil { self.pump(); return }
                        if dualLayer {
                            let reason = "Couldn’t seek for dual-layer playback. Using HDR10 Base."
                            if starting, let track, track.id == self.defaultAudioID, let file = self.sourceFile {
                                self.restartAfterHelperFailure(file: file, resume: nil, pictureFailure: reason)
                            } else {
                                self.profile7Available = false
                                self.profile7FallbackReason = reason
                                self.hdrOutput = .displayHDR
                                self.requestSeek(to: Double(target) / 1_000_000, audio: request.audio)
                            }
                            return
                        }
                        if objectOutput != .channels, let track {
                            let reason = "Couldn’t seek for object audio. Retrying with channel PCM."
                            if starting, track.id == self.defaultAudioID, let file = self.sourceFile {
                                self.restartInChannelPCM(file: file, track: track, output: objectOutput, resume: nil, reason: reason)
                            } else {
                                self.objectFailures[objectOutput, default: [:]][track.id] = reason
                                self.requestSeek(to: Double(target) / 1_000_000, audio: request.audio)
                            }
                            return
                        }
                        self.fail(request.audio == nil ? "The MKV seek index couldn’t locate that position."
                                  : "Couldn’t switch audio at this position. Reopen the movie to restore the default track.")
                        return
                    }
                    if objectOutput != .channels, !active, let track {
                        self.objectFailures[objectOutput, default: [:]][track.id] = objectOutput == .nativeDolby
                            ? "The native Dolby handoff couldn’t start. Using channel PCM."
                            : "The object renderer couldn’t start. Using channel PCM."
                    }
                    if let track, !self.configureAudio(track, objectOutput: active ? objectOutput : .channels) {
                        self.fail("The system couldn’t open the selected audio layout.")
                        return
                    }
                    self.lastProgress = ProcessInfo.processInfo.systemUptime
                    if dualLayer && !reconstruct && self.hdrOutput == .displayProfile7 {
                        self.profile7Available = false
                        self.profile7FallbackReason = "The reader couldn’t start dual-layer playback. Using HDR10 Base."
                        self.hdrOutput = .displayHDR
                    }
                    self.synchronizeSpeakerOutput()
                    self.pump()
                }
            }
            return
        }

        if videoFailed, hdrOutput == .displayProfile7, audio.status != .failed, canSeek {
            fallBackFromProfile7("The system renderer rejected the reconstructed picture. Using HDR10 Base.")
            return
        }
        if videoFailed, !isIncomplete, isUsingDolbyVision, audio.status != .failed {
            if case .dolbyVision = decoderOutput {
                retryCompressedDolbyVision()
            } else {
                fallBackFromDolbyVision(reason: "System renderer rejected Dolby Vision")
            }
            return
        }
        if videoFailed, !isIncomplete, hdr10PlusSupplied, !hdr10PlusFallback, audio.status != .failed {
            hdr10PlusFallback = true
            seek(to: clock.currentTime().seconds)
            return
        }
        if videoNeedsFlush, audio.status != .failed {
            let now = ProcessInfo.processInfo.systemUptime
            let position = clock.currentTime().seconds
            guard canSeek, position.isFinite, position <= seekLimit, now - lastVideoRecovery > 2 else {
                fail("The system couldn’t resume video decoding. Retry playback from the beginning.")
                return
            }
            lastVideoRecovery = now
            seek(to: position)
            return
        }
        if audio.status == .failed, renderingObjectOutput == .nativeDolby {
            recoverNativeDolby("The system rejected the compressed Dolby audio.")
            return
        }
        guard !videoFailed, audio.status != .failed else {
            fail("A system renderer stopped. Try the short preview for this file.")
            return
        }
        if isConvertingToSDR, let hdr10, hdr10.reorderFrames > Self.decodedQueueLimit - 2 {
            fail("This HDR10 track needs more frame reordering than the SDR playback path supports.")
            return
        }

        let now = clock.currentTime().seconds
        guard now.isFinite, abs(now) < 172_800 else { fail("Playback clock became invalid."); return }
        let micros = Int64(now * 1_000_000)
        updateCaption(at: micros)
        if micros > lastClock + 80_000 {
            elapsed = min(duration, max(0, now))
            lastClock = micros
            lastProgress = ProcessInfo.processInfo.systemUptime
        }
        let readAhead = resources.readAhead(rebuffers: rebuffers)
        let presentationLimit = micros + readAhead + 500_000
        guard fillAudio(until: presentationLimit) else {
            if renderingObjectOutput == .nativeDolby {
                recoverNativeDolby("The original Dolby audio couldn’t be prepared for the system renderer.")
            } else {
                fail("The helper returned an audio sample the system couldn’t render.")
            }
            return
        }
        guard fillVideo(at: micros, until: presentationLimit) else {
            fail("The helper returned a video sample the system couldn’t render.")
            return
        }
        if !hasSubmittedMedia, videoEnd > seekTarget, audioEnd > seekTarget {
            hasSubmittedMedia = true
        }
        if eof, pendingVideo.isEmpty, pendingAudio.isEmpty, !decodedPending, decodedReorder.isEmpty,
           micros >= max(videoEnd, audioEnd) - 30_000 {
            clock.rate = 0
            wantsPlay = false
            elapsed = isIncomplete ? min(duration, Double(max(videoEnd, audioEnd)) / 1_000_000) : duration
            status = isIncomplete ? Self.partialEnd : "Finished"
            return
        }
        let videoLead: Int64 = decoderOutput == nil ? 100_000 : 20_000
        let hasQueuedMedia = audioEnd > micros + 100_000 && videoEnd > micros + videoLead
        let ready = (eof && max(audioEnd, videoEnd) > micros) || canStartClock(hasQueuedMedia: hasQueuedMedia)
        if let start = seekBegan, ready {
            lastSeekDelay = ProcessInfo.processInfo.systemUptime - start
            seekBegan = nil
        }
        if wantsPlay {
            if clock.rate == 0 && ready {
                firstPrerollReady = nil
                clock.rate = 1
                status = "Playing"
            } else if clock.rate > 0 && !eof && min(audioEnd, videoEnd) <= micros {
                clock.rate = 0
                firstPrerollReady = nil
                rebuffers += 1
                status = "Buffering…"
            }
        } else if status != "Paused" { status = "Paused" }

        guard !reading, !eof, wantsPlay || videoEnd <= seekTarget || audioEnd <= seekTarget,
              min(videoEnd, audioEnd) < micros + readAhead,
              pendingVideo.count + pendingAudio.count < 36 else { return }
        let bytes = pendingVideo.reduce(0) { $0 + $1.size } + pendingAudio.reduce(0) { $0 + $1.size }
        let belowMinimum = min(videoEnd, audioEnd) < micros + 250_000
        guard bytes <= resources.pendingByteLimit(bufferBelowMinimum: belowMinimum) else { return }
        reading = true
        let proxy = link.remoteObjectProxy as? StreamProtocol
        proxy?.read { [weak self] payload, eof, hdr10PlusSeen, dolbyRejected, error in
            Task { @MainActor in
                guard let self, self.session == token else { return }
                self.reading = false
                if self.seekRequest != nil { self.pump(); return }
                guard let payload, let packets = StreamPacket.decode(payload), !packets.isEmpty || eof else {
                    if error == StreamReadFailure.nativeDolby.rawValue {
                        self.recoverNativeDolby("This Dolby packet layout couldn’t be handed to the system renderer.")
                        return
                    }
                    if error >= StreamReadFailure.objects.rawValue {
                        self.recoverObjectAudio(error)
                        return
                    }
                    self.fail(error == StreamReadFailure.audio.rawValue ? "The selected audio track couldn’t be decoded."
                        : self.isIncomplete ? "Playback stopped while reading the incomplete MKV."
                        : "The selected MKV couldn’t be read further.")
                    return
                }
                if dolbyRejected {
                    let wasUsingDolby = self.isUsingDolbyVision
                    if wasUsingDolby && self.isIncomplete {
                        self.fail("Dolby Vision playback stopped because this incomplete MKV couldn’t be repositioned.")
                        return
                    }
                    self.fallBackFromDolbyVision(reason: "Dolby Vision metadata failed validation")
                    if wasUsingDolby { return }
                }
                self.eof = eof
                if hdr10PlusSeen && self.hdr10 != nil && !self.hdr10PlusSeen {
                    let wasDecodingHDR10 = self.usesHardwareHDR10
                    self.hdr10PlusSeen = true
                    if wasDecodingHDR10, !self.usesHardwareHDR10 {
                        // Keep dynamic metadata in the compressed renderer path, including the first detected frame.
                        self.seek(to: self.clock.currentTime().seconds)
                        return
                    }
                }
                self.pendingVideo.append(contentsOf: packets.filter { $0.kind == 1 })
                self.pendingAudio.append(contentsOf: packets.filter { $0.kind == 2 || $0.kind == 5 })
                self.addCaptions(packets)
                self.pump()
            }
        }
    }

    private func canStartClock(hasQueuedMedia: Bool) -> Bool {
        guard hasQueuedMedia else { firstPrerollReady = nil; return false }
        guard clock.rate == 0, wantsPlay, decoderOutput == nil else { return true }
        if videoQueue.hasSufficientMediaDataForReliablePlaybackStart { return true }
        let now = ProcessInfo.processInfo.systemUptime
        let start = firstPrerollReady ?? now
        firstPrerollReady = start
        // Some output routes never signal preroll while paused. Keep that wait bounded.
        return now - start >= 0.15
    }

    private static func safeText(_ source: String) -> String? {
        let normalized = source.replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
        let scalars = normalized.unicodeScalars.filter { scalar in
            if scalar == "\n" || (0x200C...0x200D).contains(scalar.value) { return true }
            switch scalar.properties.generalCategory {
            case .control, .format, .lineSeparator, .paragraphSeparator: return false
            default: return true
            }
        }
        let text = String(String.UnicodeScalarView(scalars)).split(separator: "\n").prefix(4)
            .joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty ? nil : text
    }

    private func addCaptions(_ packets: [StreamPacket]) {
        for packet in packets where packet.kind == 3 && packet.pts + packet.duration > lastClock {
            let id = Int(packet.streamIndex)
            guard subtitles.contains(where: { $0.id == id }),
                  let source = String(data: packet.bytes, encoding: .utf8),
                  let text = Self.safeText(source) else { continue }
            var cues = captions[id, default: []].filter { $0.end > lastClock }
            cues.append(Caption(start: packet.pts, end: packet.pts + packet.duration, text: text))
            cues.sort { $0.start < $1.start }
            captions[id] = Array(cues.prefix(8))
        }
    }

    private func updateCaption(at time: Int64) {
        let active = captions[subtitleID]?.last { $0.start <= time && time < $0.end }
        if caption != active?.text { caption = active?.text }
    }

    private var videoQueue: AVQueuedSampleBufferRendering {
        if #available(macOS 14.4, iOS 17.4, *) { return video.sampleBufferRenderer }
        return video
    }

    private var videoReady: Bool { videoQueue.isReadyForMoreMediaData }

    private func requestVideoWakeup() {
        guard !waitingForVideoRenderer else { return }
        waitingForVideoRenderer = true
        let generation = videoGeneration
        videoQueue.requestMediaDataWhenReady(on: .main) { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.videoGeneration == generation, self.waitingForVideoRenderer else { return }
                self.stopVideoWakeup()
                self.pump()
            }
        }
    }

    private func stopVideoWakeup() {
        guard waitingForVideoRenderer else { return }
        waitingForVideoRenderer = false
        videoQueue.stopRequestingMediaData()
    }

    private var videoNeedsFlush: Bool {
        if #available(macOS 14.4, iOS 17.4, *) { return video.sampleBufferRenderer.requiresFlushToResumeDecoding }
        return video.requiresFlushToResumeDecoding
    }

    private var videoFailed: Bool {
        if #available(macOS 14.4, iOS 17.4, *) { return video.sampleBufferRenderer.status == .failed }
        return video.status == .failed
    }

    private func enqueueVideo(_ sample: CMSampleBuffer) {
        if #available(macOS 14.4, iOS 17.4, *) {
            video.sampleBufferRenderer.enqueue(sample)
        } else {
            video.enqueue(sample)
        }
    }

    private func dolbyTrailer(for packet: StreamPacket) -> Data? {
        guard isUsingDolbyVision, let rpu = packet.dolbyRPU,
              UInt64(rpu.count) < (UInt64(1) << (hevcLengthBytes * 8)) else { return nil }
        var trailer = Data((0..<hevcLengthBytes).reversed().map { UInt8(truncatingIfNeeded: rpu.count >> (8 * $0)) })
        trailer.append(rpu)
        return trailer
    }

    private func fillVideo(at now: Int64, until limit: Int64) -> Bool {
        guard let videoFormat = isUsingDolbyVision ? dolbyVideoFormat : videoFormat else { return false }
        let decodeOutput = decoderOutput
        if let decodeOutput {
            let reorderDepth = hdr10?.reorderFrames ?? 0
            decodedQueuedUntil.removeAll { $0 <= now }
            let draining = eof && pendingVideo.isEmpty && !decodedPending
            while videoReady, !decodedReorder.isEmpty, draining || decodedReorder.count > reorderDepth {
                let frame = decodedReorder.removeFirst()
                guard frame.pts >= decodedLastPTS else { continue }
                enqueueVideo(frame.sample)
                decodedLastPTS = frame.pts
                decodedQueuedUntil.append(frame.end)
                videoEnd = max(videoEnd, frame.end)
                switch decodeOutput {
                case .sdr:
                    if !sdrConverted { sdrConverted = true }
                    if let check = checkSDRSample { checkSDRSample = nil; check(frame.sample) }
                case .hdr10:
                    if !hardwareHDR10Submitted { hardwareHDR10Submitted = true }
                    if let check = checkHDR10Sample { checkHDR10Sample = nil; check(frame.sample) }
                case .profile7:
                    if frame.profile7Residual, !profile7ResidualSubmitted { profile7ResidualSubmitted = true }
                    checkProfile7Sample?(frame.sample)
                case .dolbyVision:
                    if frame.carriesDolbyRPU {
                        if !hardwareDolbyVisionSubmitted { hardwareDolbyVisionSubmitted = true }
                        if !dolbyVisionSupplied { dolbyVisionSupplied = true }
                        if let check = checkDolbyVisionSample { checkDolbyVisionSample = nil; check(frame.sample) }
                    }
                }
            }
            let size = CMVideoFormatDescriptionGetDimensions(videoFormat)
            let budget = resources.sdrFrameLimit(pixels: Int(size.width) * Int(size.height), reorderDepth: reorderDepth)
            // 10-bit bi-planar surfaces use twice the storage of the SDR surfaces.
            let capacity: Int
            switch decodeOutput {
            case .sdr: capacity = budget
            case .hdr10, .dolbyVision, .profile7: capacity = min(budget, max(6, reorderDepth + 2))
            }
            guard !decodedPending, decodedQueuedUntil.count + decodedReorder.count < capacity else { return true }
        }
        while (videoReady || decodeOutput != nil), let packet = pendingVideo.first, packet.pts <= limit {
            pendingVideo.removeFirst()
            let trailer = dolbyTrailer(for: packet)
            guard let sample = makeBuffer(packet.bytes, format: videoFormat, count: 1,
                pts: time(packet.pts), dts: time(packet.dts), duration: packet.duration == 0 ? .invalid : time(packet.duration),
                size: packet.bytes.count + (trailer?.count ?? 0), trailer: trailer) else { return false }
            var suppliedMetadata = false
            if let array = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true) {
                let dictionary = unsafeBitCast(CFArrayGetValueAtIndex(array, 0), to: CFMutableDictionary.self)
                if !packet.sync { CFDictionarySetValue(dictionary, Unmanaged.passUnretained(kCMSampleAttachmentKey_NotSync).toOpaque(),
                                                       Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()) }
                if packet.pts < seekTarget && decodeOutput == nil { CFDictionarySetValue(dictionary, Unmanaged.passUnretained(kCMSampleAttachmentKey_DoNotDisplay).toOpaque(),
                                                                 Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()) }
                if let metadata = packet.hdr10Plus, hdr10 != nil, decodeOutput == nil, !dolbyVisionSource, !hdr10PlusFallback {
                    let key = Unmanaged.passUnretained(kCMSampleAttachmentKey_HDR10PlusPerFrameData).toOpaque()
                    let value = metadata as CFData
                    CFDictionarySetValue(dictionary, key, Unmanaged.passUnretained(value).toOpaque())
                    suppliedMetadata = true
                }
            }
            if packet.sync, let check = checkVideoSample {
                checkVideoSample = nil
                check(sample)
            }
            if let decodeOutput {
                decodeFrame(sample, packet: packet, output: decodeOutput, carriesDolbyRPU: trailer != nil)
                break
            }
            enqueueVideo(sample)
            if trailer != nil && !dolbyVisionSupplied { dolbyVisionSupplied = true }
            if suppliedMetadata && !hdr10PlusSupplied { hdr10PlusSupplied = true }
            if packet.pts >= seekTarget { videoEnd = max(videoEnd, packet.pts + max(packet.duration, 1)) }
        }
        if decodeOutput == nil, clock.rate > 0, let next = pendingVideo.first, next.pts <= limit, !videoReady {
            requestVideoWakeup()
        }
        return true
    }

    private func decodeFrame(_ sample: CMSampleBuffer, packet: StreamPacket, output: StreamFrameDecoder.Output,
                             carriesDolbyRPU: Bool) {
        decodedPending = true
        let generation = videoGeneration
        let pts = packet.pts
        let end = pts + max(1, packet.duration)
        let completed: (CMSampleBuffer?, Bool) -> Void = { [weak self] decoded, residual in
            Task { @MainActor in
                guard let self, self.videoGeneration == generation, self.session != nil else { return }
                self.decodedPending = false
                if self.seekRequest != nil { self.pump(); return }
                // A random-access HEVC GOP can omit leading pictures before the seek target.
                guard pts >= self.seekTarget else { self.pump(); return }
                guard let decoded else {
                    if case .profile7 = output, self.canSeek {
                        self.fallBackFromProfile7("The layer pair could not be reconstructed. Using HDR10 Base.")
                    } else if case .dolbyVision = output, self.canSeek {
                        self.retryCompressedDolbyVision()
                    } else if case .hdr10 = output, self.canSeek {
                        self.hardwareHDR10Rejected = true
                        self.seek(to: self.clock.currentTime().seconds)
                    } else {
                        self.fail("The system couldn’t convert this HDR10 track to SDR. Try an SDR copy.")
                    }
                    return
                }
                let frame = DecodedFrame(sample: decoded, pts: pts, end: end,
                                         carriesDolbyRPU: carriesDolbyRPU, profile7Residual: residual)
                let position = self.decodedReorder.firstIndex { $0.pts > pts } ?? self.decodedReorder.endIndex
                self.decodedReorder.insert(frame, at: position)
                self.pump()
            }
        }
        #if os(macOS)
        if case .profile7(let hdr) = output {
            guard let enhancementFormat, let payload = packet.enhancement else {
                completed(nil, false)
                return
            }
            profile7Decoder.decode(sample, enhancementFormat: enhancementFormat, payload: payload,
                                   hdr: hdr, reply: completed)
            return
        }
        #endif
        frameDecoder.decode(sample, output: output, carriesDolbyRPU: carriesDolbyRPU) { completed($0, false) }
    }

    private func fillAudio(until limit: Int64) -> Bool {
        if renderingObjectOutput == .nativeDolby { return fillNativeDolby(until: limit) }
        guard let audioFormat else { return false }
        while audio.isReadyForMoreMediaData, let packet = pendingAudio.first, packet.pts <= limit {
            pendingAudio.removeFirst()
            let step = channels * 4, frames = Int(packet.frames)
            guard packet.kind == 2, packet.bytes.count == frames * step else { return false }
            if packet.pts + packet.duration <= seekTarget { continue }
            let skip = min(frames, Int((Double(max(0, seekTarget - packet.pts)) * Double(rate) / 1_000_000).rounded(.up)))
            if skip >= frames { continue }
            let pts = packet.pts + Int64(skip) * 1_000_000 / Int64(rate)
            let expected = (audioAnchor ?? pts) + audioFrames * 1_000_000 / Int64(rate)
            // Matroska can round each packet to milliseconds. Preserve the decoded sample clock.
            if audioAnchor == nil || abs(expected - pts) > 2_000 { audioAnchor = pts; audioFrames = 0 }
            let start = CMTimeAdd(time(audioAnchor ?? pts), CMTime(value: audioFrames, timescale: rate))
            let source = skip == 0 ? packet.bytes : packet.bytes.subdata(in: (skip * step)..<packet.bytes.count)
            guard let sample = makeBuffer(source, format: audioFormat, count: frames - skip,
                pts: start, dts: .invalid, duration: CMTime(value: 1, timescale: rate), size: step) else { return false }
            audio.enqueue(sample)
            if activeObjectOutput != renderingObjectOutput { activeObjectOutput = renderingObjectOutput }
            if let check = checkAudioSample {
                checkAudioSample = nil
                check(sample)
            }
            audioFrames += Int64(frames - skip)
            audioEnd = max(audioEnd, (audioAnchor ?? pts) + audioFrames * 1_000_000 / Int64(rate))
        }
        return true
    }

    private func fillNativeDolby(until limit: Int64) -> Bool {
        guard let track = audioTrack else { return false }
        while audio.isReadyForMoreMediaData, let packet = pendingAudio.first, packet.pts <= limit {
            pendingAudio.removeFirst()
            guard packet.kind == 5, Int(packet.streamIndex) == track.id, packet.bytes.count >= 21,
                  packet.bytes.starts(with: [0, 0, 0]) else { return false }
            if packet.pts + packet.duration <= seekTarget { continue }
            let cookieSize = Int(packet.bytes[3])
            guard cookieSize == 13 || cookieSize == 15,
                  packet.bytes[4..<8].elementsEqual([0x64, 0x65, 0x63, 0x33]),
                  packet.bytes[cookieSize..<cookieSize + 2].elementsEqual([0x0b, 0x77]),
                  packet.bytes.count - cookieSize <= 4096 else { return false }
            let cookie = packet.bytes.prefix(cookieSize)
            if nativeDolbyCookie != cookie {
                guard let format = StreamAudioFormat.nativeDolby(track, cookie: cookie) else { return false }
                nativeDolbyCookie = cookie
                audioFormat = format
            }
            let encoded = Data(packet.bytes.dropFirst(cookieSize))
            guard let audioFormat, let sample = makeBuffer(encoded, format: audioFormat, count: 1,
                pts: time(packet.pts), dts: .invalid, duration: CMTime(value: 1536, timescale: 48_000),
                size: encoded.count) else { return false }
            audio.enqueue(sample)
            if activeObjectOutput != .nativeDolby { activeObjectOutput = .nativeDolby }
            if let check = checkAudioSample {
                checkAudioSample = nil
                check(sample)
            }
            audioEnd = max(audioEnd, packet.pts + packet.duration)
        }
        return true
    }

    private func time(_ value: Int64) -> CMTime {
        value == .min ? .invalid : CMTime(value: value, timescale: 1_000_000)
    }

    private func makeBuffer(_ bytes: Data, format: CMFormatDescription, count: Int,
                            pts: CMTime, dts: CMTime, duration: CMTime, size: Int, trailer: Data? = nil) -> CMSampleBuffer? {
        let length = bytes.count + (trailer?.count ?? 0)
        var block: CMBlockBuffer?
        guard CMBlockBufferCreateWithMemoryBlock(allocator: kCFAllocatorDefault, memoryBlock: nil,
            blockLength: length, blockAllocator: kCFAllocatorDefault, customBlockSource: nil,
            offsetToData: 0, dataLength: length, flags: kCMBlockBufferAssureMemoryNowFlag,
            blockBufferOut: &block) == noErr, let block,
            bytes.withUnsafeBytes({ CMBlockBufferReplaceDataBytes(with: $0.baseAddress!,
                blockBuffer: block, offsetIntoDestination: 0, dataLength: bytes.count) }) == noErr else { return nil }
        if let trailer, trailer.withUnsafeBytes({ CMBlockBufferReplaceDataBytes(with: $0.baseAddress!,
            blockBuffer: block, offsetIntoDestination: bytes.count, dataLength: trailer.count) }) != noErr {
            return nil
        }
        var layout = CMSampleTimingInfo(duration: duration, presentationTimeStamp: pts, decodeTimeStamp: dts)
        var sampleSize = size
        var result: CMSampleBuffer?
        guard CMSampleBufferCreateReady(allocator: kCFAllocatorDefault, dataBuffer: block, formatDescription: format,
            sampleCount: count, sampleTimingEntryCount: 1, sampleTimingArray: &layout,
            sampleSizeEntryCount: 1, sampleSizeArray: &sampleSize, sampleBufferOut: &result) == noErr else { return nil }
        return result
    }

    func readDiagnostics() async -> PlaybackDiagnostics {
        let token = session
        let metrics: PlaybackDiagnostics.Renderer?
        if #available(macOS 14.4, iOS 17.4, *), token != nil,
           let measured = await video.sampleBufferRenderer.videoPerformanceMetrics,
           measured.totalNumberOfFrames > 0 {
            metrics = .init(frames: measured.totalNumberOfFrames, dropped: measured.numberOfDroppedFrames)
        } else {
            metrics = nil
        }
        return PlaybackDiagnostics(rebuffers: rebuffers, lastSeekDelay: lastSeekDelay,
                                   renderer: session == token ? metrics : nil, resources: resources.summary)
    }
}

#if os(macOS)
// Developer checks run only when explicitly requested from the executable.
extension StreamPlayback {
    static func checkMovieDisplay(picture: StreamPictureOutput, position: Double, trackID: Int?,
                                  speakerObjects: Bool = false) async -> Int32 {
        guard #available(macOS 14.4, *) else {
            print("On-screen renderer metrics require macOS 14.4 or later.")
            return 1
        }
        let file = FileHandle.standardInput
        var descriptor = stat()
        guard fstat(file.fileDescriptor, &descriptor) == 0, descriptor.st_mode & S_IFMT == S_IFREG,
              fcntl(file.fileDescriptor, F_GETFL) & O_ACCMODE == O_RDONLY else {
            print("The display check needs a selected local MKV on a read-only descriptor.")
            return 1
        }
        guard let screen = NSScreen.main else { print("Connect and unlock a display for the on-screen check."); return 1 }
        let player = StreamPlayback()
        player.setHDRPictureOutput(picture)
        let window = NSWindow(contentRect: screen.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.setFrame(screen.frame, display: true)
        window.contentView = StreamSurface.Surface(video: player.video, pictureOutput: picture)
        window.orderFrontRegardless()
        player.open(file, muted: true)
        defer { player.close(); window.close() }

        for _ in 0..<100 {
            if player.canSeek || !player.isOpen { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        if player.profile7Base && picture != .displayHDR && picture != .displayProfile7 {
            print("The Profile 7 source can be tested with the hdr10 mode.")
            return 1
        }
        guard player.canSeek, player.seekLimit > position + 11.5 else {
            print("The MKV could not provide a full display test segment at that position. \(player.status)")
            return 1
        }
        let track = trackID.flatMap { id in player.audioTracks.first { $0.id == id } }
        guard trackID == nil || track != nil else { print("The requested audio track is unavailable."); return 1 }
        if speakerObjects {
            guard player.speakerObjectsAvailable, track?.supportsSpeakerObjects == true else {
                print("The selected track cannot use speaker object rendering.")
                return 1
            }
            player.usesBuiltInSpeakers = true
        }
        player.requestSeek(to: position, audio: track)
        for _ in 0..<100 {
            if player.elapsed >= position + 1 || !player.isOpen { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.isOpen, player.elapsed >= position + 1 else {
            print("Playback did not reach the test segment. \(player.status)")
            return 1
        }
        guard window.occlusionState.contains(.visible) else {
            print("The test window is obscured. Run the check with an unlocked desktop visible.")
            return 1
        }
        guard let initial = await player.video.sampleBufferRenderer.videoPerformanceMetrics else {
            print("macOS did not report renderer metrics at the start of the test segment.")
            return 1
        }
        let start = player.elapsed
        let rebuffers = player.rebuffers
        try? await Task.sleep(for: .seconds(10))
        guard let final = await player.video.sampleBufferRenderer.videoPerformanceMetrics,
              window.occlusionState.contains(.visible) else { print("The display check lost its visible window."); return 1 }
        let frames = final.totalNumberOfFrames - initial.totalNumberOfFrames
        let drops = final.numberOfDroppedFrames - initial.numberOfDroppedFrames
        let stalls = player.rebuffers - rebuffers
        let formatConfirmed: Bool
        switch picture {
        case .standardSource: formatConfirmed = player.hdr10 == nil && player.hasSubmittedMedia
        case .displayDolbyVision: formatConfirmed = player.dolbyVisionSupplied
        case .displayProfile7: formatConfirmed = player.profile7ResidualSubmitted
        case .displayHDR: formatConfirmed = player.hardwareHDR10Submitted
        case .toneMapToSDR: formatConfirmed = player.sdrConverted
        }
        print("On-screen \(picture): \(frames) frames, \(drops) drops, \(stalls) rebuffers. Requested path delivered: \(formatConfirmed). Separate Dolby Vision decode: \(player.hardwareDolbyVisionSubmitted).")
        if speakerObjects {
            print("Speaker object rendering stayed active:", player.activeObjectOutput == .speakers, player.speakerObjectsReason ?? "")
        }
        return player.isOpen && player.hdrOutput == picture && formatConfirmed && player.elapsed >= start + 9
            && (!speakerObjects || player.activeObjectOutput == .speakers) && frames >= 100 && drops == 0 && stalls == 0 ? 0 : 1
    }

    static func checkSpeakerPlayback(position: Double, trackID: Int) async -> Int32 {
        let file = FileHandle.standardInput
        var descriptor = stat()
        guard fstat(file.fileDescriptor, &descriptor) == 0, descriptor.st_mode & S_IFMT == S_IFREG,
              fcntl(file.fileDescriptor, F_GETFL) & O_ACCMODE == O_RDONLY else { return 2 }
        let player = StreamPlayback()
        player.setHDRPictureOutput(.displayHDR)
        player.open(file, muted: true)
        defer { player.close() }

        func wait(_ predicate: () -> Bool) async -> Bool {
            for _ in 0..<70 {
                if !player.isOpen { return false }
                if predicate() { return true }
                try? await Task.sleep(for: .milliseconds(100))
            }
            return false
        }

        guard await wait({ player.canSeek }), player.speakerObjectsAvailable,
              let track = player.audioTracks.first(where: { $0.id == trackID && $0.supportsSpeakerObjects }),
              player.seekLimit > position + 7 else {
            print("Speaker object fixture or decoder unavailable.")
            return 1
        }
        player.usesBuiltInSpeakers = true
        var samplesHaveStereo = false
        func measure(_ sample: CMSampleBuffer) {
            guard let description = CMSampleBufferGetFormatDescription(sample),
                  let format = CMAudioFormatDescriptionGetStreamBasicDescription(description),
                  format.pointee.mChannelsPerFrame == 2,
                  format.pointee.mFormatFlags & kAudioFormatFlagIsFloat != 0,
                  let data = CMSampleBufferGetDataBuffer(sample),
                  let bytes = try? Self.copySpeakerSample(data) else { return }
            samplesHaveStereo = bytes.withUnsafeBytes { (data: UnsafeRawBufferPointer) in
                let samples = data.bindMemory(to: Float.self)
                return samples.allSatisfy({ $0.isFinite }) && stride(from: 0, to: samples.count - 1, by: 2).contains {
                    abs(samples[$0] - samples[$0 + 1]) > 0.000_001
                }
            }
            if !samplesHaveStereo { player.checkAudioSample = measure }
        }
        for target in [position, position + 4, position + 1] {
            samplesHaveStereo = false
            player.checkAudioSample = measure
            player.requestSeek(to: target, audio: track)
            guard await wait({ player.activeObjectOutput == .speakers && samplesHaveStereo && player.elapsed >= target + 0.55 }) else {
                print("Speaker audio could not be verified at", target, player.status, player.speakerObjectsReason ?? "")
                return 1
            }
            print("Rendered distinct Float32 stereo and advanced the A/V clock at", target, "s.")
        }
        samplesHaveStereo = false
        player.checkAudioSample = measure
        player.updateSpeakerOutput(isBuiltIn: false, isStereoBluetooth: true)
        guard await wait({ player.activeObjectOutput == .headphones && samplesHaveStereo &&
                           player.channels == 2 && player.status == "Playing" }) else {
            print("Bluetooth did not default to Fixed headphone objects.", player.speakerObjectsReason ?? "")
            return 1
        }
        player.setHeadphoneObjects(false)
        guard await wait({ player.activeObjectOutput == .channels && player.channels == track.channels && player.status == "Playing" }) else {
            print("Disabling Fixed headphone objects did not restore channel PCM.")
            return 1
        }
        player.checkAudioSample = nil
        player.updateSpeakerOutput(isBuiltIn: true)
        guard await wait({ player.activeObjectOutput == .speakers && player.status == "Playing" }) else {
            print("Object rendering did not resume automatically on the built-in speaker route.")
            return 1
        }
        player.updateSpeakerOutput(isBuiltIn: false, isStereoBluetooth: true)
        guard await wait({ !player.headphoneObjectsEnabled && player.activeObjectOutput == .channels &&
                           player.channels == track.channels && player.status == "Playing" }) else {
            print("The manual headphone PCM override did not survive a route change.")
            return 1
        }
        player.setHeadphoneObjects(true)
        guard await wait({ player.activeObjectOutput == .headphones && player.status == "Playing" }) else {
            print("Fixed headphone objects did not resume after clearing the override.")
            return 1
        }
        player.updateSpeakerOutput(isBuiltIn: true)
        guard await wait({ player.activeObjectOutput == .speakers && player.status == "Playing" }) else {
            print("Speaker objects did not resume after the Bluetooth mode check.")
            return 1
        }
        player.setSpeakerObjects(false)
        player.updateSpeakerOutput(isBuiltIn: false)
        player.updateSpeakerOutput(isBuiltIn: true)
        guard await wait({ player.activeObjectOutput == .channels && player.channels == track.channels && player.status == "Playing" }) else {
            print("The manual channel PCM override did not survive a route change.")
            return 1
        }
        print("Verified automatic Fixed headphone objects, route switches, and session PCM overrides.")
        return 0
    }

    private static func copySpeakerSample(_ buffer: CMBlockBuffer) throws -> Data {
        let count = CMBlockBufferGetDataLength(buffer)
        guard count >= 8, count <= 16_384, count % 8 == 0 else { throw CocoaError(.fileReadCorruptFile) }
        var data = Data(count: count)
        let result = data.withUnsafeMutableBytes {
            CMBlockBufferCopyDataBytes(buffer, atOffset: 0, dataLength: count, destination: $0.baseAddress!)
        }
        guard result == noErr else { throw CocoaError(.fileReadCorruptFile) }
        return data
    }

    static func checkCadence(expected: StreamFrameRate) async -> Int32 {
        // Exercise system decoder selection without an advertised hardware decoder.
        let player = StreamPlayback(hardware: .init(h264: false, hevc: false))
        var firstTimestamp: CMTime?
        var nextTimestamp: CMTime?
        player.checkVideoSample = { sample in
            firstTimestamp = CMSampleBufferGetPresentationTimeStamp(sample)
            player.checkVideoSample = { following in
                nextTimestamp = CMSampleBufferGetPresentationTimeStamp(following)
            }
        }
        player.open(.standardInput, muted: true)
        defer { player.close() }
        for _ in 0..<80 {
            if !player.isOpen || (player.elapsed > 1.3 && nextTimestamp != nil) { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.isOpen, player.hasSubmittedMedia, let actual = player.sourceFrameRate?.nominalFPS,
              let target = expected.nominalFPS, abs(actual - target) < 0.001,
              let firstTimestamp, let nextTimestamp,
              abs(CMTimeSubtract(nextTimestamp, firstTimestamp).seconds - 30 / target) < 0.002 else {
            print("Source video timing did not reach the renderer. \(player.status)")
            return 1
        }
        print("Preserved \(expected.numerator)/\(expected.denominator) fps signaling and keyframe timestamps.")
        return 0
    }

    static func checkProfile7Playback() async -> Int32 {
        let player = StreamPlayback()
        player.setHDRPictureOutput(.displayProfile7)
        player.open(.standardInput, muted: true)
        defer { player.close() }

        func wait(maxSamples: Int = 140, until condition: () -> Bool) async -> Bool {
            for _ in 0..<maxSamples {
                if !player.isOpen || player.profile7FallbackReason != nil { return false }
                if condition() { return true }
                try? await Task.sleep(for: .milliseconds(100))
            }
            return false
        }
        guard await wait(until: { player.profile7ResidualSubmitted && player.elapsed > 0.5 }),
              let fps = player.sourceFrameRate?.nominalFPS, player.seekLimit > 30 else {
            print("Profile 7 start failed. \(player.status) \(player.profile7FallbackReason ?? "-")")
            return 1
        }

        for fraction in [0.0, 0.55, 0.86] {
            let position = (player.seekLimit * fraction).rounded(.down)
            var frames = 0
            var missingMetadata = 0
            let stalls = player.rebuffers
            player.checkProfile7Sample = { sample in
                frames += 1
                guard let image = CMSampleBufferGetImageBuffer(sample),
                      CVPixelBufferGetPixelFormatType(image) == kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange,
                      StreamFrameDecoder.Output.hasDolbyRPU(image),
                      CVBufferCopyAttachment(image, "DolbyCompatibilityID" as CFString, nil) as? String == "1" else {
                    missingMetadata += 1
                    return
                }
            }
            if fraction > 0 { player.seek(to: position) }
            let elapsed = player.elapsed
            guard await wait(until: { player.elapsed > max(position, elapsed) + 6 }),
                  player.profile7ResidualSubmitted, player.hdrOutput == .displayProfile7,
                  missingMetadata == 0, frames >= Int(fps * 5), player.rebuffers == stalls else {
                print("Profile 7 did not sustain reconstruction at \(position). Frames \(frames), missing metadata \(missingMetadata), rebuffers \(player.rebuffers - stalls). \(player.status) \(player.profile7FallbackReason ?? "-")")
                return 1
            }
            print("Profile 7 at \(position)s: \(frames) reconstructed PQ frames with display metadata, source \(fps) fps, no rebuffers.")
        }
        return 0
    }

    // A bounded, muted startup check. stdin is a read-only regular file.
    static func checkMovieStart() async -> Int32 {
        let player = StreamPlayback()
        player.setHDRPictureOutput(.displayHDR)
        var videoQueued = false
        var audioQueued = false
        player.checkVideoSample = { _ in videoQueued = true }
        player.checkAudioSample = { _ in audioQueued = true }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        for _ in 0..<100 {
            if player.session == nil || player.elapsed >= 1 && videoQueued && audioQueued { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.session != nil, player.elapsed >= 1, videoQueued, audioQueued, player.hasSubmittedMedia, !player.videoFailed,
              let format = player.videoFormat, let codec = player.videoCodec, let audio = player.audioTrack else {
            print("Movie startup check failed. \(player.status)")
            return 1
        }
        let size = CMVideoFormatDescriptionGetDimensions(format)
        let picture = player.profile7Base ? "Dolby Vision Profile 7 source → HDR10 Base"
            : player.dolbyVisionSource ? "Dolby Vision source"
            : player.hdr10PlusSeen ? "HDR10+ source" : player.hdr10 != nil ? "HDR10 source" : "No HDR identified at startup"
        print("Muted playback advanced \(player.elapsed.formatted(.number.precision(.fractionLength(2)))) s.")
        print("\(codec.rawValue) \(size.width) × \(size.height) · \(picture)")
        let delivery = player.activeObjectOutput == .channels ? audio.pcmDescription : player.activeObjectOutput.title
        print("\(audio.formatGuide.name) → \(delivery)")
        return 0
    }

    static func checkRecovery() async -> Int32 {
        let player = StreamPlayback()
        let invalid = Pipe()
        player.open(invalid.fileHandleForReading, muted: true)
        defer { player.close() }
        for _ in 0..<50 {
            if !player.isOpen { break }
            try? await Task.sleep(for: .milliseconds(50))
        }
        guard !player.isOpen else { print("The streaming helper accepted an invalid descriptor."); return 1 }
        player.open(.standardInput, muted: true)
        for _ in 0..<100 {
            if !player.isOpen || player.elapsed > 0.35 { break }
            try? await Task.sleep(for: .milliseconds(50))
        }
        guard player.canSeek, player.elapsed > 0.35 else { print(player.status); return 1 }
        let target = player.duration - 6
        for seconds in [1, target / 2, target - 4] { player.seek(to: seconds) }
        player.seek(by: 1)
        player.seek(by: 3)
        for _ in 0..<120 {
            if !player.isOpen || (player.elapsed > target + 0.25 && player.lastSeekDelay != nil) { break }
            try? await Task.sleep(for: .milliseconds(50))
        }
        guard player.isOpen, player.status == "Playing", player.elapsed > target + 0.25,
              player.elapsed < target + 3, let delay = player.lastSeekDelay else {
            print("Playback didn’t resume at the latest seek. \(player.status)")
            return 1
        }
        print("Invalid input left the player reusable. Five rapid absolute and relative seeks resumed at the last target after \(delay.formatted(.number.precision(.fractionLength(2)))) s.")
        return 0
    }

    static func checkIncompleteMovie(expectEnd: Bool) async -> Int32 {
        let player = StreamPlayback()
        player.setHDRPictureOutput(.displayHDR)
        var videoQueued = false, audioQueued = false
        player.checkVideoSample = { _ in videoQueued = true }
        player.checkAudioSample = { _ in audioQueued = true }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        for _ in 0..<60 {
            if !player.isOpen || player.elapsed >= 0.5 { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.isOpen, player.isIncomplete, player.canControl, player.canSeek,
              player.seekLimit < player.duration, player.elapsed >= 0.5, videoQueued, audioQueued else {
            print("Incomplete MKV could not start with a seekable range. \(player.status) Limit \(player.seekLimit).")
            return 1
        }
        player.toggle()
        guard player.clock.rate == 0, player.status == "Paused" else { return 1 }
        player.toggle()
        let fractions = expectEnd ? [0.5, 0.1, 0.85] : [0.5, 0.1, 0.9, 0.5, 0.99]
        for fraction in fractions {
            let target = player.seekLimit * fraction
            player.seek(to: target)
            for _ in 0..<60 {
                if !player.isOpen || (player.status == "Playing" && player.elapsed > target + 0.2 && player.elapsed < target + 2) { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.isOpen, player.status == "Playing", player.elapsed > target + 0.2, player.elapsed < target + 2 else {
                print("Incomplete MKV could not resume after seeking to \(target) s. \(player.status)")
                return 1
            }
        }

        if expectEnd {
            for _ in 0..<80 {
                if !player.isOpen || player.status == Self.partialEnd { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.status == Self.partialEnd, !player.canControl, player.canSeek, player.elapsed < player.duration else {
                print("Incomplete MKV did not stop at the end of its available footage. \(player.status)")
                return 1
            }
        }
        if !expectEnd, let hdr = player.hdr10 {
            let position = player.elapsed
            player.setHDRPictureOutput(.toneMapToSDR)
            for _ in 0..<80 {
                if !player.isOpen || (player.sdrConverted && player.elapsed > position + 0.25) { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.isOpen, player.sdrConverted, player.elapsed > position + 0.25 else {
                print("The tone-mapped picture did not resume. \(player.status)")
                return 1
            }
            let resume = player.elapsed
            player.setHDRPictureOutput(.displayHDR)
            for _ in 0..<80 {
                if !player.isOpen || (!player.sdrConverted && player.elapsed > resume + 0.25) { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.isOpen, !player.sdrConverted, player.elapsed > resume + 0.25 else {
                print("The HDR picture did not resume. \(player.status)")
                return 1
            }
            print("HDR10 source range: \(hdr.fullRange ? "full" : "limited"). Mastering metadata: \(hdr.mastering != nil). Light-level metadata: \(hdr.lightLevels != nil). Both picture modes resumed.")
        }
        let audio = player.audioTrack.map { "\($0.codec.rawValue) \($0.layoutName)" } ?? "Unknown audio"
        print("Incomplete MKV played \(player.videoCodec?.rawValue ?? "unknown video") and \(audio). Seekable through \(player.seekLimit) s. Forward and backward seeks passed.")
        if expectEnd { print(player.status) }
        return 0
    }

    static func checkDolbyVision(expectFallback: Bool) async -> Int32 {
        let player = StreamPlayback()
        var probe: HDRFrameCheck?
        var displayedDolby: HDRFrameCheck.PixelReading?
        var mapped: HDRFrameCheck.PixelReading?
        func wait(_ ready: () -> Bool) async -> Bool {
            for _ in 0..<80 {
                if player.session == nil { return false }
                if ready() { return true }
                try? await Task.sleep(for: .milliseconds(100))
            }
            return false
        }
        let native: Bool
        if #available(macOS 27, iOS 27, *) { native = !expectFallback } else { native = false }
        player.setHDRPictureOutput(.displayDolbyVision)
        player.checkVideoSample = { probe = HDRFrameCheck(sample: $0) }
        player.checkDolbyVisionSample = { sample in
            displayedDolby = CMSampleBufferGetImageBuffer(sample).flatMap(HDRFrameCheck.measure)
        }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        guard await wait({ player.elapsed > 0.25 && probe?.result != nil }),
              player.dolbyVisionSource, player.dolbyVisionAvailable == native,
              player.dolbyVisionSupplied == native,
              let first = probe?.result, first.hasDolbyVisionRPU == native,
              first.transfer == kCVImageBufferTransferFunction_SMPTE_ST_2084_PQ as String,
              first.patches.count == 4,
              zip(first.patches, [64, 509, 636, 723]).allSatisfy({ abs(Int($0) - $1) <= 5 }) else {
            print("Dolby Vision path did not deliver the expected decoded frame. \(player.status) \(String(describing: probe?.result))")
            return 1
        }

        if native {
            guard player.hardwareDolbyVisionSubmitted, let displayedDolby, displayedDolby.hasDolbyVisionRPU,
                  displayedDolby.patches == first.patches, displayedDolby.transfer == first.transfer else {
                print("The separate Dolby Vision decode did not hand original PQ patches and source metadata to the renderer.")
                return 1
            }
            print("The renderer received hardware-decoded Profile 8.1 PQ patches with a Dolby Vision RPU attachment.")
            let start = player.elapsed
            probe = nil
            player.checkVideoSample = { probe = HDRFrameCheck(sample: $0) }
            player.setHDRPictureOutput(.displayHDR)
            guard await wait({ player.elapsed > start + 0.3 && probe?.result != nil }),
                  probe?.result?.hasDolbyVisionRPU == false,
                  probe?.result?.patches == first.patches, !player.dolbyVisionSupplied else {
                print("The HDR10 base path failed after switching from Dolby Vision. \(player.status)")
                return 1
            }
            print("The HDR10 base produced the same PQ test patches with no Dolby Vision RPU.")
        } else if expectFallback {
            if #available(macOS 27, *), player.dolbyFallbackReason != "Dolby Vision metadata failed validation" {
                print("The expected Dolby Vision validation failure was not reported.")
                return 1
            }
            print("The invalid RPU was discarded and the signed player continued on the HDR10 base.")
        } else {
            print("This macOS release used the HDR10 base for the Profile 8.1 fixture.")
        }

        player.checkSDRSample = { sample in
            if let image = CMSampleBufferGetImageBuffer(sample) { mapped = HDRFrameCheck.measure(image) }
        }
        let start = player.elapsed
        player.setHDRPictureOutput(.toneMapToSDR)
        guard await wait({ player.elapsed > start + 0.3 && mapped != nil }),
              let mapped, mapped.transfer == kCVImageBufferTransferFunction_ITU_R_709_2 as String,
              !mapped.hasDolbyVisionRPU, mapped.patches.count == 4,
              zip(mapped.patches, [16, 179, 230, 234]).allSatisfy({ abs(Int($0) - $1) <= 5 }) else {
            print("The Profile 8.1 SDR fallback did not produce the expected BT.709 patches. \(player.status)")
            return 1
        }
        player.seek(to: 6)
        guard await wait({ player.elapsed > 6.55 && player.sdrConverted }) else {
            print("Playback did not resume after a seek in SDR. \(player.status)")
            return 1
        }
        print("BT.709 SDR conversion of the HDR10 base passed. Playback resumed after seeking.")
        if native {
            displayedDolby = nil
            player.checkDolbyVisionSample = { sample in
                displayedDolby = CMSampleBufferGetImageBuffer(sample).flatMap(HDRFrameCheck.measure)
            }
            let resume = player.elapsed
            player.setHDRPictureOutput(.displayDolbyVision)
            guard await wait({ player.elapsed > resume + 0.25 && displayedDolby != nil }),
                  displayedDolby?.hasDolbyVisionRPU == true, player.hardwareDolbyVisionSubmitted else {
                print("Returning to Dolby Vision did not restore its source metadata.")
                return 1
            }
            print("Returned to Dolby Vision with its per-frame metadata after switching picture modes.")
        }
        return 0
    }

    static func checkHDR10(expectPlus: Bool, inBand: Bool, shadows: Bool, expectProfile7: Bool) async -> Int32 {
        let player = StreamPlayback()
        var sourceProbe: HDRFrameCheck?
        var sdr: HDRFrameCheck.PixelReading?
        var renderedHDR: CMSampleBuffer?
        if !expectPlus { player.checkHDR10Sample = { renderedHDR = $0 } }
        var dynamic: Data?
        var base: Data?
        let hdrOutput = StreamPictureOutput.resolve(hdr: true, potentialHeadroom: 2, forceSDR: false)
        let sdrOutput = StreamPictureOutput.resolve(hdr: true, potentialHeadroom: 1, forceSDR: false)
        guard hdrOutput == .displayHDR, sdrOutput == .toneMapToSDR,
              StreamPictureOutput.resolve(hdr: true, potentialHeadroom: 2, forceSDR: true) == sdrOutput,
              StreamPictureOutput.resolve(hdr: true, potentialHeadroom: nil, forceSDR: false) == sdrOutput else { return 1 }

        player.setHDRPictureOutput(expectProfile7 ? .displayDolbyVision : hdrOutput)
        player.checkVideoSample = { sample in
            sourceProbe = HDRFrameCheck(sample: sample)
            dynamic = HDRFrameCheck.metadata(sample)
            if expectPlus { base = HDRFrameCheck.sampleBytes(sample) }
        }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        for _ in 0..<80 {
            if player.elapsed > 0.25 || player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        if expectProfile7 {
            guard player.profile7Base, player.dolbyVisionSource, !player.dolbyVisionAvailable,
                  player.canSeek, player.wantsPlay, player.elapsed > 0.25, player.hdrOutput == hdrOutput,
                  player.sourceFrameRate?.nominalFPS == 24 else {
                print("Profile 7 did not start automatically on its HDR10 base. \(player.status)")
                return 1
            }
            print("Profile 7 started automatically on the HDR10 base at the source cadence.")
        }
        let expectedPatches = shadows ? [64, 96, 140, 220] : [64, 509, 636, 723]
        let expectedMastering = Data([
            33, 52, 155, 170, 25, 150, 8, 252,
            138, 72, 57, 8, 61, 19, 64, 66,
            0, 152, 150, 128, 0, 0, 0, 50
        ])
        guard player.elapsed > 0.25, let hdr = player.hdr10,
              hdr.mastering == expectedMastering, hdr.lightLevels == Data([3, 232, 1, 144]),
              let format = player.videoFormat,
              CMFormatDescriptionGetExtension(format, extensionKey: kCMFormatDescriptionExtension_MasteringDisplayColorVolume) as? Data == hdr.mastering,
              CMFormatDescriptionGetExtension(format, extensionKey: kCMFormatDescriptionExtension_ContentLightLevelInfo) as? Data == hdr.lightLevels,
              let source = sourceProbe?.result,
              source.patches.count == 4,
              source.pixelFormat == kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange,
              source.transfer == kCVImageBufferTransferFunction_SMPTE_ST_2084_PQ as String,
              zip(source.patches, expectedPatches).allSatisfy({ abs(Int($0) - $1) <= 5 }) else {
            print("HDR10 decode or static metadata check failed. \(player.status) \(String(describing: sourceProbe?.failure))")
            return 1
        }
        print("Hardware-decoded PQ patches: \(source.patches); mastering metadata and 1000/400 light levels reached Core Media.")

        if expectPlus {
            let expected = Data([
                181, 0, 60, 0, 1, 4, 1, 64, 0, 12, 128, 78,
                32, 39, 16, 19, 136, 3, 157, 7, 24, 153, 32, 20,
                79, 161, 69, 9, 194, 185, 0
            ])
            let staticSEI = Data([0, 0, 0, 9, 0x4e, 1, 144, 4, 3, 232, 1, 144, 0x80])
            guard player.hdr10PlusSeen, player.hdr10PlusSupplied, dynamic == expected,
                  let base, base.range(of: expected) == nil, !inBand || base.starts(with: staticSEI) else {
                print("HDR10+ metadata delivery or preservation check failed.")
                return 1
            }
            print("Exact \(inBand ? "in-band" : "Matroska") HDR10+ T.35 data reached the Core Media sample attachment.")
            if inBand { print("Static SEI stayed in the base stream.") }
        } else {
            guard !player.hdr10PlusSeen, dynamic == nil, player.hardwareHDR10Submitted,
                  let renderedHDR, let image = CMSampleBufferGetImageBuffer(renderedHDR),
                  let reading = HDRFrameCheck.measure(image), reading.pixelFormat == source.pixelFormat,
                  reading.transfer == source.transfer, reading.patches == source.patches, !reading.hasDolbyVisionRPU,
                  !player.dolbyVisionSupplied,
                  CVBufferCopyAttachment(image, kCVImageBufferMasteringDisplayColorVolumeKey, nil) as? Data == hdr.mastering,
                  CVBufferCopyAttachment(image, kCVImageBufferContentLightLevelInfoKey, nil) as? Data == hdr.lightLevels else {
                print("Decoded HDR10 presentation did not preserve the source PQ pixels and static metadata.")
                return 1
            }
            print("Presentation received the same decoded 10-bit PQ patches and static HDR10 metadata.")
        }

        let switchTime = player.elapsed
        player.checkSDRSample = { sample in
            if let image = CMSampleBufferGetImageBuffer(sample) { sdr = HDRFrameCheck.measure(image) }
        }
        player.setHDRPictureOutput(sdrOutput)
        for _ in 0..<80 {
            if (sdr != nil && player.elapsed > switchTime + 0.25) || player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.session != nil, player.sdrConverted, !player.hdr10PlusSupplied, player.elapsed > switchTime + 0.25,
              let mapped = sdr, mapped.pixelFormat == kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
              mapped.transfer == kCVImageBufferTransferFunction_ITU_R_709_2 as String,
              mapped.patches.count == 4, (15...18).contains(mapped.patches[0]),
              (shadows || mapped.patches[1] > source.patches[1] / 4 + 20), mapped.patches[3] <= 240,
              zip(mapped.patches, mapped.patches.dropFirst()).allSatisfy({ $0 < $1 }) else {
            print("Streaming SDR conversion failed. \(player.status) \(String(describing: sdr))")
            print("Time \(player.elapsed), from \(switchTime), clock \(player.clock.currentTime().seconds), seekTarget \(player.seekTarget), v/a ends \(player.videoEnd)/\(player.audioEnd), queued \(player.decodedQueuedUntil), pending \(player.pendingVideo.count)/\(player.pendingAudio.count), video ready \(player.videoReady), sdr pending \(player.decodedPending), reading \(player.reading).")
            return 1
        }
        print("Live output switched to BT.709 SDR. Converted patches queued to the renderer: \(mapped.patches).")

        let target = floor(player.duration - 4)
        player.seek(to: target)
        for _ in 0..<80 {
            if (player.sdrConverted && player.elapsed > target + 0.55) || player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.session != nil, player.sdrConverted, player.elapsed > target + 0.55 else {
            print("Tone-mapped video did not resume after seeking to \(target) seconds. \(player.status) at \(player.elapsed).")
            print("Clock \(player.clock.currentTime().seconds), target \(player.seekTarget), v/a ends \(player.videoEnd)/\(player.audioEnd), reserved \(player.decodedQueuedUntil), pending \(player.pendingVideo.count)/\(player.pendingAudio.count), video ready \(player.videoReady), sdr pending \(player.decodedPending), reading \(player.reading).")
            return 1
        }
        let returnTime = player.elapsed
        player.setHDRPictureOutput(hdrOutput)
        for _ in 0..<80 {
            if player.elapsed > returnTime + 0.45 || player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.session != nil, !player.sdrConverted, player.hdr10PlusSupplied == expectPlus, player.elapsed > returnTime + 0.45 else {
            print("Playback did not resume when switching back to HDR. \(player.status)")
            return 1
        }
        print("Playback resumed after a seek in SDR and after switching back to the native HDR path.")
        return 0
    }

    static func checkLosslessAudio(reference: Bool, corrupt: Bool) async -> Int32 {
        let player = StreamPlayback()
        var pcm: StreamAudioCheck?
        player.checkAudioSample = { pcm = StreamAudioCheck($0) }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        func wait(_ predicate: () -> Bool) async -> Bool {
            for _ in 0..<100 {
                if predicate() { return true }
                if player.session == nil { return false }
                try? await Task.sleep(for: .milliseconds(100))
            }
            return false
        }

        let expected: StreamAudioCodec = reference ? .dtsHDMA : .trueHD
        guard await wait({ player.elapsed > 0.25 && pcm != nil }),
              player.audioTrack?.codec == expected,
              player.audio.allowedAudioSpatializationFormats == .multichannel,
              let first = pcm, first.rate == 48_000, first.channels == (reference ? 8 : 6) else {
            print("The expected multichannel track could not start. \(player.status) \(player.audioTracks)")
            return 1
        }

        if reference {
            guard player.audioTrack?.layout == .surround71WideBack,
                  first.labels == [kAudioChannelLabel_Left, kAudioChannelLabel_Right,
                                   kAudioChannelLabel_Center, kAudioChannelLabel_LFEScreen,
                                   kAudioChannelLabel_RearSurroundLeft, kAudioChannelLabel_RearSurroundRight,
                                   kAudioChannelLabel_LeftCenter, kAudioChannelLabel_RightCenter],
                  first.hash == "a717b77f327e2604b93f65514866dfed8167c62797cf4d79436a1f40f0839ab0" else {
                print("DTS-HD MA did not preserve the reference PCM and speaker order. \(first)")
                return 1
            }
            print("DTS-HD MA 7.1 wide PCM matched the reference SHA-256 and speaker labels.")
        } else {
            guard first.firstSamples == (1...6).map({ Int32($0 * 8_388_608) }),
                  first.frames >= 480, first.tag == kAudioChannelLayoutTag_WAVE_5_1_A else {
                print("TrueHD did not preserve the 5.1 PCM reference samples and layout. \(first)")
                return 1
            }
            print("TrueHD kept all six test channels sample-exact in a coalesced PCM buffer.")
        }

        if corrupt {
            player.seek(to: 8.73)
            guard await wait({ player.session == nil }),
                  player.status == "The selected audio track couldn’t be decoded." else {
                print("Corrupt audio did not fail cleanly. \(player.status)")
                return 1
            }
            print("Corrupt TrueHD stopped playback with an audio decode error.")
            return 0
        }

        let alternate: StreamAudioCodec = reference ? .trueHD : .dts
        guard let next = player.audioTracks.first(where: { $0.codec == alternate }),
              !reference || (next.sourceObjects == .atmos && next.layout == .surround71) else {
            print("The alternate audio track could not be identified. \(player.audioTracks)")
            return 1
        }
        pcm = nil
        player.checkAudioSample = { pcm = StreamAudioCheck($0) }
        let beforeSwitch = player.elapsed
        player.selectAudio(next.id)
        guard await wait({ player.audioTrack?.id == next.id && pcm != nil && player.elapsed > beforeSwitch + 0.3 }),
              pcm?.channels == next.channels, player.audio.allowedAudioSpatializationFormats == .multichannel else {
            print("Playback did not resume after switching to \(alternate.rawValue). \(player.status)")
            return 1
        }
        print("Switched to \(alternate.rawValue) \(next.layoutName) and verified multichannel spatialization eligibility.")
        // Decode again after a random-access seek and after changing back to the original decoder.
        player.seek(to: 7.83)
        guard await wait({ player.elapsed > 8.13 }), player.audioTrack?.id == next.id else {
            print("Playback did not resume after seeking the alternate track. \(player.status)")
            return 1
        }
        guard let original = player.audioTracks.first(where: { $0.codec == expected }) else { return 1 }
        let beforeReturn = player.elapsed
        player.selectAudio(original.id)
        guard await wait({ player.audioTrack?.id == original.id && player.elapsed > beforeReturn + 0.3 }) else {
            print("Playback did not resume after returning to \(expected.rawValue). \(player.status)")
            return 1
        }
        player.seek(to: 9.037)
        guard await wait({ player.elapsed > 9.337 }), player.audioTrack?.id == original.id else {
            print("Playback did not resume after seeking the original track. \(player.status)")
            return 1
        }
        if reference {
            for (codec, rate) in [(StreamAudioCodec.dtsHDHRA, 48_000), (.dtsHDMA, 192_000)] {
                guard let track = player.audioTracks.first(where: { $0.codec == codec && $0.rate == rate }) else {
                    print("Expected a \(rate) Hz \(codec.rawValue) reference.")
                    return 1
                }
                pcm = nil
                player.checkAudioSample = { pcm = StreamAudioCheck($0) }
                let start = player.elapsed
                player.selectAudio(track.id)
                guard await wait({ player.audioTrack?.id == track.id && player.elapsed > start + 0.25 && pcm != nil }),
                      pcm?.rate == rate, pcm?.channels == 6 else {
                    print("Playback did not resume at \(rate) Hz on \(codec.rawValue). \(player.status)")
                    return 1
                }
                print("Verified \(codec.rawValue) 5.1 PCM at \(rate) Hz.")
            }
        }
        print("Both codecs resumed playback after track switches and random-access seeks.")
        return 0
    }

    static func checkCodecs(expectRejection: Bool) async -> Int32 {
        let player = StreamPlayback()
        var decodedFrame = false
        if !expectRejection {
            player.checkVideoSample = { sample in
                guard let format = CMSampleBufferGetFormatDescription(sample) else { return }
                let hardware = [kVTVideoDecoderSpecification_RequireHardwareAcceleratedVideoDecoder: true] as CFDictionary
                var session: VTDecompressionSession?
                guard VTDecompressionSessionCreate(allocator: kCFAllocatorDefault, formatDescription: format,
                        decoderSpecification: hardware, imageBufferAttributes: nil, outputCallback: nil,
                        decompressionSessionOut: &session) == noErr, let session else { return }
                defer { VTDecompressionSessionInvalidate(session) }
                VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [], infoFlagsOut: nil) {
                    status, _, image, _, _ in
                    let valid = status == noErr && (image.map {
                        CVPixelBufferGetWidth($0) == 320 && CVPixelBufferGetHeight($0) >= 180
                    } ?? false)
                    Task { @MainActor in decodedFrame = valid }
                }
                VTDecompressionSessionWaitForAsynchronousFrames(session)
            }
        }
        player.open(.standardInput, muted: true)
        defer { player.close() }

        if expectRejection {
            for _ in 0..<90 {
                if player.session == nil {
                    guard player.duration == 0, player.status.hasPrefix("This video uses unsupported color or HDR signaling") else { return 1 }
                    print("The signed streaming service rejected the unsupported HDR fixture before playback.")
                    return 0
                }
                if player.duration > 0 { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            print("Expected HDR fixture rejection. \(player.status)")
            return 1
        }

        for _ in 0..<80 {
            if player.elapsed > 0.25 || player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.elapsed > 0.25, player.videoCodec == .hevc,
              player.audioTrack?.codec == .ac3, player.channels == 6,
              player.audioTracks.map(\.codec) == [.aac, .ac3, .flac, .eac3] else {
            print("HEVC/default AC-3 did not start. \(player.status) at \(player.elapsed)s. Tracks: \(player.audioTracks)")
            return 1
        }

        guard decodedFrame else {
            print("VideoToolbox did not return a hardware-decoded HEVC frame.")
            return 1
        }
        print("VideoToolbox decoded a 320 × 180 HEVC fixture frame in hardware. Native playback advanced with 5.1 AC-3.")

        let choices: [(StreamAudioCodec, Int, Int)] = [(.aac, 2, 44_100), (.flac, 8, 48_000), (.eac3, 6, 48_000)]
        for (codec, channels, rate) in choices {
            guard let track = player.audioTracks.first(where: { $0.codec == codec }) else { return 1 }
            let start = player.elapsed
            player.selectAudio(track.id)
            for _ in 0..<80 {
                if player.session == nil { break }
                if player.audioTrack?.id == track.id && player.elapsed > start + 0.25 { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.session != nil, player.audioTrack?.id == track.id,
                  player.channels == channels, player.audioTrack?.rate == rate, player.elapsed > start + 0.25 else {
                print("Switch to \(codec.rawValue) failed at \(player.elapsed)s. \(player.status)")
                return 1
            }
            print("Switched to \(track.layoutName) \(codec.rawValue) at \(start)s and resumed playback.")
        }
        guard let subtitle = player.subtitles.first, player.subtitles.count == 1,
              player.chapters.count == 2, player.chapters[0].title == "Opening",
              player.chapters[1].title == "Second scene" else {
            print("Expected embedded subtitles and two named chapters.")
            return 1
        }
        player.selectSubtitle(subtitle.id)
        for _ in 0..<30 {
            if player.caption == "First cue" { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.caption == "First cue" else {
            print("The first subtitle did not reach the caption overlay state.")
            return 1
        }
        let chapter = Double(player.chapters[1].start) / 1_000_000
        player.seek(to: chapter)
        for _ in 0..<60 {
            if player.elapsed > chapter + 0.25 && player.caption == "Second cue" { break }
            if player.session == nil { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.session != nil, player.elapsed > chapter + 0.25, player.caption == "Second cue" else {
            print("The chapter seek did not resume with the expected subtitle. \(player.status)")
            return 1
        }
        player.selectSubtitle(-1)
        guard player.caption == nil else { return 1 }
        print("Embedded subtitles followed the chapter seek and turned off cleanly.")

        #if os(macOS)
        if StreamAudioFormat.hasNativeDolbyDecoder {
            guard player.activeObjectOutput == .nativeDolby,
                  let description = player.audioFormat,
                  CMAudioFormatDescriptionGetStreamBasicDescription(description)?.pointee.mFormatID == kAudioFormatEnhancedAC3 else {
                print("The supported Dolby Digital Plus track did not reach macOS as compressed audio.")
                return 1
            }
            var cookieSize = 0
            guard let cookie = CMAudioFormatDescriptionGetMagicCookie(description, sizeOut: &cookieSize),
                  cookieSize == 13, Data(bytes: cookie, count: cookieSize)[4..<8].elementsEqual([0x64, 0x65, 0x63, 0x33]) else {
                print("The Dolby Digital Plus sample was missing its dec3 cookie.")
                return 1
            }
            let position = player.elapsed
            player.recoverNativeDolby("Simulated native Dolby rejection.")
            for _ in 0..<60 {
                if !player.isOpen || (player.activeObjectOutput == .channels && player.elapsed >= position + 0.25) { break }
                try? await Task.sleep(for: .milliseconds(100))
            }
            guard player.isOpen, player.activeObjectOutput == .channels, player.channels == 6,
                  player.elapsed >= position + 0.25, player.speakerObjectsReason != nil,
                  let fallback = player.audioFormat,
                  CMAudioFormatDescriptionGetStreamBasicDescription(fallback)?.pointee.mFormatID == kAudioFormatLinearPCM else {
                print("Channel PCM did not recover after a simulated native Dolby rejection.")
                return 1
            }
            print("Verified original E-AC-3 with a dec3 description after seeking, then resumed with 5.1 PCM after simulated rejection.")
        }
        #endif
        return 0
    }

    static func check(expectLarge: Bool, throughput: Bool, constrained: Bool = false) async -> Int32 {
        let player = StreamPlayback()
        let source = FileHandle.standardInput
        var info = stat()
        if expectLarge {
            guard fstat(source.fileDescriptor, &info) == 0, info.st_size >= 100_000_000_000
            else { return 1 }
        }
        player.open(source, muted: true)
        defer { player.close() }
        if constrained {
            player.resources = PlaybackResources(memory: 8 * 1_024 * 1_024 * 1_024, cpuCount: 8,
                                                 thermal: .serious, lowPower: true, pressure: .warning)
            player.updatePumpTimer()
        }
        for _ in 0..<70 {
            if player.session == nil { print(player.status); return 1 }
            if player.elapsed > 0.25 { break }
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard player.elapsed > 0.25, player.channels == 6,
              !expectLarge || player.duration >= 12_599 else {
            print("Start did not advance. \(player.status) \(player.elapsed)/\(player.duration), channels: \(player.channels)")
            return 1
        }
        if throughput {
            let start = ProcessInfo.processInfo.systemUptime
            let earliest = player.elapsed
            let deadline = start + 12
            while player.elapsed < 8, ProcessInfo.processInfo.systemUptime < deadline, player.session != nil {
                try? await Task.sleep(for: .milliseconds(100))
            }
            let wall = ProcessInfo.processInfo.systemUptime - start
            guard player.elapsed >= 8, player.session != nil, wall <= 9 else {
                print("Throughput test advanced only to \(player.elapsed) s. \(player.status)")
                return 1
            }
            guard !constrained || player.resources.constrained else {
                print("The reduced playback budget was overwritten by a live system event.")
                return 1
            }
            let budget = constrained ? "reduced budget" : "system budget"
            print("Throughput under \(budget): played \(player.elapsed - earliest) s of the high-bitrate clip in \(wall) s.")
        }
        let target = floor(player.duration - 6)
        player.seek(to: target)
        for _ in 0..<80 {
            if player.session == nil { print(player.status); return 1 }
            if player.elapsed > target + 0.25 {
                player.toggle()
                guard player.clock.rate == 0 else { return 1 }
                print("5.1 playback advanced, sought to \(target) s, advanced again and paused. Duration \(player.duration) s.")
                return 0
            }
            try? await Task.sleep(for: .milliseconds(100))
        }
        print("Seek did not advance. \(player.status) \(player.elapsed)")
        return 1
    }
}

#endif
