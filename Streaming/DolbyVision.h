#ifndef CINEADAPT_DOLBY_VISION
#define CINEADAPT_DOLBY_VISION

#include <libavcodec/dovi_rpu.h>
#include <libavcodec/packet.h>

#define CA_DOLBY_CONFIG_SIZE 24
#define CA_DOLBY_RPU_MAX 4096

typedef struct {
    DOVIContext parser;
    int enabled, profile7Base, rejected, seenInSample, fullRange;
    uint8_t config[CA_DOLBY_CONFIG_SIZE];
    const uint8_t *rpu;
    size_t rpuSize;
} CADolbyVision;

// Zero means no Dolby configuration. 8 enables Dolby metadata; 7 enables the HDR10 base only.
int ca_dolby_open(CADolbyVision *dolby, const AVPacketSideData *side);
void ca_dolby_rpu(CADolbyVision *dolby, const uint8_t *nal, size_t size);
void ca_dolby_start_sample(CADolbyVision *dolby);
void ca_dolby_flush(CADolbyVision *dolby);
void ca_dolby_close(CADolbyVision *dolby);
size_t ca_unescape_nal(const uint8_t *data, size_t size, uint8_t *output);

#endif
