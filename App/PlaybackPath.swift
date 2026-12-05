import SwiftUI
import VideoToolbox

struct PlaybackDelivery: Equatable {
    let video: String
    let picture: String?
    let audio: StreamAudioTrack
    let objectOutput: StreamObjectOutput
    let output: OutputReading
}

struct PlaybackHardware {
    let h264: Bool
    let hevc: Bool

    static let local = Self(h264: VTIsHardwareDecodeSupported(kCMVideoCodecType_H264),
                            hevc: VTIsHardwareDecodeSupported(kCMVideoCodecType_HEVC))
}

struct PlaybackPath {
    struct Picture {
        let title: String
        let detail: String?
        let issue: String?

        init(_ title: String, _ detail: String? = nil, issue: String? = nil) {
            self.title = title
            self.detail = detail
            self.issue = issue
        }
    }

    static func video(_ track: SourceTrack, output: OutputReading, hardware: PlaybackHardware) -> Picture {
        guard ["h264", "hevc"].contains(track.codec) else {
            return Picture("Playback unavailable", issue: "\(track.displayCodec) is outside the current video path.")
        }
        if let width = track.width, let height = track.height, width > 3840 || height > 2160 {
            return Picture("Playback unavailable", issue: "The video exceeds the current 3840 × 2160 decoder limit.")
        }
        if track.dvProfile == 7, track.codec == "hevc", track.enhancementLayer != false,
           track.compatibility == nil || track.compatibility == 6,
           track.bitDepth == nil || track.bitDepth == 10,
           track.transfer == nil || track.transfer == "smpte2084",
           track.primaries == nil || track.primaries == "BT.2020" {
            let hasHDRDisplay = output.potential.map { $0.isFinite && $0 > 1 } ?? false
            return Picture(hasHDRDisplay ? "HDR10 Base candidate" : "SDR from HDR10 Base candidate",
                           "The player checks both layers and the display before playback.",
                           issue: "HDR10 Base skips the Dolby Vision enhancement layer and dynamic metadata.")
        }
        if let profile = track.dvProfile, profile != 8 || track.enhancementLayer == true ||
            (track.compatibility != nil && track.compatibility != 1) {
            return Picture("Playback unavailable", issue: "Dolby Vision Profile \(profile) signaling is outside the supported 8.1 path.")
        }
        if track.transfer == "arib-std-b67" {
            return Picture("Playback unavailable", issue: "HLG presentation is unavailable in this build.")
        }
        if track.transfer == "smpte2084" {
            if track.codec != "hevc" || track.bitDepth.map({ $0 != 10 }) == true || track.primaries == "BT.709" {
                return Picture("Playback unavailable", issue: "This PQ signal is outside the supported 10-bit BT.2020 HEVC path.")
            }
            if let potential = output.potential, potential.isFinite, potential > 1 {
                if track.dvProfile == 8 {
                    if #available(macOS 27, iOS 27, *), track.compatibility == 1 {
                        return Picture("Dolby Vision 8.1 candidate", "HDR10 base is available if native decode can’t be used")
                    }
                    return Picture("HDR10 base candidate", "Dolby Vision availability is checked during playback")
                }
                let decoder = hardware.hevc ? "HEVC hardware decode available" : "System decoder checked at playback"
                return Picture("HDR presentation requested", decoder)
            }
            return Picture("SDR tone mapping", "VideoToolbox will convert supported PQ on an SDR or unknown display")
        }
        if track.dvProfile == 8 {
            return Picture("Dolby Vision candidate", "Base video and display path checked during playback")
        }
        let accelerated = track.codec == "hevc" ? hardware.hevc : hardware.h264
        let decoder = accelerated ? "Hardware decode available" : "System decoder checked at playback"
        return Picture(decoder, track.transfer == nil ? "Color signaling checked during playback" : "Source color preserved when supported")
    }
}

enum CinemaPalette {
    static let canvas = Color(red: 0.048, green: 0.051, blue: 0.058)
    static let sidebar = Color(red: 0.071, green: 0.075, blue: 0.085)
    static let edge = Color.white.opacity(0.10)
    static let highlight = Color(red: 0.97, green: 0.88, blue: 0.76)
    static let issue = Color(red: 1, green: 0.44, blue: 0.46)
}

struct PlaybackPathView: View {
    let tracks: [SourceTrack]
    let output: OutputReading
    let delivered: PlaybackDelivery?

    private var route: OutputReading { delivered?.output ?? output }
    private var video: SourceTrack? { tracks.first { $0.type == "video" } }
    private var audioTracks: [SourceTrack] { tracks.filter { $0.type == "audio" } }

    var body: some View {
        VStack(alignment: .leading, spacing: 17) {
            VStack(spacing: 4) {
                Text("Playback path").font(.title2.weight(.semibold)).accessibilityAddTraits(.isHeader)
                Text(delivered == nil ? "Estimated from file headers" : "Current playback")
                    .font(.caption).foregroundStyle(delivered == nil ? Color.secondary : CinemaPalette.highlight)
            }
            .frame(maxWidth: .infinity)
            if let video {
                flow("Picture",
                     from: video.pictureDescription,
                     through: delivered.map { PlaybackPath.Picture($0.video, $0.picture) }
                        ?? PlaybackPath.video(video, output: route, hardware: .local),
                     to: route.display ?? "Display unavailable",
                     destinationDetail: route.displayPathDetail,
                     icon: "display")
            }
            soundFlow
        }
    }

    private var soundFlow: some View {
        let active = delivered?.audio
        let single = audioTracks.count == 1 ? audioTracks.first : nil
        let candidate = audioTracks.contains { $0.audioFormatGuide?.supported == true }
        let source = active?.formatGuide.name ?? single.map { $0.audioFormatGuide?.name ?? $0.codec.uppercased() }
            ?? "\(audioTracks.count) audio tracks"
        let issue = active?.sourceObjects.map { "\($0.rawValue) objects present in the source. CineAdapt supplies channel PCM for this track." }
        let processing: PlaybackPath.Picture
        if delivered?.objectOutput == .nativeDolby {
            let detail = active?.sourceObjects == .atmos ? "Original Atmos stream submitted · output unverified"
                : "Original compressed stream submitted for Apple decoding"
            processing = .init(StreamObjectOutput.nativeDolby.title, detail)
        } else if let output = delivered?.objectOutput, output.rendersObjects {
            processing = .init(output.title, "Decoded TrueHD objects and bed → stereo PCM")
        } else if let active {
            processing = .init(active.pcmDescription, issue: issue)
        } else if candidate {
            processing = .init("Channel PCM", "Layout and rate checked when playback starts")
        } else {
            processing = .init("Audio unavailable", issue: "Current playback requires a supported audio track.")
        }
        return flow("Sound", from: source, through: processing,
                    to: route.audio ?? "Audio device unavailable", destinationDetail: route.audioPathDetail,
                    icon: "speaker.wave.2", sourceDetail: active?.channelDescription ?? single?.audioHeaderDetails)
    }

    private func flow(_ name: String, from source: String, through processing: PlaybackPath.Picture,
                      to destination: String, destinationDetail: String?, icon: String, sourceDetail: String? = nil) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Label(name, systemImage: icon).font(.subheadline.weight(.semibold))
                .foregroundStyle(CinemaPalette.highlight)
            HStack(alignment: .top, spacing: 9) {
                node("Source", source, sourceDetail)
                arrow
                node(delivered == nil ? "Planned" : "To system", processing.title, processing.detail, emphasized: true)
                arrow
                node("Device", destination, destinationDetail)
            }
            if let issue = processing.issue {
                Label(issue, systemImage: "exclamationmark.triangle")
                    .font(.caption.weight(.medium)).foregroundStyle(CinemaPalette.issue)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .accessibilityElement(children: .combine)
    }

    private func node(_ label: String, _ name: String, _ detail: String? = nil, emphasized: Bool = false) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(label).font(.caption2.weight(.semibold)).textCase(.uppercase)
                .tracking(0.8).foregroundStyle(emphasized ? CinemaPalette.highlight : Color.secondary)
            Text(name).font(.subheadline.weight(.medium)).lineLimit(2)
            if let detail {
                Text(detail).font(.caption).foregroundStyle(.secondary).lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, minHeight: 65, alignment: .topLeading)
        .padding(10)
        .background(emphasized ? CinemaPalette.highlight.opacity(0.09) : Color.white.opacity(0.045),
                    in: RoundedRectangle(cornerRadius: 9))
        .overlay {
            RoundedRectangle(cornerRadius: 9).strokeBorder(
                emphasized ? CinemaPalette.highlight.opacity(0.22) : CinemaPalette.edge.opacity(0.7))
                .allowsHitTesting(false)
        }
    }

    private var arrow: some View {
        Image(systemName: "chevron.right").font(.caption2.weight(.semibold)).foregroundStyle(.tertiary)
            .padding(.top, 25)
            .accessibilityHidden(true)
    }
}

private extension SourceTrack {
    var pictureDescription: String {
        var items = [displayCodec]
        if let width, let height { items.append("\(width) × \(height)") }
        if let depth = bitDepth { items.append("\(depth)-bit") }
        if let profile = dvProfile { items.append("Dolby Vision P\(profile)") }
        else if transfer == "smpte2084" { items.append("PQ") }
        else if transfer == "arib-std-b67" { items.append("HLG") }
        return items.joined(separator: " · ")
    }

    var displayCodec: String { codec == "h264" ? "H.264" : codec.uppercased() }
}
