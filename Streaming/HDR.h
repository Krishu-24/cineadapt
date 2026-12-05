#ifndef CINEADAPT_HDR
#define CINEADAPT_HDR

#include "Reader.h"
#include "DolbyVision.h"
#include <libavcodec/codec_par.h>
#include <libavcodec/packet.h>

#define CA_HDR10_PLUS_MAX 913
typedef struct {
    uint8_t bytes[CA_HDR10_PLUS_MAX];
    size_t size;
    int seen, ambiguous;
} CAHDR10Plus;

// Negative means that the available signaling has no supported output path.
int ca_picture_range(const AVCodecParameters *video, CAHDR10 *hdr, int requireMain10SPS);
// Config output has room for the entire input. Returns zero for a rejected config.
size_t ca_hevc_config(const uint8_t *config, size_t size, CAHDR10 *hdr, CADolbyVision *dolby, uint8_t *output);
// Returns original bytes or bounded scratch storage. NULL indicates a rejected sample.
const uint8_t *ca_hevc_sample(const uint8_t *bytes, size_t *size, int lengthBytes, int hdr10,
                              CAHDR10Plus *metadata, CADolbyVision *dolby, uint8_t **scratch, unsigned int *scratchCapacity);
void ca_hdr10plus_container(const AVPacketSideData *side, CAHDR10Plus *metadata);
int ca_unsupported_hdr(const AVPacketSideData *data, int count);
int ca_static_hdr(const AVPacketSideData *data, int count);

#endif
