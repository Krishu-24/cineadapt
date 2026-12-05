import Foundation

@main struct LibraryCheck {
    static func main() throws {
        let fs = FileManager.default
        let root = fs.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try fs.createDirectory(at: root, withIntermediateDirectories: false)
        defer { try? fs.removeItem(at: root) }
        let nested = root.appendingPathComponent("Nested")
        try fs.createDirectory(at: nested, withIntermediateDirectories: false)
        for name in ["Film 2.MKV", "Film 10.mkv", "ignore.mp4", ".hidden.mkv", "Nested/child.mkv"] {
            try Data([0]).write(to: root.appendingPathComponent(name))
        }
        try fs.createSymbolicLink(at: root.appendingPathComponent("link.mkv"),
                                  withDestinationURL: nested.appendingPathComponent("child.mkv"))
        let folderLink = root.appendingPathComponent("folder-link")
        try fs.createSymbolicLink(at: folderLink, withDestinationURL: nested)
        let access = try FolderAccess(root, adoptingGrant: false)
        guard (try? FolderAccess(folderLink, adoptingGrant: false)) == nil,
              (try? FolderAccess(root.appendingPathComponent("Film 2.MKV"),
                                 adoptingGrant: false)) == nil else {
            throw CocoaError(.fileReadInvalidFileName)
        }
        let page = try Library.scan(access.url)
        guard page.movies.map(\.name) == ["Film 2", "Film 10"],
              page.movies.allSatisfy({ $0.bytes == 1 }), !page.limitReached, !page.unreadable else {
            throw CocoaError(.fileReadCorruptFile)
        }
        print("Library check passed: natural sort, size, extension, directory and link filtering.")
        let file = try SelectedFile.open(root, name: "Film 2.MKV")
        guard fcntl(file.fileDescriptor, F_GETFL) & O_ACCMODE == O_RDONLY,
              (try? SelectedFile.open(root, name: "link.mkv")) == nil,
              (try? SelectedFile.open(root, name: "Nested/child.mkv")) == nil else {
            throw CocoaError(.fileReadNoPermission)
        }
        try file.close()
        let pq = Data(#"[{"index":0,"codec":"hevc","type":"video","transfer":"smpte2084","primaries":"BT.2020","bitDepth":10,"maxCLL":1000,"maxFALL":400}]"#.utf8)
        guard let sample = SourceTrack.decode(pq)?.first,
              sample.summary.contains("10-bit"), sample.summary.contains("BT.2020"),
              sample.summary.contains("MaxCLL 1000 nits"),
              sample.summary.contains("MaxFALL 400 nits") else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let fast = PlaybackHardware(h264: true, hevc: true)
        let legacy = PlaybackHardware(h264: true, hevc: false)
        let hdr = PlaybackPath.video(sample, output: OutputReading(current: 1, potential: 3), hardware: fast)
        let sdr = PlaybackPath.video(sample, output: OutputReading(potential: 1), hardware: fast)
        let unknown = PlaybackPath.video(sample, output: OutputReading(potential: .nan), hardware: fast)
        let legacyPlan = PlaybackPath.video(sample, output: OutputReading(potential: 3), hardware: legacy)
        let hlg = Data(#"[{"index":0,"codec":"hevc","type":"video","transfer":"arib-std-b67"}]"#.utf8)
        let dolby = Data(#"[{"index":0,"codec":"hevc","type":"video","dvProfile":7,"enhancementLayer":true}]"#.utf8)
        guard hdr.title.contains("HDR"), hdr.issue == nil, sdr.title.contains("SDR"), sdr.issue == nil,
              unknown.title == sdr.title, legacyPlan.issue == nil, legacyPlan.detail?.contains("System decoder") == true,
              let taggedHLG = SourceTrack.decode(hlg)?.first,
              PlaybackPath.video(taggedHLG, output: OutputReading(potential: 3), hardware: fast).issue?.contains("HLG") == true,
              let taggedDolby = SourceTrack.decode(dolby)?.first,
              PlaybackPath.video(taggedDolby, output: OutputReading(potential: 3), hardware: fast).title == "HDR10 Base candidate",
              PlaybackPath.video(taggedDolby, output: OutputReading(potential: 1), hardware: fast).title == "SDR from HDR10 Base candidate",
              PlaybackPath.video(taggedDolby, output: OutputReading(potential: 3), hardware: fast).issue?.contains("enhancement layer") == true else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let output = OutputReading(display: "Test display", current: 1, potential: 2,
                                   audio: "Test output", outputChannels: 2, nominalRate: 48_000, audioConnection: .hdmi)
        guard output.displaySummary.contains("2× potential"),
              output.audioSummary.contains("2 device channels"), output.audioPathDetail?.contains("HDMI") == true,
              output.audioSummary.contains("48 kHz device rate") else {
            throw CocoaError(.fileReadCorruptFile)
        }
        print("Descriptor restrictions and HDR, SDR, legacy decode and unsupported-format paths passed.")
        let taggedAudio = Data(#"[{"index":1,"type":"audio","codec":"eac3","channels":6,"rate":48000},{"index":2,"type":"audio","codec":"A_DTS","channels":8}]"#.utf8)
        let plain = StreamAudioTrack(id: 1, rate: 48_000, codec: .eac3, layout: .surround51,
                                     sourceObjects: nil, language: nil)
        let atmos = StreamAudioTrack(id: 1, rate: 48_000, codec: .eac3, layout: .surround51,
                                     sourceObjects: .atmos, language: nil)
        let master = StreamAudioTrack(id: 2, rate: 48_000, codec: .dtsHDMA, layout: .surround71,
                                      sourceObjects: nil, language: nil)
        guard let audio = SourceTrack.decode(taggedAudio), audio.count == 2,
              audio[0].audioFormatGuide == .dolbyDigitalPlus,
              audio[0].summary.contains("Dolby Digital Plus (E‑AC‑3)"),
              audio[1].audioFormatGuide == .dtsFamily,
              plain.formatGuide == .dolbyDigitalPlus, atmos.formatGuide == .dolbyDigitalPlusAtmos,
              atmos.formatGuide.referenceOutput.contains("object data omitted"),
              plain.pcmDescription.hasPrefix("5.1 PCM"), plain.pcmDescription.hasSuffix(" kHz"),
              master.formatGuide == .dtsMasterAudio, AudioFormatGuide.pcm.supported == false else {
            throw CocoaError(.fileReadCorruptFile)
        }
        print("Audio lookup distinguishes Dolby Digital Plus, detected Atmos, the DTS family, and actual PCM output.")
        try checkPlaybackBudget()
    }

    private static func checkPlaybackBudget() throws {
        let gib: UInt64 = 1_024 * 1_024 * 1_024
        let standard = PlaybackResources(memory: 8 * gib, cpuCount: 8, thermal: .nominal,
                                         lowPower: false, pressure: .normal)
        let roomy = PlaybackResources(memory: 24 * gib, cpuCount: 12, thermal: .nominal,
                                       lowPower: false, pressure: .normal)
        let limited = PlaybackResources(memory: 24 * gib, cpuCount: 12, thermal: .nominal,
                                         lowPower: true, pressure: .normal)
        let hot = PlaybackResources(memory: 24 * gib, cpuCount: 12, thermal: .serious,
                                     lowPower: false, pressure: .normal)
        let critical = PlaybackResources(memory: 24 * gib, cpuCount: 12, thermal: .nominal,
                                          lowPower: false, pressure: .critical)
        let uhd = 3_840 * 2_160
        guard standard.readAhead(rebuffers: 0) < roomy.readAhead(rebuffers: 0),
              roomy.readAhead(rebuffers: 9) == roomy.readAhead(rebuffers: 2),
              limited.readAhead(rebuffers: 9) < standard.readAhead(rebuffers: 0),
              critical.pendingByteLimit(bufferBelowMinimum: true) == StreamPacket.maximumBytes,
              limited.pendingByteLimit(bufferBelowMinimum: false) < standard.pendingByteLimit(bufferBelowMinimum: false),
              limited.constrained, hot.constrained, critical.constrained,
              standard.sdrFrameLimit(pixels: uhd, reorderDepth: 2) == 6,
              roomy.sdrFrameLimit(pixels: uhd, reorderDepth: 2) == 8,
              critical.sdrFrameLimit(pixels: uhd, reorderDepth: 2) == 4,
              critical.sdrFrameLimit(pixels: uhd, reorderDepth: 6) == 8,
              limited.pumpInterval(working: true, clockRunning: true) > standard.pumpInterval(working: true, clockRunning: true),
              limited.pumpInterval(working: true, clockRunning: false) == standard.pumpInterval(working: true, clockRunning: true),
              standard.pumpInterval(working: false, clockRunning: false) == 0.20 else {
            throw CocoaError(.validationMissingMandatoryProperty)
        }
        print("Playback budgets respect hardware, power and pressure while retaining refill and frame-reordering capacity.")
    }
}
