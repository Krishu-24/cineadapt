// Fixture-only inspection of audio buffers already queued to AVFoundation.
import AVFoundation
import CryptoKit

struct StreamAudioCheck {
    let frames, rate, channels: Int
    let tag: AudioChannelLayoutTag
    let labels: [AudioChannelLabel]
    let firstSamples: [Int32]
    let hash: String

    init?(_ sample: CMSampleBuffer) {
        guard let format = CMSampleBufferGetFormatDescription(sample),
              let description = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee,
              let block = CMSampleBufferGetDataBuffer(sample) else { return nil }
        var layoutSize = 0
        guard let layout = CMAudioFormatDescriptionGetChannelLayout(format, sizeOut: &layoutSize) else { return nil }
        tag = layout.pointee.mChannelLayoutTag
        frames = CMSampleBufferGetNumSamples(sample)
        rate = Int(description.mSampleRate)
        channels = Int(description.mChannelsPerFrame)
        let count = Int(layout.pointee.mNumberChannelDescriptions)
        if count > 0 {
            guard count <= 8, let offset = MemoryLayout<AudioChannelLayout>.offset(of: \.mChannelDescriptions),
                  layoutSize >= offset + count * MemoryLayout<AudioChannelDescription>.stride else { return nil }
            let descriptions = UnsafeRawPointer(layout).advanced(by: offset)
                .assumingMemoryBound(to: AudioChannelDescription.self)
            labels = (0..<count).map { descriptions[$0].mChannelLabel }
        } else {
            labels = []
        }
        let length = CMBlockBufferGetDataLength(block)
        guard (1...8).contains(channels), length >= channels * 4, length <= 2 * 1024 * 1024 else { return nil }
        var bytes = Data(count: length)
        let copied = bytes.withUnsafeMutableBytes { buffer in
            CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: buffer.count, destination: buffer.baseAddress!)
        }
        guard copied == noErr else { return nil }
        let localChannels = channels
        firstSamples = bytes.withUnsafeBytes { buffer in
            (0..<localChannels).map { buffer.loadUnaligned(fromByteOffset: $0 * 4, as: Int32.self) }
        }
        hash = SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
    }
}
