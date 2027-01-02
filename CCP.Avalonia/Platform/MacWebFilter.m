#import <Foundation/Foundation.h>
#import <WebKit/WebKit.h>

// The managed caller owns its retained view until this entry point returns.
// Only the content controller and the immutable rules survive compilation.
typedef void (*CCPReport)(int64_t request, int installed);

#ifdef CCP_WEB_FILTER_FIXTURE
// A production object must not link into the isolated rule store trial.
#define ccp_web_attach ccp_web_fixture_attach
#endif
int ccp_web_attach(void *raw, const char *name, const char *json, int64_t request, CCPReport report)
{
    if (!raw || !name || !json || !report || ![NSThread isMainThread]) return 0;
    @try {
        WKWebView *view = (__bridge WKWebView *)raw;
        if (![view isKindOfClass:WKWebView.class]) return 0;
        WKUserContentController *controller = view.configuration.userContentController;
#ifdef CCP_WEB_FILTER_FIXTURE
        extern WKContentRuleListStore *ccp_fixture_store(void);
        WKContentRuleListStore *store = ccp_fixture_store();
#else
        WKContentRuleListStore *store = WKContentRuleListStore.defaultStore;
#endif
        NSString *identifier = [NSString stringWithUTF8String:name];
        NSString *rules = [NSString stringWithUTF8String:json];
        if (!store || !controller || !identifier.length || !rules.length) return 0;
        [store compileContentRuleListForIdentifier:identifier encodedContentRuleList:rules
            completionHandler:^(WKContentRuleList *list, NSError *error) {
                int installed = 0;
                @try {
                    if (list && !error && [NSThread isMainThread] && [identifier isEqual:list.identifier]) {
                        [controller addContentRuleList:list];
                        installed = 1;
                    }
                } @catch (NSException *exception) { installed = 0; }
                report(request, installed);
            }];
        return 1;
    } @catch (NSException *exception) { return 0; }
}

// The top document alone determines the existing partner exemption.
// Pass a copy to the caller, with no logging, persistence or navigation.
char *ccp_web_document(void *raw)
{
    if (!raw || ![NSThread isMainThread]) return NULL;
    @try {
        WKWebView *view = (__bridge WKWebView *)raw;
        if (![view isKindOfClass:WKWebView.class]) return NULL;
        const char *url = view.URL.absoluteString.UTF8String;
        return url ? strdup(url) : NULL;
    } @catch (NSException *exception) { return NULL; }
}
