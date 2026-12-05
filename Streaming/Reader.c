#include "Reader.h"
#include "HDR.h"
#ifdef CINEADAPT_FEL
#include "Profile7.h"
#endif
#include <libavcodec/avcodec.h>
#include <libavcodec/ac3_parser_internal.h>
#include <libavformat/avformat.h>
#include <libavutil/intreadwrite.h>
#include <libavutil/mem.h>
#include <libavutil/time.h>
#include <fcntl.h>
#include <math.h>
#include <string.h>
#include <stdlib.h>
#include <sys/stat.h>
#include <unistd.h>

#define IO_SIZE 65536
#define PACKET_MAX (8 * 1024 * 1024)

struct CAReader {
    int fd, video, audio, eof, channels, rate, hevcLengthBytes, hdr10;
    int64_t size, offset, deadline, origin;
    AVChannelLayout audioLayout;
    AVIOContext *io;
    AVFormatContext *format;
    AVCodecContext *decoder;
    AVPacket *packet;
    AVFrame *frame;
    int32_t *pcm;
    int pcmFrames, audioSyncPackets, objectPackets;
    int nativeDolby, nativeDolbyJOC;
    size_t dolbyCookieSize;
    uint8_t dolbyAudio[15 + 4096];
    int64_t pcmStart, audioSyncDeadline;
    int64_t trueHDPosition, trueHDAnchor;
    int trueHDSamples;
    uint8_t *videoConfig, *videoScratch;
    unsigned int videoScratchCapacity;
    int hdr10PlusSeen;
    CAHDR10Plus hdr10PlusPacket;
    CADolbyVision dolby;
#ifdef CINEADAPT_FEL
    CAProfile7 *profile7;
    const AVPacketSideData *enhancementConfig, *profile7Config;
    int baseConfigSize;
#endif
    unsigned int pcmCapacity;
};

static int expired(void *opaque) {
    return av_gettime_relative() >= ((CAReader *)opaque)->deadline;
}

static int readInput(void *opaque, uint8_t *data, int count) {
    CAReader *r = opaque;
    if (expired(r)) return AVERROR_EXIT;
    ssize_t n = pread(r->fd, data, count, r->offset);
    if (n <= 0) return n == 0 ? AVERROR_EOF : AVERROR(errno);
    r->offset += n;
    return (int)n;
}

static int64_t seekInput(void *opaque, int64_t offset, int whence) {
    CAReader *r = opaque;
    whence &= ~AVSEEK_FORCE;
    if (whence == AVSEEK_SIZE) return r->size;
    if (whence != SEEK_SET && whence != SEEK_CUR && whence != SEEK_END) return AVERROR(EINVAL);
    int64_t base = whence == SEEK_CUR ? r->offset : whence == SEEK_END ? r->size : 0, next;
    if (__builtin_add_overflow(base, offset, &next) || next < 0 || next > r->size) return AVERROR(EINVAL);
    return r->offset = next;
}

static int denyURL(AVFormatContext *ctx, AVIOContext **pb, const char *url, int flags, AVDictionary **options) {
    return AVERROR(EPERM);
}

static int64_t micros(const CAReader *r, int64_t value, AVRational base) {
    if (value == AV_NOPTS_VALUE) return INT64_MIN;
    int64_t converted = av_rescale_q(value, base, AV_TIME_BASE_Q), result;
    return __builtin_sub_overflow(converted, r->origin, &result) ? INT64_MIN : result;
}

void ca_close(CAReader *r) {
    if (!r) return;
#ifdef CINEADAPT_FEL
    ca_profile7_destroy(r->profile7);
#endif
    av_frame_free(&r->frame);
    av_packet_free(&r->packet);
    avcodec_free_context(&r->decoder);
    avformat_close_input(&r->format);
    if (r->io) av_freep(&r->io->buffer);
    avio_context_free(&r->io);
    av_free(r->pcm);
    av_free(r->videoConfig);
    av_free(r->videoScratch);
    ca_dolby_close(&r->dolby);
    av_free(r);
}

static CAAudioLayout supportedLayout(const AVChannelLayout *layout) {
    static const AVChannelLayout supported[] = {
        AV_CHANNEL_LAYOUT_MONO, AV_CHANNEL_LAYOUT_STEREO, AV_CHANNEL_LAYOUT_5POINT1,
        AV_CHANNEL_LAYOUT_5POINT1_BACK, AV_CHANNEL_LAYOUT_7POINT1,
        AV_CHANNEL_LAYOUT_7POINT1_WIDE_BACK, AV_CHANNEL_LAYOUT_7POINT1_WIDE
    };
    for (size_t i = 0; i < sizeof(supported) / sizeof(*supported); i++)
        if (!av_channel_layout_compare(layout, &supported[i])) return (CAAudioLayout)(i + 1);
    return 0;
}

static uint32_t languageASCII(const AVDictionary *metadata) {
    const AVDictionaryEntry *language = av_dict_get(metadata, "language", NULL, 0);
    uint32_t letters = 0;
    if (language) {
        const unsigned char *value = (const unsigned char *)language->value;
        int count = 0;
        for (; count < 3 && value[count] >= 'a' && value[count] <= 'z'; count++)
            letters = (letters << 8) | value[count];
        if (count < 2 || value[count]) letters = 0;
    }
    return letters;
}

static int dtsMasterProfile(int profile) {
    return profile == AV_PROFILE_DTS_HD_MA || profile == AV_PROFILE_DTS_HD_MA_X ||
           profile == AV_PROFILE_DTS_HD_MA_X_IMAX;
}

int ca_audio_track(const CAReader *r, int index, CAAudioTrack *out) {
    if (index < 0 || (unsigned)index >= r->format->nb_streams) return 0;
    const AVStream *stream = r->format->streams[index];
    const AVCodecParameters *p = stream->codecpar;
    if (p->codec_type != AVMEDIA_TYPE_AUDIO) return 0;
    CAAudioLayout layout = supportedLayout(&p->ch_layout);
    int highRate = p->codec_id == AV_CODEC_ID_TRUEHD || p->codec_id == AV_CODEC_ID_DTS;
    if (!layout ||
        p->sample_rate < 8000 || p->sample_rate > (highRate ? 192000 : 96000) ||
        p->extradata_size < 0 || p->extradata_size > 65536) return 0;
    CAAudioCodec codec;
    CAAudioObjects objects = CA_AUDIO_CHANNELS;
    switch (p->codec_id) {
        case AV_CODEC_ID_FLAC: codec = CA_FLAC; break;
        case AV_CODEC_ID_AAC: codec = CA_AAC; break;
        case AV_CODEC_ID_AC3: codec = CA_AC3; break;
        case AV_CODEC_ID_EAC3:
            codec = CA_EAC3;
            if (p->profile == AV_PROFILE_EAC3_DDP_ATMOS) objects = CA_AUDIO_ATMOS;
            break;
        case AV_CODEC_ID_TRUEHD:
            codec = CA_TRUEHD;
            if (p->profile == AV_PROFILE_TRUEHD_ATMOS) objects = CA_AUDIO_ATMOS;
            break;
        case AV_CODEC_ID_DTS:
            switch (p->profile) {
                case AV_PROFILE_DTS_HD_MA_X:
                case AV_PROFILE_DTS_HD_MA_X_IMAX:
                    objects = CA_AUDIO_DTS_X;
                    // DTS:X extends the DTS-HD MA channel decode.
                    /* fall through */
                case AV_PROFILE_DTS_HD_MA:
                    codec = CA_DTS_HD_MA;
                    break;
                case AV_PROFILE_DTS_HD_HRA:
                    codec = CA_DTS_HD_HRA;
                    break;
                default:
                    codec = CA_DTS;
                    break;
            }
            break;
        default: return 0;
    }
    *out = (CAAudioTrack){codec, layout, objects, p->ch_layout.nb_channels, p->sample_rate,
                         !!(stream->disposition & AV_DISPOSITION_DEFAULT), languageASCII(stream->metadata)};
    return 1;
}

int ca_subtitle_track(const CAReader *r, int index, uint32_t *language) {
    if (index < 0 || (unsigned)index >= r->format->nb_streams) return 0;
    const AVStream *stream = r->format->streams[index];
    if (stream->codecpar->codec_type != AVMEDIA_TYPE_SUBTITLE ||
        stream->codecpar->codec_id != AV_CODEC_ID_SUBRIP) return 0;
    if (language) *language = languageASCII(stream->metadata);
    return 1;
}

int ca_chapter(const CAReader *r, int index, CAChapter *out) {
    if (index < 0 || index >= 128 || (unsigned)index >= r->format->nb_chapters) return 0;
    const AVChapter *chapter = r->format->chapters[index];
    int64_t start = micros(r, chapter->start, chapter->time_base);
    if (start < -500000 || start >= r->format->duration) return 0;
    const AVDictionaryEntry *title = av_dict_get(chapter->metadata, "title", NULL, 0);
    size_t size = title ? strnlen(title->value, 128) : 0;
    *out = (CAChapter){FFMAX(0, start), size < 128 && title ? (const uint8_t *)title->value : NULL,
                       size < 128 ? size : 0};
    return 1;
}

static AVCodecContext *openAudio(const CAReader *r, int index) {
    CAAudioTrack track;
    if (!ca_audio_track(r, index, &track)) return NULL;
    const AVStream *stream = r->format->streams[index];
    const AVCodecParameters *p = stream->codecpar;
    const AVCodec *codec = avcodec_find_decoder(p->codec_id);
    if (!codec) return NULL;
    AVCodecContext *decoder = avcodec_alloc_context3(codec);
    if (!decoder) return NULL;
    if (avcodec_parameters_to_context(decoder, p) >= 0) {
        decoder->thread_count = 1;
        decoder->pkt_timebase = p->codec_id == AV_CODEC_ID_TRUEHD ? AV_TIME_BASE_Q : stream->time_base;
        if (p->codec_id == AV_CODEC_ID_TRUEHD || p->codec_id == AV_CODEC_ID_DTS)
            decoder->err_recognition = AV_EF_CRCCHECK | AV_EF_EXPLODE;
        if (avcodec_open2(decoder, codec, NULL) >= 0) return decoder;
    }
    avcodec_free_context(&decoder);
    return NULL;
}

static void setAudio(CAReader *r, int index, AVCodecContext *decoder) {
    avcodec_free_context(&r->decoder);
    r->decoder = decoder;
    r->audio = index;
    const AVCodecParameters *p = r->format->streams[index]->codecpar;
    // Only native channel masks from supportedLayout reach this point.
    r->audioLayout = p->ch_layout;
    r->channels = r->audioLayout.nb_channels;
    r->rate = p->sample_rate;
}

static void beginAudioSync(CAReader *r, int64_t target) {
    r->trueHDPosition = -1;
    r->trueHDSamples = 0;
    r->audioSyncPackets = r->decoder->codec_id == AV_CODEC_ID_TRUEHD ? 512 : 0;
    const AVStream *track = r->format->streams[r->audio];
    int64_t start = micros(r, track->start_time, track->time_base);
    if (start < 0 || start > r->format->duration) start = 0;
    r->audioSyncDeadline = r->audioSyncPackets ? FFMAX(target, start) + 1000000 : 0;
}

static int64_t trueHDPacketTime(CAReader *r, const AVPacket *packet, AVRational timeBase) {
    int samples = 0;
    // The access unit carries 40 samples at the base rate, doubled for each rate step.
    if (packet->size >= 8 && (AV_RB16(packet->data) & 0x0fff) * 2 == packet->size) {
        switch (r->rate) {
        case 44100: case 48000: samples = 40; break;
        case 88200: case 96000: samples = 80; break;
        case 176400: case 192000: samples = 160; break;
        }
    }
    int64_t pts = micros(r, packet->pts, timeBase);
    if (packet->pts == AV_NOPTS_VALUE) {
        // In Matroska, later packets of a lace can omit PTS and share their block's byte position.
        if (packet->pos < 0 || packet->pos != r->trueHDPosition || !samples ||
            r->trueHDSamples <= 0 || r->trueHDSamples >= 256 * samples) return INT64_MIN;
        pts = r->trueHDAnchor + av_rescale(r->trueHDSamples, AV_TIME_BASE, r->rate);
        r->trueHDSamples += samples;
    } else if (pts >= -60000000 && pts <= 172800000000) {
        r->trueHDPosition = packet->pos;
        r->trueHDAnchor = pts;
        r->trueHDSamples = samples;
    } else {
        return INT64_MIN;
    }
    return pts;
}

CAReader *ca_open(int fd, CAStreamInfo *info, CAOpenError *error) {
    *error = CA_OPEN_UNREADABLE;
    av_max_alloc(32 * 1024 * 1024);
    struct stat st;
    int flags = fcntl(fd, F_GETFL);
    if (flags < 0 || (flags & O_ACCMODE) != O_RDONLY ||
        fstat(fd, &st) || !S_ISREG(st.st_mode) || st.st_size <= 0) return NULL;
    CAReader *r = av_mallocz(sizeof(*r));
    if (!r) return NULL;
    r->fd = fd;
    r->size = st.st_size;
    r->video = r->audio = -1;
    r->deadline = av_gettime_relative() + 3000000;
    uint8_t *buffer = av_malloc(IO_SIZE);
    if (!buffer) goto fail;
    r->io = avio_alloc_context(buffer, IO_SIZE, 0, r, readInput, NULL, seekInput);
    if (!r->io) { av_free(buffer); goto fail; }
    r->format = avformat_alloc_context();
    if (!r->format) goto fail;
    r->format->pb = r->io;
    r->format->flags |= AVFMT_FLAG_CUSTOM_IO;
    r->format->io_open = denyURL;
    r->format->interrupt_callback = (AVIOInterruptCB){expired, r};
    r->format->max_streams = CA_MAX_TRACKS;
    r->format->probesize = 4 * 1024 * 1024;
    r->format->max_analyze_duration = 2000000;
    const AVInputFormat *mkv = av_find_input_format("matroska");
    if (!mkv || avformat_open_input(&r->format, NULL, mkv, NULL) < 0) goto fail;
    if (avformat_find_stream_info(r->format, NULL) < 0) goto fail;
    int preferred = -1, first = -1;
    for (unsigned i = 0; i < r->format->nb_streams; i++) {
        AVStream *s = r->format->streams[i];
        if (s->disposition & AV_DISPOSITION_ATTACHED_PIC) continue;
        if (s->codecpar->codec_type == AVMEDIA_TYPE_VIDEO && r->video < 0) r->video = (int)i;
        CAAudioTrack track;
        if (ca_audio_track(r, (int)i, &track)) {
            if (first < 0) first = (int)i;
            if (preferred < 0 && track.preferred) preferred = (int)i;
        }
    }
    if (r->video < 0 || first < 0 || r->format->duration <= 0 ||
        r->format->duration > 86400LL * AV_TIME_BASE) goto fail;
    AVCodecParameters *v = r->format->streams[r->video]->codecpar;
    if (v->width <= 0 || v->width > 3840 || v->height <= 0 || v->height > 2160 ||
        v->extradata_size < 7 || v->extradata_size > 65536 || v->extradata[0] != 1) goto fail;
    CAHDR10 hdr = {0};
    int dolby = ca_dolby_open(&r->dolby,
        av_packet_side_data_get(v->coded_side_data, v->nb_coded_side_data, AV_PKT_DATA_DOVI_CONF));
    int range = ca_picture_range(v, &hdr, r->dolby.profile7Base);
    if (range < 0 || dolby < 0 || (dolby && range != 1)) {
        *error = CA_OPEN_HDR_UNSUPPORTED;
        goto fail;
    }
    r->hdr10 = range;
    r->dolby.fullRange = hdr.fullRange;

    CAVideoCodec codec;
    const uint8_t *videoConfig = v->extradata;
    size_t configSize = v->extradata_size;
    if (v->codec_id == AV_CODEC_ID_H264) {
        codec = CA_H264;
    } else if (v->codec_id == AV_CODEC_ID_HEVC && v->extradata_size >= 23) {
        int profile = v->extradata[1] & 31;
        if (profile != 1 && profile != 2) goto fail;
        r->videoConfig = av_malloc(configSize);
        if (!r->videoConfig) goto fail;
        configSize = ca_hevc_config(videoConfig, configSize, r->hdr10 ? &hdr : NULL, &r->dolby, r->videoConfig);
        if (!configSize) {
            *error = CA_OPEN_HDR_UNSUPPORTED;
            goto fail;
        }
        videoConfig = r->videoConfig;
        codec = CA_HEVC;
        r->hevcLengthBytes = (v->extradata[21] & 3) + 1;
    } else {
        goto fail;
    }
#ifdef CINEADAPT_FEL
    if (r->dolby.profile7Base && !hdr.fullRange && r->hevcLengthBytes == 4) {
        const AVPacketSideData *enhancement = av_packet_side_data_get(v->coded_side_data,
            v->nb_coded_side_data, AV_PKT_DATA_HEVC_CONF);
        if (enhancement && enhancement->size >= 23 && enhancement->size <= 65536 &&
            enhancement->data[0] == 1 && (enhancement->data[21] & 3) == 3 &&
            (enhancement->data[1] & 31) == 2 && (enhancement->data[16] & 3) == 1 &&
            (enhancement->data[17] & 7) == 2 && (enhancement->data[18] & 7) == 2) {
            r->enhancementConfig = enhancement;
            r->profile7Config = av_packet_side_data_get(v->coded_side_data, v->nb_coded_side_data, AV_PKT_DATA_DOVI_CONF);
            r->baseConfigSize = (int)configSize;
        }
    }
#endif
    r->hdr10PlusSeen = hdr.hasHDR10Plus;
    r->origin = r->format->start_time == AV_NOPTS_VALUE ? 0 : r->format->start_time;
    int selected = preferred >= 0 ? preferred : first;
    AVCodecContext *decoder = openAudio(r, selected);
    if (!decoder && selected != first) {
        selected = first;
        decoder = openAudio(r, selected);
    }
    if (!decoder) goto fail;
    setAudio(r, selected, decoder);
    beginAudioSync(r, 0);
    r->packet = av_packet_alloc();
    r->frame = av_frame_alloc();
    if (!r->packet || !r->frame) goto fail;
    AVRational frameRate = av_guess_frame_rate(r->format, r->format->streams[r->video], NULL);
    *info = (CAStreamInfo){codec, v->width, v->height, r->audio, (int)r->format->nb_streams,
                          (int)FFMIN(128, r->format->nb_chapters),
                          r->format->duration, videoConfig, (int)configSize, r->hdr10, hdr,
                          r->dolby.enabled ? r->dolby.config : NULL,
                          r->dolby.enabled ? sizeof(r->dolby.config) : 0,
                          frameRate.num, frameRate.den, r->dolby.profile7Base};
#ifdef CINEADAPT_FEL
    if (r->enhancementConfig) {
        info->enhancementConfig = r->enhancementConfig->data;
        info->enhancementConfigSize = r->enhancementConfig->size;
    }
#endif
    return r;
fail:
    ca_close(r);
    return NULL;
}

static int32_t floatPCM(float sample) {
    if (!isfinite(sample)) return 0;
    if (sample >= 1) return INT32_MAX;
    if (sample <= -1) return INT32_MIN;
    return (int32_t)((double)sample * 2147483648.0);
}

static int emitPCM(CAReader *r, CAPacket *out) {
    int frames = r->pcmFrames;
    *out = (CAPacket){2, frames, 1, r->audio, r->pcmStart, INT64_MIN,
                      av_rescale(frames, AV_TIME_BASE, r->rate), (const uint8_t *)r->pcm,
                      (size_t)frames * r->channels * sizeof(int32_t)};
    r->pcmFrames = 0;
    return 1;
}

static int readPCM(CAReader *r, CAPacket *out) {
    AVFrame *frame = r->frame;
    while (!expired(r)) {
        if (!frame->nb_samples) {
            int result = avcodec_receive_frame(r->decoder, frame);
            if (result == AVERROR_EOF) return r->pcmFrames ? emitPCM(r, out) : 0;
            if (result == AVERROR(EAGAIN) ||
                (result == AVERROR_INVALIDDATA && r->audioSyncPackets > 0)) return 0;
            if (result < 0) return -1;
        }
        if (frame->nb_samples <= 0 || frame->nb_samples > 65536 || frame->sample_rate != r->rate ||
            av_channel_layout_compare(&frame->ch_layout, &r->audioLayout)) return -1;
        const AVStream *track = r->format->streams[r->audio];
        if (r->decoder->codec_id == AV_CODEC_ID_DTS) {
            int expected = track->codecpar->profile;
            int decoded = r->decoder->profile;
            if ((dtsMasterProfile(expected) && !dtsMasterProfile(decoded)) ||
                (expected == AV_PROFILE_DTS_HD_HRA && decoded != expected)) return -1;
        }
        enum AVSampleFormat packed = av_get_packed_sample_fmt(frame->format);
        if (packed != AV_SAMPLE_FMT_S16 && packed != AV_SAMPLE_FMT_S32 && packed != AV_SAMPLE_FMT_FLT) return -1;
        int64_t pts = r->decoder->codec_id == AV_CODEC_ID_TRUEHD ? frame->pts : micros(r, frame->pts, track->time_base);
        if (pts == INT64_MIN || pts < -60000000 || pts > 172800000000) return -1;
        if (r->pcmFrames) {
            int64_t expected = r->pcmStart + av_rescale(r->pcmFrames, AV_TIME_BASE, r->rate);
            // A Matroska timestamp can round to milliseconds even for sub-millisecond TrueHD frames.
            if (llabs(expected - pts) > 2000 || r->pcmFrames + frame->nb_samples > 65536)
                return emitPCM(r, out);
        } else {
            r->pcmStart = pts;
        }
        int frames = r->pcmFrames + frame->nb_samples;
        size_t bytes = (size_t)frames * r->channels * sizeof(int32_t);
        int32_t *pcm = av_fast_realloc(r->pcm, &r->pcmCapacity, bytes);
        if (!pcm) return -1;
        r->pcm = pcm;
        int32_t *destination = pcm + (size_t)r->pcmFrames * r->channels;
        int planar = av_sample_fmt_is_planar(frame->format);
        if (frame->format == AV_SAMPLE_FMT_S32) {
            memcpy(destination, frame->data[0], (size_t)frame->nb_samples * r->channels * sizeof(int32_t));
        } else {
            for (int i = 0; i < frame->nb_samples; i++) {
                for (int c = 0; c < r->channels; c++) {
                    int index = planar ? i : i * r->channels + c;
                    const uint8_t *plane = frame->extended_data[planar ? c : 0];
                    int32_t value;
                    switch (packed) {
                        case AV_SAMPLE_FMT_S16: value = (int32_t)((const int16_t *)plane)[index] * 65536; break;
                        case AV_SAMPLE_FMT_S32: value = ((const int32_t *)plane)[index]; break;
                        default: value = floatPCM(((const float *)plane)[index]); break;
                    }
                    destination[i * r->channels + c] = value;
                }
            }
        }
        r->pcmFrames = frames;
        r->audioSyncPackets = 0;
        r->audioSyncDeadline = 0;
        av_frame_unref(frame);
        // Keep ordinary surround frames intact and combine small audio frames into about 10 ms.
        if (frames >= r->rate / 100) return emitPCM(r, out);
    }
    return -1;
}

int ca_dolby_rejected(const CAReader *r) { return r->dolby.rejected; }

int ca_hdr10plus_seen(const CAReader *r) { return r->hdr10PlusSeen; }

static int nativeDolbyPacket(CAReader *r, CAPacket *out) {
    const AVPacket *packet = r->packet;
    const AVStream *stream = r->format->streams[r->audio];
    int64_t pts = micros(r, packet->pts, stream->time_base);
    if (pts < -60000000 || pts > 172800000000 || packet->size < 8 || packet->size > 4096 ||
        packet->flags & AV_PKT_FLAG_CORRUPT) return CA_READ_NATIVE_DOLBY_INVALID;

    AC3HeaderInfo *header = NULL;
    const int parsed = avpriv_ac3_parse_header(&header, packet->data, (size_t)packet->size);
    if (parsed < 0 || !header || header->frame_size != packet->size || header->substreamid != 0 ||
        header->frame_type != EAC3_FRAME_TYPE_INDEPENDENT || header->sample_rate != 48000 ||
        header->num_blocks != 6 || header->bitstream_id <= 10 || header->channels != r->channels ||
        header->bit_rate / 1000 > 8191) {
        av_free(header);
        return CA_READ_NATIVE_DOLBY_INVALID;
    }

    // Core Media uses the complete dec3 box as the format's magic cookie.
    if (!r->dolbyCookieSize) {
        uint8_t *cookie = r->dolbyAudio;
        const int complexity = header->complexity_index_type_a;
        if (r->nativeDolbyJOC && (!header->eac3_extension_type_a || !complexity)) {
            av_free(header);
            return CA_READ_NATIVE_DOLBY_INVALID;
        }
        r->dolbyCookieSize = complexity ? 15 : 13;
        AV_WB32(cookie, (uint32_t)r->dolbyCookieSize);
        memcpy(cookie + 4, "dec3", 4);
        AV_WB16(cookie + 8, (header->bit_rate / 1000) << 3);
        cookie[10] = (header->sr_code << 6) | (header->bitstream_id << 1);
        cookie[11] = (header->bitstream_mode << 4) | (header->channel_mode << 1) | header->lfe_on;
        cookie[12] = 0; // One independent substream, no dependent substreams.
        if (complexity) {
            cookie[13] = 1; // EC3 extension type A.
            cookie[14] = complexity;
        }
    }
    av_free(header);
    memcpy(r->dolbyAudio + r->dolbyCookieSize, packet->data, (size_t)packet->size);
    *out = (CAPacket){5, 1536, 1, r->audio, pts, INT64_MIN, 32000, r->dolbyAudio,
                      r->dolbyCookieSize + (size_t)packet->size};
    return 1;
}

int ca_next(CAReader *r, CAPacket *out) {
    r->deadline = av_gettime_relative() + 2000000;
    av_packet_unref(r->packet);
    for (int attempts = 0; attempts < 4096 && !expired(r); attempts++) {
        int pcm = (r->objectPackets || r->nativeDolby) ? 0 : readPCM(r, out);
        if (pcm > 0) return pcm;
        if (pcm < 0) return CA_READ_AUDIO_INVALID;
        if (r->eof) {
            if (r->audioSyncDeadline) return CA_READ_AUDIO_INVALID;
            return r->pcmFrames ? emitPCM(r, out) : 0;
        }
        int result = av_read_frame(r->format, r->packet);
        if (result == AVERROR_EOF) {
            r->eof = 1;
            if (!r->objectPackets && !r->nativeDolby && avcodec_send_packet(r->decoder, NULL) < 0) return CA_READ_AUDIO_INVALID;
            continue;
        }
        if (result < 0) return -1;
        if ((r->packet->stream_index == r->video || r->packet->stream_index == r->audio) &&
            (r->packet->size < 0 || r->packet->size > PACKET_MAX)) return -1;
        if (r->packet->stream_index == r->video && r->packet->size > 0) {
            const AVPacket *packet = r->packet;
            const AVPacketSideData *sideHDR10Plus = av_packet_side_data_get(
                packet->side_data, packet->side_data_elems, AV_PKT_DATA_DYNAMIC_HDR10_PLUS);
            if (ca_unsupported_hdr(packet->side_data, packet->side_data_elems) ||
                av_packet_side_data_get(packet->side_data, packet->side_data_elems, AV_PKT_DATA_DOVI_CONF) ||
                (!r->hdr10 && (sideHDR10Plus || ca_static_hdr(packet->side_data, packet->side_data_elems)))) return -1;
            size_t contentSize = (size_t)packet->size;
            const uint8_t *content = packet->data;
            CAHDR10Plus *hdr10Plus = &r->hdr10PlusPacket;
            hdr10Plus->size = 0;
            hdr10Plus->seen = hdr10Plus->ambiguous = 0;
            ca_dolby_start_sample(&r->dolby);
            if (r->hevcLengthBytes) {
                content = ca_hevc_sample(content, &contentSize, r->hevcLengthBytes, r->hdr10,
                                         hdr10Plus, &r->dolby, &r->videoScratch, &r->videoScratchCapacity);
                if (!content) return -1;
            }
            ca_hdr10plus_container(sideHDR10Plus, hdr10Plus);
            r->hdr10PlusSeen |= hdr10Plus->seen;
            if (!contentSize) {
                av_packet_unref(r->packet);
                continue;
            }
            AVRational base = r->format->streams[r->video]->time_base;
            int64_t pts = micros(r, r->packet->pts, base);
            if (pts == INT64_MIN) return -1;
            // The demuxer can drop damaged TrueHD before it reaches the decoder.
            if (r->audioSyncDeadline && pts > r->audioSyncDeadline) return CA_READ_AUDIO_INVALID;
            int64_t duration = r->packet->duration > 0
                ? av_rescale_q(r->packet->duration, base, AV_TIME_BASE_Q) : 0;
            *out = (CAPacket){1, 1, !!(r->packet->flags & AV_PKT_FLAG_KEY), r->video, pts,
                              micros(r, r->packet->dts, base), duration,
                              content, contentSize, hdr10Plus->bytes, hdr10Plus->size,
                              r->dolby.rpu, r->dolby.rpuSize};
#ifdef CINEADAPT_FEL
            if (r->profile7)
                out->enhancement = ca_profile7_read(r->profile7, packet, content, contentSize, &out->enhancementSize);
#endif
            return 1;
        }
        int index = r->packet->stream_index;
        if (r->packet->size > 0 && r->packet->size <= 4096 && r->packet->duration > 0 &&
            ca_subtitle_track(r, index, NULL)) {
            AVRational base = r->format->streams[index]->time_base;
            int64_t pts = micros(r, r->packet->pts, base);
            int64_t duration = av_rescale_q(r->packet->duration, base, AV_TIME_BASE_Q);
            if (pts >= -60000000 && pts <= 172800000000 && duration > 0) {
                *out = (CAPacket){3, 1, 1, index, pts, INT64_MIN, FFMIN(duration, 30000000),
                                  r->packet->data, (size_t)r->packet->size};
                return 1;
            }
        }
        if (index == r->audio && r->nativeDolby) return nativeDolbyPacket(r, out);
        if (index == r->audio && r->decoder->codec_id == AV_CODEC_ID_TRUEHD) {
            AVRational base = r->format->streams[index]->time_base;
            int64_t pts = trueHDPacketTime(r, r->packet, base);
            if (pts < -60000000 || pts > 172800000000) return CA_READ_AUDIO_INVALID;
            if (r->objectPackets) {
                if (r->packet->size <= 0 || r->packet->size > 65536) return CA_READ_AUDIO_INVALID;
                *out = (CAPacket){4, 1, 1, index, pts, INT64_MIN, 0, r->packet->data, (size_t)r->packet->size};
                return 1;
            }
            r->packet->pts = r->packet->dts = pts;
            r->packet->duration = av_rescale_q(r->packet->duration, base, AV_TIME_BASE_Q);
            r->packet->time_base = AV_TIME_BASE_Q;
        }
        if (index == r->audio) {
            result = avcodec_send_packet(r->decoder, r->packet);
            if (r->audioSyncPackets > 0) {
                r->audioSyncPackets--;
                // After a seek, TrueHD can start between major sync frames.
                if (result == AVERROR_INVALIDDATA && r->audioSyncPackets > 0) result = 0;
            }
        } else {
            result = 0;
        }
        av_packet_unref(r->packet);
        if (result < 0) return CA_READ_AUDIO_INVALID;
    }
    return -1;
}

int64_t ca_index_partial(CAReader *r, const CAPartialSeekPoint *points, size_t count) {
    AVStream *stream = r->format->streams[r->video];
    if (count < 2 || count > 8192) return 0;
    int64_t last = 0, offset = -1;
    size_t added = 0;
    for (size_t i = 0; i < count; i++) {
        const CAPartialSeekPoint *point = &points[i];
        if (point->timestamp < 0 || point->clusterOffset <= offset || point->clusterOffset >= r->size) break;
        int64_t current = micros(r, point->timestamp, stream->time_base);
        if (current < -500000 || current >= r->format->duration || current > last + 12000000) break;
        if (added && current <= last) continue;
        if (av_add_index_entry(stream, point->clusterOffset, point->timestamp, 0, 0, AVINDEX_KEYFRAME) < 0) break;
        last = current;
        offset = point->clusterOffset;
        added++;
    }
    // Keep the last indexed cluster available as a boundary, with decode time after the last allowed target.
    return added >= 2 && last > 250000 ? last - 250000 : 0;
}

int ca_seek(CAReader *r, int64_t target, int audioIndex) {
    int64_t absolute;
    if (target < 0 || target >= r->format->duration ||
        __builtin_add_overflow(target, r->origin, &absolute)) return -1;
    r->deadline = av_gettime_relative() + 3000000;
    int64_t ts = av_rescale_q(absolute, AV_TIME_BASE_Q, r->format->streams[r->video]->time_base);
    AVCodecContext *decoder = NULL;
    if (audioIndex >= 0 && audioIndex != r->audio) {
        decoder = openAudio(r, audioIndex);
        if (!decoder) return -1;
    }
    // The generic seek can return its last indexed position after an interrupted scan.
    if (av_seek_frame(r->format, r->video, ts, AVSEEK_FLAG_BACKWARD) < 0 || expired(r)) {
        avcodec_free_context(&decoder);
        return -1;
    }
    if (decoder) setAudio(r, audioIndex, decoder);
    else avcodec_flush_buffers(r->decoder);
    av_frame_unref(r->frame);
    r->pcmFrames = 0;
    r->objectPackets = 0;
    r->nativeDolby = 0;
    r->dolbyCookieSize = 0;
    beginAudioSync(r, target);
    ca_dolby_flush(&r->dolby);
    r->eof = 0;
    return 0;
}

int ca_profile7_packets(CAReader *r, int enabled) {
#ifdef CINEADAPT_FEL
    ca_profile7_destroy(r->profile7);
    r->profile7 = NULL;
    if (enabled && r->enhancementConfig)
        r->profile7 = ca_profile7_create(r->videoConfig, (size_t)r->baseConfigSize, r->enhancementConfig->data,
                                        r->enhancementConfig->size, r->profile7Config);
    return r->profile7 != NULL;
#else
    return 0;
#endif
}

int ca_native_dolby_packets(CAReader *r) {
    CAAudioTrack track;
    r->nativeDolby = ca_audio_track(r, r->audio, &track) && track.codec == CA_EAC3 && track.sampleRate == 48000;
    r->nativeDolbyJOC = r->nativeDolby && track.objects == CA_AUDIO_ATMOS;
    return r->nativeDolby;
}

int ca_object_packets(CAReader *r, int enabled) {
    CAAudioTrack track;
    r->objectPackets = enabled && ca_audio_track(r, r->audio, &track) && track.codec == CA_TRUEHD &&
        track.objects == CA_AUDIO_ATMOS && track.sampleRate == 48000;
    if (r->objectPackets) {
        r->audioSyncPackets = 0;
        r->audioSyncDeadline = 0;
    }
    return r->objectPackets;
}
