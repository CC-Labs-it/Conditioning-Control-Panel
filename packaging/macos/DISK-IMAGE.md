# Internal Apple silicon disk image

The separate bundle probe signs a framework-dependent app from the Release build.
This packager publishes a self-contained .NET 10 app and verifies the copy on the mounted disk.
It retains the temporary `invalid.example.ccp.bundleprobe` identifier and version 0.0.1.

Use a clean checkout on a fresh macOS 15+ Apple silicon host with an interactive desktop,
Xcode tools, Python 3.9+ and the .NET 10 SDK. From the repository root, run the controller
tests, restore the runtime packs, then use a new output directory outside the checkout.

```sh
python3 -B packaging/macos/test_probe_bundle.py
python3 -I -B packaging/macos/test_package_disk.py
dotnet restore CCP.Avalonia/CCP.Avalonia.csproj -r osx-arm64 -p:Configuration=Release -p:SelfContained=true
python3 -I -B packaging/macos/package_disk.py "${RUNNER_TEMP:?}/ccp-disk"
```

The restore can use NuGet. Publish and the mounted app run under the probe network denial.
The packager signs nested Mach-O files first and the app last. It checks signatures,
the app's file list, the resource links and the license after mounting the compressed
DMG read-only. The app launches there with no SDK override, using a fresh offline profile
with Gentle Visuals enabled. The check matches the foreground splash to the bundle ID
and process, requests shutdown, checks the exit code, rechecks signatures and detaches.
A splash does not establish that the panel or a session works.

On success the output contains `CCP.Avalonia.app`, `CCP.Avalonia-osx-arm64.dmg` and
`evidence.json`. Keep both binaries private and outside Git. Only the small JSON report
is intended for CI evidence. Check its commit, stage, launch, digest, omitted native library
count and LFS pointer count. A pointer checkout measures startup with incomplete media.
The temporary identity, native dependencies, asset completeness, notices and physical
Mac checks still need release review.

## Optional distribution tooling

The default is ad hoc with no timestamp or notarization. CI ignores every distribution
option, including on hosted GitHub runners. This script never imports keys or creates accounts.
Do not enable these steps during the port. They require separate release authorization.

- Outside CI, `CCP_MAC_SIGN=1` and `CCP_MAC_SIGN_IDENTITY` select an existing Developer ID
  Application identity by its 40-character certificate fingerprint. Missing either skips
  distribution signing. This mode signs the app with hardened runtime and only the JIT
  entitlement, signs the DMG and requires hydrated media.
- With distribution signing enabled, `CCP_MAC_NOTARIZE=1` and `CCP_MAC_NOTARY_PROFILE`
  select a preconfigured notarytool keychain profile. Missing either skips submission.
  This step sends an app ZIP and then the DMG to Apple and validates each stapled ticket.
  Keep passwords, private keys and account details out of arguments and the repository.

No release, upload to members, approval prompt or notification is part of this script.
