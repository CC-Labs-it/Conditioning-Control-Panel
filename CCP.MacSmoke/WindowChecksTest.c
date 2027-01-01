// mkdir -p bin && cc -std=c11 -Wall -Wextra -Werror WindowChecksTest.c -o bin/window-checks && ./bin/window-checks
#include <assert.h>
#include <stdio.h>
#include "WindowChecks.h"

int main(void)
{
    const char *shell = "[SANDBOX] Conditioning Control Panel v7.5.4 - Home";
    assert(isShell(71, 71, 5, 0, true, 1131, 620, shell));
    assert(!isShell(71, 72, 5, 0, true, 1131, 620, shell));
    assert(!isShell(71, 71, 0, 0, true, 1131, 620, shell));
    assert(!isShell(71, 71, 5, 1, true, 1131, 620, shell));
    assert(!isShell(71, 71, 5, 0, false, 1131, 620, shell));
    assert(!isShell(71, 71, 5, 0, true, 120, 80, shell));
    assert(!isShell(71, 71, 5, 0, true, 1131, 620, NULL));
    assert(!isShell(71, 71, 5, 0, true, 1131, 620, "[SANDBOX] Loading..."));
    assert(!isShell(71, 71, 5, 0, true, 1131, 620, "Conditioning Control Panel v7.5.4"));

    uint8_t pixels[128 * 128 * 4] = {0};
    assert(!hasContent(pixels, 128 * 128));
    memset(pixels, 255, sizeof(pixels));
    assert(!hasContent(pixels, 128 * 128));
    pixels[0] = 0;
    assert(!hasContent(pixels, 128 * 128));
    for (int i = 0; i < 128 * 128; i++) pixels[4 * i + 1] = (uint8_t)i;
    assert(hasContent(pixels, 128 * 128));
    puts("9 window selection and 4 frame checks passed");
    return 0;
}
