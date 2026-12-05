#ifndef CINEADAPT_PROFILE7
#define CINEADAPT_PROFILE7

#include <libavcodec/packet.h>

typedef struct CAProfile7 CAProfile7;
CAProfile7 *ca_profile7_create(const uint8_t *baseConfig, size_t baseSize,
                              const uint8_t *enhancementConfig, size_t enhancementSize,
                              const AVPacketSideData *configuration);
void ca_profile7_destroy(CAProfile7 *state);
// Read-only packet data stays owned by the caller. The result is valid until the next call.
const uint8_t *ca_profile7_read(CAProfile7 *state, const AVPacket *packet,
                               const uint8_t *base, size_t baseSize, size_t *size);
#endif
