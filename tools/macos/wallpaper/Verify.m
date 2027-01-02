#import "../../../CCP.Avalonia/Platform/MacWallpaperFrame.m"
#include <stdio.h>

// Run only on a disposable hosted Mac. The panel stays hidden throughout.
// No screen pixels, events, disk images or wallpaper settings are accessed.
#define REQUIRE(expr) do { if (!(expr)) { fprintf(stderr, "wallpaper assertion %d failed\n", __LINE__); return 1; } } while (0)

static int copyTest(void)
{
    uint8_t bytes[] = { 0, 0, 255, 255, 0, 255, 0, 255, 35, 67, 78, 123,
                        128, 0, 0, 128, 255, 255, 255, 255 };
    uint8_t expected[] = { 0, 0, 255, 255, 0, 255, 0, 255,
                           128, 0, 0, 128, 255, 255, 255, 255 };
    REQUIRE(!copyFrame(NULL, 2, 2, 12, 20));
    REQUIRE(!copyFrame(bytes, 2, 2, 7, 20));
    REQUIRE(!copyFrame(bytes, 2, 2, 12, 19));
    REQUIRE(!copyFrame(bytes, 2, 2, INT_MAX, 20));
    id retained = copyFrame(bytes, 2, 2, 12, 20);
    memset(bytes, 0, sizeof(bytes));
    CGImageRef image = (__bridge CGImageRef)retained;
    REQUIRE(image && CGImageGetWidth(image) == 2 && CGImageGetHeight(image) == 2);
    REQUIRE(CGImageGetBytesPerRow(image) == 8);
    REQUIRE(CGImageGetAlphaInfo(image) == kCGImageAlphaPremultipliedFirst);
    REQUIRE((CGImageGetBitmapInfo(image) & kCGBitmapByteOrderMask) == kCGBitmapByteOrder32Little);
    CFDataRef data = CGDataProviderCopyData(CGImageGetDataProvider(image));
    REQUIRE(data && CFDataGetLength(data) == sizeof(expected));
    int same = memcmp(CFDataGetBytePtr(data), expected, sizeof(expected)) == 0;
    CFRelease(data);
    REQUIRE(same);
    puts("wallpaper copy=owned padding=discarded layout=BGRA-premul");
    return 0;
}

static int hiddenTest(void)
{
    [NSApplication sharedApplication];
    REQUIRE(NSApp && appKitThread());
    CGRect rect = CGDisplayBounds(CGMainDisplayID());
    int w = (int)rect.size.width, h = (int)rect.size.height;
    REQUIRE(w > 8 && h > 8);
    REQUIRE(!ccp_wallpaper_open(0, 0, w - 1, h));
    REQUIRE(!ccp_wallpaper_open(0, 0, INT_MAX, h));
    REQUIRE(!ccp_wallpaper_open(0, 0, w, 0));
    void *first = ccp_wallpaper_open(0, 0, w, h);
    REQUIRE(first && panels.count == 1 && ccp_wallpaper_visible(first) == 0);
    CCPWallpaperPanel *panel = panels[@((uintptr_t)first)];
    REQUIRE(panel && !panel.isVisible && !panel.isKeyWindow && !panel.isMainWindow);
    REQUIRE(!panel.canBecomeKeyWindow && !panel.canBecomeMainWindow && panel.ignoresMouseEvents);
    REQUIRE(panel.level > CGWindowLevelForKey(kCGDesktopWindowLevelKey));
    REQUIRE(panel.level < CGWindowLevelForKey(kCGDesktopIconWindowLevelKey));
    REQUIRE(!ccp_wallpaper_open(0, 0, w, h));
    uint8_t pixel[4] = {0};
    REQUIRE(!ccp_wallpaper_present(first, pixel, w, h, w * 4, sizeof(pixel)));
    REQUIRE(!ccp_wallpaper_present(first, NULL, w, h, w * 4, w * h * 4));
    REQUIRE(!ccp_wallpaper_present(first, pixel, 1, 1, 4, 4));
    REQUIRE(!panel.isVisible && !panel.ordered && !panel.picture.image);
    ccp_wallpaper_close(first);
    ccp_wallpaper_close(first);
    REQUIRE(!panels.count && ccp_wallpaper_visible(first) == -1);
    void *second = ccp_wallpaper_open(0, 0, w, h);
    REQUIRE(second && first != second && ccp_wallpaper_visible(second) == 0);
    ccp_wallpaper_close(first);
    REQUIRE(ccp_wallpaper_visible(second) == 0);
    CCPWallpaperPanel *pending = panels[@((uintptr_t)second)];
    REQUIRE(pending.spaceObserver && pending.pixels >= (int64_t)w * h);
    [pending ccpSpaceChanged];
    REQUIRE(pending.invalid && !pending.spaceObserver && !pending.isVisible);
    REQUIRE(!panels.count && ccp_wallpaper_visible(second) == -1);
    ccp_wallpaper_close(second);
    uint64_t version = ccp_wallpaper_space_version();
    REQUIRE(version && ccp_wallpaper_space_version() == version);
    advanceSpaceVersion();
    REQUIRE(ccp_wallpaper_space_version() == version + 1);
    int power = ccp_wallpaper_external_power();
    REQUIRE(power == 0 || power == 1);
    CCPWallpaperPicture *picture = [[CCPWallpaperPicture alloc] initWithFrame:NSMakeRect(0, 0, 2, 2)];
    NSBitmapImageRep *bitmap = [[NSBitmapImageRep alloc] initWithBitmapDataPlanes:NULL
        pixelsWide:2 pixelsHigh:2 bitsPerSample:8 samplesPerPixel:4 hasAlpha:YES
        isPlanar:NO colorSpaceName:NSDeviceRGBColorSpace bytesPerRow:8 bitsPerPixel:32];
    uint8_t input[16] = {0, 0, 255, 255, 0, 255, 0, 255, 0, 0, 255, 255, 0, 255, 0, 255};
    picture.image = copyFrame(input, 2, 2, 8, 16);
    REQUIRE(!picture.hasDrawn);
    [NSGraphicsContext saveGraphicsState];
    NSGraphicsContext.currentContext = [NSGraphicsContext graphicsContextWithBitmapImageRep:bitmap];
    [picture drawRect:picture.bounds];
    [NSGraphicsContext restoreGraphicsState];
    REQUIRE(picture.hasDrawn && [bitmap colorAtX:0 y:0].redComponent > 0.9);
    REQUIRE([bitmap colorAtX:1 y:0].greenComponent > 0.9);
    picture.image = copyFrame(input, 2, 2, 8, 16);
    REQUIRE(!picture.hasDrawn);
    puts("wallpaper hidden=2 displayed=0 handles=0 stale=rejected drawn=offscreen");
    return 0;
}

int main(void)
{
    @autoreleasepool {
        if (!getenv("GITHUB_ACTIONS") || strcmp(getenv("GITHUB_ACTIONS"), "true")) return 2;
        return copyTest() || hiddenTest();
    }
}
