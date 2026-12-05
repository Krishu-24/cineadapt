import Foundation

private let streamQueue = DispatchQueue(label: "cineapt.streaming")

final class StreamReaderSession: NSObject, StreamProtocol {
    private var file: FileHandle?
    private var reader: OpaquePointer?
    private var deferredPacket: StreamPacket?
    private var ended = false
    #if CINEADAPT_OBJECTS
    private var speakerRenderer: SpeakerObjectRenderer?
    private var objectIndex: UInt8?
    #endif

    private static var supportsObjects: Bool {
        #if CINEADAPT_OBJECTS
        true
        #else
        false
        #endif
    }
    private var seekLimit: Int64 = 0

    func inspect(_ file: FileHandle, reply: @escaping (Data?) -> Void) {
        streamQueue.async {
            alarm(5)
            defer { alarm(0); try? file.close() }
            do { var headers = try MatroskaHeaders(file); reply(try headers.report()) }
            catch { reply(nil) }
        }
    }

    func open(_ file: FileHandle, reply: @escaping (Data?, Int32) -> Void) {
        streamQueue.async {
            guard !self.ended, self.reader == nil else { reply(nil, StreamOpenFailure.unreadable.rawValue); return }
            alarm(8)
            defer { alarm(0) }
            let segment = MatroskaHeaders.incompleteSegment(file)
            let indexDeadline = DispatchTime.now().uptimeNanoseconds + 6_000_000_000
            var info = CAStreamInfo()
            var error = CA_OPEN_UNREADABLE
            guard let reader = ca_open(file.fileDescriptor, &info, &error) else {
                let failure: StreamOpenFailure = error == CA_OPEN_HDR_UNSUPPORTED ? .unsupportedHDR
                    : segment != nil ? .incompleteFile : .unreadable
                reply(nil, failure.rawValue)
                return
            }
            self.reader = reader
            self.file = file
            if let segment {
                let points = PartialMatroskaIndex.scan(file, start: segment.start, fileSize: segment.fileSize,
                                                       deadline: indexDeadline)
                self.seekLimit = points.withUnsafeBufferPointer { ca_index_partial(reader, $0.baseAddress, $0.count) }
            } else {
                self.seekLimit = info.duration
            }
            let tracks: [StreamAudioTrack] = (0..<info.streamCount).compactMap { index in
                var entry = CAAudioTrack()
                guard ca_audio_track(reader, index, &entry) == 1 else { return nil }
                let codec: StreamAudioCodec
                switch entry.codec {
                case CA_FLAC: codec = .flac
                case CA_AAC: codec = .aac
                case CA_AC3: codec = .ac3
                case CA_EAC3: codec = .eac3
                case CA_TRUEHD: codec = .trueHD
                case CA_DTS: codec = .dts
                case CA_DTS_HD_MA: codec = .dtsHDMA
                case CA_DTS_HD_HRA: codec = .dtsHDHRA
                default: return nil
                }
                let layout: StreamAudioLayout
                switch entry.layout {
                case CA_MONO: layout = .mono
                case CA_STEREO: layout = .stereo
                case CA_5_1_SIDE: layout = .surround51
                case CA_5_1_BACK: layout = .surround51Back
                case CA_7_1: layout = .surround71
                case CA_7_1_WIDE_BACK: layout = .surround71WideBack
                case CA_7_1_WIDE_SIDE: layout = .surround71WideSide
                default: return nil
                }
                let objects: StreamObjectAudio?
                switch entry.objects {
                case CA_AUDIO_ATMOS: objects = .atmos
                case CA_AUDIO_DTS_X: objects = .dtsX
                default: objects = nil
                }
                guard layout.channels == Int(entry.channels) else { return nil }
                return StreamAudioTrack(id: Int(index), rate: Int(entry.sampleRate), codec: codec,
                                        layout: layout, sourceObjects: objects,
                                        language: Self.language(entry.languageASCII))
            }
            let subtitles: [StreamSubtitleTrack] = (0..<info.streamCount).compactMap { index in
                var letters: UInt32 = 0
                guard ca_subtitle_track(reader, index, &letters) == 1 else { return nil }
                return StreamSubtitleTrack(id: Int(index), language: Self.language(letters))
            }
            let chapters: [StreamChapter] = (0..<info.chapterCount).compactMap { index in
                var chapter = CAChapter()
                guard ca_chapter(reader, index, &chapter) == 1 else { return nil }
                let title = chapter.title.flatMap {
                    String(data: Data(bytes: $0, count: chapter.titleSize), encoding: .utf8)
                }
                return StreamChapter(id: Int(index), start: chapter.start, title: title)
            }
            let hdr: StreamHDR10? = info.hdr10 == 1 ? StreamHDR10(
                mastering: info.hdr.hasMastering == 1 ? withUnsafeBytes(of: &info.hdr.mastering) { Data($0) } : nil,
                lightLevels: info.hdr.hasLight == 1 ? withUnsafeBytes(of: &info.hdr.light) { Data($0) } : nil,
                fullRange: info.hdr.fullRange == 1, reorderFrames: Int(info.hdr.reorderFrames),
                hasHDR10Plus: info.hdr.hasHDR10Plus == 1
            ) : nil
            let dolbyConfig = info.dolbyConfigSize == 24 ? info.dolbyConfig.map {
                Data(bytes: $0, count: info.dolbyConfigSize)
            } : nil
            let frameRate = StreamFrameRate(numerator: Int(info.frameRateNumerator),
                                            denominator: Int(info.frameRateDenominator))
            let result = StreamInfo(codec: info.codec == CA_HEVC ? .hevc : .h264,
                                    width: Int(info.width), height: Int(info.height), audioIndex: Int(info.audioIndex),
                                    duration: info.duration, isIncomplete: segment != nil, seekLimit: self.seekLimit,
                                    videoConfig: Data(bytes: info.videoPrivate, count: Int(info.videoPrivateSize)),
                                    frameRate: frameRate.nominalFPS == nil ? nil : frameRate,
                                    hdr10: hdr, dolbyConfig: dolbyConfig, profile7Base: info.profile7Base == 1,
                                    enhancementConfig: segment == nil && (23...65_536).contains(info.enhancementConfigSize)
                                        ? info.enhancementConfig.map { Data(bytes: $0, count: info.enhancementConfigSize) } : nil,
                                    speakerObjectsAvailable: Self.supportsObjects && segment == nil,
                                    audioTracks: tracks, subtitles: subtitles, chapters: chapters)
            reply(try? JSONEncoder().encode(result), 0)
        }
    }

    private static func language(_ code: UInt32) -> String? {
        let letters: [UInt8] = [16, 8, 0].compactMap { shift in
            let byte = UInt8(truncatingIfNeeded: code >> shift)
            return byte == 0 ? nil : byte
        }
        return letters.isEmpty ? nil : String(decoding: letters, as: UTF8.self)
    }

    func read(reply: @escaping (Data?, Bool, Bool, Bool, Int32) -> Void) {
        streamQueue.async {
            guard let reader = self.reader else { reply(nil, false, false, false, StreamReadFailure.media.rawValue); return }
            alarm(8)
            defer { alarm(0) }
            var batch = Data()
            var sent = 0
            for _ in 0..<512 {
                if sent == StreamPacket.maximumBatchPackets { break }
                let packet: StreamPacket
                if let deferred = self.deferredPacket {
                    packet = deferred
                    self.deferredPacket = nil
                } else {
                    var item = CAPacket()
                    let status = ca_next(reader, &item)
                    if status == 0 {
                        #if CINEADAPT_OBJECTS
                        if let renderer = self.speakerRenderer, let index = self.objectIndex {
                            do {
                                if let final = try renderer.finish(streamIndex: index) { final.append(to: &batch) }
                            } catch {
                                reply(nil, false, false, false, (error as? SpeakerObjectRenderer.Failure)?.code ?? 7)
                                return
                            }
                        }
                        #endif
                        reply(batch, true, ca_hdr10plus_seen(reader) != 0, ca_dolby_rejected(reader) != 0, 0)
                        return
                    }
                    guard status > 0, let bytes = item.bytes, (0..<CA_MAX_TRACKS).contains(item.streamIndex),
                          item.size <= StreamPacket.maximumBytes, item.hdr10PlusSize <= StreamPacket.maximumHDR10PlusBytes,
                          item.dolbyRPUSize <= StreamPacket.maximumDolbyRPUBytes,
                          item.enhancementSize <= StreamPacket.maximumEnhancementBytes else {
                        var failure: StreamReadFailure = status == CA_READ_AUDIO_INVALID ? .audio : .media
                        if status == CA_READ_NATIVE_DOLBY_INVALID { failure = .nativeDolby }
                        #if CINEADAPT_OBJECTS
                        if status == CA_READ_AUDIO_INVALID, self.speakerRenderer != nil { failure = .objects }
                        #endif
                        reply(nil, false, false, false, failure.rawValue)
                        return
                    }
                    #if CINEADAPT_OBJECTS
                    if item.kind == 4, let renderer = self.speakerRenderer {
                        do {
                            self.objectIndex = UInt8(item.streamIndex)
                            guard let rendered = try renderer.push(item) else { continue }
                            packet = rendered
                            let packetSize = packet.size + StreamPacket.headerBytes
                            if !batch.isEmpty && batch.count + packetSize > 2 * 1024 * 1024 {
                                self.deferredPacket = packet
                                break
                            }
                            packet.append(to: &batch)
                            sent += 1
                            continue
                        } catch {
                            reply(nil, false, false, false, (error as? SpeakerObjectRenderer.Failure)?.code ?? 7)
                            return
                        }
                    }
                    #endif
                    let metadata = item.hdr10PlusSize > 0 ? item.hdr10Plus.map {
                        Data(bytes: $0, count: item.hdr10PlusSize)
                    } : nil
                    let dolbyRPU = item.dolbyRPUSize > 0 ? item.dolbyRPU.map {
                        Data(bytes: $0, count: item.dolbyRPUSize)
                    } : nil
                    let enhancement = item.enhancementSize > 0 ? item.enhancement.map {
                        Data(bytes: $0, count: item.enhancementSize)
                    } : nil
                    packet = StreamPacket(kind: UInt8(item.kind), streamIndex: UInt8(item.streamIndex),
                                          sync: item.sync == 1,
                                          frames: UInt32(item.frames), pts: item.pts, dts: item.dts,
                                          duration: item.duration, bytes: Data(bytes: bytes, count: item.size), hdr10Plus: metadata,
                                          dolbyRPU: dolbyRPU, enhancement: enhancement)
                }
                let packetSize = packet.size + StreamPacket.headerBytes
                if !batch.isEmpty && batch.count + packetSize > 2 * 1024 * 1024 {
                    self.deferredPacket = packet
                    break
                }
                packet.append(to: &batch)
                sent += 1
            }
            #if CINEADAPT_OBJECTS
            if batch.isEmpty, self.speakerRenderer != nil {
                reply(nil, false, false, false, StreamReadFailure.objects.rawValue)
                return
            }
            #endif
            reply(batch, false, ca_hdr10plus_seen(reader) != 0, ca_dolby_rejected(reader) != 0, 0)
        }
    }

    func seek(_ microseconds: Int64, audioIndex: Int32, objectOutput: Int32, profile7: Bool,
              reply: @escaping (Bool, Bool, Bool) -> Void) {
        streamQueue.async {
            guard let reader = self.reader, self.seekLimit > 0,
                  (0...self.seekLimit).contains(microseconds) else { reply(false, false, false); return }
            alarm(8)
            defer { alarm(0) }
            self.deferredPacket = nil
            #if CINEADAPT_OBJECTS
            self.speakerRenderer = nil
            self.objectIndex = nil
            #endif
            guard ca_seek(reader, microseconds, audioIndex) == 0 else { reply(false, false, false); return }
            let dualLayer = ca_profile7_packets(reader, profile7 ? 1 : 0) != 0
            let output = StreamObjectOutput(rawValue: objectOutput)
            if output == .nativeDolby {
                reply(true, ca_native_dolby_packets(reader) != 0, dualLayer)
                return
            }
            #if CINEADAPT_OBJECTS
            if let output, output.rendersObjects,
               let renderer = SpeakerObjectRenderer(output: output), ca_object_packets(reader, 1) != 0 {
                self.speakerRenderer = renderer
                reply(true, true, dualLayer)
                return
            }
            #endif
            reply(true, false, dualLayer)
        }
    }

    func invalidate() {
        streamQueue.async {
            self.ended = true
            if let reader = self.reader { ca_close(reader) }
            self.reader = nil
            self.deferredPacket = nil
            self.file = nil
            #if CINEADAPT_OBJECTS
            self.speakerRenderer = nil
            #endif
        }
    }
}

#if os(macOS)
private final class Listener: NSObject, NSXPCListenerDelegate {
    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection link: NSXPCConnection) -> Bool {
        let session = StreamReaderSession()
        link.exportedInterface = NSXPCInterface(with: StreamProtocol.self)
        link.exportedObject = session
        link.invalidationHandler = { session.invalidate() }
        link.interruptionHandler = { session.invalidate() }
        link.resume()
        return true
    }
}

@main private enum StreamingService {
    static func main() {
        signal(SIGALRM, SIG_DFL)
        let delegate = Listener()
        let listener = NSXPCListener.service()
        listener.delegate = delegate
        withExtendedLifetime(delegate) { listener.resume() }
    }
}

#endif
