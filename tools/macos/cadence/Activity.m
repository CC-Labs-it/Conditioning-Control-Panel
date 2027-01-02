#import <AppKit/AppKit.h>

// The host supplies only handles for its own static tile, on the main thread.
static NSWindow *resolve(void *handle)
{
    id object = (__bridge id)handle;
    if ([object isKindOfClass:NSView.class]) return [(NSView *)object window];
    return [object isKindOfClass:NSWindow.class] ? object : nil;
}

int make_passive(void *handle)
{
    NSWindow *w = resolve(handle);
    if (!w || w.isVisible) return 0;
    w.ignoresMouseEvents = YES;
    return w.ignoresMouseEvents;
}

// Showing a non-key window does not always relinquish launch activation.
// Yield our own status once without activating, naming or polling another app.
int yield_launch_activation(void *handle)
{
    NSWindow *w = resolve(handle);
    if (!w || !NSApp || !w.ignoresMouseEvents || w.isKeyWindow || !w.isVisible) return 0;
    if (NSApp.isActive) [NSApp deactivate];
    return 1;
}

// Require a passive window that is at least partly visible. Never identify the front app.
int visibility(void *handle)
{
    NSWindow *w = resolve(handle);
    if (!w || !NSApp || !w.ignoresMouseEvents || w.isKeyWindow || !w.isVisible ||
        !(w.occlusionState & NSWindowOcclusionStateVisible)) return -1;
    return NSApp.isActive ? 1 : 0;
}

// ARC retains one activity for the timed interval. No sleep assertions.
static id token;
int start_activity(void)
{
    NSActivityOptions options = NSActivityUserInitiatedAllowingIdleSystemSleep;
    if (token || (options & (NSActivityIdleSystemSleepDisabled |
                             NSActivityIdleDisplaySleepDisabled | NSActivityLatencyCritical))) return 0;
    token = [NSProcessInfo.processInfo beginActivityWithOptions:options
                                                        reason:@"Measure visible frame cadence"];
    return token != nil;
}

int stop_activity(void)
{
    if (!token) return 0;
    [NSProcessInfo.processInfo endActivity:token];
    token = nil;
    return 1;
}

int activity_count(void) { return token != nil; }

#ifdef CADENCE_HOSTED_HELPER
#import <dispatch/dispatch.h>
#include <errno.h>
#include <unistd.h>
// Only the helper owns this square. It has no controls or input handlers.
@interface CadenceSquare : NSWindow @end
@implementation CadenceSquare
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return YES; }
@end

int foreground_square(void)
{
    @autoreleasepool {
        alarm(102); // Hard expiry even if the host or event loop stalls.
        char start;
        if (read(STDIN_FILENO, &start, 1) != 1 || start != 's') return 2;
        NSApplication *app = NSApplication.sharedApplication;
        if (app.activationPolicy != NSApplicationActivationPolicyRegular &&
            ![app setActivationPolicy:NSApplicationActivationPolicyRegular]) return 2;
        NSScreen *screen = NSScreen.screens.firstObject;
        if (!screen) return 3;
        NSRect area = screen.visibleFrame;
        NSRect rect = NSMakeRect(NSMinX(area) + 24, NSMinY(area) + 24, 16, 16);
        NSWindow *square = [[CadenceSquare alloc] initWithContentRect:rect
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        square.ignoresMouseEvents = YES;
        square.animationBehavior = NSWindowAnimationBehaviorNone;
        square.backgroundColor = NSColor.darkGrayColor;
        square.hasShadow = NO;
        dispatch_async(dispatch_get_main_queue(), ^{
            [square orderFront:nil];
            if (write(STDOUT_FILENO, "shown\n", 6) != 6) _exit(2);
        });
        // Wait for the measuring host to yield, then activate only this process.
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_DEFAULT, 0), ^{
            char command;
            ssize_t n = read(STDIN_FILENO, &command, 1);
            if (n == 1 && command == 'a') {
                dispatch_async(dispatch_get_main_queue(), ^{
                    [square makeKeyAndOrderFront:nil];
                    [app activate];
                    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC), dispatch_get_main_queue(), ^{
                        BOOL ready = app.isActive && square.isKeyWindow && square.isVisible && square.ignoresMouseEvents;
                        if (write(STDOUT_FILENO, ready ? "ready\n" : "unfit\n", 6) != 6) _exit(2);
                    });
                });
                // Only EOF is a normal shutdown. The host owns the sole writer.
                do { n = read(STDIN_FILENO, &command, 1); } while (n < 0 && errno == EINTR);
            }
            if (n != 0) _exit(2);
            dispatch_async(dispatch_get_main_queue(), ^{
                [square orderOut:nil];
                [app terminate:nil];
            });
        });
        [app run];
        return 2;
    }
}
#endif
