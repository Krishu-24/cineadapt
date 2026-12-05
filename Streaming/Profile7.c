#include "Profile7.h"
#include "DolbyVision.h"
#include <libavcodec/avcodec.h>
#include <libavutil/intreadwrite.h>
#include <libavutil/mem.h>
#include <math.h>
#include <string.h>

// Shared with Profile7FrameDecoder: eight pieces of method + 22 coefficients
// follow each component's pivot count, nine pivots, and four NLQ coefficients.
enum { COMPONENT_WORDS = 198, PARAMETER_COUNT = 3 * COMPONENT_WORDS };
#define MAX_LAYER ((size_t)2 * 1024 * 1024)

struct CAProfile7 {
    AVCodecParserContext *baseParser, *enhancementParser;
    AVCodecContext *baseCodec, *enhancementCodec;
    DOVIContext rpu;
    uint8_t *enhancement, *baseScratch, *payload;
    unsigned enhancementCapacity, baseCapacity, payloadCapacity;
    int started;
};

static AVCodecContext *hevc(const uint8_t *config, size_t size) {
    if (!config || size < 23 || size > 65536 || config[0] != 1 || (config[21] & 3) != 3) return NULL;
    AVCodecContext *context = avcodec_alloc_context3(NULL);
    if (!context) return NULL;
    context->codec_id = AV_CODEC_ID_HEVC;
    context->extradata = av_mallocz(size + AV_INPUT_BUFFER_PADDING_SIZE);
    if (!context->extradata) {
        avcodec_free_context(&context);
        return NULL;
    }
    memcpy(context->extradata, config, size);
    context->extradata_size = (int)size;
    return context;
}

CAProfile7 *ca_profile7_create(const uint8_t *baseConfig, size_t baseSize,
                              const uint8_t *enhancementConfig, size_t enhancementSize,
                              const AVPacketSideData *configuration) {
    CAProfile7 *state = av_mallocz(sizeof(*state));
    if (!state) return NULL;
    state->baseCodec = hevc(baseConfig, baseSize);
    state->enhancementCodec = hevc(enhancementConfig, enhancementSize);
    state->baseParser = av_parser_init(AV_CODEC_ID_HEVC);
    state->enhancementParser = av_parser_init(AV_CODEC_ID_HEVC);
    if (!state->baseCodec || !state->enhancementCodec || !state->baseParser || !state->enhancementParser ||
        !configuration || configuration->size != sizeof(state->rpu.cfg)) {
        ca_profile7_destroy(state);
        return NULL;
    }
    memcpy(&state->rpu.cfg, configuration->data, sizeof(state->rpu.cfg));
    state->baseParser->flags |= PARSER_FLAG_COMPLETE_FRAMES;
    state->enhancementParser->flags |= PARSER_FLAG_COMPLETE_FRAMES;
    return state;
}

void ca_profile7_destroy(CAProfile7 *state) {
    if (!state) return;
    av_parser_close(state->baseParser);
    av_parser_close(state->enhancementParser);
    avcodec_free_context(&state->baseCodec);
    avcodec_free_context(&state->enhancementCodec);
    ff_dovi_ctx_unref(&state->rpu);
    av_free(state->enhancement);
    av_free(state->baseScratch);
    av_free(state->payload);
    av_free(state);
}

static int picture(AVCodecParserContext *parser, AVCodecContext *codec, const uint8_t *input,
                   int size, const AVPacket *packet) {
    uint8_t *result;
    int resultSize;
    parser->pict_type = AV_PICTURE_TYPE_NONE;
    return av_parser_parse2(parser, codec, &result, &resultSize, input, size,
                            packet->pts, packet->dts, packet->pos) == size &&
           resultSize == size && parser->pict_type != AV_PICTURE_TYPE_NONE;
}

static int coefficients(const DOVIContext *context, float params[PARAMETER_COUNT]) {
    const AVDOVIRpuDataHeader *header = &context->header;
    const AVDOVIDataMapping *mapping = context->mapping;
    if (!mapping || !context->color || header->rpu_format != 18 || header->bl_video_full_range_flag ||
        header->bl_bit_depth != 10 || header->el_bit_depth != 10 || header->vdr_bit_depth != 12 ||
        header->vdr_rpu_profile != 1 || header->spatial_resampling_filter_flag ||
        header->ext_mapping_idc_0_4 || header->ext_mapping_idc_5_7 ||
        header->coef_log2_denom > 32 || mapping->mapping_color_space || mapping->mapping_chroma_format_idc ||
        mapping->num_x_partitions != 1 || mapping->num_y_partitions != 1 ||
        (!header->disable_residual_flag && mapping->nlq_method_idc != AV_DOVI_NLQ_LINEAR_DZ)) return 0;
    const double scale = ldexp(1.0, -(int)header->coef_log2_denom);
    for (int i = 0; i < 3; i++) {
        const AVDOVIReshapingCurve *curve = &mapping->curves[i];
        float *dst = params + i * COMPONENT_WORDS;
        if (curve->num_pivots < 2 || curve->num_pivots > 9) return 0;
        dst[0] = curve->num_pivots;
        for (int p = 0; p < curve->num_pivots; p++) {
            if (curve->pivots[p] > 1023 || (p && curve->pivots[p] <= curve->pivots[p-1])) return 0;
            dst[1 + p] = curve->pivots[p];
        }
        if (!header->disable_residual_flag) {
            const AVDOVINLQParams *nlq = &mapping->nlq[i];
            if (nlq->nlq_offset > 1023) return 0;
            dst[10] = nlq->nlq_offset;
            dst[11] = nlq->vdr_in_max * scale;
            dst[12] = nlq->linear_deadzone_slope * scale;
            dst[13] = nlq->linear_deadzone_threshold * scale;
        }
        for (int p = 0; p < curve->num_pivots - 1; p++) {
            float *piece = dst + 14 + p * 23;
            if (curve->mapping_idc[p] == AV_DOVI_MAPPING_POLYNOMIAL) {
                if (curve->poly_order[p] < 1 || curve->poly_order[p] > 2) return 0;
                for (int k = 0; k <= curve->poly_order[p]; k++) piece[1+k] = curve->poly_coef[p][k] * scale;
            } else if (curve->mapping_idc[p] == AV_DOVI_MAPPING_MMR) {
                int order = curve->mmr_order[p];
                if (order < 1 || order > 3) return 0;
                piece[0] = order;
                piece[1] = curve->mmr_constant[p] * scale;
                for (int degree = 0; degree < order; degree++)
                    for (int term = 0; term < 7; term++)
                        piece[2 + degree * 7 + term] = curve->mmr_coef[p][degree][term] * scale;
            } else {
                return 0;
            }
        }
        for (int n = 0; n < COMPONENT_WORDS; n++)
            if (!isfinite(dst[n]) || fabsf(dst[n]) > 8192) return 0;
    }
    return 1;
}

// Reconstructed pixels already include the mapping. Carry display trims with identity
// mapping so the system applies display management without applying the curves twice.
static int displayRPU(DOVIContext *source, uint8_t **data, int *size) {
    AVDOVIMetadata *metadata = NULL;
    if (ff_dovi_get_metadata(source, &metadata) < 0 || !metadata) return 0;
    AVDOVIRpuDataHeader *header = av_dovi_get_header(metadata);
    AVDOVIDataMapping *mapping = av_dovi_get_mapping(metadata);
    header->disable_residual_flag = 1;
    header->el_spatial_resampling_filter_flag = 0;
    memset(mapping, 0, sizeof(*mapping));
    mapping->nlq_method_idc = AV_DOVI_NLQ_NONE;
    mapping->num_x_partitions = mapping->num_y_partitions = 1;
    for (int component = 0; component < 3; component++) {
        AVDOVIReshapingCurve *curve = &mapping->curves[component];
        curve->num_pivots = 2;
        curve->pivots[1] = 1023;
        curve->poly_order[0] = 1;
        curve->poly_coef[0][1] = INT64_C(1) << header->coef_log2_denom;
    }
    DOVIContext output = {0};
    output.cfg = source->cfg;
    output.cfg.dv_profile = 8;
    output.cfg.dv_bl_signal_compatibility_id = 1;
    output.cfg.el_present_flag = 0;
    const int success = ff_dovi_rpu_generate(&output, metadata, FF_DOVI_WRAP_NAL, data, size) == 0;
    ff_dovi_ctx_unref(&output);
    av_free(metadata);
    return success && *size >= 6 && *size <= CA_DOLBY_RPU_MAX - 2;
}

const uint8_t *ca_profile7_read(CAProfile7 *state, const AVPacket *packet,
                               const uint8_t *base, size_t baseSize, size_t *size) {
    *size = 0;
    size_t used = 0;
    const size_t layerLimit = FFMIN((size_t)packet->size, MAX_LAYER);
    av_fast_malloc(&state->enhancement, &state->enhancementCapacity, layerLimit + AV_INPUT_BUFFER_PADDING_SIZE);
    if (!state->enhancement) return NULL;
    int baseType = -1, enhancementType = -1, haveRPU = 0;
    for (size_t offset = 0; offset < (size_t)packet->size;) {
        if ((size_t)packet->size - offset < 4) return NULL;
        const size_t length = AV_RB32(packet->data + offset);
        offset += 4;
        if (length < 2 || length > (size_t)packet->size - offset) return NULL;
        const uint8_t *nal = packet->data + offset;
        const unsigned type = (nal[0] >> 1) & 63;
        if (type <= 31) baseType = (int)type;
        if (type == 63) {
            if (nal[0] != 0x7e || nal[1] != 1 || length < 5 || length + 2 > layerLimit - used) return NULL;
            const unsigned inner = (nal[2] >> 1) & 63;
            if (inner <= 31) enhancementType = (int)inner;
            AV_WB32(state->enhancement + used, length - 2);
            memcpy(state->enhancement + used + 4, nal + 2, length - 2);
            used += length + 2;
        } else if (type == 62) {
            if (haveRPU || length < 8 || length > CA_DOLBY_RPU_MAX || nal[0] != 0x7c || nal[1] != 1) return NULL;
            uint8_t rbsp[CA_DOLBY_RPU_MAX + AV_INPUT_BUFFER_PADDING_SIZE] = {0};
            size_t n = ca_unescape_nal(nal + 2, length - 2, rbsp);
            if (ff_dovi_rpu_parse(&state->rpu, rbsp, n, AV_EF_CRCCHECK | AV_EF_EXPLODE | AV_EF_CAREFUL) < 0)
                return NULL;
            haveRPU = 1;
        }
        offset += length;
    }
    if (!haveRPU || baseType < 0 || enhancementType < 0 ||
        (baseType >= 16) != (enhancementType >= 16) ||
        (!state->started && baseType < 16)) return NULL;
    memset(state->enhancement + used, 0, AV_INPUT_BUFFER_PADDING_SIZE);
    av_fast_malloc(&state->baseScratch, &state->baseCapacity, baseSize + AV_INPUT_BUFFER_PADDING_SIZE);
    if (!state->baseScratch) return NULL;
    memcpy(state->baseScratch, base, baseSize);
    memset(state->baseScratch + baseSize, 0, AV_INPUT_BUFFER_PADDING_SIZE);
    if (!picture(state->baseParser, state->baseCodec, state->baseScratch, (int)baseSize, packet) ||
        !picture(state->enhancementParser, state->enhancementCodec, state->enhancement, (int)used, packet) ||
        state->baseParser->output_picture_number != state->enhancementParser->output_picture_number) return NULL;
    float params[PARAMETER_COUNT] = {0};
    if (!coefficients(&state->rpu, params)) return NULL;
    uint8_t *rpu = NULL;
    int rpuSize = 0;
    if (!displayRPU(&state->rpu, &rpu, &rpuSize)) {
        av_free(rpu);
        return NULL;
    }
    size_t total = 3 + sizeof(params) + rpuSize + used;
    av_fast_malloc(&state->payload, &state->payloadCapacity, total);
    if (!state->payload) {
        av_free(rpu);
        return NULL;
    }
    AV_WB16(state->payload, rpuSize);
    state->payload[2] = !state->rpu.header.disable_residual_flag;
    memcpy(state->payload + 3, params, sizeof(params));
    memcpy(state->payload + 3 + sizeof(params), rpu, rpuSize);
    memcpy(state->payload + 3 + sizeof(params) + rpuSize, state->enhancement, used);
    av_free(rpu);
    state->started = 1;
    *size = total;
    return state->payload;
}
