#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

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

// Same field order as Native.State. No pointers are logged.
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

// Never request access. Match the live Avalonia handle to our own AppKit and WindowServer records.
int captureId(void *handle) {
    if (!CGPreflightScreenCaptureAccess()) return -1;
    NSWindow *w = resolve(handle);
    NSInteger number = w.windowNumber;
    if (!w.isVisible || number <= 0 || number > INT32_MAX ||
        [NSApp windowWithWindowNumber:number] != w) return 0;
    NSArray *rows = CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionIncludingWindow, (CGWindowID)number));
    if (rows.count != 1) return 0;
    NSDictionary *row = rows.firstObject;
    if ([row[(__bridge NSString *)kCGWindowOwnerPID] intValue] != getpid() ||
        [row[(__bridge NSString *)kCGWindowNumber] intValue] != number) return 0;
    return (int)number;
}

// Premultiplied sRGB. Require the 56 x 32 SlateGray tile at 35% opacity and a clear surround.
// Sample away from the boundary so backing scale and edge antialiasing can vary.
static bool matchesTile(const uint8_t *rgba) {
    for (int y = 2; y < 72; y += 4) {
        for (int x = 2; x < 112; x += 4) {
            const uint8_t *p = rgba + 4 * (y * 112 + x);
            int a = p[3];
            if (x < 28 || x >= 84 || y < 20 || y >= 52) {
                if (a > 8) return false;
            } else if (a < 70 || a > 110 || abs(255*p[0] - 112*a) > 25*a ||
                       abs(255*p[1] - 128*a) > 25*a || abs(255*p[2] - 144*a) > 25*a ||
                       p[2] <= p[0]) return false;
        }
    }
    return true;
}

int validatePng(const char *path) {
    NSData *data = [NSData dataWithContentsOfFile:[NSString stringWithUTF8String:path]];
    if (data.length < 8 || memcmp(data.bytes, "\x89PNG\r\n\x1a\n", 8)) return 0;
    NSBitmapImageRep *rep = [[NSBitmapImageRep alloc] initWithData:data];
    if (!rep.hasAlpha || rep.pixelsWide < 112 || rep.pixelsWide > 448 ||
        rep.pixelsWide * 72 != rep.pixelsHigh * 112 || !rep.CGImage) return 0;
    uint8_t pixels[112 * 72 * 4] = {0};
    CGColorSpaceRef rgb = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    if (!rgb) return 0;
    CGContextRef ctx = CGBitmapContextCreate(pixels, 112, 72, 8, 112 * 4, rgb,
        kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
    CGColorSpaceRelease(rgb);
    if (!ctx) return 0;
    CGContextDrawImage(ctx, CGRectMake(0, 0, 112, 72), rep.CGImage);
    CGContextRelease(ctx);
    return matchesTile(pixels);
}
