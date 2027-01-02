#pragma once
#include <stdbool.h>
#include <stdint.h>

typedef struct {
    int32_t desktop, icons, normal;
} DSLevels;

// Refuse unknown or collapsed levels. Widen before adding even on bad input.
static inline bool DSLevel(DSLevels levels, int32_t *chosen)
{
    int64_t next = (int64_t)levels.desktop + 1;
    if (!chosen || levels.desktop == INT32_MIN || levels.normal != 0 ||
        next >= levels.icons || levels.icons >= levels.normal) return false;
    *chosen = (int32_t)next;
    return true;
}

typedef struct {
    int64_t level;
    bool ignoresMouse, neverKey, neverMain, localSpace, sameDisplay, passive;
} DSReadback;

static inline bool DSAllowed(DSLevels levels, DSReadback state)
{
    int32_t chosen;
    return DSLevel(levels, &chosen) && state.level == chosen && state.ignoresMouse &&
        state.neverKey && state.neverMain && state.localSpace && state.sameDisplay && state.passive;
}

// Missing cleanup evidence is a harness failure. Occlusion cannot count as success.
static inline int DSOutcome(bool valid, unsigned screens, unsigned created, unsigned checks,
                            unsigned visible, unsigned closed)
{
    if (created != closed || created > screens || visible > checks) return 2;
    return valid && screens >= 1 && screens <= 4 && created == screens &&
        checks == screens * 3 && visible == checks ? 0 : 3;
}

#ifdef __OBJC__
#import <AppKit/AppKit.h>
DSLevels DSSystemLevels(void);

// Only the main thread may create, present, inspect or dispose of an owned panel.
@interface CCPDesktopPanel : NSPanel
+ (instancetype)panelOn:(NSScreen *)screen frame:(NSRect)frame content:(NSView *)content;
- (BOOL)presentBelowIcons;
- (BOOL)stillPassive;
- (BOOL)removeSurface;
@end
#endif
