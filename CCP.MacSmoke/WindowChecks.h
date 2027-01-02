#pragma once

#include <stdbool.h>
#include <stdint.h>
#include <string.h>

// SandboxMarker adds the prefix to MainShellWindow.ShellTitle before navigation adds
// the current section. The splash, launcher and first-run dialog are separate windows.
static bool isShell(int pid, int owner, uint32_t window, int layer, bool onScreen,
                    double width, double height, const char *title)
{
    static const char prefix[] = "[SANDBOX] Conditioning Control Panel v";
    return pid > 0 && owner == pid && window != 0 && layer == 0 && onScreen &&
           width >= 640 && height >= 360 && title &&
           strncmp(title, prefix, sizeof(prefix) - 1) == 0 &&
           title[sizeof(prefix) - 1] >= '0' && title[sizeof(prefix) - 1] <= '9';
}

// Reject transparent, solid and nearly empty frames. This does not judge visual correctness.
static bool hasContent(const uint8_t *rgba, size_t count)
{
    size_t opaque = 0;
    unsigned bins[16] = {0};
    for (size_t i = 0; i < count; i++, rgba += 4) {
        if (rgba[3] < 224) continue;
        opaque++;
        unsigned brightness = (rgba[0] + 2 * rgba[1] + rgba[2]) / 4;
        bins[brightness / 16]++;
    }
    unsigned populated = 0;
    for (int i = 0; i < 16; i++)
        if (bins[i] > count / 1000) populated++;
    return opaque > count / 2 && populated >= 3;
}
