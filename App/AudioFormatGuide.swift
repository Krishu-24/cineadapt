import Foundation

enum AudioFormatGuide: String, CaseIterable, Identifiable {
    case flac, aac, dolbyDigital, dolbyDigitalPlus, dolbyDigitalPlusAtmos, trueHD, trueHDAtmos
    case dtsFamily, dts, dtsHighResolution, dtsMasterAudio, dtsX
    case pcm, opus, vorbis, mp3, ac4

    var id: String { rawValue }

    var name: String {
        switch self {
        case .flac: "FLAC"
        case .aac: "AAC"
        case .dolbyDigital: "Dolby Digital (AC‑3)"
        case .dolbyDigitalPlus: "Dolby Digital Plus (E‑AC‑3)"
        case .dolbyDigitalPlusAtmos: "Dolby Digital Plus with Atmos (JOC)"
        case .trueHD: "Dolby TrueHD"
        case .trueHDAtmos: "Dolby TrueHD with Atmos"
        case .dtsFamily: "DTS family"
        case .dts: "DTS (core path)"
        case .dtsHighResolution: "DTS‑HD High Resolution"
        case .dtsMasterAudio: "DTS‑HD Master Audio"
        case .dtsX: "DTS:X (DTS‑HD MA)"
        case .pcm: "PCM in MKV"
        case .opus: "Opus"
        case .vorbis: "Vorbis"
        case .mp3: "MP3"
        case .ac4: "Dolby AC‑4"
        }
    }

    var sourceQuality: String {
        switch self {
        case .flac, .trueHD, .trueHDAtmos, .dtsMasterAudio, .dtsX: "Lossless channel audio"
        case .dtsFamily: "Profile checked at playback"
        case .pcm: "Uncompressed"
        default: "Lossy"
        }
    }

    var supported: Bool {
        switch self {
        case .pcm, .opus, .vorbis, .mp3, .ac4: false
        default: true
        }
    }

    var referenceOutput: String {
        switch self {
        case .dolbyDigitalPlusAtmos, .trueHDAtmos, .dtsX: "Channel PCM · object data omitted"
        case .dtsFamily: "Channel PCM if the profile is supported"
        case .pcm, .opus, .vorbis, .mp3, .ac4: "Unavailable in this build"
        default: "Channel PCM"
        }
    }

    init?(header codec: String) {
        switch codec.lowercased() {
        case "flac", "a_flac": self = .flac
        case "aac", "a_aac": self = .aac
        case "ac3", "a_ac3": self = .dolbyDigital
        case "eac3", "a_eac3": self = .dolbyDigitalPlus
        case "truehd", "a_truehd": self = .trueHD
        case "dts", "a_dts", "a_dts/lossless", "a_dts/express": self = .dtsFamily
        case "opus", "a_opus": self = .opus
        case "vorbis", "a_vorbis": self = .vorbis
        case "mp3", "a_mpeg/l3": self = .mp3
        case "ac4", "a_ac4": self = .ac4
        case let name where name.hasPrefix("a_aac/"): self = .aac
        case "pcm": self = .pcm
        case let name where name.hasPrefix("a_pcm/"): self = .pcm
        default: return nil
        }
    }

    init(track: StreamAudioTrack) {
        switch track.codec {
        case .flac: self = .flac
        case .aac: self = .aac
        case .ac3: self = .dolbyDigital
        case .eac3: self = track.sourceObjects == .atmos ? .dolbyDigitalPlusAtmos : .dolbyDigitalPlus
        case .trueHD: self = track.sourceObjects == .atmos ? .trueHDAtmos : .trueHD
        case .dts: self = .dts
        case .dtsHDHRA: self = .dtsHighResolution
        case .dtsHDMA: self = track.sourceObjects == .dtsX ? .dtsX : .dtsMasterAudio
        }
    }

    static func sampleRate(_ rate: Int) -> String {
        "\((Double(rate) / 1_000).formatted(.number.precision(.fractionLength(0...3)))) kHz"
    }
}

extension StreamAudioTrack {
    var formatGuide: AudioFormatGuide { AudioFormatGuide(track: self) }
    var pcmDescription: String { "\(layoutName) PCM · \(AudioFormatGuide.sampleRate(rate))" }
    var channelDescription: String { "\(layoutName) · \(AudioFormatGuide.sampleRate(rate))" }
}

extension SourceTrack {
    var audioFormatGuide: AudioFormatGuide? { type == "audio" ? AudioFormatGuide(header: codec) : nil }

    var audioHeaderDetails: String? {
        var details: [String] = []
        if let channels { details.append("\(channels) channels") }
        if let rate { details.append(AudioFormatGuide.sampleRate(rate)) }
        return details.isEmpty ? nil : details.joined(separator: " · ")
    }
}
