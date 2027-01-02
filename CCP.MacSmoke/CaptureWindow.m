#import <Foundation/Foundation.h>
#import <CoreGraphics/CoreGraphics.h>
#import <ImageIO/ImageIO.h>
#include <libproc.h>
#include <unistd.h>
#include <stdio.h>
#include <stdlib.h>
#import "WindowChecks.h"

// Only accept a live sibling of this capture process. Reject a recycled PID.
static void checkParent(pid_t pid)
{
    struct proc_bsdinfo info = {0};
    if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, sizeof(info)) != sizeof(info)
        || getppid() <= 1 || info.pbi_ppid != (uint32_t)getppid()) exit(18);
}

// Decode the actual PNG and sample it in a known RGBA layout before allowing it out.
static bool verifyPNG(NSData *png, size_t width, size_t height)
{
    CGImageSourceRef source = CGImageSourceCreateWithData((__bridge CFDataRef)png, NULL);
    if (!source) return false;
    CGImageRef decoded = CGImageSourceCreateImageAtIndex(source, 0, NULL);
    CFRelease(source);
    if (!decoded) return false;

    uint8_t sample[128 * 128 * 4] = {0};
    CGColorSpaceRef rgb = CGColorSpaceCreateDeviceRGB();
    CGContextRef context = CGBitmapContextCreate(sample, 128, 128, 8, 128 * 4, rgb,
        kCGImageAlphaPremultipliedLast | kCGBitmapByteOrder32Big);
    CGColorSpaceRelease(rgb);
    if (!context) exit(15);
    CGContextDrawImage(context, CGRectMake(0, 0, 128, 128), decoded);
    CGContextRelease(context);
    bool valid = width == CGImageGetWidth(decoded) && height == CGImageGetHeight(decoded)
                 && hasContent(sample, 128 * 128);
    CGImageRelease(decoded);
    return valid;
}

// Resolve only the sandbox shell before and after the window-only command.
static CGWindowID shellID(pid_t pid, CGSize *size)
{
    checkParent(pid);
    NSArray *windows = CFBridgingRelease(CGWindowListCopyWindowInfo(
        kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements, kCGNullWindowID));
    CGWindowID match = 0;
    for (NSDictionary *row in windows) {
        int owner = [row[(__bridge id)kCGWindowOwnerPID] intValue];
        if (owner != pid) continue;
        CGWindowID wid = [row[(__bridge id)kCGWindowNumber] unsignedIntValue];
        CGRect frame;
        if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)row[(__bridge id)kCGWindowBounds], &frame)) continue;
        if (![row[(__bridge id)kCGWindowAlpha] doubleValue]) continue;
        if (!isShell(pid, owner, wid, [row[(__bridge id)kCGWindowLayer] intValue],
                     [row[(__bridge id)kCGWindowIsOnscreen] boolValue], frame.size.width,
                     frame.size.height, [row[(__bridge id)kCGWindowName] UTF8String])) continue;
        if (match) exit(12);
        match = wid;
        *size = frame.size;
    }
    return match;
}

static int windowOnly(pid_t pid, NSString *path)
{
    CGSize size = CGSizeZero;
    CGWindowID wid = 0;
    for (int i = 0; i < 40 && !(wid = shellID(pid, &size)); i++) usleep(250000);
    if (!wid) return 17;
    NSTask *task = [NSTask new];
    task.executableURL = [NSURL fileURLWithPath:@"/usr/sbin/screencapture"];
    task.arguments = @[@"-x", @"-o", [NSString stringWithFormat:@"-l%u", wid], path];
    fprintf(stderr, "capture-stage=window-command\n");
    if (shellID(pid, &size) != wid) return 14;
    if (![task launchAndReturnError:NULL]) return 19;
    [task waitUntilExit];
    if (task.terminationStatus != 0) return 19;
    if (shellID(pid, &size) != wid) return 14;
    NSData *png = [NSData dataWithContentsOfFile:path];
    if (!png || png.length < 8 || memcmp(png.bytes, "\211PNG\r\n\032\n", 8)) return 15;
    for (int scale = 1; scale <= 2; scale++) {
        size_t w = (size_t)size.width * scale, h = (size_t)size.height * scale;
        if (!verifyPNG(png, w, h)) continue;
        printf("%d %u %zu %zu\n", pid, wid, w, h);
        return 0;
    }
    return 15;
}

int main(int argc, char **argv)
{
    @autoreleasepool {
        if (argc != 3 || atoi(argv[1]) <= 0) return 2;
        pid_t pid = atoi(argv[1]);
        checkParent(pid);
        fprintf(stderr, "capture-stage=preflight\n");
        if (!CGPreflightScreenCaptureAccess()) return 10;
        NSString *path = [NSString stringWithUTF8String:argv[2]];
        return windowOnly(pid, path);
    }
}
