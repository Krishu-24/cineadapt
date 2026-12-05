#ifndef CINEADAPT_TRUEHD_OBJECTS
#define CINEADAPT_TRUEHD_OBJECTS
#include <stdint.h>
#include <stddef.h>

#define CA_OBJECT_LANES 16
#define CA_OBJECT_FRAMES 160
#define CA_OBJECT_EVENTS 128

typedef struct {
    uint64_t frame;
    uint16_t ramp;
    uint8_t lane;
    int8_t gain;
    float right, front, up;
} CAObjectEvent;

typedef struct {
    int64_t pts;
    uint64_t start;
    uint16_t frames, lanes, bed, events;
    uint8_t speakers[CA_OBJECT_LANES];
    int32_t pcm[CA_OBJECT_FRAMES][CA_OBJECT_LANES];
    CAObjectEvent poses[CA_OBJECT_EVENTS];
} CAObjectBlock;

void *ca_objects_create(void);
void ca_objects_destroy(void *decoder);
int ca_objects_push(void *decoder, const uint8_t *bytes, size_t size, int64_t pts);
// 1: block, 2: discarded preroll, 0: need input, -1: invalid or unsupported.
int ca_objects_pull(void *decoder, CAObjectBlock *block);
#endif
