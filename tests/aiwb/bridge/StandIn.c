#include <stdint.h>
typedef struct { uint64_t coordinates, tail; } Position;
__attribute__((noinline)) Position sample_target(uint32_t *player, uint32_t *state,
        uintptr_t a, uintptr_t b, uintptr_t c, uintptr_t d, uintptr_t e) {
    return (Position){ ((uint64_t)*state << 32) | *player, a + 10*b + 100*c + 1000*d + 10000*e };
}
__attribute__((noinline)) int sample_attribute(int id, uint64_t mask, uint8_t *flag) {
    if (id == 22 && mask == (1ULL << 44)) {
        *flag = 1;
        return 1;
    }
    return 0;
}
__attribute__((noinline)) uint32_t sample_invert(uint32_t *player, uint32_t *state, void *source, void *point, void *context) {
    if (*player == 51 || *player == 44) return *state;
    return 0;
}
__attribute__((noinline)) Position sample_defence(uint32_t *player, uint32_t *state,
        uintptr_t a, uintptr_t b, uintptr_t c, uintptr_t d, int32_t mode, uintptr_t context) {
    return (Position){ ((uint64_t)*state << 32) | *player,
        a + 10*b + 100*c + 1000*d + 10000*mode + 100000*context };
}
