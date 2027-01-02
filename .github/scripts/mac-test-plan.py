"""Select affected tests for a single internal Mac feature. Unknown or mixed work runs in full."""
from pathlib import Path
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

CORE = "CCP.Core.Tests"
UI = "CCP.Avalonia.Tests"
APP = "CCP.Avalonia/CCP.Avalonia.csproj"
CI = {".github/workflows/build.yml", ".github/scripts/mac-test-plan.py"}
TOOLS = ("CCP.MacSmoke/", "docs/macos-port/", "tools/macos/", "packaging/macos/")
# Every selected feature is tested on all three platforms. These are exact path sets.
# Keep the fixture names explicit so a missing or renamed class cannot disappear silently.
FEATURES = {
    "display": ({
        "CCP.Avalonia/Platform/MacStartupDisplay.cs",
        "CCP.Avalonia/Platform/StartupPlacement.cs",
        "Tests/CCP.Avalonia.Tests/MacStartupDisplayTests.cs",
    }, {
        UI: "MacStartupDisplayTests StartupPlacementTests ShellWorkAreaFitTests".split(),
    }),
    "performance": ({
        "CCP.Avalonia/Platform/SoftwareRender.cs",
        "CCP.Avalonia/Views/Controls/AppSettings/PerformanceSettingsSection.axaml",
        "CCP.Avalonia/Views/Controls/AppSettings/PerformanceSettingsSection.axaml.cs",
        "Tests/CCP.Avalonia.Tests/MacLighterEffectsTests.cs",
    }, {
        UI: "MacLighterEffectsTests SoftwareRenderTierTests PerformanceSettingsWiringTests PerformanceSettingsMotionTests".split(),
    }),
    "devices": ({
        "Tests/CCP.Core.Tests/MacDeviceProviderTests.cs",
    }, {
        CORE: "MacDeviceProviderTests LovenseFailedSendTests HapticStrokeTests HapticDrainTests AttentionToyButtonBindingTests".split(),
    }),
    "counter": ({
        "CCP.Avalonia/Platform/WebViewStill.cs",
        "CCP.Avalonia/Platform/MacWebState.cs",
        "CCP.Avalonia/Views/Controls/WebHost.PageVisibility.cs",
        "CCP.Avalonia/Views/Controls/WebHost.axaml.cs",
        "CCP.Avalonia/Views/Games/GameCounterSheet.cs",
        "Tests/CCP.Avalonia.Tests/MacGameCounterTests.cs",
    }, {
        UI: "MacGameCounterTests MacWebStateTests GameStillTests GameWindowTests WebHostBoundsResyncTests BrowserEmbeddedFullscreenTests".split(),
    }),
    "hint": ({
        "Tests/CCP.Avalonia.Tests/QuickRecalHotkeyTests.cs",
    }, {
        UI: "QuickRecalHotkeyTests".split(),
    }),
    "comparison": ({
        "CCP.Avalonia/Views/Dialogs/VaultGateDialog.Compare.cs",
    }, {
        UI: "VaultCompareTests VaultCompareShotTests VaultCompareReviewTests VaultGateTests".split(),
    }),
    "catalogue": ({
        "Tests/CCP.Avalonia.CatalogueStartup.Tests/RealCatalogueFailureFallbackTests.cs",
    }, {
        UI: "CatalogueTabViewTests".split(),
        "CCP.Avalonia.CatalogueStartup.Tests": ["RealCatalogueFailureFallbackTests"],
    }),
    "output": ({
        "CCP.Avalonia/Platform/LibVlcAudio.cs",
        "CCP.Avalonia/Platform/MacOutputDevices.cs",
        "CCP.Avalonia/Views/Controls/AppSettings/AudioSettingsBinder.cs",
        "Tests/CCP.Avalonia.Tests/MacOutputDevicesTests.cs",
    }, {
        UI: "MacOutputDevicesTests AudioSettingsTests MacVlcNativeTests WindowsAudioSessionTests AudioOutputBreakerTests WinterSoundsTests RadioServiceTests BackRoomVoiceTests".split(),
    }),
    "awareness": ({
        "CCP.Avalonia/App.Awareness.cs",
        "CCP.Avalonia/Platform/MacAwarenessInputProbe.cs",
        "Tests/CCP.Avalonia.Tests/MacAwarenessInputProbeTests.cs",
    }, {
        UI: "MacAwarenessInputProbeTests AwarenessInputProbeTests AwarenessObserverHeadTests AwarenessObserverHostTests WaylandAwarenessIdleStartupTests MacPermissionStatusTests MacDesktopActivityTests".split(),
    }),
    "dismiss": ({
        "CCP.Avalonia/Platform/MacEmiDismiss.cs",
        "CCP.Avalonia/Views/Windows/EmiDesk/EmiOptionsWindow.axaml.cs",
        "CCP.Avalonia/Views/Windows/EmiDesk/EmiRingWindow.axaml.cs",
        "Tests/CCP.Avalonia.Tests/MacEmiDismissTests.cs",
    }, {
        UI: "MacEmiDismissTests EmiOptionsDismissTests EmiRingDismissTests".split(),
    }),
    "activity": ({
        "CCP.Avalonia/Platform/DesktopIdle.cs",
        "CCP.Avalonia/Platform/ScrolllerAwayHost.cs",
        "CCP.Avalonia/Platform/MacDesktopActivity.cs",
        "Tests/CCP.Avalonia.Tests/MacDesktopActivityTests.cs",
    }, {
        CORE: "ActivityIdleTrackerTests ScrolllerAwayRuleTests".split(),
        UI: "MacDesktopActivityTests ActivityIdleSourceTests ScrolllerAwayHostTests LinuxScreenBlankTests VideoSystemAwayTests WaylandAwarenessIdleStartupTests".split(),
    }),
    "geometry": ({
        "CCP.Avalonia/Platform/MacDisplayGeometry.cs",
        "CCP.Avalonia/Platform/MonitorCentimetres.cs",
        "Tests/CCP.Avalonia.Tests/MacDisplayGeometryTests.cs",
    }, {
        UI: "MacDisplayGeometryTests WebcamMonitorRecoveryTests OverlayPerMonitorBoundsTests GlobalTargetMonitorResolveTests".split(),
    }),
    "finder": ({
        "CCP.Avalonia/Program.cs",
        "CCP.Avalonia/Platform/MacOpenDocuments.cs",
        "Tests/CCP.Avalonia.Tests/MacOpenDocumentsTests.cs",
    }, {
        UI: "MacOpenDocumentsTests HandoffQueueTests LauncherPresetDropTests LauncherLinksTests WindowDropTests SingleInstanceTests StartupSeamParityTests".split(),
    }),
    "wake": ({
        "Tests/CCP.Avalonia.Tests/SherpaWakeSpotterTests.cs",
    }, {
        UI: "SherpaWakeSpotterTests SherpaWakeCaptureTests".split(),
    }),
    "engine": ({
        "CCP.Core/Vr/VrBridgeCert.cs",
        "CCP.Core/CoreModArt.cs",
        "CCP.Core/Services/SubliminalWhisper.cs",
        "CCP.Core/MacFileSpelling.cs",
    }, {
        CORE: "CoreModArtResolutionTests SubliminalWhisperTests VrBridgeLoopbackTests VrBridgeRulesTests VrBridgeLifeTests VrBridgeCutTests VrBridgeHookTests".split(),
    }),
    "runtime": ({
        "CCP.Avalonia/Platform/LibVlcAudio.cs",
        "CCP.Avalonia/CCP.Avalonia.csproj",
        "CCP.Avalonia/Platform/MacVlcNative.cs",
        "Tests/CCP.Avalonia.Tests/MacVlcNativeTests.cs",
    }, {
        UI: "MacVlcNativeTests LibVlcNativeTests VlcFrameSinkTests LibVlcEngineTitleTests LibVlcStartupOffUiThreadTests LibVlcOneShotPauseTests VlcAudioRangeReaderTests AudioOutputBreakerTests VlcVolumePumpTests VideoThumbnailTests WebcamProbeFallbackTests".split(),
    }),
    "storage": ({
        "CCP.Avalonia/Program.cs",
        "CCP.Core/CorePaths.cs",
        "CCP.Core/MacProfilePaths.cs",
        "CCP.Core/Services/Audio/AudioDiagnosticTrace.cs",
        "CCP.Core/Services/Logging/LogRedactor.cs",
        "CCP.Core/Services/Logging/MacLogPaths.cs",
        "Tests/CCP.Core.Tests/MacLogPathsTests.cs",
        "Tests/CCP.Core.Tests/MacProfilePathsTests.cs",
    }, {
        CORE: "MacLogPathsTests MacProfilePathsTests AudioDiagnosticTraceTests SandboxNetTests".split(),
        UI: "StartupSeamParityTests XdgConfigSandboxTests SecretStoreTests".split(),
    }),
    "keychain": ({
        "CCP.Avalonia/Platform/MacKeychain.cs",
        "CCP.Avalonia/Platform/MacKeychainItems.cs",
        "CCP.Avalonia/Platform/SecretStore.cs",
        "Tests/CCP.Avalonia.Tests/MacKeychainTests.cs",
    }, {
        UI: "MacKeychainTests SecretStoreTests".split(),
    }),
    "diagnostics": ({
        "CCP.Avalonia/Platform/MacDependencies.cs",
        "CCP.Avalonia/Platform/MacPerf.cs",
        "CCP.Avalonia/Platform/MacThreadFacts.cs",
        "CCP.Avalonia/Platform/RenderFailureReport.cs",
        "CCP.Avalonia/Platform/StallFacts.cs",
        "CCP.Avalonia/Platform/UiThreadStacks.cs",
        "Tests/CCP.Avalonia.Tests/MacDesktopDiagnosticsTests.cs",
        "Tests/CCP.Avalonia.Tests/UiThreadStackCaptureTests.cs",
    }, {
        UI: "UiThreadStackCaptureTests MacDesktopDiagnosticsTests DevicesDiagnosticsTests".split(),
    }),
    "foreground": ({
        "CCP.Avalonia/Platform/X11ActiveWindow.cs",
        "CCP.Avalonia/Platform/Win32Windows.cs",
        "CCP.Avalonia/Platform/MacWindows.cs",
        "Tests/CCP.Avalonia.Tests/MacWindowsTests.cs",
    }, {
        UI: "MacWindowsTests AwarenessForegroundPrivacyTests ForegroundGrabTests X11ForegroundProbeTests WaylandForegroundTests".split(),
    }),
    "webprofile": ({
        "CCP.Avalonia/Platform/WebViewProfile.cs",
        "CCP.Avalonia/Platform/WebViewCarrier.cs",
        "CCP.Avalonia/Platform/WebViewZoom.cs",
        "CCP.Avalonia/Views/Controls/WebHost.axaml.cs",
        "Tests/CCP.Avalonia.Tests/MacWebViewProfileTests.cs",
    }, {
        UI: "MacWebViewProfileTests WebViewProfileTests WebHostPersistentProfileTests WebHostSandboxTests WebViewZoomTests WebHostScrolllerGateTests WebHostProbeTests WebHostBoundsResyncTests WebViewCheckTests".split(),
    }),
    "webgames": ({
        "CCP.Avalonia/Platform/MacWebProcessWatch.cs",
        "CCP.Avalonia/Platform/TrailerBrowserPolicy.cs",
        "CCP.Avalonia/Platform/WebViewCarrier.cs",
        "CCP.Avalonia/Platform/WebViewZoom.cs",
        "CCP.Avalonia/Views/Controls/WebHost.axaml.cs",
        "CCP.Avalonia/Views/Games/GameWindow.cs",
        "CCP.Avalonia/Views/Games/MacGameWebView.cs",
        "Tests/CCP.Avalonia.Tests/MacGameWebViewTests.cs",
    }, {
        UI: "MacGameWebViewTests WebHostSandboxTests WebHostScrolllerGateTests GameWindowTests WebViewZoomTests WebHostPersistentProfileTests".split(),
    }),
    "webstate": ({
        "CCP.Avalonia/Platform/MacWebOutput.cs",
        "CCP.Avalonia/Platform/MacWebState.cs",
        "CCP.Avalonia/Platform/WebFullscreenSignal.cs",
        "CCP.Avalonia/Views/Controls/WebHost.PageVisibility.cs",
        "CCP.Avalonia/Views/Controls/WebHost.Sink.cs",
        "CCP.Avalonia/Views/Controls/WebHost.axaml.cs",
        "Tests/CCP.Avalonia.Tests/MacWebStateTests.cs",
    }, {
        UI: "MacWebStateTests WebHostBoundsResyncTests WebHostPanicAdapterTests WebHostScrolllerGateTests BrowserEmbeddedFullscreenTests WebHostSandboxTests".split(),
    }),
    "instance": ({
        "CCP.Avalonia/Platform/SingleInstance.cs",
        "Tests/CCP.Avalonia.Tests/SingleInstanceTests.cs",
        "Tests/CCP.Avalonia.Tests/MacPipeNameTests.cs",
    }, {
        UI: "MacPipeNameTests SingleInstanceTests SingleInstanceProcessTests".split(),
    }),
    "wallpaper": ({
        "CCP.Avalonia/Platform/MacWallpaperDesktop.cs",
        "CCP.Avalonia/Platform/MacWallpaperPlatform.cs",
        "CCP.Avalonia/Platform/WallpaperHead.cs",
        "Tests/CCP.Avalonia.Tests/MacWallpaperPlatformTests.cs",
    }, {
        UI: "MacWallpaperPlatformTests WallpaperHostTests WallpaperEngineTests WallpaperFeatureControlTests DynamicWallpaperTests WallpaperCreditTests".split(),
    }),
    "updater": ({
        "CCP.Avalonia/Platform/AppUpdater.cs",
        "CCP.Avalonia/Views/Dialogs/UpdateFailedDialog.axaml.cs",
        "CCP.Avalonia/Views/Dialogs/UpdateNotificationDialog.axaml.cs",
        "CCP.Core/Services/Content/ContentLocator.cs",
        "CCP.Core/Services/Content/MacPackLayout.cs",
        "CCP.Core/Services/Content/ReleaseContentService.cs",
        "CCP.Core/Services/Update/ReleaseFeed.cs",
        "Tests/CCP.Avalonia.Tests/AppUpdaterTests.cs",
        "Tests/CCP.Avalonia.Tests/UpdateCheckFallbackTests.cs",
        "Tests/CCP.Core.Tests/MacReleaseTests.cs",
    }, {
        CORE: "MacReleaseTests MacPackLayoutTests ContentLocatorNormalizeTests ReleaseFeedTests UpdateAttemptOutcomeTests".split(),
        UI: "AppUpdaterTests UpdateCheckFallbackTests".split(),
    }),
    "pixels": ({
        "Tests/CCP.Avalonia.Tests/BubbleSkinPaintersTests.cs",
        "Tests/CCP.Avalonia.Tests/BillboardCtaTests.cs",
        "Tests/CCP.Avalonia.Tests/BubbleBaublesSkinTests.cs",
        "Tests/CCP.Avalonia.Tests/BubbleNatashaTests.cs",
        "Tests/CCP.Avalonia.Tests/BubbleOverlayTests.cs",
        "Tests/CCP.Avalonia.Tests/AmbientFxSkiaCompositingTests.cs",
        "Tests/CCP.Avalonia.Tests/DareLookTests.cs",
        "Tests/CCP.Avalonia.Tests/FlashBubbleChaosFrothTests.cs",
        "Tests/CCP.Avalonia.Tests/QuestClipboardArtTests.cs",
        "Tests/CCP.Avalonia.Tests/PossessionReorderDoorsTests.cs",
        "Tests/CCP.Avalonia.Tests/PremiumSparkTests.cs",
        "Tests/CCP.Avalonia.Tests/VaultMotesTests.cs",
        "Tests/CCP.Avalonia.Tests/WindowConfirmationParityTests.cs",
        "Tests/CCP.Avalonia.Tests/MacTestPixels.cs",
        "Tests/CCP.Avalonia.Tests/OnnxRuntimeSplitTests.cs",
    }, {
        UI: "BubbleSkinPaintersTests BillboardCtaTests BubbleBaublesSkinTests BubbleNatashaTests BubbleOverlayTests AmbientFxSkiaCompositingTests DareLookTests FlashBubbleChaosFrothTests QuestClipboardArtTests PossessionReorderDoorsTests PremiumSparkTests VaultMotesTests WindowConfirmationParityTests OnnxRuntimeSplitTests".split(),
    }),
    "timing": ({
        "Tests/CCP.Avalonia.Tests/EmiDeskSummonTests.cs",
        "Tests/CCP.Avalonia.Tests/EmiBookOfferTests.cs",
        "Tests/CCP.Avalonia.Tests/WebAssetServerTests.cs",
    }, {
        UI: "EmiBookOfferTests EmiDeskSummonTests WebAssetServerTests".split(),
    }),
    "header": ({
        "CCP.Avalonia/Views/Windows/MainShellWindow.axaml.cs",
        "CCP.Avalonia/Platform/MacPanelChrome.cs",
        "Tests/CCP.Avalonia.Tests/MacPanelChromeTests.cs",
        "CCP.Avalonia/Views/Windows/MainShellWindow.Tray.cs",
    }, {
        UI: "MacPanelChromeTests IconGuardTests IconGlyphRenderTests MainShellChromeC5Tests MainShellTitleBarLocTests WindowChromeLifecycleTests ShellTrayTests".split(),
    }),
    "login": ({
        "CCP.Avalonia/Platform/SessionAutostart.cs",
        "CCP.Avalonia/Platform/MacLoginItem.cs",
        "CCP.Avalonia/Views/Controls/AppSettings/GeneralSettingsSection.axaml.cs",
        "Tests/CCP.Avalonia.Tests/MacLoginItemTests.cs",
    }, {
        UI: "MacLoginItemTests XdgConfigSandboxTests StartupRepairTests".split(),
    }),
    "permissions": ({
        "CCP.Avalonia/Platform/MacPermissionStatus.cs",
        "Tests/CCP.Avalonia.Tests/MacPermissionStatusTests.cs",
        "CCP.Avalonia/Views/Controls/AppSettings/MacPermissionsPanel.cs",
        "Tests/CCP.Avalonia.Tests/MacPermissionsPanelTests.cs",
    }, {
        UI: "MacPermissionStatusTests".split(),
    }),
    "capture": ({
        "CCP.Avalonia/CCP.Avalonia.csproj",
        "CCP.Avalonia/Platform/MacDesktopCapture.swift",
        "CCP.Avalonia/Views/Overlays/BrainDrainOverlay.cs",
        "CCP.Avalonia/Views/Overlays/DesktopFrames/DesktopFrames.cs",
        "CCP.Avalonia/Views/Overlays/DesktopFrames/MacDesktopFrameSource.cs",
        "Tests/CCP.Avalonia.Tests/MacDesktopFrameSourceTests.cs",
    }, {
        UI: "MacDesktopFrameSourceTests DesktopFramesTests BrainDrainOverlayLifecycleTests".split(),
    }),
    "ocr": ({
        "CCP.Avalonia/CCP.Avalonia.csproj",
        "CCP.Avalonia/Platform/KeywordTriggerHead.cs",
        "CCP.Avalonia/Platform/MacDesktopCapture.swift",
        "CCP.Avalonia/Platform/MacOcrModels.cs",
        "CCP.Avalonia/Platform/MacScreenFrames.cs",
        "CCP.Avalonia/Platform/RapidScreenOcrEngine.cs",
        "CCP.Avalonia/Platform/ScreenFrameSource.cs",
        "CCP.Avalonia/Platform/ScreenOcrService.cs",
        "CCP.Avalonia/Views/Overlays/DesktopFrames/MacDesktopFrameSource.cs",
        "Tests/CCP.Avalonia.Tests/MacScreenOcrTests.cs",
    }, {
        UI: "MacScreenOcrTests MacDesktopFrameSourceTests ScreenOcrServiceTests LinuxScreenOcrTests ScreenFrameSourceTests".split(),
    }),
    "links": ({
        "Tests/CCP.Avalonia.Tests/MacMediaSymlinkTests.cs",
        "Tests/CCP.Avalonia.Tests/MacPackagedOcrTests.cs",
    }, {
        UI: "MacMediaSymlinkTests MacPackagedOcrTests".split(),
    }),
}


def scope(paths):
    if not paths:
        return "full"
    source = {p for p in paths if p not in CI and not p.startswith(TOOLS)}
    if not source:
        return "probes"
    if paths & CI or source == {APP}:
        return "full"
    match = [name for name, (allowed, _) in FEATURES.items() if source <= allowed]
    return match[0] if len(match) == 1 else "full"


def changed():
    data = subprocess.check_output(["git", "diff", "--no-renames", "--name-only", "-z", "HEAD^1", "HEAD"])
    return {os.fsdecode(p) for p in data.split(b"\0") if p}


# The project file is shared by every platform. Accept only the reviewed Mac
# additions, and fall back to full tests for any other change, even a one-line edit.
PROJECT_INSERTS = {
    "runtime": r"""  <!-- The package's default loader can select osx-x64. Share the arm64 tree with project references. -->
  <ItemGroup Condition="'$(RuntimeIdentifier)' == 'osx-arm64' Or ('$(RuntimeIdentifier)' == '' And $([MSBuild]::IsOSPlatform('OSX')))">
    <PackageReference Include="OpenCvSharp4.runtime.osx.arm64" Version="[4.13.0.20260627]" />
    <PackageReference Include="VideoLAN.LibVLC.Mac" Version="[3.1.3.2]" GeneratePathProperty="true" PrivateAssets="all" ExcludeAssets="all" />
    <Content Include="$(PkgVideoLAN_LibVLC_Mac)/build/macos/osx-arm64/lib/**/*" Condition="'$(PkgVideoLAN_LibVLC_Mac)' != ''"
             Link="libvlc/osx-arm64/lib/%(RecursiveDir)%(Filename)%(Extension)"
             CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" ExcludeFromSingleFile="true" />
  </ItemGroup>

""",
    "capture": r"""  <!-- Build the local ScreenCaptureKit bridge on an Apple silicon Mac only. -->
  <PropertyGroup Condition="$([MSBuild]::IsOSPlatform('OSX')) And ('$(RuntimeIdentifier)' == 'osx-arm64' Or '$(RuntimeIdentifier)' == '')">
    <MacCaptureFile>$(BaseIntermediateOutputPath)mac-capture/$(Configuration)/$(TargetFramework)/$(RuntimeIdentifier)/libCCPDesktopCapture.dylib</MacCaptureFile>
  </PropertyGroup>
  <ItemGroup Condition="'$(MacCaptureFile)' != ''">
    <Content Include="$(MacCaptureFile)" Link="libCCPDesktopCapture.dylib"
             CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" ExcludeFromSingleFile="true" />
  </ItemGroup>
  <Target Name="BuildMacDesktopCapture" BeforeTargets="PrepareForBuild"
          Condition="'$(MacCaptureFile)' != '' And '$(DesignTimeBuild)' != 'true'"
          Inputs="Platform/MacDesktopCapture.swift;$(MSBuildProjectFullPath)" Outputs="$(MacCaptureFile)">
    <MakeDir Directories="$([System.IO.Path]::GetDirectoryName('$(MacCaptureFile)'))" />
    <Exec Command="xcrun --sdk macosx swiftc -swift-version 5 -target arm64-apple-macosx15.0 -O -parse-as-library -emit-library -module-name CCPDesktopCapture -Xlinker -install_name -Xlinker @rpath/libCCPDesktopCapture.dylib &quot;Platform/MacDesktopCapture.swift&quot; -o &quot;$(MacCaptureFile)&quot;" />
  </Target>
""",
    "ocr": r"""    <!-- Same packaged and repository OCR models as the Linux head. -->
    <Content Include="$(PkgRapidOcrNet)/models/v5/*;../Assets/OcrModels/*" Condition="'$(PkgRapidOcrNet)' != ''"
             Link="models/v5/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest"
             CopyToPublishDirectory="PreserveNewest" ExcludeFromSingleFile="true" />
""",
}


def mac_project_only(name):
    before = subprocess.check_output(["git", "show", "HEAD^1:" + APP]).decode("utf-8").replace("\r\n", "\n")
    after = Path(APP).read_text(encoding="utf-8")
    addition = PROJECT_INSERTS.get(name)
    return addition and after.count(addition) == 1 and after.replace(addition, "", 1) == before


def plan(paths):
    name = scope(paths)
    if name not in FEATURES or (APP in paths and not mac_project_only(name)):
        return name, {}
    cases = {key: list(value) for key, value in FEATURES[name][1].items()}
    # A replaced or deleted test file must not be hidden by an otherwise valid filter.
    for path in paths:
        if path.startswith("Tests/") and not Path(path).is_file():
            return "full", {}
    if name == "permissions":
        if Path("Tests/CCP.Avalonia.Tests/MacPermissionsPanelTests.cs").is_file():
            cases[UI].append("MacPermissionsPanelTests")
        elif any(path.endswith("/MacPermissionsPanel.cs") for path in paths):
            return "full", {}
    for path in paths:
        if path.startswith("Tests/"):
            # A single source can declare more than one test class.
            defined = re.findall(r"\bclass\s+(\w+Tests)\b", Path(path).read_text(encoding="utf-8"))
            if not set(defined) <= set(cases.get(path.split("/")[1], [])):
                return "full", {}
    if name == "login":
        cases["CCP.Avalonia.GeneralSettings.Tests"] = []
    if name == "updater":
        cases["CCP.Core.Content.Tests"] = []
    return name, cases


def run_tests(cases):
    if not cases:
        raise SystemExit("No feature selected")
    failed = []
    for project, classes in cases.items():
        out = Path(os.environ["RUNNER_TEMP"]) / ("affected-" + project)
        out.mkdir()
        (out / "profile").mkdir()
        args = ["dotnet", "test", f"Tests/{project}/{project}.csproj", "-c", "Release",
                "--logger", "trx;LogFileName=checks.trx", "--results-directory", str(out)]
        if classes:
            args += ["--filter", "|".join(f"FullyQualifiedName~.{c}." for c in classes)]
        result = subprocess.run(args, env=dict(os.environ, CCP_USERDATA_DIR=str(out / "profile")))
        if result.returncode:
            failed.append(project)
            continue
        tree = ET.parse(out / "checks.trx")
        counts = tree.find(".//{*}Counters")
        if counts is None or int(counts.get("total", 0)) <= 0 or int(counts.get("failed", 1)):
            failed.append(project)
            continue
        methods = {t.get("id"): t.find("{*}TestMethod") for t in tree.iterfind(".//{*}UnitTest")}
        names = {key: t.get("className", "").split(",")[0].split(".")[-1]
                 for key, t in methods.items() if t is not None}
        results = list(tree.iterfind(".//{*}UnitTestResult"))
        reported = {names.get(t.get("testId")) for t in results}
        passed = {names.get(t.get("testId")) for t in results if t.get("outcome") == "Passed"}
        missing = sorted(set(classes) - reported)
        skipped = sorted(set(classes) & reported - passed)
        print(project, counts.get("total"), "tests, passed", counts.get("passed"),
              "skipped", counts.get("notExecuted"), "entirely skipped fixtures", skipped,
              "missing filters", missing)
        if missing or (sys.platform == 'darwin' and not passed):
            failed.append(project)
    if failed:
        raise SystemExit("Failed test projects " + ", ".join(failed))


def self_test():
    assert scope(set()) == "full"
    assert scope({"docs/macos-port/GATE-A.md"}) == "probes"
    assert scope({"CCP.Core/CorePaths.cs", "CCP.Core/Unknown.cs"}) == "full"
    assert scope({"CCP.Avalonia/App.axaml.cs"}) == "full"
    assert scope({"CCP.Core/CorePaths.cs", "CCP.Core/CoreModArt.cs"}) == "full"
    assert scope({APP}) == "full"
    program = "CCP.Avalonia/Program.cs"
    assert scope({program}) == "full"
    assert scope({program, "CCP.Avalonia/Platform/MacOpenDocuments.cs"}) == "finder"
    assert scope({program, "CCP.Core/CorePaths.cs"}) == "storage"
    assert scope({"CCP.Avalonia/Platform/ScrolllerAwayHost.cs", program}) == "full"
    assert scope({APP, "CCP.Avalonia/Platform/MacVlcNative.cs"}) == "runtime"
    assert scope({"CCP.Core/CorePaths.cs", ".github/workflows/build.yml"}) == "full"
    for name, (paths, cases) in FEATURES.items():
        assert scope(paths) == name and cases
        for path in paths:
            if path.startswith("Tests/") and not path.endswith(("/MacTestPixels.cs", "/MacPermissionsPanelTests.cs")):
                assert Path(path).stem in cases[path.split("/")[1]], path


if __name__ == "__main__":
    self_test()
    name, cases = plan(changed())
    print("Selected Mac scope", name, flush=True)
    if sys.argv[1:] == ["scope"]:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as handle:
            print("suite=" + ("focused" if cases else name), file=handle)
    elif sys.argv[1:] == ["test"]:
        run_tests(cases)
    else:
        raise SystemExit("Use scope or test")
