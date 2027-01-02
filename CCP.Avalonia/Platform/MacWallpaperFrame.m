#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <IOKit/ps/IOPowerSources.h>
#import <IOKit/ps/IOPSKeys.h>
#include <stdbool.h>
#include <stdint.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>

// The app owns playback and policy. This presenter only replaces a still picture
// in a passive panel on one display. The entire ABI runs on AppKit's main thread.
static const int64_t pixelBudget = 16777216;
static const NSWindowCollectionBehavior localSpace =
    NSWindowCollectionBehaviorStationary | NSWindowCollectionBehaviorIgnoresCycle |
    NSWindowCollectionBehaviorFullScreenNone;

static BOOL appKitThread(void)
{
#if defined(__arm64__)
    if (@available(macOS 15.0, *)) return NSThread.isMainThread;
#endif
    return NO;
}

static BOOL desktopLevel(NSWindowLevel *result)
{
    int32_t desktop = CGWindowLevelForKey(kCGDesktopWindowLevelKey);
    int32_t icons = CGWindowLevelForKey(kCGDesktopIconWindowLevelKey);
    int32_t normal = CGWindowLevelForKey(kCGNormalWindowLevelKey);
    int64_t level = (int64_t)desktop + 1;
    if (desktop == INT32_MIN || normal != 0 || level >= icons || icons >= normal) return NO;
    *result = (NSWindowLevel)level;
    return YES;
}

static CGDirectDisplayID displayID(NSScreen *screen)
{
    return [screen.deviceDescription[@"NSScreenNumber"] unsignedIntValue];
}

// CG origins are top-left desktop coordinates. Only the dimensions may be
// Retina backing pixels. Reject a mixed or changing snapshot and never
// estimate a target from the nearest screen or scale the origin.
static NSScreen *matchScreen(CGRect requested)
{
    NSArray<NSScreen *> *screens = NSScreen.screens;
    uint32_t count = 0;
    if (CGGetActiveDisplayList(0, NULL, &count) != kCGErrorSuccess ||
        count == 0 || count != screens.count) return nil;
    CGRect main = CGDisplayBounds(CGMainDisplayID());
    if (CGRectIsEmpty(main) || main.origin.x != 0 || main.origin.y != 0) return nil;
    NSScreen *found = nil;
    for (NSUInteger i = 0; i < screens.count; ++i) {
        NSScreen *screen = screens[i];
        CGDirectDisplayID d = displayID(screen);
        if (!d || !CGDisplayIsActive(d) || !CGDisplayIsOnline(d) ||
            CGDisplayIsInMirrorSet(d) || CGDisplayMirrorsDisplay(d) != kCGNullDirectDisplay) return nil;
        CGRect rect = CGDisplayBounds(d);
        NSRect expected = NSMakeRect(rect.origin.x, main.size.height - CGRectGetMaxY(rect),
                                     rect.size.width, rect.size.height);
        if (CGRectIsEmpty(rect) || !NSEqualRects(screen.frame, expected)) return nil;
        for (NSUInteger j = 0; j < i; ++j)
            if (NSIntersectsRect(screen.frame, screens[j].frame)) return nil;
        if (!CGPointEqualToPoint(rect.origin, requested.origin)) continue;
        BOOL retina = screen.backingScaleFactor == 2 &&
            requested.size.width == rect.size.width * 2 && requested.size.height == rect.size.height * 2;
        if (!retina && !CGSizeEqualToSize(rect.size, requested.size)) continue;
        if (found) return nil;
        found = screen;
    }
    return found;
}

static void releasePixels(void *info, const void *data, size_t size)
{
    (void)info;
    (void)size;
    free((void *)data);
}

// The caller pins a premultiplied BGRA bitmap for this call only. Copy active
// bytes from each row. The last row need not have trailing padding.
static id copyFrame(const void *bgra, int width, int height, int stride, int length)
{
    int row = width * 4; // Dimensions already checked against the open panel.
    if (!bgra || stride < row || length < (int64_t)(height - 1) * stride + row) return nil;
    size_t bytes = (size_t)row * height;
    unsigned char *copy = malloc(bytes);
    if (!copy) return nil;
    for (int i = 0; i < height; ++i)
        memcpy(copy + (size_t)i * row, (const unsigned char *)bgra + (size_t)i * stride, row);

    CGDataProviderRef data = CGDataProviderCreateWithData(NULL, copy, bytes, releasePixels);
    if (!data) { free(copy); return nil; }
    CGColorSpaceRef rgb = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGBitmapInfo format = kCGBitmapByteOrder32Little | (CGBitmapInfo)kCGImageAlphaPremultipliedFirst;
    CGImageRef image = rgb ? CGImageCreate(width, height, 8, 32, row, rgb, format,
                                           data, NULL, false, kCGRenderingIntentDefault) : NULL;
    if (rgb) CGColorSpaceRelease(rgb);
    CGDataProviderRelease(data);
    return CFBridgingRelease(image);
}

@interface CCPWallpaperPicture : NSView
@property(nonatomic, strong) id image;
@property(nonatomic, readonly) BOOL hasDrawn;
@end

@implementation CCPWallpaperPicture
- (void)setImage:(id)image
{
    _hasDrawn = NO;
    _image = image;
}
- (void)drawRect:(NSRect)dirty
{
    (void)dirty;
    CGContextRef context = NSGraphicsContext.currentContext.CGContext;
    id frame = self.image;
    if (!context || !frame) return;
    CGContextSaveGState(context);
    CGContextSetBlendMode(context, kCGBlendModeCopy);
    CGContextDrawImage(context, NSRectToCGRect(self.bounds), (__bridge CGImageRef)frame);
    CGContextRestoreGState(context);
    _hasDrawn = self.image == frame;
}
@end

@interface CCPWallpaperPanel : NSPanel
@property(nonatomic) CGRect input;
@property(nonatomic) NSRect destination;
@property(nonatomic) CGDirectDisplayID displayID;
@property(nonatomic) CGFloat scale;
@property(nonatomic) uintptr_t cookie;
@property(nonatomic) int64_t pixels;
@property(nonatomic, strong) id spaceObserver;
@property(nonatomic) BOOL ordered;
@property(nonatomic) BOOL invalid;
@property(nonatomic, strong) CCPWallpaperPicture *picture;
- (BOOL)ccpValid;
- (void)ccpInvalidate;
- (void)ccpSpaceChanged;
@end

// Integer cookies avoid dereferencing caller handles, retaining stale native
// addresses or aliasing a new panel after the old one closes.
static NSMutableDictionary<NSNumber *, CCPWallpaperPanel *> *panels;
static uintptr_t sequence;

@implementation CCPWallpaperPanel
- (BOOL)canBecomeKeyWindow { return NO; }
- (BOOL)canBecomeMainWindow { return NO; }

- (BOOL)ccpValid
{
    NSWindowLevel level;
    if (_invalid || !desktopLevel(&level) || self.level != level ||
        !self.ignoresMouseEvents || self.acceptsMouseMovedEvents ||
        self.canBecomeKeyWindow || self.canBecomeMainWindow || self.isKeyWindow || self.isMainWindow ||
        self.isFloatingPanel || self.parentWindow || self.collectionBehavior != localSpace ||
        !(self.styleMask & NSWindowStyleMaskNonactivatingPanel) || !_picture ||
        self.contentView != _picture || _picture.window != self ||
        !NSEqualRects(self.frame, _destination)) return NO;
    NSScreen *target = matchScreen(_input);
    if (!target || displayID(target) != _displayID || target.backingScaleFactor != _scale ||
        !NSEqualRects(target.frame, _destination)) return NO;
    if (!self.isVisible) return !_ordered || !self.isOnActiveSpace;
    return _picture.image && self.backingScaleFactor == _scale && displayID(self.screen) == _displayID;
}

// The picture belongs to the desktop on which it was first ordered. AppKit
// hides it when leaving that Space. Never order or move it onto a new one.
- (void)ccpSpaceChanged
{
    @try {
        if (!_ordered || ![self ccpValid]) [self ccpInvalidate];
        else if (self.isOnActiveSpace) _picture.needsDisplay = YES;
    }
    @catch (NSException *exception) { (void)exception; [self ccpInvalidate]; }
}

// These are notifications from our own application and this panel. Immediately
// withdraw a displaced surface even if the compositor has paused frame delivery.
- (void)ccpScreenChanged:(NSNotification *)note
{
    @try {
        if (note.object == NSApp || ![self ccpValid]) [self ccpInvalidate];
    }
    @catch (NSException *exception) { (void)exception; [self ccpInvalidate]; }
}

- (void)ccpInvalidate
{
    if (_invalid) return;
    _invalid = YES;
    if (_spaceObserver) {
        [NSWorkspace.sharedWorkspace.notificationCenter removeObserver:_spaceObserver];
        _spaceObserver = nil;
    }
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    [center removeObserver:self name:NSApplicationDidChangeScreenParametersNotification object:NSApp];
    [center removeObserver:self name:nil object:self];
    @try { [self orderOut:nil]; }
    @catch (NSException *exception) { (void)exception; }
    _picture.image = nil;
    @try { [self close]; }
    @catch (NSException *exception) { (void)exception; }
    if (_cookie) [panels removeObjectForKey:@(_cookie)];
}
@end

void *ccp_wallpaper_open(int x, int y, int width, int height)
{
    if (!appKitThread() || !NSApp || width < 1 || height < 1 ||
        width > 8192 || height > 8192 || sequence >= UINTPTR_MAX - 1) return NULL;
    @autoreleasepool {
        CCPWallpaperPanel *panel = nil;
        @try {
            CGRect input = CGRectMake(x, y, width, height);
            NSScreen *screen = matchScreen(input);
            NSWindowLevel level;
            if (!screen || !desktopLevel(&level)) return NULL;
            NSRect backing = [screen convertRectToBacking:screen.frame];
            if (!(backing.size.width > 0 && backing.size.height > 0 &&
                  backing.size.width <= 8192 && backing.size.height <= 8192)) return NULL;
            int64_t budget = MAX((int64_t)width * height,
                (int64_t)ceil(backing.size.width) * (int64_t)ceil(backing.size.height));
            int64_t pixels = budget;
            for (CCPWallpaperPanel *other in panels.allValues) {
                if (other.invalid) continue;
                if (other.displayID == displayID(screen)) return NULL;
                pixels += other.pixels;
            }
            if (pixels > pixelBudget) return NULL;

            panel = [[CCPWallpaperPanel alloc] initWithContentRect:screen.frame
                styleMask:NSWindowStyleMaskBorderless | NSWindowStyleMaskNonactivatingPanel
                backing:NSBackingStoreBuffered defer:NO];
            if (!panel) return NULL;
            panel.releasedWhenClosed = NO;
            panel.animationBehavior = NSWindowAnimationBehaviorNone;
            panel.floatingPanel = NO;
            panel.hidesOnDeactivate = NO;
            panel.ignoresMouseEvents = YES;
            panel.acceptsMouseMovedEvents = NO;
            panel.excludedFromWindowsMenu = YES;
            panel.hasShadow = NO;
            panel.opaque = NO;
            panel.backgroundColor = NSColor.clearColor;
            panel.collectionBehavior = localSpace;
            panel.level = level;
            panel.input = input;
            panel.destination = screen.frame;
            panel.displayID = displayID(screen);
            panel.scale = screen.backingScaleFactor;
            panel.pixels = budget;
            panel.picture = [[CCPWallpaperPicture alloc] initWithFrame:
                NSMakeRect(0, 0, screen.frame.size.width, screen.frame.size.height)];
            panel.contentView = panel.picture;
            [panel setFrame:screen.frame display:NO];
            if (panel.isVisible || ![panel ccpValid]) { [panel ccpInvalidate]; return NULL; }

            NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
            [center addObserver:panel selector:@selector(ccpScreenChanged:)
                           name:NSApplicationDidChangeScreenParametersNotification object:NSApp];
            for (NSString *name in @[NSWindowDidChangeScreenNotification,
                                     NSWindowDidChangeBackingPropertiesNotification,
                                     NSWindowDidMoveNotification, NSWindowDidResizeNotification])
                [center addObserver:panel selector:@selector(ccpScreenChanged:) name:name object:panel];

            __weak CCPWallpaperPanel *weakPanel = panel;
            panel.spaceObserver = [NSWorkspace.sharedWorkspace.notificationCenter
                addObserverForName:NSWorkspaceActiveSpaceDidChangeNotification object:nil
                queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *note) {
                    (void)note;
                    [weakPanel ccpSpaceChanged];
                }];
            if (!panels) panels = [NSMutableDictionary dictionary];
            uintptr_t cookie = ++sequence;
            panel.cookie = cookie;
            panels[@(cookie)] = panel;
            return (void *)cookie;
        }
        @catch (NSException *exception) { (void)exception; [panel ccpInvalidate]; return NULL; }
    }
}

int ccp_wallpaper_present(void *token, const void *bgra, int width, int height, int stride, int length)
{
    if (!appKitThread() || !token) return 0;
    @autoreleasepool {
        CCPWallpaperPanel *panel = panels[@((uintptr_t)token)];
        if (!panel || panel.invalid) return 0;
        @try {
            if (![panel ccpValid]) { [panel ccpInvalidate]; return 0; }
            if (width != panel.input.size.width || height != panel.input.size.height) return 0;
            id image = copyFrame(bgra, width, height, stride, length);
            if (!image) return 0;
            panel.picture.image = image;
            panel.picture.needsDisplay = YES;
            if (!panel.ordered) {
                if (panel.isVisible || ![panel ccpValid]) { [panel ccpInvalidate]; return 0; }
                [panel orderWindow:NSWindowBelow relativeTo:0];
                panel.ordered = YES;
            }
            [panel display];
            if ([panel ccpValid] && panel.picture.image == image) return 1;
        }
        @catch (NSException *exception) { (void)exception; }
        [panel ccpInvalidate];
        return 0;
    }
}

int ccp_wallpaper_visible(void *token)
{
    if (!appKitThread() || !token) return -1;
    @autoreleasepool {
        CCPWallpaperPanel *panel = panels[@((uintptr_t)token)];
        if (!panel || panel.invalid) return -1;
        @try {
            if ([panel ccpValid])
                return panel.ordered && panel.isOnActiveSpace && panel.isVisible &&
                    panel.picture.hasDrawn &&
                    (panel.occlusionState & NSWindowOcclusionStateVisible) ? 1 : 0;
        }
        @catch (NSException *exception) { (void)exception; }
        [panel ccpInvalidate];
        return -1;
    }
}

void ccp_wallpaper_close(void *token)
{
    if (!appKitThread() || !token) return;
    @autoreleasepool {
        CCPWallpaperPanel *panel = panels[@((uintptr_t)token)];
        [panel ccpInvalidate];
    }
}

int ccp_wallpaper_external_power(void)
{
    if (!appKitThread()) return 0;
    CFTypeRef info = IOPSCopyPowerSourcesInfo();
    if (!info) return 0;
    CFStringRef source = IOPSGetProvidingPowerSourceType(info);
    int ac = source && CFEqual(source, CFSTR(kIOPSACPowerValue));
    CFRelease(info);
    return ac;
}

// Watch for changes, without querying private Space IDs or changing desktops.
// A single observer lasts for this process and holds no screen or picture data.
static uint64_t spaceVersion = 1;
static void advanceSpaceVersion(void) { if (spaceVersion) ++spaceVersion; }

uint64_t ccp_wallpaper_space_version(void)
{
    if (!appKitThread()) return 0;
    @try {
        static id observer;
        if (!observer) {
            observer = [NSWorkspace.sharedWorkspace.notificationCenter
                addObserverForName:NSWorkspaceActiveSpaceDidChangeNotification object:nil
                queue:NSOperationQueue.mainQueue usingBlock:^(NSNotification *note) {
                    (void)note;
                    advanceSpaceVersion();
                }];
        }
        return observer ? spaceVersion : 0;
    } @catch (NSException *exception) { return 0; }
}
