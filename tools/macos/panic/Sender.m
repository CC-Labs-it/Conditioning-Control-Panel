#import <AppKit/AppKit.h>
#import <Carbon/Carbon.h>
#import <ApplicationServices/ApplicationServices.h>
#import <dispatch/dispatch.h>
#include <stdio.h>
#include <math.h>
#include <sys/stat.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

static int env(const char *key, const char *expected)
{
    const char *value = getenv(key);
    return value && !strcmp(value, expected);
}

static int authorized(void)
{
    return env("GITHUB_ACTIONS", "true") && env("RUNNER_ENVIRONMENT", "github-hosted") &&
        env("RUNNER_OS", "macOS") && env("GITHUB_REPOSITORY", "CC-Labs-it/Conditioning-Control-Panel") &&
        env("GITHUB_REF", "refs/heads/mac/ci-gate-a") && env("GITHUB_EVENT_NAME", "workflow_dispatch") &&
        env("CCP_PANIC_SYNTHETIC_OPT_IN", "send-ctrl-cmd-esc-once");
}

// Refuse known recording contexts. There is no general recording detector.
static int captureRisk(void)
{
    return CGDisplayIsCaptured(CGMainDisplayID()) ||
        [NSRunningApplication runningApplicationsWithBundleIdentifier:@"com.apple.screencaptureui"].count ||
        [NSRunningApplication runningApplicationsWithBundleIdentifier:@"com.apple.QuickTimePlayerX"].count;
}

static int sendOnce(FILE *log, NSWindow *window, int receiver, double armed)
{
    NSRunningApplication *other = [NSRunningApplication runningApplicationWithProcessIdentifier:receiver];
    int post = CGPreflightPostEventAccess(), secure = IsSecureEventInputEnabled(), risk = captureRisk();
    int focused = NSApp.isActive && window.isVisible && window.isKeyWindow && NSApp.keyWindow == window &&
        NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier == getpid();
    int background = other && !other.isTerminated && !other.isActive &&
        [other.bundleIdentifier isEqualToString:NSProcessInfo.processInfo.environment[@"S3_BUNDLE"]];
    fprintf(log, "sender_pid=%d receiver_pid=%d post_access=%d secure_input=%d capture_risk=%d focused=%d receiver_background=%d\n",
            getpid(), receiver, post, secure, risk, focused, background);
    if (!post || secure || risk || !focused || !background) return 10;

    double now = GetCurrentEventTime();
    CGEventRef down = CGEventCreateKeyboardEvent(NULL, kVK_Escape, true);
    CGEventRef up = CGEventCreateKeyboardEvent(NULL, kVK_Escape, false);
    if (!down || !up) return 2;
    CGEventFlags flags = kCGEventFlagMaskControl | kCGEventFlagMaskCommand;
    CGEventSetFlags(down, flags);
    CGEventSetFlags(up, flags);
    if (now < armed || now - armed > 5 || captureRisk() || !CGPreflightPostEventAccess() ||
        IsSecureEventInputEnabled() || !window.isKeyWindow || NSApp.keyWindow != window ||
        !NSApp.isActive || other.isTerminated || other.isActive ||
        NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier != getpid()) return 10;
    CGEventPost(kCGHIDEventTap, down);
    CGEventPost(kCGHIDEventTap, up);
    CFRelease(down);
    CFRelease(up);
    fprintf(log, "posted_at=%.9f\n", now);
    return 0;
}

int main(int argc, const char **argv)
{
    (void)argv;
    alarm(5);
    struct stat input;
    if (argc != 1 || !authorized() || fstat(STDIN_FILENO, &input) || !S_ISFIFO(input.st_mode)) return 2;
    @autoreleasepool {
        NSString *cwd = NSFileManager.defaultManager.currentDirectoryPath;
        if (!env("CCP_USERDATA_DIR", cwd.fileSystemRepresentation) ||
            ![cwd.lastPathComponent isEqualToString:@"profile"] ||
            ![cwd.stringByDeletingLastPathComponent.lastPathComponent hasPrefix:@"ccp-panic."]) return 2;
        int parent, receiver;
        double armed;
        if (scanf("%d %d %lf", &parent, &receiver, &armed) != 3 || parent != getppid() ||
            receiver <= 1 || !isfinite(armed)) return 2;
        FILE *log = fopen("sender", "wx");
        if (!log) return 2;
        setvbuf(log, NULL, _IONBF, 0);
        int allowed = CGPreflightPostEventAccess(), secure = IsSecureEventInputEnabled(), risk = captureRisk();
        fprintf(log, "sender_pid=%d preflight_post=%d secure_input=%d capture_risk=%d\n", getpid(), allowed, secure, risk);
        if (!allowed || secure || risk) return 10;

        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,180,90)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.backgroundColor = NSColor.darkGrayColor;
        window.animationBehavior = NSWindowAnimationBehaviorNone;
        [window center];
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC), dispatch_get_main_queue(), ^{
            if (parent != getppid()) exit(2);
            int rc = sendOnce(log, window, receiver, armed);
            if (rc) exit(rc);
            // Keep the blank destination in place while the posted pair is dispatched.
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC), dispatch_get_main_queue(), ^{
                exit(NSApp.isActive && window.isKeyWindow && !IsSecureEventInputEnabled() ? 0 : 10);
            });
        });
        [NSApp run];
        return 2;
    }
}
