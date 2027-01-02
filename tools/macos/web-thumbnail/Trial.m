#import <AppKit/AppKit.h>
#import <WebKit/WebKit.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

extern NSData *silentMovie(void);

// Flush constant milestones so a crash before the summary remains diagnosable.
// Never include WebKit, Cocoa or codec errors in the output.
static void checkpoint(const char *stage)
{
    printf("checkpoint=%s\n", stage);
    fflush(stdout);
}

static BOOL passive(void)
{
    return NSThread.isMainThread && NSApp && !NSApp.isActive &&
        NSApp.activationPolicy == NSApplicationActivationPolicyProhibited;
}

static BOOL env(const char *key, const char *value)
{
    const char *actual = getenv(key);
    return actual && !strcmp(actual, value);
}

static BOOL hosted(void)
{
    return env("CI", "true") && env("GITHUB_ACTIONS", "true") &&
        env("RUNNER_ENVIRONMENT", "github-hosted") && env("RUNNER_OS", "macOS") &&
        env("RUNNER_ARCH", "ARM64") && env("CCP_THUMBNAIL_TRIAL", "own-page") &&
        (env("CCP_THUMBNAIL_PHASE", "page") || env("CCP_THUMBNAIL_PHASE", "video") ||
            env("CCP_THUMBNAIL_PHASE", "blob") || env("CCP_THUMBNAIL_PHASE", "host")) &&
        env("GITHUB_REPOSITORY", "CC-Labs-it/Conditioning-Control-Panel") &&
        (env("CCP_THUMBNAIL_SOURCE", "branch") || env("CCP_THUMBNAIL_SOURCE", "draft-6899"));
}

// No disk URL, subframes, remote content, page scripts or transitions. All three
// samples are centred vertically so image coordinate direction cannot affect them.
static NSString *const page = @"<!doctype html><meta charset=utf-8>"
    "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; "
    "base-uri 'none'; form-action 'none'; style-src 'unsafe-inline'; media-src data: blob:\">"
    "<style>body{display:flex;margin:0;background:#78828a}div,video{width:64px;height:96px;"
    "object-fit:fill}canvas{width:128px;height:96px}body>*{flex:none}</style>"
    "<div></div><canvas width=128 height=96></canvas>";
static NSString *const videoElement = @"<video muted playsinline disablepictureinpicture preload=auto></video>";

// Only these two explicit states. The video remains paused and has no controls.
static NSString *const update = @"const box=document.querySelector('div'),c=document.querySelector('canvas'),"
    "v=document.querySelector('video');"
    "if(location.href!=='about:blank'||!box||!c||(clip&&!v)||window!==top)throw Error();"
    "box.style.background=step?'#99897b':'#677e96';"
    "const g=c.getContext('2d');g.fillStyle='#5e6f80';g.fillRect(0,0,128,96);"
    "g.fillStyle='#99abb7';g.fillRect(step?80:16,32,32,32);"
    "if(!clip)return false;"
    "return await new Promise(resolve=>{"
    " const t=step?1.5:0.5;"
    " const frame=()=>{"
    "  if(!attached||v.readyState<2||!v.paused||!v.currentSrc.startsWith('blob:'))return 0;"
    "  try{const tile=document.createElement('canvas');tile.width=64;tile.height=64;"
    "   const pen=tile.getContext('2d');pen.drawImage(v,0,0,64,64);"
    "   const wanted=step?[165,147,111]:[77,124,143];"
    "   for(const x of [8,32,56])for(const y of [8,32,56]){"
    "    const p=pen.getImageData(x,y,1,1).data;"
    "    if(p[3]<250||wanted.some((c,i)=>Math.abs(p[i]-c)>22))return 2;"
    "   }return 1;"
    "  }catch{return 3}"
    " };"
    " const finish=why=>{clearTimeout(timer);v.onseeked=v.onloadedmetadata=v.oncanplay=v.onerror=null;"
    " resolve([why,v.readyState,v.networkState,v.error?v.error.code:0,Number(v.seekable.length>0),Number(v.paused),Math.min(2000,Math.round(v.currentTime*1000)),frame()])};"
    " const timer=setTimeout(()=>finish(2),1800);"
    " v.onseeked=()=>finish(v.paused&&v.readyState>=2&&Math.abs(v.currentTime-t)<0.1?1:3);"
    " v.onerror=()=>finish(4);"
    " const seek=()=>{try{v.currentTime=t}catch{finish(5)}};"
    " if(step===0){"
    " if(attached){v.oncanplay=()=>{v.oncanplay=null;seek()}}else v.onloadedmetadata=seek;"
    " v.muted=true;"
    " if(objectURL){const raw=Uint8Array.from(atob(clip),ch=>ch.charCodeAt(0));"
    " v.src=URL.createObjectURL(new Blob([raw],{type:'video/mp4'}));v.load()}"
    " else v.src='data:video/mp4;base64,'+clip}"
    " else if(v.readyState>=1)seek();else finish(6);"
    "});";

typedef struct { BOOL dom, canvas, video; } Evidence;

static BOOL nearRGB(const unsigned char *p, int rgb, int tolerance)
{
    return p[3] >= 250 && abs(p[0] - (rgb >> 16)) <= tolerance &&
        abs(p[1] - ((rgb >> 8) & 255)) <= tolerance && abs(p[2] - (rgb & 255)) <= tolerance;
}

static Evidence check(NSImage *snapshot, unsigned step)
{
    Evidence result = {0};
    CGImageRef image = [snapshot CGImageForProposedRect:NULL context:nil hints:nil];
    if (!image || CGImageGetWidth(image) < 256 || CGImageGetWidth(image) > 1024 ||
        CGImageGetWidth(image) * 96 != CGImageGetHeight(image) * 256) return result;
    unsigned char rgba[96][256][4] = {0};
    CGColorSpaceRef rgb = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    if (!rgb) return result;
    CGContextRef ctx = CGBitmapContextCreate(rgba, 256, 96, 8, 1024, rgb,
        kCGBitmapByteOrder32Big | (CGBitmapInfo)kCGImageAlphaPremultipliedLast);
    CGColorSpaceRelease(rgb);
    if (!ctx) return result;
    CGContextDrawImage(ctx, CGRectMake(0, 0, 256, 96), image);
    CGContextRelease(ctx);
    result.dom = nearRGB(rgba[48][32], step ? 0x99897b : 0x677e96, 8);
    result.video = nearRGB(rgba[48][224], step ? 0xa5936f : 0x4d7c8f, 22);
    // Verify the whole pattern on an inset grid, including the vacated square.
    result.canvas = YES;
    for (int y = 8; y < 96; y += 16) for (int x = 8; x < 128; x += 16) {
        int left = step ? 80 : 16;
        BOOL inside = x >= left && x < left + 32 && y >= 32 && y < 64;
        if (!nearRGB(rgba[y][64 + x], inside ? 0x99abb7 : 0x5e6f80, 8)) result.canvas = NO;
    }
    return result;
}

@interface Trial : NSObject <WKNavigationDelegate>
@property(nonatomic, strong) WKWebView *view;
@property(nonatomic, strong) NSPanel *host;
- (BOOL)hiddenHost;
@property(nonatomic, strong) WKNavigation *navigation;
@property(nonatomic, copy) NSString *clip;
@property(nonatomic) BOOL allowed, loaded, stopped, ready;
@property(nonatomic) unsigned steps;
@property(nonatomic) const char *stage;
@property(nonatomic) Evidence evidence;
- (void)advance;
@end

@implementation Trial
- (BOOL)hiddenHost
{
    if (!env("CCP_THUMBNAIL_PHASE", "host")) return !_host && !_view.window;
    return _host && _view.window == _host && _host.contentView == _view && !_host.visible &&
        !_host.keyWindow && !_host.mainWindow && _host.ignoresMouseEvents;
}
- (BOOL)owns:(WKWebView *)web step:(unsigned)step
{
    return passive() && !_stopped && _allowed && _loaded && _navigation &&
        step == _steps && step < 2 && web == _view && web.navigationDelegate == self &&
        [self hiddenHost] && !web.isLoading &&
        [web.URL.absoluteString isEqualToString:@"about:blank"];
}

- (void)webView:(WKWebView *)web decidePolicyForNavigationAction:(WKNavigationAction *)action
        decisionHandler:(void (^)(WKNavigationActionPolicy))decide
{
    checkpoint("policy");
    BOOL ok = passive() && web == _view && [self hiddenHost] && !_allowed && !_stopped &&
        action.targetFrame.isMainFrame && action.navigationType == WKNavigationTypeOther &&
        [action.request.URL.absoluteString isEqualToString:@"about:blank"];
    if (ok) _allowed = YES;
    else { _stage = "policy"; _stopped = YES; }
    decide(ok ? WKNavigationActionPolicyAllow : WKNavigationActionPolicyCancel);
}

- (void)webView:(WKWebView *)web didFinishNavigation:(WKNavigation *)navigation
{
    checkpoint("loaded");
    if (_loaded || navigation != _navigation || web != _view) { _stopped = YES; return; }
    _loaded = YES;
    _ready = YES;
    _evidence = (Evidence){YES, YES, YES};
    dispatch_async(dispatch_get_main_queue(), ^{ [self advance]; });
}

- (void)webViewWebContentProcessDidTerminate:(WKWebView *)web
{
    (void)web;
    _stage = "terminated";
    _stopped = YES;
}

- (void)advance
{
    _stage = "lease";
    unsigned step = _steps;
    WKWebView *web = _view;
    if (![self owns:web step:step]) { _stopped = YES; return; }
    checkpoint(step ? "script_two" : "script_one");
    _stage = "script";
    [web callAsyncJavaScript:update arguments:@{@"step":@(step), @"clip":_clip,
            @"attached":@(env("CCP_THUMBNAIL_PHASE", "host")),
            @"objectURL":@(env("CCP_THUMBNAIL_PHASE", "blob") || env("CCP_THUMBNAIL_PHASE", "host"))}
        inFrame:nil inContentWorld:WKContentWorld.defaultClientWorld
        completionHandler:^(id value, NSError *error) {
            if (![self owns:web step:step] || error) { self.stopped = YES; return; }
            if (self.clip.length) {
                if (![value isKindOfClass:NSArray.class] || [value count] != 8) { self.stopped = YES; return; }
                NSArray<NSNumber *> *values = value;
                for (NSUInteger i = 0; i < values.count; i++) {
                    id part = values[i];
                    if (![part isKindOfClass:NSNumber.class] || [part unsignedIntValue] > (i == 6 ? 2000 : 6)) {
                        self.stopped = YES;
                        return;
                    }
                }
                printf("seek_state step=%u result=%u ready=%u network=%u error=%u ranges=%u paused=%u ms=%u frame=%u\n",
                       (unsigned)step, values[0].unsignedIntValue, values[1].unsignedIntValue,
                       values[2].unsignedIntValue, values[3].unsignedIntValue, values[4].unsignedIntValue,
                       values[5].unsignedIntValue, values[6].unsignedIntValue, values[7].unsignedIntValue);
                self.ready = self.ready && values[0].unsignedIntValue == 1;
            } else {
                if (![value isKindOfClass:NSNumber.class] || [value boolValue]) { self.stopped = YES; return; }
                self.ready = NO;
            }
            self.stage = "lease";
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 200 * NSEC_PER_MSEC), dispatch_get_main_queue(), ^{
                if (![self owns:web step:step]) { self.stopped = YES; return; }
                WKSnapshotConfiguration *config = [WKSnapshotConfiguration new];
                config.rect = web.bounds;
                config.snapshotWidth = @256;
                config.afterScreenUpdates = YES;
                checkpoint(step ? "snapshot_two" : "snapshot_one");
                self.stage = "snapshot";
                [web takeSnapshotWithConfiguration:config completionHandler:^(NSImage *image, NSError *failure) {
                    if (![self owns:web step:step] || failure || !image) { self.stopped = YES; return; }
                    checkpoint(step ? "pixels_two" : "pixels_one");
                    Evidence current = check(image, step), prior = self.evidence;
                    self.evidence = (Evidence){prior.dom && current.dom, prior.canvas && current.canvas,
                                               prior.video && current.video};
                    self.steps++;
                    if (self.steps == 2) { self.stage = "done"; self.stopped = YES; }
                    else [self advance];
                }];
            });
        }];
}
@end

static const char *answer(BOOL ok) { return ok ? "yes" : "no"; }

static int run(BOOL video)
{
    checkpoint("shared_app");
    NSApplication *app = NSApplication.sharedApplication;
    // A command-line process may already be prohibited. Request a transition
    // only if necessary, then verify the actual state before and after launch.
    BOOL prohibited = app.activationPolicy == NSApplicationActivationPolicyProhibited;
    puts(prohibited ? "initial=prohibited" : "initial=other");
    checkpoint("activation_policy");
    if (app.isActive || (!prohibited && ![app setActivationPolicy:NSApplicationActivationPolicyProhibited]))
        return 2;
    if (!passive()) return 2;
    checkpoint("launch");
    [app finishLaunching];
    checkpoint("inactive");
    if (!passive()) return 2;
    Trial *trial = [Trial new];
    trial.clip = @"";
    if (video) {
        checkpoint("movie");
        trial.clip = [silentMovie() base64EncodedStringWithOptions:0] ?: @"";
        checkpoint(trial.clip.length ? "movie_ready" : "movie_unavailable");
    }
    if (!passive()) return 2;
    checkpoint("configuration");
    WKWebViewConfiguration *config = [WKWebViewConfiguration new];
    checkpoint("data_store");
    config.websiteDataStore = WKWebsiteDataStore.nonPersistentDataStore;
    config.defaultWebpagePreferences.allowsContentJavaScript = NO;
    config.preferences.javaScriptCanOpenWindowsAutomatically = NO;
    config.mediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypeAll;
    checkpoint("view");
    trial.view = [[WKWebView alloc] initWithFrame:NSMakeRect(0, 0, 256, 96) configuration:config];
    if (!passive() || !trial.view || trial.view.window) return 2;
    if (env("CCP_THUMBNAIL_PHASE", "host")) {
        // Attach the view without ordering, activating or making any window visible.
        NSPanel *panel = [[NSPanel alloc] initWithContentRect:trial.view.bounds
            styleMask:NSWindowStyleMaskBorderless | NSWindowStyleMaskNonactivatingPanel
            backing:NSBackingStoreBuffered defer:YES];
        panel.releasedWhenClosed = NO;
        panel.ignoresMouseEvents = YES;
        panel.excludedFromWindowsMenu = YES;
        panel.contentView = trial.view;
        trial.host = panel;
    }
    if (![trial hiddenHost]) return 2;
    trial.view.navigationDelegate = trial;
    trial.stage = "load";
    checkpoint("load");
    NSString *document = video ? [page stringByAppendingString:videoElement] : page;
    trial.navigation = [trial.view loadHTMLString:document baseURL:nil];
    double deadline = NSProcessInfo.processInfo.systemUptime + 12;
    while (trial.navigation && !trial.stopped && passive() && [trial hiddenHost] &&
           NSProcessInfo.processInfo.systemUptime < deadline) {
        @autoreleasepool {
            [NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.04]];
        }
    }
    BOOL held = passive() && [trial hiddenHost];
    BOOL complete = held && trial.steps == 2 && !strcmp(trial.stage, "done");
    checkpoint("cleanup");
    trial.stopped = YES;
    trial.view.navigationDelegate = nil;
    [trial.view stopLoading];
    trial.host.contentView = nil;
    [trial.host close];
    trial.host = nil;
    trial.view = nil;
    if (!held || !passive()) return 2;
    Evidence e = trial.evidence;
    printf("steps=%u dom=%s canvas=%s movie=%s seek=%s video=%s stage=%s\n", trial.steps,
        answer(complete && e.dom), answer(complete && e.canvas), answer(trial.clip.length > 0),
        answer(complete && trial.ready), answer(complete && trial.ready && e.video), trial.stage);
    checkpoint("reported");
    return complete && e.dom && e.canvas ? 0 : 3;
}

int main(int argc, const char *argv[])
{
    alarm(23);
    checkpoint("main");
    @autoreleasepool {
        @try {
            if (argc != 2 || strcmp(argv[1], "--own-page") || !hosted()) return 2;
            checkpoint("trusted");
            if (@available(macOS 15.0, *)) return run(!env("CCP_THUMBNAIL_PHASE", "page"));
        }
        @catch (NSException *exception) {
            (void)exception;
            puts("exception=yes");
            fflush(stdout);
        }
        return 2;
    }
}
