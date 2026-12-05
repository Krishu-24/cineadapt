import Foundation

public struct PlaybackOptimizer {
    public init() {}

    public func plan(
        system: SystemProfile,
        media: MediaAnalysis,
        mode: PlaybackMode = .automatic,
        mpvURL: URL? = DependencyLocator().mpv()
    ) -> PlaybackPlan {
        let video = media.primaryVideo
        let codec = video?.codec.lowercased() ?? "unknown"
        let decoderName = codec == "h265" ? "hevc" : codec
        let hardwareSupported = system.hardwareDecoders.first { $0.codec == decoderName }?.hardwareDecode == true
        let hasFEL = video?.hdr?.dolbyVision?.enhancementLayerPresent == true

        let decode: DecodeStrategy
        var reasons: [String] = []
        var fallbacks: [String] = []
        if mode == .maximumFidelity && hasFEL {
            decode = .software
            reasons.append("Dolby Vision enhancement-layer content was detected; Maximum Fidelity requests a software path until the hardware path is experimentally verified.")
            fallbacks.append("Fall back to VideoToolbox base-layer playback if render deadlines are missed.")
        } else if hardwareSupported {
            decode = .videoToolbox
            reasons.append("VideoToolbox reports hardware decode support for \(decoderName).")
            fallbacks.append("Fall back to software decoding only if hardware initialization fails or loses required metadata.")
        } else {
            decode = .software
            reasons.append("No API-reported hardware decoder was found for \(decoderName).")
        }

        let edrAvailable = system.displays.contains { ($0.potentialEDRHeadroom ?? 1.0) > 1.0 }
        let hdrFormat = video?.hdr?.format ?? .sdr
        let hdrPath: HDRProcessingPath
        if !edrAvailable && hdrFormat != .sdr {
            hdrPath = .toneMappedToSDR
            reasons.append("No active display reports potential EDR headroom; request HDR-to-SDR tone mapping.")
        } else {
            switch hdrFormat {
            case .sdr: hdrPath = .nativeSDR
            case .hdr10Plus: hdrPath = .hdr10PlusMappedToEDR
            case .dolbyVision: hdrPath = .dolbyVisionMappedToEDR
            case .hdr10, .hlg, .unknownHDR: hdrPath = .hdrMappedToEDR
            }
        }

        if hdrFormat == .dolbyVision {
            reasons.append("This plan processes Dolby Vision metadata into the macOS EDR pipeline; it does not claim certified Dolby Vision output.")
        }

        var arguments = [
            "--no-config",
            "--load-scripts=no",
            "--ytdl=no",
            "--use-filedir-conf=no",
            "--vo=gpu-next",
            "--audio-channels=auto-safe",
        ]
        arguments.append(decode == .videoToolbox ? "--hwdec=videotoolbox" : "--hwdec=no")

        switch mode {
        case .automatic:
            arguments += ["--scale=lanczos", "--cscale=lanczos", "--dscale=mitchell"]
        case .maximumFidelity:
            arguments += ["--scale=ewa_lanczos", "--cscale=ewa_lanczos", "--dscale=mitchell", "--correct-downscaling=yes"]
        case .efficiency:
            arguments += ["--scale=bicubic", "--cscale=bilinear", "--dscale=bilinear"]
        }

        return PlaybackPlan(
            mode: mode,
            backend: "mpv external process (planned)",
            backendAvailable: mpvURL != nil,
            decodeStrategy: decode,
            hdrPath: hdrPath,
            audioPath: "decode to CoreAudio-compatible PCM; encoded passthrough not claimed",
            mpvArguments: arguments,
            fallbacks: fallbacks,
            reasons: reasons,
            verified: false
        )
    }
}
