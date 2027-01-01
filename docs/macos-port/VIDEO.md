# S4 video on Apple silicon

**not seen yet.** The macOS 15+ arm64 build, ad hoc signature, playback, bitmap dimensions and output enumeration await a real runner. The Linux Cloud image lacked the .NET SDK. This headless probe opens no windows. Visual proof requires separate inspection of a Mac screenshot tied to the build SHA and PID. Audio assessment requires a human listener.

## Evidence at `9fcb7ea`

[NuGet](https://www.nuget.org/packages/VideoLAN.LibVLC.Mac/3.1.3.2) lists VideoLAN as owner and [the version index](https://api.nuget.org/v3-flatcontainer/videolan.libvlc.mac/index.json) ends at 3.1.3.2. Cloud inspection of the ZIP directory and selected headers found 298 plugin dylibs under `build/macos/osx-arm64/lib/vlc/plugins`. The two libraries (`libvlc` and `libvlccore`) and the `vmem` and `auhal` plugins have Mach-O CPU type `0x0100000c` (arm64). The package targets preserve `libvlc/osx-arm64/lib` on publish.

[CCP.Avalonia](../../CCP.Avalonia/CCP.Avalonia.csproj) uses Avalonia 12.2.1 and LibVLCSharp 3.10.1 without a Mac native package. [MandatoryVideoOverlay](../../CCP.Avalonia/Views/Overlays/MandatoryVideoOverlay.cs#L496) tries the browser for eligible clips. Its native path and [floating instances](../../CCP.Avalonia/Views/Overlays/MandatoryVideoOverlay.FloatingInstances.cs#L208) use [VlcFrameSink](../../CCP.Avalonia/Platform/VlcFrameSink.cs) to copy RV32 frames into a shared Avalonia bitmap. [LibVlcAudio](../../CCP.Avalonia/Platform/LibVlcAudio.cs#L1390) calls `Core.Initialize()` without an explicit Mac path and offers only the default picker entry on Mac.

## Runner and recommendation

Run `bash tools/macos/video/probe.sh "$RUNNER_TEMP/mac-evidence"` from the root with .NET 10. The temporary bundle passes its own Resources path to `Core.Initialize` and verifies both loaded libraries. The probe checks playback time, end state and a bar reversal in 160x96 frames from a generated silent Y4M clip. It counts LibVLC output candidates before playback. Zero candidates leave device support unresolved.

Read `video/probe.txt` under the evidence root. Unsupported outcomes are findings, while build, signing, process timeout and harness errors return nonzero. Keep the package isolated pending these results. If unusable, compare the official VLC distribution's plugin layout and signing requirements with the work to bridge AVFoundation pixel buffers into Avalonia before selecting a backend.
