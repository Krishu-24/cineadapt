#include "HDR.h"
#include <libavcodec/avcodec.h>
#include <libavcodec/hevc/parse.h>
#include <libavutil/intreadwrite.h>
#include <libavutil/hdr_dynamic_metadata.h>
#include <libavutil/mem.h>
#include <libavutil/mastering_display_metadata.h>
#include <libavutil/mathematics.h>
#include <string.h>

int ca_unsupported_hdr(const AVPacketSideData *data, int count) {
    return !!av_packet_side_data_get(data, count, AV_PKT_DATA_DYNAMIC_HDR_SMPTE_2094_APP5);
}

int ca_static_hdr(const AVPacketSideData *data, int count) {
    return av_packet_side_data_get(data, count, AV_PKT_DATA_MASTERING_DISPLAY_METADATA) ||
           av_packet_side_data_get(data, count, AV_PKT_DATA_CONTENT_LIGHT_LEVEL);
}

static int64_t fixedPoint(AVRational value, int64_t scale, int64_t maximum) {
    if (value.den <= 0 || value.num < 0) return -1;
    int64_t result = av_rescale(value.num, scale, value.den);
    return result <= maximum ? result : -1;
}

static int writeMastering(uint8_t bytes[24], const AVMasteringDisplayMetadata *metadata) {
    if (!metadata->has_primaries || !metadata->has_luminance) return 0;
    // FFmpeg uses RGB order. SMPTE ST 2086 payload uses G, B, R.
    for (int point = 0; point < 4; point++) {
        const AVRational *pair = point == 3 ? metadata->white_point :
            metadata->display_primaries[(point + 1) % 3];
        for (int component = 0; component < 2; component++) {
            int64_t value = fixedPoint(pair[component], 50000, 50000);
            if (value < 0) return 0;
            AV_WB16(bytes + point * 4 + component * 2, value);
        }
    }
    int64_t max = fixedPoint(metadata->max_luminance, 10000, 100000000);
    int64_t min = fixedPoint(metadata->min_luminance, 10000, 100000000);
    if (min < 0 || max <= min) return 0;
    AV_WB32(bytes + 16, max);
    AV_WB32(bytes + 20, min);
    return 1;
}

typedef struct {
    int primaries, transfer, matrix;
} ColorSignal;

static int reconcile(int container, int elementary, int unspecified) {
    if (container == unspecified) return elementary;
    if (elementary == unspecified || container == elementary) return container;
    return -1;
}

static int colorSignal(const AVCodecParameters *video, ColorSignal *color, int *fullRange, int *reorderFrames,
                       int requireMain10SPS) {
    int fields[] = {video->color_primaries, video->color_trc, video->color_space};
    int bitstreamFullRange = -1;
    int valid = 1;
    if (video->codec_id == AV_CODEC_ID_HEVC) {
        // Use the HEVC parser bundled with the pinned FFmpeg build, without opening a decoder.
        HEVCParamSets parameters = {0};
        HEVCSEI sei = {0};
        int lengthPrefixed = 0, lengthSize = 0;
        AVCodecContext *context = avcodec_alloc_context3(NULL);
        if (!context) return 0;
        int status = ff_hevc_decode_extradata(video->extradata, video->extradata_size, &parameters, &sei,
                                             &lengthPrefixed, &lengthSize, AV_EF_EXPLODE, 0, context);
        valid = status >= 0 && lengthPrefixed;
        int foundSPS = 0;
        for (unsigned i = 0; valid && i < HEVC_MAX_SPS_COUNT; i++) {
            const HEVCSPS *sps = parameters.sps_list[i];
            if (!sps) continue;
            foundSPS = 1;
            if (requireMain10SPS && (sps->bit_depth != 10 || sps->bit_depth_chroma != 10 ||
                                     sps->chroma_format_idc != 1)) {
                valid = 0;
                break;
            }
            for (int layer = 0; layer < sps->max_sub_layers && layer < HEVC_MAX_SUB_LAYERS; layer++)
                *reorderFrames = FFMAX(*reorderFrames, sps->temporal_layer[layer].num_reorder_pics);
            if (!sps->vui_present) continue;
            const H2645VUI *vui = &sps->vui.common;
            if (vui->colour_description_present_flag) {
                fields[0] = reconcile(fields[0], vui->colour_primaries, AVCOL_PRI_UNSPECIFIED);
                fields[1] = reconcile(fields[1], vui->transfer_characteristics, AVCOL_TRC_UNSPECIFIED);
                fields[2] = reconcile(fields[2], vui->matrix_coeffs, AVCOL_SPC_UNSPECIFIED);
            }
            if (vui->video_signal_type_present_flag) {
                if (bitstreamFullRange >= 0 && bitstreamFullRange != vui->video_full_range_flag) valid = 0;
                bitstreamFullRange = vui->video_full_range_flag;
            }
        }
        if (requireMain10SPS && !foundSPS) valid = 0;
        ff_hevc_ps_uninit(&parameters);
        ff_hevc_reset_sei(&sei);
        avcodec_free_context(&context);
    }
    if (video->color_range != AVCOL_RANGE_UNSPECIFIED && bitstreamFullRange >= 0 &&
        (video->color_range == AVCOL_RANGE_JPEG) != bitstreamFullRange) valid = 0;
    *fullRange = video->color_range == AVCOL_RANGE_UNSPECIFIED ?
        bitstreamFullRange == 1 : video->color_range == AVCOL_RANGE_JPEG;
    *color = (ColorSignal){fields[0], fields[1], fields[2]};
    return valid && fields[0] >= 0 && fields[1] >= 0 && fields[2] >= 0;
}

int ca_picture_range(const AVCodecParameters *video, CAHDR10 *hdr, int requireMain10SPS) {
    const AVPacketSideData *data = video->coded_side_data;
    int count = video->nb_coded_side_data;
    ColorSignal color;
    hdr->hasHDR10Plus = !!av_packet_side_data_get(data, count, AV_PKT_DATA_DYNAMIC_HDR10_PLUS);
    if (ca_unsupported_hdr(data, count) ||
        !colorSignal(video, &color, &hdr->fullRange, &hdr->reorderFrames, requireMain10SPS) ||
        color.transfer == AVCOL_TRC_ARIB_STD_B67) return -1;
    if (color.transfer != AVCOL_TRC_SMPTE2084) {
        return color.primaries == AVCOL_PRI_BT2020 || hdr->hasHDR10Plus || ca_static_hdr(data, count) ? -1 : 0;
    }
    if (video->codec_id != AV_CODEC_ID_HEVC || video->extradata_size < 23 ||
        (video->extradata[1] & 31) != 2 ||
        (video->extradata[16] & 3) != 1 ||
        (video->extradata[17] & 7) != 2 || (video->extradata[18] & 7) != 2 ||
        color.primaries != AVCOL_PRI_BT2020 || color.matrix != AVCOL_SPC_BT2020_NCL) return -1;

    const AVPacketSideData *mastering = av_packet_side_data_get(data, count, AV_PKT_DATA_MASTERING_DISPLAY_METADATA);
    if (mastering && mastering->size == sizeof(AVMasteringDisplayMetadata)) {
        AVMasteringDisplayMetadata value;
        memcpy(&value, mastering->data, sizeof(value));
        hdr->hasMastering = writeMastering(hdr->mastering, &value);
    }
    const AVPacketSideData *light = av_packet_side_data_get(data, count, AV_PKT_DATA_CONTENT_LIGHT_LEVEL);
    if (light && light->size == sizeof(AVContentLightMetadata)) {
        AVContentLightMetadata value;
        memcpy(&value, light->data, sizeof(value));
        if (value.MaxCLL && value.MaxCLL <= 10000 && value.MaxFALL <= value.MaxCLL) {
            AV_WB16(hdr->light, value.MaxCLL);
            AV_WB16(hdr->light + 2, value.MaxFALL);
            hdr->hasLight = 1;
        }
    }
    return 1;
}

static int readSEIValue(const uint8_t *bytes, size_t count, size_t *offset) {
    int value = 0;
    while (*offset < count) {
        int next = bytes[(*offset)++];
        value += next;
        if (next != 255) return value;
    }
    return -1;
}

// Keep one validated payload per sample. Conflicting payloads leave the static base intact.
static void recordHDR10Plus(CAHDR10Plus *metadata, const uint8_t *data, size_t size) {
    metadata->seen = 1;
    if (metadata->ambiguous || size <= 6 || size > sizeof(metadata->bytes) || data[6] != 1) return;
    AVDynamicHDRPlus parsed = {0};
    if (av_dynamic_hdr_plus_from_t35(&parsed, data + 6, size - 6) < 0) return;
    if (metadata->size && (metadata->size != size || memcmp(metadata->bytes, data, size))) {
        metadata->ambiguous = 1;
        metadata->size = 0;
        return;
    }
    memcpy(metadata->bytes, data, size);
    metadata->size = size;
}

void ca_hdr10plus_container(const AVPacketSideData *side, CAHDR10Plus *metadata) {
    if (!side) return;
    metadata->seen = 1;
    if (side->size != sizeof(AVDynamicHDRPlus) || metadata->ambiguous) return;
    AVDynamicHDRPlus value;
    memcpy(&value, side->data, sizeof(value));
    // Matroska's demuxer has validated the bitfields and set the rational denominators.
    // Serialize only the single-window form with no sampled luminance grid or saturation transform.
    const AVHDRPlusColorTransformParams *params = &value.params[0];
    if (value.application_version != 1 || value.num_windows != 1 ||
        value.targeted_system_display_actual_peak_luminance_flag ||
        value.mastering_display_actual_peak_luminance_flag ||
        params->color_saturation_mapping_flag ||
        params->num_distribution_maxrgb_percentiles > 15 ||
        params->num_bezier_curve_anchors > 15) return;
    uint8_t payload[CA_HDR10_PLUS_MAX] = {0xb5, 0, 0x3c, 0, 1, 4};
    uint8_t *body = payload + 6;
    size_t size = sizeof(payload) - 6;
    if (av_dynamic_hdr_plus_to_t35(&value, &body, &size) < 0 || size > sizeof(payload) - 6) return;
    recordHDR10Plus(metadata, payload, size + 6);
}

#define SEI_LIMIT 16384

static void readStaticSEI(CAHDR10 *hdr, int type, const uint8_t *payload, int size) {
    if (type == 137 && size == 24 && !hdr->hasMastering) {
        int valid = AV_RB32(payload + 16) <= 100000000 &&
                    AV_RB32(payload + 16) > AV_RB32(payload + 20);
        for (int point = 0; point < 16; point += 2) valid &= AV_RB16(payload + point) <= 50000;
        if (valid) {
            memcpy(hdr->mastering, payload, 24);
            hdr->hasMastering = 1;
        }
    }
    if (type == 144 && size == 4 && !hdr->hasLight) {
        unsigned peak = AV_RB16(payload), average = AV_RB16(payload + 2);
        if (peak && peak <= 10000 && average <= peak) {
            memcpy(hdr->light, payload, 4);
            hdr->hasLight = 1;
        }
    }
}

// Return original length when unchanged, zero for a removed NAL, or a negative error.
static int filterNAL(const uint8_t *nal, size_t size, int hdr10, CAHDR10 *configHDR,
                     CAHDR10Plus *metadata, CADolbyVision *dolby, uint8_t *replacement) {
    if (size < 2) return -1;
    unsigned type = (nal[0] >> 1) & 63;
    unsigned layer = ((nal[0] & 1) << 5) | (nal[1] >> 3);
    if ((nal[0] & 0x80) || !(nal[1] & 7) || layer != 0) return -1;
    if (type == 63) {
        // Profile 7 can wrap a second HEVC stream in NAL type 63. Keep it out of the base decoder.
        if (!dolby || !dolby->profile7Base || nal[1] != 1 || size < 5 ||
            (nal[2] & 0x81) || (nal[3] & 0xf8) || !(nal[3] & 7) || ((nal[2] >> 1) & 63) > 40) return -1;
        return 0;
    }
    if (type == 62) {
        if (!dolby) return -1;
        if (dolby->profile7Base) return nal[1] == 1 && size > 2 ? 0 : -1;
        if (!dolby->enabled) return -1;
        if (!configHDR) ca_dolby_rpu(dolby, nal, size);
        return 0;
    }
    if (type != 39 && type != 40) return (int)size;

    uint8_t rbsp[SEI_LIMIT];
    if (size - 2 > sizeof(rbsp)) return -1;
    size_t length = ca_unescape_nal(nal + 2, size - 2, rbsp);

    size_t kept = 0, offset = 0;
    while (offset < length && !(rbsp[offset] == 0x80 && offset + 1 == length)) {
        size_t start = offset;
        int message = readSEIValue(rbsp, length, &offset);
        int count = readSEIValue(rbsp, length, &offset);
        if (message < 0 || count < 0 || (size_t)count > length - offset) return -1;
        const uint8_t *payload = rbsp + offset;
        offset += count;
        static const uint8_t hdr10plus[] = {0xb5, 0x00, 0x3c, 0x00, 0x01, 0x04};
        if (message == 4 && (size_t)count >= sizeof(hdr10plus) &&
            !memcmp(payload, hdr10plus, sizeof(hdr10plus))) {
            if (!hdr10) return -1;
            if (metadata) recordHDR10Plus(metadata, payload, count);
            if (configHDR) configHDR->hasHDR10Plus = 1;
            continue;
        }
        if (message == 147 || (!hdr10 && (message == 137 || message == 144))) return -1;
        if (configHDR) readStaticSEI(configHDR, message, payload, count);
        if (kept != start) memmove(rbsp + kept, rbsp + start, offset - start);
        kept += offset - start;
    }
    if (offset >= length) return -1;
    if (kept == offset) return (int)size;
    if (!kept) return 0;

    rbsp[kept++] = 0x80;
    replacement[0] = nal[0];
    replacement[1] = nal[1];
    size_t written = 2;
    int zeroes = 0;
    for (size_t i = 0; i < kept; i++) {
        uint8_t value = rbsp[i];
        if (zeroes == 2 && value <= 3) {
            if (written >= size) return -1;
            replacement[written++] = 3;
            zeroes = 0;
        }
        if (written >= size) return -1;
        replacement[written++] = value;
        zeroes = value ? 0 : FFMIN(zeroes + 1, 2);
    }
    return written < size ? (int)written : -1;
}

size_t ca_hevc_config(const uint8_t *config, size_t size, CAHDR10 *hdr, CADolbyVision *dolby, uint8_t *output) {
    if (size < 23) return 0;
    uint8_t replacement[SEI_LIMIT + 2];
    unsigned arrays = config[22], units = 0, arraysKept = 0;
    size_t offset = 23, written = 23;
    memcpy(output, config, written);
    for (unsigned i = 0; i < arrays; i++) {
        if (size - offset < 3) return 0;
        unsigned count = AV_RB16(config + offset + 1), kept = 0;
        size_t header = written;
        output[written] = config[offset];
        written += 3;
        offset += 3;
        for (unsigned j = 0; j < count; j++) {
            if (size - offset < 2 || units++ >= 1024) return 0;
            size_t length = AV_RB16(config + offset);
            offset += 2;
            if (length > size - offset) return 0;
            int next = filterNAL(config + offset, length, hdr != NULL, hdr, NULL, dolby, replacement);
            if (next < 0) return 0;
            if (next) {
                AV_WB16(output + written, next);
                written += 2;
                memcpy(output + written, (size_t)next == length ? config + offset : replacement, next);
                written += next;
                kept++;
            }
            offset += length;
        }
        if (kept) {
            AV_WB16(output + header + 1, kept);
            arraysKept++;
        } else {
            written = header;
        }
    }
    output[22] = arraysKept;
    return offset == size ? written : 0;
}

const uint8_t *ca_hevc_sample(const uint8_t *bytes, size_t *size, int lengthBytes, int hdr10,
                              CAHDR10Plus *metadata, CADolbyVision *dolby, uint8_t **scratch, unsigned int *scratchCapacity) {
    if (lengthBytes < 1 || lengthBytes > 4) return NULL;
    uint8_t replacement[SEI_LIMIT + 2];
    size_t offset = 0, written = 0;
    uint8_t *output = NULL;
    int hasPicture = 0;
    for (int units = 0; offset < *size; units++) {
        if (*size - offset < (size_t)lengthBytes || units >= 1024) return NULL;
        const uint8_t *prefix = bytes + offset;
        uint32_t length = 0;
        for (int i = 0; i < lengthBytes; i++) length = (length << 8) | prefix[i];
        offset += lengthBytes;
        if (length > *size - offset) return NULL;
        if (length >= 2 && ((bytes[offset] >> 1) & 63) <= 31) hasPicture = 1;
        int next = filterNAL(bytes + offset, length, hdr10, NULL, metadata, dolby, replacement);
        if (next < 0) return NULL;
        if (!output && (uint32_t)next != length) {
            av_fast_malloc(scratch, scratchCapacity, *size);
            if (!*scratch) return NULL;
            output = *scratch;
            written = offset - lengthBytes;
            memcpy(output, bytes, written);
        }
        if (output && next) {
            for (int i = lengthBytes - 1; i >= 0; i--)
                output[written++] = ((unsigned)next >> (8 * i)) & 0xff;
            memcpy(output + written, (uint32_t)next == length ? bytes + offset : replacement, next);
            written += next;
        }
        offset += length;
    }
    if (!hasPicture && dolby) {
        dolby->rpu = NULL;
        dolby->rpuSize = 0;
    }
    if (!output) return bytes;
    *size = written;
    return output;
}
