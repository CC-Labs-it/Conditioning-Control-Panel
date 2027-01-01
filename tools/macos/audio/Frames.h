#include <stdbool.h>
#include <stdint.h>
#include <string.h>

// The source and sink have independent cursors. A silent but disconnected graph must fail.
static bool supplyStereo(const float *left, const float *right, int total, int *cursor,
                         float *outLeft, float *outRight, uint32_t count)
{
    if (!left || !right || !outLeft || !outRight || !count || !cursor ||
        *cursor < 0 || *cursor > total || count > (uint32_t)(total - *cursor))
        return false;
    memcpy(outLeft, left + *cursor, count * sizeof(float));
    memcpy(outRight, right + *cursor, count * sizeof(float));
    *cursor += (int)count;
    return true;
}

static bool acceptSilence(const float *left, const float *right, uint32_t expected, uint32_t actual)
{
    if (!left || !right || !expected || actual != expected) return false;
    for (uint32_t i = 0; i < actual; i++)
        if (left[i] != 0 || right[i] != 0) return false;
    return true;
}
