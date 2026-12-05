import SwiftUI

struct AudioFormatLookup: View {
    let sources: [SourceTrack]
    let active: StreamAudioTrack?

    @State private var expanded = false

    private var headerFormats: Set<AudioFormatGuide> { Set(sources.compactMap(\.audioFormatGuide)) }

    var body: some View {
        DisclosureGroup(isExpanded: $expanded) {
            VStack(alignment: .leading, spacing: 12) {
                if !sources.isEmpty {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("Tracks in this file").font(.caption.weight(.semibold))
                        ForEach(sources, id: \.index) { source in
                            Text(source.summary).font(.caption).foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                }
                if active == nil, !headerFormats.isDisjoint(with: [.dolbyDigitalPlus, .trueHD, .dtsFamily]) {
                    Text("Atmos and DTS profiles are checked when playback starts.")
                        .font(.caption).foregroundStyle(.secondary)
                }
                if let active {
                    Label("\(active.formatGuide.name) → \(active.pcmDescription)", systemImage: "speaker.wave.2.fill")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(CinemaPalette.highlight)
                        .fixedSize(horizontal: false, vertical: true)
                }
                Divider()
                referenceTable
                Text("Device channel count and device sample rate describe the current system route. The system can mix, resample or spatialize the PCM for that device.")
                    .font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.top, 12)
        } label: {
            Label("Audio format lookup", systemImage: "list.bullet.rectangle")
                .font(.subheadline.weight(.medium))
        }
    }

    private var referenceTable: some View {
        Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 8) {
            GridRow {
                Text("Source format")
                Text("Encoding")
                Text("CineAdapt output")
            }
            .font(.caption2.weight(.semibold))
            .foregroundStyle(.secondary)
            forEachFormat
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var forEachFormat: some View {
        ForEach(AudioFormatGuide.allCases) { format in
            GridRow(alignment: .top) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(format.name).font(.caption.weight(.medium))
                    if active?.formatGuide == format {
                        Label("Active track", systemImage: "play.fill").font(.caption2)
                            .foregroundStyle(CinemaPalette.highlight)
                    } else if headerFormats.contains(format) {
                        Text("File header").font(.caption2).foregroundStyle(.secondary)
                    }
                }
                Text(format.sourceQuality).font(.caption).foregroundStyle(.secondary)
                Text(format.referenceOutput).font(.caption)
                    .foregroundStyle(format.supported ? Color.secondary : CinemaPalette.issue)
            }
            .accessibilityElement(children: .combine)
        }
    }
}
