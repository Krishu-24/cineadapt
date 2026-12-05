// Generates a synthetic Profile 8.1 RPU for the signed playback regression.
#include <libavcodec/dovi_rpu.h>
#include <libavutil/mem.h>
#include <stdio.h>

int main(void) {
    DOVIContext context = {0};
    context.cfg = (AVDOVIDecoderConfigurationRecord){
        .dv_version_major = 1, .dv_profile = 8, .dv_level = 2,
        .rpu_present_flag = 1, .bl_present_flag = 1, .dv_bl_signal_compatibility_id = 1
    };
    AVDOVIMetadata *metadata = av_dovi_metadata_alloc(NULL);
    if (!metadata) return 1;
    *av_dovi_get_header(metadata) = (AVDOVIRpuDataHeader){
        .rpu_type = 2, .rpu_format = 18, .vdr_rpu_profile = 1, .coef_log2_denom = 23,
        .vdr_rpu_normalized_idc = 1, .bl_bit_depth = 10, .el_bit_depth = 10,
        .vdr_bit_depth = 12, .disable_residual_flag = 1
    };
    AVDOVIDataMapping *mapping = av_dovi_get_mapping(metadata);
    mapping->nlq_method_idc = AV_DOVI_NLQ_NONE;
    mapping->num_x_partitions = mapping->num_y_partitions = 1;
    for (int component = 0; component < 3; component++) {
        AVDOVIReshapingCurve *curve = &mapping->curves[component];
        curve->num_pivots = 2;
        curve->pivots[1] = 1023;
        curve->poly_order[0] = 1;
        curve->poly_coef[0][1] = 1 << 23;
    }
    *av_dovi_get_color(metadata) = ff_dovi_color_default;
    metadata->num_ext_blocks = 1;
    AVDOVIDmData *block = av_dovi_get_ext(metadata, 0);
    block->level = 1;
    block->l1.min_pq = 16;
    block->l1.avg_pq = 1500;
    block->l1.max_pq = 3079;

    uint8_t *rpu = NULL;
    int size = 0;
    int status = ff_dovi_rpu_generate(&context, metadata, FF_DOVI_WRAP_NAL, &rpu, &size);
    static const uint8_t nalHeader[] = {0x7c, 0x01};
    int success = status == 0 && size > 0 && size <= 4094 &&
                  fwrite(nalHeader, 1, sizeof(nalHeader), stdout) == sizeof(nalHeader) &&
                  fwrite(rpu, 1, size, stdout) == (size_t)size && fflush(stdout) == 0;
    av_free(rpu);
    av_free(metadata);
    ff_dovi_ctx_unref(&context);
    return success ? 0 : 1;
}
