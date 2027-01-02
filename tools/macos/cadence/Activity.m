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
