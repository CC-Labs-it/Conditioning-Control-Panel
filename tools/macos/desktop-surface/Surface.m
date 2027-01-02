#import "Surface.h"
#import <CoreGraphics/CoreGraphics.h>

DSLevels DSSystemLevels(void)
{
    return (DSLevels){
        CGWindowLevelForKey(kCGDesktopWindowLevelKey),
        CGWindowLevelForKey(kCGDesktopIconWindowLevelKey),
        CGWindowLevelForKey(kCGNormalWindowLevelKey)
    };
}

static const NSWindowCollectionBehavior local =
    NSWindowCollectionBehaviorStationary | NSWindowCollectionBehaviorIgnoresCycle |
    NSWindowCollectionBehaviorFullScreenNone;

@implementation CCPDesktopPanel {
    NSScreen *_target;
    NSRect _intended;
}

- (BOOL)canBecomeKeyWindow { return NO; }
- (BOOL)canBecomeMainWindow { return NO; }

+ (instancetype)panelOn:(NSScreen *)screen frame:(NSRect)frame content:(NSView *)content
{
    int32_t chosen;
    if (!NSThread.isMainThread || !screen || !content || content.window ||
        NSIsEmptyRect(frame) || !NSContainsRect(screen.frame, frame) ||
        !DSLevel(DSSystemLevels(), &chosen)) return nil;
    CCPDesktopPanel *panel = [[self alloc] initWithContentRect:frame
        styleMask:NSWindowStyleMaskBorderless | NSWindowStyleMaskNonactivatingPanel
        backing:NSBackingStoreBuffered defer:NO];
    if (!panel) return nil;
    panel->_target = screen;
    panel->_intended = frame;
    panel.releasedWhenClosed = NO;
    panel.animationBehavior = NSWindowAnimationBehaviorNone;
    panel.floatingPanel = NO;
    panel.hidesOnDeactivate = NO;
    panel.ignoresMouseEvents = YES;
    panel.acceptsMouseMovedEvents = NO;
    panel.excludedFromWindowsMenu = YES;
    panel.hasShadow = NO;
    panel.collectionBehavior = local;
    panel.level = chosen;
    panel.contentView = content;
    [panel setFrame:frame display:NO];
    return panel;
}

- (BOOL)checkedProperties
{
    DSReadback state = {
        .level = self.level,
        .ignoresMouse = self.ignoresMouseEvents && !self.acceptsMouseMovedEvents,
        .neverKey = !self.canBecomeKeyWindow && !self.isKeyWindow,
        .neverMain = !self.canBecomeMainWindow && !self.isMainWindow,
        .localSpace = self.collectionBehavior == local,
        .sameDisplay = NSEqualRects(self.frame, _intended) && NSContainsRect(_target.frame, self.frame),
        .passive = !self.isFloatingPanel && !self.parentWindow &&
            (self.styleMask & NSWindowStyleMaskNonactivatingPanel) != 0
    };
    return DSAllowed(DSSystemLevels(), state);
}

- (BOOL)presentBelowIcons
{
    if (!NSThread.isMainThread || !_target || self.isVisible || ![self checkedProperties]) return NO;
    // At the back of our own level. No reference to another application's windows.
    [self orderWindow:NSWindowBelow relativeTo:0];
    if ([self stillPassive]) return YES;
    [self orderOut:nil];
    return NO;
}

- (BOOL)stillPassive
{
    return NSThread.isMainThread && _target && [self checkedProperties] && self.isVisible &&
        self.isOnActiveSpace && [self.screen isEqual:_target];
}

- (BOOL)removeSurface
{
    if (!NSThread.isMainThread) return NO;
    [self orderOut:nil];
    [self close];
    _target = nil;
    return !self.isVisible && !self.isKeyWindow && !self.isMainWindow;
}
@end
