#include "Surface.h"
#include <assert.h>
#ifdef NDEBUG
#error Surface rule checks must remain enabled
#endif

int main(void)
{
    int32_t level = 0;
    DSLevels levels = { -100, -90, 0 };
    assert(DSLevel(levels, &level) && level == -99);
    assert(!DSLevel((DSLevels){ -10, -9, 0 }, &level));
    assert(!DSLevel((DSLevels){ -10, -11, 0 }, &level));
    assert(!DSLevel((DSLevels){ -10, 0, 0 }, &level));
    assert(!DSLevel((DSLevels){ 0, 1, 2 }, &level));
    assert(!DSLevel((DSLevels){ INT32_MAX, -1, 0 }, &level));
    assert(!DSLevel((DSLevels){ INT32_MIN, -1, 0 }, &level));
    assert(!DSLevel(levels, 0));

    DSReadback good = { -99, true, true, true, true, true, true };
    assert(DSAllowed(levels, good));
    DSReadback bad = good;
    bad.level = levels.icons;
    assert(!DSAllowed(levels, bad));
    bad.level = levels.desktop;
    assert(!DSAllowed(levels, bad));
    bad.level = 0;
    assert(!DSAllowed(levels, bad));
    bad = good; bad.ignoresMouse = false; assert(!DSAllowed(levels, bad));
    bad = good; bad.neverKey = false; assert(!DSAllowed(levels, bad));
    bad = good; bad.neverMain = false; assert(!DSAllowed(levels, bad));
    bad = good; bad.localSpace = false; assert(!DSAllowed(levels, bad));
    bad = good; bad.sameDisplay = false; assert(!DSAllowed(levels, bad));
    bad = good; bad.passive = false; assert(!DSAllowed(levels, bad));
    assert(DSOutcome(true, 2, 2, 6, 6, 2) == 0);
    assert(DSOutcome(false, 2, 2, 6, 6, 2) == 3);
    assert(DSOutcome(true, 2, 2, 6, 5, 2) == 3);
    assert(DSOutcome(true, 2, 2, 6, 6, 1) == 2);
    assert(DSOutcome(true, 2, 1, 3, 3, 1) == 3);
    assert(DSOutcome(true, 0, 0, 0, 0, 0) == 3);
    assert(DSOutcome(true, 5, 5, 15, 15, 5) == 3);
    return 0;
}
