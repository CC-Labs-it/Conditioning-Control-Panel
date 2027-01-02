#import <AppKit/AppKit.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#import <WebKit/WebKit.h>

// No DNS or sockets. Every test resource uses the handler registered below.
extern int ccp_web_fixture_attach(void *, const char *, const char *, int64_t, void (*)(int64_t, int));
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
        if (!ccp_web_fixture_attach(raw, name.UTF8String, rules.UTF8String, mode, complete)) return 11;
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

static WKContentRuleListStore *ruleStore;
WKContentRuleListStore *ccp_fixture_store(void) { return ruleStore; }

static NSData *regular(NSString *path, NSUInteger maxSize) {
    if (!path.isAbsolutePath) return nil;
    int fd = open(path.fileSystemRepresentation, O_RDONLY | O_NOFOLLOW | O_NONBLOCK);
    if (fd < 0) return nil;
    struct stat s;
    NSData *bytes = nil;
    if (!fstat(fd, &s) && S_ISREG(s.st_mode) && s.st_size > 0 && s.st_size <= maxSize) {
        NSFileHandle *handle = [[NSFileHandle alloc] initWithFileDescriptor:fd closeOnDealloc:NO];
        bytes = [handle readDataOfLength:(NSUInteger)s.st_size + 1];
        if (bytes.length != s.st_size) bytes = nil;
    }
    close(fd);
    return bytes;
}

static BOOL trusted(NSDictionary *env) {
    NSString *name = @"CC-Labs-it/Conditioning-Control-Panel";
    NSDictionary *expected = @{@"CI": @"true", @"GITHUB_ACTIONS": @"true",
        @"GITHUB_REPOSITORY": name, @"RUNNER_ENVIRONMENT": @"github-hosted",
        @"RUNNER_OS": @"macOS", @"RUNNER_ARCH": @"ARM64", @"GITHUB_EVENT_NAME": @"pull_request",
        @"GITHUB_REF": @"refs/pull/6899/merge", @"GITHUB_BASE_REF": @"port/macos",
        @"GITHUB_HEAD_REF": @"mac/ci-preflight"};
    for (NSString *key in expected) if (![env[key] isEqual:expected[key]]) return NO;
    NSData *event = regular(env[@"GITHUB_EVENT_PATH"], 4 << 20);
    if (!event) return NO;
    NSDictionary *data = [NSJSONSerialization JSONObjectWithData:event options:0 error:NULL];
    NSDictionary *pr = data[@"pull_request"], *repo = data[@"repository"];
    NSDictionary *head = pr[@"head"], *base = pr[@"base"];
    if (![data[@"number"] isEqual:@6899] || ![pr[@"number"] isEqual:@6899] ||
        ![pr[@"state"] isEqual:@"open"] || pr[@"draft"] != (__bridge id)kCFBooleanTrue ||
        ![head[@"ref"] isEqual:env[@"GITHUB_HEAD_REF"]] || ![base[@"ref"] isEqual:env[@"GITHUB_BASE_REF"]] ||
        ![repo[@"id"] isKindOfClass:NSNumber.class] || [repo[@"id"] longLongValue] <= 0) return NO;
    for (NSDictionary *r in @[repo, head[@"repo"], base[@"repo"]]) {
        if (![r[@"id"] isEqual:repo[@"id"]] || ![r[@"full_name"] isEqual:name] || r[@"fork"] != (__bridge id)kCFBooleanFalse) return NO;
    }
    return YES;
}

static BOOL inactive(void) {
    return NSApp.activationPolicy == NSApplicationActivationPolicyProhibited && !NSApp.active;
}

int main(int argc, char **argv) {
    @autoreleasepool {
        NSDictionary *env = NSProcessInfo.processInfo.environment;
        NSString *temp = env[@"RUNNER_TEMP"];
        @try {
            if (argc != 1 || !trusted(env) || !temp.isAbsolutePath) return 2;
        } @catch (NSException *exception) { return 2; }
        NSString *folder = [temp stringByAppendingPathComponent:NSUUID.UUID.UUIDString];
        NSFileManager *fs = NSFileManager.defaultManager;
        if (![fs createDirectoryAtPath:folder withIntermediateDirectories:NO
              attributes:@{NSFilePosixPermissions:@0700} error:NULL]) return 4;
        @try {
            [NSApplication sharedApplication];
            BOOL prohibited = NSApp.activationPolicy == NSApplicationActivationPolicyProhibited;
            if (!prohibited) [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
            printf("WEB_RULES initial_prohibited=%d prohibited=%d active=%d\n", prohibited,
                   NSApp.activationPolicy == NSApplicationActivationPolicyProhibited, NSApp.active);
            if (!inactive()) return 5;
            ruleStore = [WKContentRuleListStore storeWithURL:[NSURL fileURLWithPath:folder isDirectory:YES]];
            if (!ruleStore) return 6;
            for (int mode = 0; mode < 4; mode++) {
                @autoreleasepool {
                    NSString *rules = @"invalid rules";
                    if (mode == 1 || mode == 2) {
                        NSString *name = mode == 1 ? @"embedded-rules.json" : @"home-rules.json";
                        NSData *data = regular([temp stringByAppendingPathComponent:name], 1 << 20);
                        if (!data) return 3;
                        rules = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
                        if (!rules.length) return 3;
                    }
                    int result = trial(mode, rules);
                    if (!inactive()) return 7;
                    if (result) { printf("WEB_RULES mode=%d failure=%d\n", mode, result); return result; }
                }
            }
        } @finally {
            ruleStore = nil;
            [fs removeItemAtPath:folder error:NULL];
        }
        if ([fs fileExistsAtPath:folder]) return 8;
        puts("WEB_RULES malformed=rejected activation=prohibited active=0 storage=removed");
        return 0;
    }
}