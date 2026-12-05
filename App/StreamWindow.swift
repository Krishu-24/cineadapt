import AVFoundation
import SwiftUI
#if os(iOS)
import UIKit
#endif

@MainActor final class StreamPresentation: ObservableObject {
    @Published var fullScreen = false
    @Published var transitioning = false
    @Published var showsAdvanced = false
}

struct StreamWindow: View {
    let openFile: () async throws -> FileHandle
    @ObservedObject var stream: StreamPlayback
    @ObservedObject var presentation: StreamPresentation
    let toggleFullScreen: () -> Void
    let deliveryChanged: (PlaybackDelivery?) -> Void

    @State private var output = OutputReading()
    @State private var hoveringControls = false
    @State private var dragging = false
    @State private var scrub = 0.0
    @State private var opened = false
    @State private var openError: String?
    @State private var openTask: Task<Void, Never>?
    #if os(iOS)
    @State private var touchControls = false
    @FocusState private var keysFocused: Bool
    #endif
    @State private var keepsControlsVisible = false
    @State private var showsDiagnostics = false
    @State private var diagnostics: PlaybackDiagnostics?
    private enum PictureChoice: Hashable { case automatic, dolbyVision, profile7, hdr10Base, sdr }
    @State private var pictureChoice = PictureChoice.automatic

    private var pictureOutput: StreamPictureOutput {
        stream.hdr10 == nil ? .standardSource : stream.hdrOutput
    }

    private var hdrOutput: StreamPictureOutput {
        .resolve(hdr: true, potentialHeadroom: output.potential, forceSDR: pictureChoice == .sdr,
                 dolby: (pictureChoice == .automatic || pictureChoice == .dolbyVision) && stream.dolbyVisionAvailable,
                 profile7: (pictureChoice == .automatic || pictureChoice == .profile7) && stream.profile7Available)
    }

    private var pictureSummary: String? {
        if stream.profile7Base {
            if pictureOutput == .displayProfile7 {
                return stream.profile7ResidualSubmitted ? "Dolby Vision Profile 7 FEL · Both layers reconstructed"
                    : stream.hasSubmittedMedia ? "Dolby Vision Profile 7 · Reconstructed picture sent"
                    : "Dolby Vision Profile 7 · Reconstructing both layers"
            }
            if pictureOutput == .toneMapToSDR {
                return stream.sdrConverted ? "Dolby Vision Profile 7 source → HDR10 Base → BT.709 SDR"
                    : "Dolby Vision Profile 7 source · SDR conversion requested"
            }
            return stream.profile7FallbackReason ?? "Dolby Vision Profile 7 source → HDR10 Base"
        }
        if stream.dolbyVisionSource {
            if pictureOutput == .displayDolbyVision {
                if stream.hardwareDolbyVisionSubmitted { return "Dolby Vision 8.1 · Hardware-decoded 10-bit PQ and dynamic metadata sent" }
                return stream.dolbyVisionSupplied ? "Dolby Vision 8.1 · Encoded video and dynamic metadata sent"
                    : pictureOutput.summary
            }
            if pictureOutput == .toneMapToSDR {
                if pictureChoice == .dolbyVision { return "Dolby Vision requested · HDR unavailable on the current display" }
                return stream.sdrConverted ? "Dolby Vision 8.1 · HDR10 base → BT.709 SDR"
                    : "Dolby Vision 8.1 · SDR conversion requested"
            }
            if pictureChoice == .dolbyVision && !stream.dolbyVisionAvailable {
                return "HDR10 base · " + (stream.dolbyFallbackReason ?? "Dolby Vision unavailable")
            }
            if pictureChoice == .automatic, let reason = stream.dolbyFallbackReason {
                return "HDR10 base · \(reason)"
            }
            return stream.hardwareHDR10Submitted
                ? "Dolby Vision 8.1 · HDR10 base · Hardware-decoded 10-bit PQ"
                : "Dolby Vision 8.1 · HDR10 base"
        }
        if stream.hdr10PlusSeen {
            if pictureOutput == .toneMapToSDR {
                return stream.sdrConverted ? "HDR10+ source · HDR10 base → BT.709 SDR"
                    : "HDR10+ source · SDR conversion requested"
            }
            if stream.hdr10PlusFallback { return "HDR10 base · System renderer rejected HDR10+" }
            if stream.hdr10PlusSupplied { return "HDR10+ metadata sent to the system · Output unverified" }
            return "HDR10+ detected · HDR10 base"
        }
        if stream.hardwareHDR10Submitted { return "HDR10 · Hardware-decoded 10-bit PQ" }
        return stream.sdrConverted ? "HDR10 → BT.709 SDR via VideoToolbox" : pictureOutput.summary
    }

    private var controlsVisible: Bool {
        #if os(iOS)
        if touchControls { return true }
        #endif
        return !presentation.fullScreen || hoveringControls || dragging || presentation.showsAdvanced || keepsControlsVisible ||
            !stream.wantsPlay || !stream.isOpen || openError != nil
    }

    private var delivery: PlaybackDelivery? {
        guard stream.isOpen, stream.hasSubmittedMedia, let video = stream.videoCodec, let audio = stream.audioTrack else {
            return nil
        }
        let size = stream.videoDimensions.map { " · \($0.width) × \($0.height)" } ?? ""
        return PlaybackDelivery(video: video.rawValue + size,
                                picture: pictureSummary,
                                audio: audio, objectOutput: stream.activeObjectOutput,
                                output: output)
    }

    @ViewBuilder private var pictureSurface: some View {
        let surface = StreamSurface(layer: stream.video, pictureOutput: pictureOutput)
        #if os(iOS)
        surface.onTapGesture {
            touchControls.toggle()
            keysFocused = true
        }
        #else
        surface
        #endif
    }

    var body: some View {
        pictureSurface
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .overlay(alignment: .bottom) {
                if let caption = stream.caption {
                    Text(verbatim: caption)
                        .font(.headline).foregroundStyle(.white)
                        .multilineTextAlignment(.center).lineLimit(4)
                        .padding(8).background(.black.opacity(0.78), in: RoundedRectangle(cornerRadius: 4))
                        .padding(.horizontal, 24).padding(.bottom, controlsVisible ? 112 : 20)
                        .allowsHitTesting(false)
                }
            }
            .overlay(alignment: .bottom) {
                ZStack(alignment: .bottom) {
                    #if os(macOS)
                    if presentation.fullScreen {
                        Color.clear.frame(height: 112)
                    }
                    #endif
                    if controlsVisible {
                        controls
                            .padding(.horizontal, 20).padding(.vertical, 12)
                            .frame(maxWidth: 820)
                            .background(.black.opacity(0.10), in: RoundedRectangle(cornerRadius: 16))
                            .overlay {
                                RoundedRectangle(cornerRadius: 16).strokeBorder(.white.opacity(0.12))
                                    .allowsHitTesting(false)
                            }
                            .padding(.horizontal, 18).padding(.bottom, 13)
                    }
                }
                .frame(maxWidth: .infinity)
                .contentShape(Rectangle())
                .onHover { hoveringControls = $0 }
                #if os(iOS)
                .allowsHitTesting(controlsVisible)
                #endif
            }
            .background(.black)
            .preferredColorScheme(.dark)
            .background(OutputMonitor { reading in
                stream.updateSpeakerOutput(isBuiltIn: reading.builtInSpeakers, isStereoBluetooth: reading.stereoBluetooth)
                if output != reading { output = reading }
            }.frame(width: 0, height: 0))
            .onAppear {
                guard !opened else { return }
                opened = true
                stream.setHDRPictureOutput(hdrOutput)
                openMovie()
            }
            .task(id: presentation.showsAdvanced && showsDiagnostics) {
                guard presentation.showsAdvanced && showsDiagnostics else { return }
                while !Task.isCancelled {
                    let reading = await stream.readDiagnostics()
                    if Task.isCancelled { return }
                    diagnostics = reading
                    try? await Task.sleep(for: .seconds(1))
                }
            }
            .onChange(of: delivery) { deliveryChanged($0) }
            .onChange(of: hdrOutput) { stream.setHDRPictureOutput($0) }
            .onChange(of: presentation.fullScreen) { _ in hoveringControls = false }
            .onDisappear { openTask?.cancel() }
            #if os(iOS)
            .focusable()
            .focused($keysFocused)
            .onKeyPress(phases: [.down, .repeat], action: handleKey)
            .task { keysFocused = true }
            .task(id: touchControls && presentation.fullScreen && stream.wantsPlay) {
                guard touchControls, presentation.fullScreen, stream.wantsPlay else { return }
                do { try await Task.sleep(for: .seconds(3)) } catch { return }
                touchControls = false
            }
            #else
            .onExitCommand {
                if presentation.showsAdvanced { presentation.showsAdvanced = false }
                else if presentation.fullScreen { toggleFullScreen() }
            }
            #endif
    }

    private func openMovie() {
        guard openTask == nil else { return }
        openError = nil
        openTask = Task {
            defer { openTask = nil }
            do {
                let file = try await openFile()
                try Task.checkCancellation()
                stream.open(file)
            } catch is CancellationError {
                return
            } catch {
                openError = "CineAdapt couldn’t open the selected movie. Check that the file is still available."
            }
        }
    }

    #if os(iOS)
    private func handleKey(_ press: KeyPress) -> KeyPress.Result {
        guard !presentation.showsAdvanced,
              press.modifiers.intersection([.command, .control, .option]).isEmpty else { return .ignored }
        let shifted = press.modifiers.contains(.shift)
        if !shifted, press.key == .space, stream.canControl {
            if press.phase == .down { stream.toggle() }
            return .handled
        }
        if press.key == .escape, presentation.fullScreen {
            toggleFullScreen()
            return .handled
        }
        guard stream.canSeek else { return .ignored }
        let seconds: Double
        switch press.key.character {
        case KeyEquivalent.leftArrow.character where !shifted: seconds = -10
        case KeyEquivalent.rightArrow.character where !shifted: seconds = 10
        case "1", "!": seconds = shifted ? -3 : 3
        case "2", "@": seconds = shifted ? -10 : 10
        case "3", "#": seconds = shifted ? -60 : 60
        case "4", "$": seconds = shifted ? -300 : 300
        default: return .ignored
        }
        stream.seek(by: seconds)
        return .handled
    }
    #endif

    private var controls: some View {
        VStack(alignment: .leading, spacing: 9) {
            if let openError {
                statusLine(openError, warning: true)
            } else if !["Playing", "Paused"].contains(stream.status) {
                statusLine(stream.status, warning: !stream.isOpen && opened)
            } else if stream.isIncomplete {
                statusLine("Incomplete file · \(format(stream.seekLimit)) of \(format(stream.duration)) seekable", warning: true)
            }
            if stream.isOpen, stream.profile7Base {
                let message = pictureSummary ?? "Dolby Vision Profile 7"
                statusLine(message, warning: !stream.profile7ResidualSubmitted)
            }
            HStack(spacing: 11) {
                Text(format(dragging ? scrub : stream.elapsed))
                Slider(value: Binding(get: { dragging ? scrub : min(stream.elapsed, stream.seekLimit) }, set: {
                    if dragging { scrub = $0 } else { stream.seek(to: $0) }
                }), in: 0...max(0.001, stream.seekLimit)) { editing in
                    if editing { scrub = min(stream.elapsed, stream.seekLimit) }
                    else if dragging { stream.seek(to: scrub) }
                    dragging = editing
                }
                .tint(CinemaPalette.highlight)
                .disabled(!stream.canSeek).accessibilityLabel("Seek")
                Text(format(stream.isIncomplete ? stream.seekLimit : stream.duration))
                    .foregroundStyle(.secondary)
            }
            .font(.caption.monospacedDigit())

            ZStack {
                HStack(spacing: 18) {
                    iconButton("Back 10 seconds", "gobackward.10", shortcut: "←") { stream.seek(by: -10) }
                        .disabled(!stream.canSeek)
                    if opened && !stream.isOpen {
                        iconButton("Retry", "arrow.clockwise", prominent: true, action: openMovie)
                            .disabled(openTask != nil)
                    } else {
                        iconButton(stream.wantsPlay ? "Pause" : "Play",
                                   stream.wantsPlay ? "pause.fill" : "play.fill", prominent: true, shortcut: "Space") {
                            stream.toggle()
                        }
                        .disabled(!stream.canControl)
                    }
                    iconButton("Forward 10 seconds", "goforward.10", shortcut: "→") { stream.seek(by: 10) }
                        .disabled(!stream.canSeek)
                }
                HStack(spacing: 13) {
                    Spacer()
                    iconButton("Advanced Playback", "slider.horizontal.3") { presentation.showsAdvanced.toggle() }
                        .popover(isPresented: $presentation.showsAdvanced, arrowEdge: .bottom) { advanced }
                    iconButton(presentation.fullScreen ? "Exit Full Screen" : "Full Screen",
                               presentation.fullScreen ? "arrow.down.right.and.arrow.up.left"
                                                       : "arrow.up.left.and.arrow.down.right",
                               action: toggleFullScreen)
                        #if os(iOS)
                        .keyboardShortcut("f", modifiers: [.control, .command])
                        #endif
                        .disabled(presentation.transitioning)
                }
            }
        }
        .foregroundStyle(.white)
    }

    private func iconButton(_ label: String, _ symbol: String, prominent: Bool = false,
                            shortcut: String? = nil, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Label(label, systemImage: symbol).labelStyle(.iconOnly)
                .font(.system(size: prominent ? 22 : 16, weight: .semibold))
                .foregroundStyle(prominent ? CinemaPalette.highlight : .white)
                .frame(minWidth: prominent ? 40 : 30, minHeight: 36)
                .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .shadow(color: .black.opacity(0.8), radius: 2, y: 1)
        .help(shortcut.map { "\(label) (\($0))" } ?? label)
    }

    private func statusLine(_ text: String, warning: Bool) -> some View {
        Label(text, systemImage: warning ? "exclamationmark.triangle" : "info.circle")
            .font(.caption.weight(.medium))
            .foregroundStyle(warning ? CinemaPalette.issue : Color.white.opacity(0.85))
            .lineLimit(2)
    }

    private var advanced: some View {
        VStack(alignment: .leading, spacing: 13) {
            Text("Advanced Playback").font(.headline)
            if let summary = pictureSummary {
                Picker("Picture", selection: $pictureChoice) {
                    Text("Automatic").tag(PictureChoice.automatic)
                    if stream.dolbyVisionAvailable || pictureChoice == .dolbyVision {
                        Text("Dolby Vision").tag(PictureChoice.dolbyVision)
                    }
                    if stream.profile7Available || pictureChoice == .profile7 {
                        Text("Dolby Vision Profile 7").tag(PictureChoice.profile7)
                    }
                    if stream.dolbyVisionSource { Text("HDR10 Base").tag(PictureChoice.hdr10Base) }
                    Text("SDR (Tone Mapped)").tag(PictureChoice.sdr)
                }
                .disabled(!stream.canChangePictureOutput)
                Text(summary).font(.caption).foregroundStyle(.secondary)
                if stream.profile7Base && pictureOutput != .displayProfile7 {
                    Text("Enhancement layer and Dolby Vision metadata skipped.")
                        .font(.caption).foregroundStyle(CinemaPalette.issue)
                }
            }
            if let audio = stream.audioTrack {
                let delivery = switch stream.activeObjectOutput {
                case .channels: audio.pcmDescription
                case .speakers, .headphones: "\(stream.activeObjectOutput.title) · 48 kHz stereo PCM"
                case .nativeDolby: stream.activeObjectOutput.title
                }
                Text("\(audio.formatGuide.name) → \(delivery)")
                    .font(.caption).foregroundStyle(.secondary)
                if audio.sourceObjects == .atmos, stream.activeObjectOutput == .nativeDolby {
                    Text("Original Atmos stream submitted. Device rendering is unverified.")
                        .font(.caption).foregroundStyle(.secondary)
                }
                if let objects = audio.sourceObjects, stream.activeObjectOutput == .channels {
                    Label("\(objects.rawValue) objects are absent from this PCM playback path.",
                          systemImage: "exclamationmark.triangle")
                        .font(.caption).foregroundStyle(CinemaPalette.issue)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if output.builtInSpeakers, stream.speakerObjectsAvailable, audio.supportsSpeakerObjects {
                    Toggle("Render objects on built-in speakers", isOn: Binding(
                        get: { stream.requestedObjectOutput == .speakers }, set: { stream.setSpeakerObjects($0) }))
                        .disabled(!stream.canSeek)
                }
                if output.stereoBluetooth, stream.speakerObjectsAvailable, audio.supportsSpeakerObjects {
                    Toggle("Render headphone objects (Fixed)", isOn: Binding(
                        get: { stream.headphoneObjectsEnabled }, set: { stream.setHeadphoneObjects($0) }))
                        .disabled(!stream.canSeek)
                    if stream.headphoneObjectsEnabled {
                        Text("Turn off to use macOS Head Tracked Spatial Audio with the channel mix.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                if let reason = stream.speakerObjectsReason {
                    Text(reason).font(.caption).foregroundStyle(CinemaPalette.issue)
                }
            }
            if stream.audioTracks.count > 1, let audio = stream.audioTrack {
                Picker("Audio", selection: Binding(get: { audio.id }, set: { stream.selectAudio($0) })) {
                    ForEach(stream.audioTracks) { track in
                        let language = track.language.map { " · \($0)" } ?? ""
                        Text("Track \(track.id + 1) · \(track.formatGuide.name) · \(track.layoutName)\(language)").tag(track.id)
                    }
                }
                .disabled(!stream.canSeek || stream.isIncomplete || stream.status == "Seeking…")
            }
            if !stream.subtitles.isEmpty {
                Picker("Subtitles", selection: Binding(get: { stream.subtitleID }, set: { stream.selectSubtitle($0) })) {
                    Text("Off").tag(-1)
                    ForEach(stream.subtitles) { track in
                        let language = track.language.map { " · \($0)" } ?? ""
                        Text("Track \(track.id + 1)\(language)").tag(track.id)
                    }
                }
                .disabled(!stream.canControl)
            }
            if !stream.chapters.isEmpty {
                Menu("Chapters") {
                    ForEach(stream.chapters) { chapter in
                        Button(chapter.title ?? "Chapter \(chapter.id + 1)") {
                            stream.seek(to: Double(chapter.start) / 1_000_000)
                        }.disabled(Double(chapter.start) / 1_000_000 > stream.seekLimit)
                    }
                }
                .disabled(!stream.canSeek)
            }
            Divider()
            Toggle("Keep controls visible in full screen", isOn: $keepsControlsVisible)
            Toggle("Playback diagnostics", isOn: $showsDiagnostics)
            if showsDiagnostics {
                VStack(alignment: .leading, spacing: 5) {
                    Text(output.displaySummary)
                    if let fps = stream.sourceFrameRate?.nominalFPS {
                        Text("Source cadence: \(fps.formatted(.number.precision(.fractionLength(0...3)))) fps nominal")
                    }
                    Text(output.audioSummary)
                    if let formats = output.advertisedEncodedAudio {
                        Text(formats.isEmpty ? "No encoded formats advertised by the audio driver"
                            : "Audio driver advertises \(formats.joined(separator: ", "))")
                            .lineLimit(3)
                    }
                    if let diagnostics {
                        Text(diagnostics.summary)
                        Text(diagnostics.resources)
                    }
                }
                .font(.caption).foregroundStyle(.secondary)
            }
        }
        .frame(width: 310, alignment: .leading)
        .padding(18)
    }

    private func format(_ value: Double) -> String {
        let seconds = Int(max(0, value))
        return String(format: "%d:%02d:%02d", seconds / 3_600, seconds / 60 % 60, seconds % 60)
    }
}

#if os(macOS)
struct StreamSurface: NSViewRepresentable {
    let layer: AVSampleBufferDisplayLayer
    let pictureOutput: StreamPictureOutput
    func makeNSView(context: Context) -> Surface {
        Surface(video: layer, pictureOutput: pictureOutput)
    }
    func updateNSView(_ view: Surface, context: Context) {
        guard view.pictureOutput != pictureOutput else { return }
        pictureOutput.apply(to: layer)
        view.pictureOutput = pictureOutput
    }

    final class Surface: NSView {
        var pictureOutput: StreamPictureOutput
        private let video: AVSampleBufferDisplayLayer

        init(video: AVSampleBufferDisplayLayer, pictureOutput: StreamPictureOutput) {
            self.video = video
            self.pictureOutput = pictureOutput
            super.init(frame: .zero)
            wantsLayer = true
            layer?.isOpaque = true
            video.isOpaque = true
            layer?.backgroundColor = NSColor.black.cgColor
            layer?.addSublayer(video)
            pictureOutput.apply(to: video)
            updateVideoGeometry()
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { return nil }

        override var isOpaque: Bool { true }

        override func layout() {
            super.layout()
            updateVideoGeometry()
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            updateVideoGeometry()
        }

        override func viewDidChangeBackingProperties() {
            super.viewDidChangeBackingProperties()
            updateVideoGeometry()
        }

        private func updateVideoGeometry() {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            video.frame = bounds
            video.contentsScale = window?.backingScaleFactor ?? 1
            CATransaction.commit()
        }
    }
}

#endif
