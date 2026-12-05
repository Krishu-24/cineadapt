import AVFoundation

enum StreamAudioFormat {
    static let hasNativeDolbyDecoder: Bool = {
        var size: UInt32 = 0
        let width = MemoryLayout<AudioFormatID>.stride
        guard AudioFormatGetPropertyInfo(kAudioFormatProperty_DecodeFormatIDs, 0, nil, &size) == noErr,
              size > 0, size <= 4096, Int(size).isMultiple(of: width) else { return false }
        var decoders = Array(repeating: AudioFormatID(0), count: Int(size) / width)
        let result = decoders.withUnsafeMutableBytes {
            AudioFormatGetProperty(kAudioFormatProperty_DecodeFormatIDs, 0, nil, &size, $0.baseAddress!)
        }
        return result == noErr && decoders.contains(kAudioFormatEnhancedAC3)
    }()

    static func nativeDolby(_ track: StreamAudioTrack, cookie: Data) -> CMAudioFormatDescription? {
        guard track.supportsNativeDolby, cookie.count == 13 || cookie.count == 15 else { return nil }
        var asbd = AudioStreamBasicDescription(mSampleRate: 48_000, mFormatID: kAudioFormatEnhancedAC3,
            mFormatFlags: 0, mBytesPerPacket: 0, mFramesPerPacket: 1536, mBytesPerFrame: 0,
            mChannelsPerFrame: UInt32(track.channels), mBitsPerChannel: 0, mReserved: 0)
        var format: CMAudioFormatDescription?
        let status = cookie.withUnsafeBytes {
            CMAudioFormatDescriptionCreate(allocator: kCFAllocatorDefault, asbd: &asbd, layoutSize: 0,
                layout: nil, magicCookieSize: cookie.count, magicCookie: $0.baseAddress,
                extensions: nil, formatDescriptionOut: &format)
        }
        return status == noErr ? format : nil
    }

    static func speakerStereo() -> CMAudioFormatDescription? {
        var description = AudioStreamBasicDescription(mSampleRate: 48_000, mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, mBytesPerPacket: 8,
            mFramesPerPacket: 1, mBytesPerFrame: 8, mChannelsPerFrame: 2, mBitsPerChannel: 32, mReserved: 0)
        guard let layout = AVAudioChannelLayout(layoutTag: kAudioChannelLayoutTag_Stereo) else { return nil }
        return create(&description, layout: layout.layout, size: MemoryLayout<AudioChannelLayout>.size)
    }

    static func make(_ track: StreamAudioTrack) -> CMAudioFormatDescription? {
        var description = AudioStreamBasicDescription(
            mSampleRate: Double(track.rate), mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked,
            mBytesPerPacket: UInt32(track.channels * 4), mFramesPerPacket: 1,
            mBytesPerFrame: UInt32(track.channels * 4), mChannelsPerFrame: UInt32(track.channels),
            mBitsPerChannel: 32, mReserved: 0
        )
        switch track.layout {
        case .surround71WideBack, .surround71WideSide:
            return wideSurround(&description, rear: track.layout == .surround71WideBack)
        default:
            guard let tag = layoutTag(track.layout),
                  let layout = AVAudioChannelLayout(layoutTag: tag) else { return nil }
            return create(&description, layout: layout.layout, size: MemoryLayout<AudioChannelLayout>.size)
        }
    }

    private static func layoutTag(_ layout: StreamAudioLayout) -> AudioChannelLayoutTag? {
        switch layout {
        case .mono: return kAudioChannelLayoutTag_Mono
        case .stereo: return kAudioChannelLayoutTag_Stereo
        case .surround51: return kAudioChannelLayoutTag_WAVE_5_1_A
        case .surround51Back: return kAudioChannelLayoutTag_WAVE_5_1_B
        // FFmpeg's native order puts back surrounds before side surrounds.
        case .surround71: return kAudioChannelLayoutTag_WAVE_7_1
        case .surround71WideBack, .surround71WideSide: return nil
        }
    }

    private static func wideSurround(_ description: inout AudioStreamBasicDescription,
                                     rear: Bool) -> CMAudioFormatDescription? {
        // The wide layouts have different PCM order. Retain the labels that describe each sample.
        var labels: [AudioChannelLabel] = [
            kAudioChannelLabel_Left, kAudioChannelLabel_Right, kAudioChannelLabel_Center, kAudioChannelLabel_LFEScreen
        ]
        if rear {
            labels += [kAudioChannelLabel_RearSurroundLeft, kAudioChannelLabel_RearSurroundRight,
                       kAudioChannelLabel_LeftCenter, kAudioChannelLabel_RightCenter]
        } else {
            labels += [kAudioChannelLabel_LeftCenter, kAudioChannelLabel_RightCenter,
                       kAudioChannelLabel_LeftSurround, kAudioChannelLabel_RightSurround]
        }
        guard let offset = MemoryLayout<AudioChannelLayout>.offset(of: \.mChannelDescriptions) else { return nil }
        let size = offset + labels.count * MemoryLayout<AudioChannelDescription>.stride
        let storage = UnsafeMutableRawPointer.allocate(byteCount: size, alignment: MemoryLayout<AudioChannelLayout>.alignment)
        defer { storage.deallocate() }
        let initial = AudioChannelDescription(mChannelLabel: 0, mChannelFlags: [], mCoordinates: (0, 0, 0))
        storage.storeBytes(of: AudioChannelLayout(mChannelLayoutTag: kAudioChannelLayoutTag_UseChannelDescriptions,
            mChannelBitmap: [], mNumberChannelDescriptions: UInt32(labels.count), mChannelDescriptions: initial),
            as: AudioChannelLayout.self)
        for (index, label) in labels.enumerated() {
            let speaker = AudioChannelDescription(mChannelLabel: label, mChannelFlags: [], mCoordinates: (0, 0, 0))
            storage.storeBytes(of: speaker, toByteOffset: offset + index * MemoryLayout<AudioChannelDescription>.stride,
                               as: AudioChannelDescription.self)
        }
        return create(&description, layout: UnsafeRawPointer(storage).assumingMemoryBound(to: AudioChannelLayout.self),
                      size: size)
    }

    private static func create(_ description: inout AudioStreamBasicDescription,
                               layout: UnsafePointer<AudioChannelLayout>, size: Int) -> CMAudioFormatDescription? {
        var format: CMAudioFormatDescription?
        let status = CMAudioFormatDescriptionCreate(
            allocator: kCFAllocatorDefault, asbd: &description, layoutSize: size, layout: layout,
            magicCookieSize: 0, magicCookie: nil, extensions: nil, formatDescriptionOut: &format
        )
        return status == noErr ? format : nil
    }
}
