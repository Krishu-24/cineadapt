#include "DolbyVision.h"
#include <libavcodec/avcodec.h>
#include <libavutil/intreadwrite.h>
#include <string.h>

int ca_dolby_open(CADolbyVision *dolby, const AVPacketSideData *side) {
    if (!side) return 0;
    if (side->size != sizeof(AVDOVIDecoderConfigurationRecord)) return -1;
    AVDOVIDecoderConfigurationRecord record;
    memcpy(&record, side->data, sizeof(record));
    if (record.dv_version_major != 1 || record.dv_version_minor != 0 ||
        record.dv_level < 1 || record.dv_level > 13 ||
        record.rpu_present_flag != 1 || record.bl_present_flag != 1 ||
        record.dv_md_compression != AV_DOVI_COMPRESSION_NONE) return -1;
    if (record.dv_profile == 7 && record.dv_bl_signal_compatibility_id == 6 && record.el_present_flag == 1) {
        dolby->profile7Base = 1;
        return 7;
    }
    if (record.dv_profile != 8 || record.dv_bl_signal_compatibility_id != 1 || record.el_present_flag) return -1;
    dolby->parser.cfg = record;
    dolby->config[0] = record.dv_version_major;
    dolby->config[1] = record.dv_version_minor;
    AV_WB16(dolby->config + 2, (record.dv_profile << 9) | (record.dv_level << 3) | 5);
    dolby->config[4] = record.dv_bl_signal_compatibility_id << 4;
    dolby->enabled = 1;
    return 8;
}

size_t ca_unescape_nal(const uint8_t *data, size_t size, uint8_t *output) {
    size_t length = 0;
    int zeroes = 0;
    for (size_t i = 0; i < size; i++) {
        uint8_t value = data[i];
        if (zeroes == 2 && value == 3 && i + 1 < size && data[i + 1] <= 3) {
            zeroes = 0;
            continue;
        }
        output[length++] = value;
        zeroes = value ? 0 : FFMIN(zeroes + 1, 2);
    }
    return length;
}

void ca_dolby_rpu(CADolbyVision *dolby, const uint8_t *nal, size_t size) {
    if (dolby->rejected) return;
    if (!dolby->seenInSample && size >= 8 && size <= CA_DOLBY_RPU_MAX && nal[0] == 0x7c && nal[1] == 1) {
        // The pinned FFmpeg reader verifies the RPU syntax and CRC in the sandbox.
        uint8_t rbsp[CA_DOLBY_RPU_MAX + AV_INPUT_BUFFER_PADDING_SIZE] = {0};
        size_t length = ca_unescape_nal(nal + 2, size - 2, rbsp);
        if (length >= 6 && (rbsp[1] >> 2) == 2 &&
            ff_dovi_rpu_parse(&dolby->parser, rbsp, length, AV_EF_CRCCHECK | AV_EF_EXPLODE | AV_EF_CAREFUL) == 0 &&
            dolby->parser.mapping && dolby->parser.header.bl_bit_depth == 10 &&
            dolby->parser.header.bl_video_full_range_flag == dolby->fullRange &&
            ff_dovi_guess_profile_hevc(&dolby->parser.header) == 8 &&
            dolby->parser.header.disable_residual_flag) {
            dolby->rpu = nal;
            dolby->rpuSize = size;
            dolby->seenInSample = 1;
            return;
        }
    }
    dolby->rejected = 1;
    dolby->rpu = NULL;
    dolby->rpuSize = 0;
}

void ca_dolby_start_sample(CADolbyVision *dolby) {
    dolby->rpu = NULL;
    dolby->rpuSize = 0;
    dolby->seenInSample = 0;
}

void ca_dolby_flush(CADolbyVision *dolby) {
    ca_dolby_start_sample(dolby);
    if (dolby->enabled && !dolby->rejected) {
        AVDOVIDecoderConfigurationRecord config = dolby->parser.cfg;
        ff_dovi_ctx_unref(&dolby->parser);
        dolby->parser.cfg = config;
    }
}

void ca_dolby_close(CADolbyVision *dolby) {
    ff_dovi_ctx_unref(&dolby->parser);
}
