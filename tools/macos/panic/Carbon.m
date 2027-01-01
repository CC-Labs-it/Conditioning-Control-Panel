#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#import <Carbon/Carbon.h>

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

static OSStatus ReceiveShortcut(double timeout, EventRef fixture, int *matched)
{
    EventRef event = NULL;
    *matched = 0;
    OSStatus status = ReceiveNextEvent(1, &pressed, timeout, true, &event);
    if (status == eventLoopTimedOutErr && !fixture) return noErr;
    if (status != noErr) return status;
    if (!event) return paramErr;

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
    if (status == noErr) status = ReceiveShortcut(0.5, event, matched);
    ReleaseEvent(event);
    return status;
}

// Only the separate human check waits for the registered hot key. Inspect our own
// activation state without identifying the frontmost application.
OSStatus WaitForShortcut(int *matched, int *background)
{
    @autoreleasepool {
        NSRunningApplication *app = NSRunningApplication.currentApplication;
        BOOL startedInactive = app && !app.active;
        OSStatus status = ReceiveShortcut(8.0, NULL, matched);
        *background = startedInactive && !app.active;
        return status;
    }
}
