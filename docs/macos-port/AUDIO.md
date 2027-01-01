# S6 audio assessment for Gate A

**Mac results pending.** Source review at `9fcb7ea` supports reusing CCP's playback
contracts, gain rules and playlist logic. A human must still verify audible playback,
route switching and microphone input.

**Playback.** [Avalonia](../../CCP.Avalonia/CCP.Avalonia.csproj#L100-L103) retains NAudio.Wasapi
for Windows. On Linux, [LibVlcAudio.Seed](../../CCP.Avalonia/Platform/LibVlcAudio.cs#L342-L354)
wires CCP's CoreAudio providers to LibVLCSharp with a shared engine and per-clip players.
Mac reuse depends on arm64 libraries and plugins and a Mac output path.
[WithOutput](../../CCP.Avalonia/Platform/LibVlcAudio.cs#L270-L272) currently defaults
all non-Windows hosts to `pulse,alsa,jack,none`.

**Routing.** Linux [lists Pulse sinks](../../CCP.Avalonia/Platform/LibVlcAudio.cs#L1390-L1456)
with `pactl` and passes a sink name to the player. Mac offers only the default entry.
For later selection, resolve a saved Core Audio device UID to the player's current
identifier and fall back to default if absent, leaving system settings alone.

**Input.** [PulseMicSource](../../CCP.Avalonia/Platform/PulseMicSource.cs#L12-L42) uses
`parec` or `pw-record` on Linux and creates no Mac source. An AVFoundation adapter could
feed [IMicSource](../../CCP.Core/Services/Speech/SpeechEngine.cs#L70-L88) 16 kHz mono
signed PCM16 little-endian. Require `NSMicrophoneUsageDescription`, user authorization
and the applicable audio-input entitlement (`com.apple.security.device.audio-input`).
Keep capture unavailable on denial regardless of device counts.

**Other apps.** Linux [ducks individual sink inputs](../../CCP.Avalonia/Platform/LibVlcAudio.cs#L1166-L1236).
Core Audio device gain affects the whole endpoint and process taps involve capture.
Keep gain within CCP until a public per-app volume and restore mechanism is verified.

## Runner evidence

On macOS 15+ arm64 with the .NET 10 SDK and Apple developer tools, run
`bash tools/macos/audio/probe.sh "$RUNNER_TEMP/mac-evidence"` from the repository root.
`audio/probe.txt` records OS, architecture, checkout SHA, stream-capable device counts
and whether each default matched. The probe requests no permission and opens no microphone.

[WinterClip](../../CCP.Core/Services/Season/WinterSoundsMixer.cs#L15-L44) resamples 4,800
generated stereo zero frames at 48 kHz. Expect AVAudioEngine in manual offline mode to
consume and return exactly 4,410 silent frames at 44.1 kHz. Empty lists and explicit
unsupported results are findings. Timeouts, other errors, nonzero samples or count
mismatches fail the run.
