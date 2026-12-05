import AVFoundation
import AVKit
import SwiftUI

enum PreviewClip: String, CaseIterable, Identifiable {
    case stereo = "Stereo"
    case surround = "5.1 Surround"
    case mkvSurround = "MKV → 5.1 PCM"

    var id: Self { self }
    var channels: UInt32 { self == .stereo ? 2 : 6 }
    var file: URL? {
        let resource: String
        switch self {
        case .stereo: resource = "preview-stereo"
        case .surround: resource = "preview-surround"
        case .mkvSurround: resource = "preview-mkv-surround"
        }
        return Bundle.main.url(forResource: resource, withExtension: "mov")
    }
    var channelOrder: String {
        switch self {
        case .stereo: return "Left → Right. The pattern repeats every four seconds."
        case .surround, .mkvSurround:
            return "Front left → Front right → Center → Subwoofer → Surround left → Surround right."
        }
    }

    func makeItem() -> AVPlayerItem? {
        guard let file else { return nil }
        let item = AVPlayerItem(url: file)
        item.allowedAudioSpatializationFormats = channels == 6 ? .multichannel : .monoAndStereo
        return item
    }

    // Check the packaged test media through AVFoundation on the target OS.
    @MainActor static func check() async -> Int32 {
        for clip in allCases {
            guard let item = clip.makeItem(),
                  let video = try? await item.asset.loadTracks(withMediaType: .video),
                  !video.isEmpty,
                  let track = try? await item.asset.loadTracks(withMediaType: .audio).first,
                  let formats = try? await track.load(.formatDescriptions),
                  let format = formats.first,
                  let info = CMAudioFormatDescriptionGetStreamBasicDescription(format),
                  info.pointee.mChannelsPerFrame == clip.channels,
                  info.pointee.mSampleRate == 48_000 else {
                print("Preview check failed: \(clip.rawValue) track metadata.")
                return 1
            }
            if clip == .mkvSurround {
                guard info.pointee.mFormatID == kAudioFormatLinearPCM,
                      info.pointee.mBitsPerChannel == 16,
                      let layout = CMAudioFormatDescriptionGetChannelLayout(format, sizeOut: nil),
                      isStandard51(layout.pointee) else {
                    print("Preview check failed: MKV-origin clip needs tagged 5.1, 16-bit PCM.")
                    return 1
                }
                print("MKV-origin clip carries explicit L, R, C, LFE, Ls, Rs channel order.")
            }
            let player = AVPlayer(playerItem: item)
            player.isMuted = true
            player.play()
            var advanced = false
            for _ in 0..<40 {
                try? await Task.sleep(for: .milliseconds(100))
                if item.status == .failed { break }
                let seconds = player.currentTime().seconds
                if seconds.isFinite && seconds >= 0.10 {
                    advanced = true
                    break
                }
            }
            player.pause()
            guard advanced, player.rate == 0 else {
                print("Preview check failed: \(clip.rawValue) playback. \(item.error?.localizedDescription ?? "Timed out.")")
                return 1
            }
            print("\(clip.rawValue): \(clip.channels) channels at 48 kHz. Muted playback advanced and paused.")
        }
        return 0
    }

    private static func isStandard51(_ layout: AudioChannelLayout) -> Bool {
        // MOV can carry the same order as a standard tag or a six-speaker bitmap.
        let surroundSpeakers = AudioChannelBitmap(rawValue: 0b111111) // L, R, C, LFE, Ls, Rs
        return layout.mChannelLayoutTag == kAudioChannelLayoutTag_MPEG_5_1_A ||
            (layout.mChannelLayoutTag == kAudioChannelLayoutTag_UseChannelBitmap &&
             layout.mChannelBitmap == surroundSpeakers)
    }
}

struct NativePreview: View {
    @Environment(\.dismiss) private var dismiss
    @State private var clip = PreviewClip.surround
    @State private var player = AVPlayer()
    @State private var status = ""
    @State private var itemStatus: NSKeyValueObservation?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text("Playback Preview").font(.title2.weight(.semibold))
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
            Picker("Test audio", selection: $clip) {
                ForEach(PreviewClip.allCases) { entry in
                    Text(entry.rawValue).tag(entry)
                }
            }.pickerStyle(.segmented)
            PreviewSurface(player: player)
                .frame(height: 270)
            Text(status).font(.callout)
            if clip == .mkvSurround {
                Text("Generated MKV · H.264 copied · FLAC decoded to 5.1 PCM")
                    .font(.callout).foregroundStyle(.secondary)
            }
            Text(clip.channelOrder).font(.callout).foregroundStyle(.secondary)
            Text("With AirPods connected, press Play and check Spatial Audio in the macOS Sound menu.")
                .font(.callout).foregroundStyle(.secondary)
        }
        .padding(22)
        .frame(width: 535)
        .onAppear { load(clip) }
        .onChange(of: clip) { load($0) }
        .onDisappear {
            itemStatus?.invalidate()
            itemStatus = nil
            player.pause()
            player.replaceCurrentItem(with: nil)
        }
    }

    private func load(_ clip: PreviewClip) {
        player.pause()
        itemStatus?.invalidate()
        itemStatus = nil
        guard let item = clip.makeItem() else {
            player.replaceCurrentItem(with: nil)
            status = "The bundled preview clip is missing. Rebuild CineAdapt to restore it."
            return
        }
        status = "Loading generated clip…"
        player.replaceCurrentItem(with: item)
        let player = player
        itemStatus = item.observe(\.status, options: [.initial, .new]) { current, _ in
            Task { @MainActor in
                guard player.currentItem === current else { return }
                switch current.status {
                case .readyToPlay:
                    status = "AVFoundation · \(clip.rawValue) source · 48 kHz"
                case .failed:
                    status = current.error?.localizedDescription ?? "The preview couldn’t play."
                case .unknown: break
                @unknown default: break
                }
            }
        }
    }
}

struct PreviewSurface: NSViewRepresentable {
    let player: AVPlayer

    func makeNSView(context: Context) -> AVPlayerView {
        let view = AVPlayerView()
        view.controlsStyle = .inline
        view.allowsPictureInPicturePlayback = false
        view.showsFullScreenToggleButton = false
        view.player = player
        return view
    }

    func updateNSView(_ view: AVPlayerView, context: Context) {
        if view.player !== player { view.player = player }
    }

    static func dismantleNSView(_ view: AVPlayerView, coordinator: ()) { view.player = nil }
}
