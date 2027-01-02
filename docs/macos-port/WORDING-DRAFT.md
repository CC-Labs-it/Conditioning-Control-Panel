# Draft Mac permissions wording

For owner review only. No strings on this page are wired to the app.

| Topic | Draft |
| --- | --- |
| Permissions | Choose which features can use your Mac. You can change access in System Settings. |
| Input Monitoring | Your custom key needs Input Monitoring while another app is active. |
| Shortcut conflict | The emergency shortcut could not be registered. Resolve the shortcut conflict before starting. |
| Screen capture | Screen awareness stays off without screen recording access. |
| Microphone | Voice commands stay off without microphone access. |
| Camera | Gaze and blink controls stay off without camera access. Camera processing stays on your Mac. |
| Bluetooth | Check Bluetooth access in your device companion. |
| Local network | Local devices may need network access. Hosted phone pairing uses the relay. |
| Unsupported lock | This lock is unavailable on this Mac. |
| Settings button | Open System Settings |
| Login Items | Approve the app in Login Items to let it start when you sign in. |
| Not determined | Not requested |
| Denied | Access denied |
| Restricted | Restricted by your Mac |
| Granted | Access allowed |
| Unknown | Check System Settings |
| Companion | Managed by your companion app |

## Additional Mac prompts

Keep the system permission descriptions separate from the settings labels. Confirm the related feature is available before presenting any prompt. Reuse existing translations for common actions.

| Context | Proposed text |
| --- | --- |
| Camera purpose | CCP uses your camera for gaze and blink controls when you turn them on. Camera images stay on your Mac. |
| Microphone purpose | CCP uses your microphone for the voice features you turn on, including wake words and voice commands. |
| Local network purpose | CCP uses your local network to connect to the devices and companion apps you select. |
| Screen capture purpose | CCP reads on-screen text for the awareness features you turn on. |
| Access removed | This feature is off because access was removed. |
| Shortcut unavailable | The emergency shortcut is unavailable. Resolve the shortcut conflict before starting a session. |
| Custom key unavailable | Your custom key needs Input Monitoring to work outside CCP. |
| Lock unavailable | This Mac cannot enforce that lock. You can still switch apps and use Force Quit. |
| Login approval pending | Allow CCP in Login Items to finish setup. |
| Mac update button | View Mac download |
| Mac update instructions | Open the disk image and copy CCP to Applications. Quit the old version before replacing it. |
| Download unavailable | There is no Mac download for this version. |
| Missing pack | This content pack is incomplete. Download it again to use it. |

The update examples currently use the shared installer wording. The Mac flow should have a single download action and no automatic-install promise. A shortcut label naming a fixed key combination needs physical delivery and conflict checks first.
