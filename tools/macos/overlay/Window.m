#import <AppKit/AppKit.h>

// Only called on the UI thread, with handles supplied by this process's Avalonia windows.
static NSWindow *resolve(void *handle) {
    id object = (__bridge id)handle;
    if ([object isKindOfClass:NSView.class]) return [(NSView *)object window];
    return [object isKindOfClass:NSWindow.class] ? object : nil;
}

static const NSWindowCollectionBehavior spaces =
    NSWindowCollectionBehaviorCanJoinAllSpaces | NSWindowCollectionBehaviorStationary |
    NSWindowCollectionBehaviorIgnoresCycle | NSWindowCollectionBehaviorFullScreenAuxiliary;

int configure(void *handle) {
    NSWindow *window = resolve(handle);
    if (!window) return 0;
    window.ignoresMouseEvents = YES;
    window.hasShadow = NO;
    window.collectionBehavior = spaces;
    window.level = NSFloatingWindowLevel;
    return 1;
}

// Only exercise the window-wide switch while unmapped. No cursor query or event posting.
int trial(void *handle, int inside) {
    NSWindow *window = resolve(handle);
    if (!window || window.isVisible) return -1;
    window.ignoresMouseEvents = !inside;
    int ignored = window.ignoresMouseEvents;
    window.ignoresMouseEvents = YES;
    return ignored;
}

// Same field order as Native.State. No handles or window numbers leave the process.
typedef struct {
    int level, floating, collection, flagsMatch, ignores, opaque, visible, key;
    int titled, fullScreen, activeSpace, hasParent, parentMatches, policy, active;
} State;

int observe(void *handle, void *owner, State *state) {
    NSWindow *w = resolve(handle);
    if (!w) return 0;
    *state = (State){
        (int)w.level, w.level == NSFloatingWindowLevel, (int)w.collectionBehavior,
        (w.collectionBehavior & spaces) == spaces, w.ignoresMouseEvents,
        w.isOpaque, w.isVisible, w.isKeyWindow,
        !!(w.styleMask & NSWindowStyleMaskTitled), !!(w.styleMask & NSWindowStyleMaskFullScreen),
        w.isOnActiveSpace, w.parentWindow != nil, w.parentWindow == resolve(owner),
        (int)NSApp.activationPolicy, NSApp.isActive
    };
    return 1;
}

int active(void) { return NSApp.isActive; }

// Cache just our NSView. No WindowServer enumeration, desktop pixels or screen recording API.
int snapshot(void *handle, const char *path) {
    NSView *view = resolve(handle).contentView;
    if (!view || NSIsEmptyRect(view.bounds)) return 0;
    NSBitmapImageRep *rep = [view bitmapImageRepForCachingDisplayInRect:view.bounds];
    if (!rep) return 0;
    [view cacheDisplayInRect:view.bounds toBitmapImageRep:rep];
    NSData *png = [rep representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
    if (!png || ![png writeToFile:[NSString stringWithUTF8String:path] atomically:YES]) return -1;
    NSColor *center = [rep colorAtX:rep.pixelsWide / 2 y:rep.pixelsHigh / 2];
    NSColor *edge = [rep colorAtX:0 y:0];
    return center && edge && center.alphaComponent > edge.alphaComponent ? 1 : 2;
}
