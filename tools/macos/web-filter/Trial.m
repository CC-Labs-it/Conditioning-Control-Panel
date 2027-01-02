#import <AppKit/AppKit.h>
#import <WebKit/WebKit.h>

// No DNS or sockets. Every test resource uses the handler registered below.
extern int ccp_web_attach(void *, const char *, const char *, int64_t, void (*)(int64_t, int));
extern char *ccp_web_document(void *);

static int64_t lastTicket;
static int lastResult;
static void complete(int64_t ticket, int installed) {
    lastTicket = ticket;
    lastResult = installed;
}

@interface Fixture : NSObject <WKURLSchemeHandler>
@property(nonatomic, strong) NSMutableSet<NSString *> *seen;
@end
@implementation Fixture
- (void)webView:(WKWebView *)webView startURLSchemeTask:(id<WKURLSchemeTask>)task {
    NSURL *url = task.request.URL;
    if (![url.scheme isEqual:@"ccpfixture"]) exit(10);
    NSString *body;
    if ([url.path isEqual:@"/index"]) {
        body = @"<!doctype html><meta charset=utf-8>"
            "<script src='ccpfixture://scrolller.com/license'></script>"
            "<script src='ccpfixture://static.scrolller.com/subdomain'></script>"
            "<script src='ccpfixture://ads.doubleclick.net/ad'></script>"
            "<script src='ccpfixture://scrolller.com.example.invalid/control'></script>"
            "<script src='ccpfixture://fixture.invalid/done'></script>";
    } else {
        [self.seen addObject:url.path];
        body = @"void 0;";
    }
    NSData *data = [body dataUsingEncoding:NSUTF8StringEncoding];
    NSURLResponse *response = [[NSURLResponse alloc] initWithURL:url
        MIMEType:[url.path isEqual:@"/index"] ? @"text/html" : @"application/javascript"
        expectedContentLength:data.length textEncodingName:@"utf-8"];
    [task didReceiveResponse:response];
    [task didReceiveData:data];
    [task didFinish];
}
- (void)webView:(WKWebView *)webView stopURLSchemeTask:(id<WKURLSchemeTask>)task { }
@end

static BOOL waitFor(BOOL (^ready)(void)) {
    NSDate *deadline = [NSDate dateWithTimeIntervalSinceNow:20];
    while (!ready() && deadline.timeIntervalSinceNow > 0) {
        @autoreleasepool {
            [[NSRunLoop mainRunLoop] runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.02]];
        }
    }
    return ready();
}

static int trial(int mode, NSString *rules) {
    WKWebViewConfiguration *config = [WKWebViewConfiguration new];
    config.websiteDataStore = [WKWebsiteDataStore nonPersistentDataStore];
    Fixture *fixture = [Fixture new];
    fixture.seen = [NSMutableSet set];
    [config setURLSchemeHandler:fixture forURLScheme:@"ccpfixture"];
    WKWebView *view = [[WKWebView alloc] initWithFrame:NSMakeRect(0,0,200,160) configuration:config];
    void *raw = (__bridge void *)view;
    if (mode) {
        NSString *name = [NSString stringWithFormat:@"ccp-fixture-%d", mode];
        if (!ccp_web_attach(raw, name.UTF8String, rules.UTF8String, mode, complete)) return 11;
        if (!waitFor(^BOOL { return lastTicket == mode; })) return 12;
        if (mode == 3) return lastResult ? 13 : 0;
        if (!lastResult) return 14;
    }
    NSURL *url = [NSURL URLWithString:@"ccpfixture://fixture.invalid/index"];
    [view loadRequest:[NSURLRequest requestWithURL:url]];
    if (!waitFor(^BOOL { return [fixture.seen containsObject:@"/done"] && !view.loading; })) return 15;
    char *current = ccp_web_document((__bridge void *)view);
    BOOL matched = current && strcmp(current, url.absoluteString.UTF8String) == 0;
    free(current);
    BOOL license = [fixture.seen containsObject:@"/license"];
    BOOL subdomain = [fixture.seen containsObject:@"/subdomain"];
    BOOL ad = [fixture.seen containsObject:@"/ad"];
    BOOL control = [fixture.seen containsObject:@"/control"];
    printf("WEB_RULES mode=%d top=%d license=%d subdomain=%d ad=%d control=%d\n",
        mode, matched, license, subdomain, ad, control);
    if (!matched || !control || license != (mode == 0) || subdomain != (mode == 0) || ad != (mode != 2)) return 16;
    return 0;
}

int main(int argc, char **argv) {
    @autoreleasepool {
        if (argc != 3 || !getenv("GITHUB_ACTIONS")) return 2;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        for (int mode = 0; mode < 4; mode++) {
            @autoreleasepool {
                NSString *rules = @"invalid rules";
                if (mode == 1 || mode == 2) {
                    rules = [NSString stringWithContentsOfFile:[NSString stringWithUTF8String:argv[mode]]
                        encoding:NSUTF8StringEncoding error:NULL];
                    if (!rules.length) return 3;
                }
                int result = trial(mode, rules);
                if (result) { printf("WEB_RULES mode=%d failure=%d\n", mode, result); return result; }
            }
        }
        puts("WEB_RULES malformed=rejected");
        return 0;
    }
}
