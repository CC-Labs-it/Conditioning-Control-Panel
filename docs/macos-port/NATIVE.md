# S7 native packages on macOS

**Mac evidence pending.** The [Avalonia head](../../CCP.Avalonia/CCP.Avalonia.csproj) at `9fcb7eae` targets .NET 10. The table uses official NuGet package records. Native paths use `runtimes/<rid>/native/` unless shown in full. Architecture labels describe packaging until a runner reads the Mach-O slices.

| Package | osx-arm64 | osx-x64 | App gap or dependency |
| --- | --- | --- | --- |
| [OpenCvSharp4 4.13.0.20260627][cv] | [runtime.osx.arm64][cva] | [runtime.osx.x64][cvx] | Neither binding is referenced for Mac. Both offer `libOpenCvSharpExtern.dylib`. |
| [Microsoft.ML.OnnxRuntime 1.32.0][ort] | `libonnxruntime.dylib` | Missing, [build required][build] at this pin | Pairs with [Managed 1.32.0][managed]. |
| [org.k2fsa.sherpa.onnx 1.13.3][sherpa] | [Transitive][sa] | [Transitive][sx] | Both carry `libsherpa-onnx-c-api.dylib`, `libonnxruntime.1.24.4.dylib` and the unversioned ONNX name. |
| [Vosk 0.3.38][vosk] | Universal | Universal | `build/lib/osx-universal/libvosk.dylib` uses host-dependent build targets. Output copy remains unverified. |
| [RapidOcrNet 4.2.0][ocr] | Managed | Managed | [Clipper2 2.0.0][clip] is managed. OCR needs ONNX and Managed >= 1.29.0, SkiaSharp >= 3.119.1 and [Linux natives][linux] excluded by the app. Model content is Linux-only here. |
| [SkiaSharp 3.119.4][skia] via [Avalonia.Skia 12.2.1][ava] | Shared osx asset | Shared osx asset | [NativeAssets.macOS][mac] supplies `runtimes/osx/native/libSkiaSharp.dylib`. Confirm both slices. |

The [sherpa resolver](../../CCP.Avalonia/Platform/SherpaWakeSpotter.cs) is Linux-only. On Mac, [.NET][names] can expand `sherpa-onnx-c-api` to `libsherpa-onnx-c-api.dylib`.

**Recommendation.** Prefer the matching official arm64 OpenCV package in a later wave. Both ONNX providers use the same basename. A runtime conflict remains unconfirmed until publish layout and dyld binding are checked.

After an existing arm64 app restore on macOS 15+ with Python 3.9+ and Apple command line tools, run `bash tools/macos/native/probe.sh "$RUNNER_TEMP/mac-evidence"`. The offline probe reads `CCP.Avalonia/obj/project.assets.json` and the default or `NUGET_PACKAGES` cache. It distinguishes portable candidates from RID selections, verifies catalog hashes and extracted bytes, then checks each package in isolation with `lipo`, `otool`, `dlopen` and one symbol lookup. No exports are called.

`native/probe.json` records absent packages, loader findings and byte comparisons with any matching files at the root of `CCP.Avalonia/bin/Release/net10.0/osx-arm64`. Harness errors exit nonzero. Successful lookups leave .NET resolution, coexistence, models and the published app untested.

[cv]: https://www.nuget.org/packages/OpenCvSharp4/4.13.0.20260627
[cva]: https://api.nuget.org/v3/catalog0/data/2026.06.27.05.06.48/opencvsharp4.runtime.osx.arm64.4.13.0.20260627.json
[cvx]: https://api.nuget.org/v3/catalog0/data/2026.06.27.05.06.10/opencvsharp4.runtime.osx.x64.4.13.0.20260627.json
[ort]: https://api.nuget.org/v3/catalog0/data/2026.11.13.10.13.14/microsoft.ml.onnxruntime.1.32.0.json
[build]: https://onnxruntime.ai/docs/build/inferencing.html#macos
[managed]: https://api.nuget.org/v3/catalog0/data/2026.11.13.10.04.36/microsoft.ml.onnxruntime.managed.1.32.0.json
[sherpa]: https://api.nuget.org/v3/catalog0/data/2026.06.16.01.42.17/org.k2fsa.sherpa.onnx.1.13.3.json
[sa]: https://api.nuget.org/v3/catalog0/data/2026.06.16.01.41.37/org.k2fsa.sherpa.onnx.runtime.osx-arm64.1.13.3.json
[sx]: https://api.nuget.org/v3/catalog0/data/2026.06.16.01.43.38/org.k2fsa.sherpa.onnx.runtime.osx-x64.1.13.3.json
[vosk]: https://api.nuget.org/v3/catalog0/data/2022.05.24.15.06.15/vosk.0.3.38.json
[ocr]: https://api.nuget.org/v3/catalog0/data/2026.09.09.20.21.47/rapidocrnet.4.2.0.json
[clip]: https://api.nuget.org/v3/catalog0/data/2025.12.17.11.51.58/clipper2.2.0.0.json
[linux]: https://api.nuget.org/v3/catalog0/data/2026.05.25.08.15.50/skiasharp.nativeassets.linux.nodependencies.3.119.4.json
[skia]: https://api.nuget.org/v3/catalog0/data/2026.05.25.08.14.31/skiasharp.3.119.4.json
[ava]: https://api.nuget.org/v3/catalog0/data/2026.12.01.12.23.10/avalonia.skia.12.2.1.json
[mac]: https://api.nuget.org/v3/catalog0/data/2026.05.25.08.14.31/skiasharp.nativeassets.macos.3.119.4.json
[names]: https://learn.microsoft.com/en-us/dotnet/standard/native-interop/native-library-loading
