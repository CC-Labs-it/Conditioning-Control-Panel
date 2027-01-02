#import "Surface.h"
#import <CoreFoundation/CoreFoundation.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static bool env(const char *key, const char *value)
{
    const char *actual = getenv(key);
    return actual && strcmp(actual, value) == 0;
}

static bool own(NSDictionary *repo)
{
    return [repo[@"full_name"] isEqual:@"CC-Labs-it/Conditioning-Control-Panel"] &&
        repo[@"fork"] == (__bridge id)kCFBooleanFalse;
}

static bool hosted(void)
{
    if (!env("CI", "true") || !env("GITHUB_ACTIONS", "true") ||
        !env("RUNNER_ENVIRONMENT", "github-hosted") || !env("RUNNER_OS", "macOS") ||
        !env("RUNNER_ARCH", "ARM64") || !env("CCP_SURFACE_TRIAL", "static-tile") ||
        !env("GITHUB_REPOSITORY", "CC-Labs-it/Conditioning-Control-Panel")) return false;
    const char *ref = getenv("GITHUB_REF");
    if (env("GITHUB_EVENT_NAME", "workflow_dispatch") || env("GITHUB_EVENT_NAME", "push"))
        return ref && strncmp(ref, "refs/heads/", 11) == 0;
    if (!env("GITHUB_EVENT_NAME", "pull_request") || !env("GITHUB_REF", "refs/pull/6899/merge") ||
        !env("GITHUB_HEAD_REF", "mac/ci-preflight") || !env("GITHUB_BASE_REF", "port/macos")) return false;

    const char *path = getenv("GITHUB_EVENT_PATH");
    struct stat info;
    if (!path || path[0] != '/' || lstat(path, &info) || !S_ISREG(info.st_mode)) return false;
    NSData *data = [NSData dataWithContentsOfFile:[NSString stringWithUTF8String:path]];
    if (!data) return false;
    NSDictionary *event = [NSJSONSerialization JSONObjectWithData:data options:0 error:NULL];
    NSDictionary *pr = event[@"pull_request"], *head = pr[@"head"], *base = pr[@"base"];
    NSDictionary *repo = event[@"repository"];
    NSNumber *identifier = repo[@"id"];
    return [event[@"number"] isEqual:@6899] && [pr[@"number"] isEqual:@6899] &&
        pr[@"draft"] == (__bridge id)kCFBooleanTrue && [pr[@"state"] isEqual:@"open"] &&
        [head[@"ref"] isEqual:@"mac/ci-preflight"] && [base[@"ref"] isEqual:@"port/macos"] &&
        own(repo) && own(head[@"repo"]) && own(base[@"repo"]) &&
        [identifier isKindOfClass:NSNumber.class] && identifier.longLongValue > 0 &&
        [identifier isEqual:head[@"repo"][@"id"]] && [identifier isEqual:base[@"repo"][@"id"]];
}

@interface StillTile : NSView
@property(nonatomic) BOOL drew;
@end

@implementation StillTile
- (void)drawRect:(NSRect)dirty
{
    (void)dirty;
    [[NSColor colorWithSRGBRed:0.23 green:0.31 blue:0.35 alpha:1] setFill];
    NSRectFill(self.bounds);
    [[NSColor colorWithSRGBRed:0.30 green:0.39 blue:0.42 alpha:1] setFill];
    NSRectFill(NSInsetRect(self.bounds, 14, 14));
    self.drew = YES;
}
@end

static int trial(void)
{
    DSLevels levels = DSSystemLevels();
    int32_t requested;
    if (!DSLevel(levels, &requested)) return 3;
    NSApplication *app = NSApplication.sharedApplication;
    if (![app setActivationPolicy:NSApplicationActivationPolicyAccessory]) return 3;
    [app finishLaunching];
    if (app.isActive || app.activationPolicy != NSApplicationActivationPolicyAccessory) return 3;
    NSArray<NSScreen *> *screens = NSScreen.screens;
    if (!screens.count || screens.count > 4) return 3;
    NSMutableArray<CCPDesktopPanel *> *panels = [NSMutableArray array];
    unsigned reads = 0, visible = 0, closed = 0;
    BOOL valid = YES;
    @try {
        for (NSScreen *screen in screens) {
            NSRect frame = screen.frame;
            for (NSScreen *other in screens)
                if (screen != other && NSIntersectsRect(frame, other.frame)) valid = NO;
            if (!valid) break;
            NSRect target = NSMakeRect(floor(NSMidX(frame)) - 72, floor(NSMidY(frame)) - 40, 144, 80);
            StillTile *tile = [[StillTile alloc] initWithFrame:NSMakeRect(0, 0, 144, 80)];
            CCPDesktopPanel *panel = [CCPDesktopPanel panelOn:screen frame:target content:tile];
            if (!panel) { valid = NO; break; }
            [panels addObject:panel];
        }
        if (valid) for (CCPDesktopPanel *panel in panels) {
            if (app.isActive || ![panel presentBelowIcons] || app.isActive) { valid = NO; break; }
            [panel display];
        }
        for (int pass = 0; valid && pass < 3; pass++) {
            [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.65]];
            if (app.isActive || ![NSScreen.screens isEqualToArray:screens]) { valid = NO; break; }
            for (CCPDesktopPanel *panel in panels) {
                if (![panel stillPassive] || panel.level != requested) { valid = NO; break; }
                reads++;
                if (((StillTile *)panel.contentView).drew &&
                    (panel.occlusionState & NSWindowOcclusionStateVisible)) visible++;
            }
        }
    }
    @finally {
        for (CCPDesktopPanel *panel in panels.reverseObjectEnumerator)
            if ([panel removeSurface]) closed++;
    }
    printf("levels=%d,%d,%d screens=%lu checks=%u visible=%u closed=%u\n",
           levels.desktop, requested, levels.icons, (unsigned long)screens.count, reads, visible, closed);
    return DSOutcome(valid && !app.isActive, (unsigned)screens.count, (unsigned)panels.count, reads, visible, closed);
}

int main(int argc, const char *argv[])
{
    alarm(8);
    @autoreleasepool {
        @try {
            if (argc != 2 || strcmp(argv[1], "--static-tile") || !hosted()) return 2;
            if (@available(macOS 15.0, *)) return trial();
            return 2;
        }
        @catch (NSException *exception) { (void)exception; return 2; }
    }
}
