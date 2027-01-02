#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#import <Carbon/Carbon.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

// Only this ID can count as a press. No raw key events or global monitors.
static const EventHotKeyID shortcut = { 'CCPp', 1 };
static const EventTypeSpec pressed = { kEventClassKeyboard, kEventHotKeyPressed };

void ReadAccessFlags(int *ax, int *listen, int *post, int *secure)
{
    *ax = AXIsProcessTrusted();
    *listen = CGPreflightListenEventAccess();
    *post = CGPreflightPostEventAccess();
    *secure = IsSecureEventInputEnabled();
}

OSStatus RegisterShortcut(EventHotKeyRef *binding)
{
    EventTargetRef target = GetApplicationEventTarget();
    if (!target) return paramErr;
    return RegisterEventHotKey(kVK_Escape, controlKey | cmdKey, shortcut, target, 0, binding);
}

OSStatus UnregisterShortcut(EventHotKeyRef binding)
{
    return UnregisterEventHotKey(binding);
}

static OSStatus ReceiveShortcut(double timeout, EventRef fixture, int *matched, double *when)
{
    EventRef event = NULL;
    *matched = 0;
    OSStatus status = ReceiveNextEvent(1, &pressed, timeout, true, &event);
    if (status != noErr) return status;
    if (!event) return paramErr;

    if (when) *when = GetEventTime(event);
    EventHotKeyID received = {0};
    status = GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID,
                               NULL, sizeof(received), NULL, &received);
    if (status == noErr && (!fixture || fixture == event))
        *matched = received.signature == shortcut.signature && received.id == shortcut.id;
    ReleaseEvent(event);
    return status;
}

// Before binding, exercise the same queue and ID check with a process-local event.
// Never synthesize a keystroke into the login session.
OSStatus TestQueue(int *matched)
{
    EventRef event = NULL;
    OSStatus status = CreateEvent(NULL, pressed.eventClass, pressed.eventKind,
                                  GetCurrentEventTime(), kEventAttributeNone, &event);
    if (status != noErr) return status;
    if (!event) return paramErr;
    status = SetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID,
                               sizeof(shortcut), &shortcut);
    if (status == noErr)
        status = PostEventToQueue(GetMainEventQueue(), event, kEventPriorityStandard);
    if (status == noErr) status = ReceiveShortcut(0.5, event, matched, NULL);
    ReleaseEvent(event);
    return status;
}

// LaunchServices starts this executable directly. No managed host or terminal
// makes the access queries on behalf of the bundle.
enum { Finding = 10, HarnessError = 2 };

static int clean(FILE *log, const char *phase)
{
    int ax, listen, post, secure;
    ReadAccessFlags(&ax, &listen, &post, &secure);
    fprintf(log, "%s ax_trusted=%d listen_access=%d post_access=%d secure_input=%d\n",
            phase, ax, listen, post, secure);
    return !ax && !listen && !post && !secure;
}

static int foreground(void)
{
    NSRunningApplication *app = NSRunningApplication.currentApplication;
    return app ? (int)app.active : -1;
}

static int cycle(FILE *log, const char *phase, int listen)
{
    EventHotKeyRef binding = NULL;
    OSStatus status = RegisterShortcut(&binding);
    fprintf(log, "%s register_status=%d\n", phase, (int)status);
    if (status != noErr) {
        if (listen) fprintf(log, "background_trigger=untested\n");
        return status == paramErr ? HarnessError : Finding;
    }
    if (!binding) return HarnessError;

    int result = 0;
    @try {
        if (listen) {
            int before = foreground(), matched = 0;
            fprintf(log, "armed_seconds=8 foreground_before=%d\n", before);
            double when = 0;
            if (!strcmp(phase, "synthetic") && before == 0)
                fprintf(log, "armed_at=%.9f\n", GetCurrentEventTime());
            status = ReceiveShortcut(8.0, NULL, &matched, &when);
            if (matched) fprintf(log, "matched_id=CCPp.1 event_at=%.9f\n", when);
            int after = foreground();
            fprintf(log, "receive_status=%d matched=%d foreground_after=%d\n",
                    (int)status, matched, after);
            if (status != noErr && status != eventLoopTimedOutErr) {
                result = HarnessError;
            } else {
                int inactive = before == 0 && after == 0;
                fprintf(log, "background_trigger=%s\n", !matched ? "not_observed" :
                        inactive ? "observed_inactive" : "focus_unconfirmed");
                if (!matched || !inactive) result = Finding;
            }
        }
    } @finally {
        OSStatus release = UnregisterShortcut(binding);
        fprintf(log, "%s unregister_status=%d\n", phase, (int)release);
        if (release != noErr) result = HarnessError;
    }
    return result;
}

static int measure(FILE *log, const char *phase)
{
    int listen = !strcmp(phase, "human") || !strcmp(phase, "synthetic");
    if (!clean(log, "before")) {
        fprintf(log, "registration=skipped background_trigger=untested reason=unsuitable_session\n");
        return Finding;
    }
    if (!listen) {
        fprintf(log, "background_trigger=untested\n");
        int matched = 0;
        OSStatus status = TestQueue(&matched);
        fprintf(log, "local_fixture_status=%d local_fixture_match=%d\n", (int)status, matched);
        if (status != noErr || !matched) return HarnessError;
    }
    int result = cycle(log, phase, listen);
    if (!result && strcmp(phase, "initial") == 0)
        result = clean(log, "before_rebind") ? cycle(log, "rebind", 0) : Finding;
    if (!clean(log, "after") && result == 0) result = Finding;
    return result;
}

int main(int argc, const char *argv[])
{
    alarm(16); // Independent limit even if the LaunchServices client goes away.
    @autoreleasepool {
        if (argc != 4 || (strcmp(argv[1], "initial") && strcmp(argv[1], "relaunch") &&
                          strcmp(argv[1], "human") && strcmp(argv[1], "synthetic"))) return HarnessError;
        NSString *identifier = [NSString stringWithUTF8String:argv[2]];
        if (![identifier hasPrefix:@"org.ccp.s3.x"] ||
            ![NSBundle.mainBundle.bundleIdentifier isEqualToString:identifier]) return HarnessError;
        NSString *profile = [NSString stringWithUTF8String:argv[3]];
        if (!profile.isAbsolutePath || setenv("CCP_USERDATA_DIR", argv[3], 1)) return HarnessError;
        NSString *name = [NSString stringWithUTF8String:argv[1]];
        FILE *log = fopen([profile stringByAppendingPathComponent:name].fileSystemRepresentation, "wx");
        if (!log) return HarnessError;
        setvbuf(log, NULL, _IONBF, 0);
        fprintf(log, "launch=%s pid=%d identity_verified=1\n", argv[1], getpid());
        int result = measure(log, argv[1]);
        fprintf(log, "completed=%s exit=%d\n", argv[1], result);
        fclose(log);
        return result;
    }
}
