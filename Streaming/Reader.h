#ifndef CINEADAPT_STREAM_READER
#define CINEADAPT_STREAM_READER
#include <stdint.h>
#include <stddef.h>

#define CA_MAX_TRACKS 64

typedef struct CAReader CAReader;
typedef enum { CA_H264 = 1, CA_HEVC } CAVideoCodec;
typedef enum { CA_FLAC = 1, CA_AAC, CA_AC3, CA_EAC3, CA_TRUEHD, CA_DTS, CA_DTS_HD_MA, CA_DTS_HD_HRA } CAAudioCodec;
typedef enum { CA_OPEN_UNREADABLE = 1, CA_OPEN_HDR_UNSUPPORTED } CAOpenError;
typedef struct {
    uint8_t mastering[24];
    uint8_t light[4];
    int hasMastering, hasLight, fullRange, reorderFrames, hasHDR10Plus;
} CAHDR10;
typedef struct {
    CAVideoCodec codec;
    int width, height, audioIndex, streamCount, chapterCount;
    int64_t duration;
    const uint8_t *videoPrivate;
    int videoPrivateSize, hdr10;
    CAHDR10 hdr;
    const uint8_t *dolbyConfig;
    size_t dolbyConfigSize;
    int frameRateNumerator, frameRateDenominator, profile7Base;
    const uint8_t *enhancementConfig;
    size_t enhancementConfigSize;
} CAStreamInfo;
typedef enum {
    CA_MONO = 1, CA_STEREO, CA_5_1_SIDE, CA_5_1_BACK, CA_7_1, CA_7_1_WIDE_BACK, CA_7_1_WIDE_SIDE
} CAAudioLayout;
typedef enum { CA_AUDIO_CHANNELS = 0, CA_AUDIO_ATMOS, CA_AUDIO_DTS_X } CAAudioObjects;
typedef struct {
    CAAudioCodec codec;
    CAAudioLayout layout;
    CAAudioObjects objects;
    int channels, sampleRate, preferred;
    uint32_t languageASCII;
} CAAudioTrack;
typedef struct {
    int64_t start;
    const uint8_t *title;
    size_t titleSize;
} CAChapter;
typedef struct {
    int kind, frames, sync, streamIndex;
    int64_t pts, dts, duration;
    const uint8_t *bytes;
    size_t size;
    const uint8_t *hdr10Plus;
    size_t hdr10PlusSize;
    const uint8_t *dolbyRPU;
    size_t dolbyRPUSize;
    const uint8_t *enhancement;
    size_t enhancementSize;
} CAPacket;

typedef struct {
    int64_t timestamp, clusterOffset;
} CAPartialSeekPoint;

int64_t ca_index_partial(CAReader *r, const CAPartialSeekPoint *points, size_t count);
CAReader *ca_open(int fd, CAStreamInfo *info, CAOpenError *error);
enum { CA_READ_AUDIO_INVALID = -2, CA_READ_NATIVE_DOLBY_INVALID = -3 };
// Bytes remain valid until the next read/seek/close. Times are microseconds.
int ca_next(CAReader *r, CAPacket *out);
// A negative audio index keeps the current track.
int ca_seek(CAReader *r, int64_t microseconds, int audioIndex);
int ca_object_packets(CAReader *r, int enabled);
int ca_native_dolby_packets(CAReader *r);
int ca_profile7_packets(CAReader *r, int enabled);
int ca_audio_track(const CAReader *r, int index, CAAudioTrack *out);
int ca_subtitle_track(const CAReader *r, int index, uint32_t *language);
int ca_chapter(const CAReader *r, int index, CAChapter *out);
int ca_dolby_rejected(const CAReader *r);
int ca_hdr10plus_seen(const CAReader *r);
void ca_close(CAReader *r);
#endif
