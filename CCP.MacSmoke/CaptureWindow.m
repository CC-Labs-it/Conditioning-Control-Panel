#import <Foundation/Foundation.h>
#import <CoreGraphics/CoreGraphics.h>
#import <ImageIO/ImageIO.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <dispatch/dispatch.h>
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

// Keep names and coordinates out of the evidence. Read titles only for our child.
static void findShell(pid_t pid, void (^done)(SCWindow *))
{
    [SCShareableContent getShareableContentExcludingDesktopWindows:YES onScreenWindowsOnly:YES
        completionHandler:^(SCShareableContent *content, NSError *error) {
            if (error || !content) exit(11);
            checkParent(pid);
            SCWindow *match = nil;
            for (SCWindow *window in content.windows) {
                if (window.owningApplication.processID != pid) continue;
                CGRect frame = window.frame;
                if (!isShell(pid, window.owningApplication.processID, window.windowID,
                             (int)window.windowLayer, window.isOnScreen, frame.size.width,
                             frame.size.height, window.title.UTF8String)) continue;
                for (SCDisplay *display in content.displays) {
                    CGRect visible = CGRectIntersection(frame, display.frame);
                    if (visible.size.width < 320 || visible.size.height < 180) continue;
                    if (match) exit(12);
                    match = window;
                    break;
                }
            }
            done(match);
        }];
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

static void capture(pid_t pid, SCWindow *window, NSString *path)
{
    // A desktop-independent window filter cannot fall back to a display or an area.
    SCContentFilter *filter = [[SCContentFilter alloc] initWithDesktopIndependentWindow:window];
    SCStreamConfiguration *config = [SCStreamConfiguration new];
    config.showsCursor = NO;
    config.includeChildWindows = NO;
    config.ignoreShadowsSingleWindow = YES;
    config.width = (size_t)(filter.contentRect.size.width * filter.pointPixelScale);
    config.height = (size_t)(filter.contentRect.size.height * filter.pointPixelScale);
    if (config.width < 640 || config.height < 360) exit(15);
    checkParent(pid);
    [SCScreenshotManager captureImageWithFilter:filter configuration:config
        completionHandler:^(CGImageRef image, NSError *error) {
            if (error || !image) exit(13);
            size_t width = CGImageGetWidth(image), height = CGImageGetHeight(image);
            if (width != config.width || height != config.height) exit(15);
            NSMutableData *png = [NSMutableData data];
            CGImageDestinationRef dest = CGImageDestinationCreateWithData(
                (__bridge CFMutableDataRef)png, CFSTR("public.png"), 1, NULL);
            if (!dest) exit(15);
            CGImageDestinationAddImage(dest, image, NULL);
            bool encoded = CGImageDestinationFinalize(dest);
            CFRelease(dest);
            if (!encoded || !verifyPNG(png, width, height)) exit(15);

            findShell(pid, ^(SCWindow *current) {
                if (!current || current.windowID != window.windowID) exit(14);
                if (![png writeToFile:path options:NSDataWritingWithoutOverwriting error:NULL]) exit(16);
                printf("%d %u %zu %zu\n", current.owningApplication.processID,
                       current.windowID, width, height);
                exit(0);
            });
        }];
}

static void waitForShell(pid_t pid, NSString *path, int attempts)
{
    findShell(pid, ^(SCWindow *window) {
        if (window) {
            capture(pid, window, path);
        } else if (attempts > 1) {
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 250 * NSEC_PER_MSEC),
                           dispatch_get_main_queue(), ^{ waitForShell(pid, path, attempts - 1); });
        } else {
            exit(17);
        }
    });
}

int main(int argc, char **argv)
{
    @autoreleasepool {
        if (argc != 3 || atoi(argv[1]) <= 0) return 2;
        checkParent(atoi(argv[1]));
        if (!CGPreflightScreenCaptureAccess()) return 10;
        waitForShell(atoi(argv[1]), [NSString stringWithUTF8String:argv[2]], 80);
    }
    dispatch_main();
}
