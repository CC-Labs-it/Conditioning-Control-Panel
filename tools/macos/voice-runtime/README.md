# Offline Mac speech library check

Run once on a GitHub-hosted arm64 Mac with macOS 15 or newer, from a clean checkout
of this helper. Use a same-repository branch push or manual branch run, or the open
same-repository preflight draft #6899. Provide .NET 10 on PATH, the original restore
cache in `NUGET_PACKAGES` or its usual location, and the absolute path to the
unmodified self-contained Release publish for `CCP.Avalonia` targeting `osx-arm64`.

```bash
python3 -I -B -S tools/macos/voice-runtime/measure.py "$publish"
```

The check reads the publish manifests, three managed bindings and four dylibs. It
compares their bytes with the cached archives, using the native probe's package pins
and separate pins for the signed managed archives. The SDK content hashes in the
publish manifest differ from the raw signed archive hashes. The [paired restores](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53251046292)
verified both packages with the SDK on Linux and Mac and measured identical archive
digests. The helper also checks each published binding byte for byte. Each native file
must include arm64. The helper builds separately with empty package sources and
launches three short processes with network access denied and fresh temporary
profiles. Only fixed result labels, library names, compiler codes and the helper
checkout SHA are printed. Keep the publish revision alongside that output.

A zero exit requires all three processes to finish successfully. Vosk must resolve
through its normal binding and expose the grammar and recognition entry points.
Sherpa 1.13.3 and Microsoft ONNX Runtime 1.32.0 must resolve in both orders. The
helper checks the mapped paths before looking up exports and requires Sherpa's
versioned ONNX library alongside Microsoft's unversioned one.

This measures library loading from verified copies under the SDK runtime. It leaves
app startup, final bundle signing and layout, model availability, recognition and
device behavior untested. No CCP code, model, waveform or microphone is used.
