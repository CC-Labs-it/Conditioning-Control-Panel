"""Rebuild the Mac inventory tables from pinned source and reviewed routing decisions."""
import os
import re
import subprocess
import sys
from collections import Counter, defaultdict
from pathlib import Path

os.environ["GIT_LFS_SKIP_SMUDGE"] = "1"
BASE = "9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad"
DOC = Path(__file__).with_name("INVENTORY.md")
ROOT = DOC.resolve().parents[2]


def git(*args):
    return subprocess.check_output(["git", "-c", "grep.column=false", "-c", "color.grep=false", *args], cwd=ROOT, text=True).splitlines()


# Unique source stems. @ marks dedicated Linux files, + marks shared files with a Linux component.
# Anchors cite evidence even if there is no OperatingSystem call. A colon overrides one site's route.
routes = """
M.input PanicRouteGate@14 ChaosCursorGlowOverlay+45 EscapeClaim GazeDriftMouseHook KeyboardReclaim KeywordTriggerHead RipplePointer SuperPointer
M.input PortalCameraHotkey@14 PortalChatHotkey@14 PortalEmiHotkey@14 PortalPanicShortcut@12 PortalPauseShortcut@14 PortalQuickRecalHotkey@14
M.input X11GazeDriftMouseHook@6 X11KeywordInput@9 X11OptionsDismiss@13 X11PanicKey@10 X11Pointer+19 X11SummonChord@12
M.input MainShellWindow.CameraHotkey MainShellWindow.ChatHotkey MainShellWindow.LeashHold MainShellWindow.PanicKey MainShellWindow.PauseKey MainShellWindow.QuickRecal
M.input DevicesSettingsSection.axaml EmiDeskService EmiDeskWindow.Alive FirstShowStageWindow ChasterBookedPop KeyCapture+37
M.state LinuxScreenBlank@30 ActivityIdleSource+20 BarkHead DesktopIdle+22 MprisMediaWatcher@47 ScrolllerAwayHost+37 WaylandAwarenessInputProbe@11 WaylandForeground@18 X11ActiveWindow@11 X11AwarenessInputProbe@10 X11Windows@16
M.state App.axaml Avatar3dLookBaker App.Awareness UiMotionPreference
M.window ForegroundGrab BubbleCountWedgeWatchdog MonitorCentimetres NativeViewCut NativeWindowOwner OverlayZOrder OwnedStaysAbove
M.window DynamicWallpaperFactory DesktopWallpaper@22 WallpaperHead X11DynamicWallpaper@15 X11Overlay+48 X11ScreenSettle@18
M.window AvatarTubeWindow.InputShape AvatarTubeWindow.Windowing ChaosHudWindow.axaml ChaosOverlayWindow.axaml LeashPunishWindow
M.window LightsDownOverlay+76 BubblePayloadHost+69 WallpaperFeatureControl.axaml+205 GameWindow.FypGhost GameWindow.JustDropOwner BouncingTextOverlay.Scrawl FloatingVideoFrame SharedOverlayHost
M.window EmiDeskWindow.InputRegion EmiDeskWindow.Topmost EmiDeskWindow.axaml IntakeHostWindow.Owner LockCardWindow.axaml MainShellWindow.TakeoverFullscreenRetry
M.capture FirstShowCapture ScreenFrameSource+25 ScreenMirrorHead ScreenOcrService+56 RapidScreenOcrEngine@31 X11BrowserCopyThumb@12
M.capture BrainDrainOverlay+77 BrainDrainFeatureControl.axaml BrainDrainCapturePump DesktopFrames+22 DesktopFrameRules+21 PortalFrameSource@19 PipeWireStream@9 X11DesktopCapture@9
M.av AwarenessMicrophoneProbe@41 LibVlcAudio+29 PulseMicSource+13 SherpaWakeSpotter+19 WebcamTracker+88 DuckRecovery+85
M.web JustDropAssetTransport LocalPageContextMenu@15 ScrolllerWebHostGate ScrolllerWebKitFilter@12 TrailerBrowserPolicy
M.web WebAudioProbe WebFullscreenSignal WebKeySignal WebNavigationErrorSignal WebViewAudio WebViewStill WebViewZoom
M.web WebHost.PageVisibility WebHost.Sink WebHost.axaml SpiralEmbedView+96
M.shell LauncherShortcuts+69 RevealArguments+38 LauncherShortcutWriter OsNotifications SessionAutostart TrashBin XdgAutostart@10 MainShellWindow.Tray RemoteJoinAttention
M.store SecretStore
M.build ReleaseFeed+59 AppUpdater MainShellWindow.AccountShell UpdateNotificationDialog.axaml CCP.Avalonia.csproj+150
M.diag MainWindow.axaml+41 RenderFailureReport StallFacts UiThreadStacks FlashOverlay.Remix RenderBudget+204
L.unix CoreModArt CompanionPhrase OllamaSetupService LoopbackOAuth CcpmodArchive ReleaseContentService EnhancementLibrary GazeMemoryFile
L.unix DataSettingsSection.axaml ModCreatorWindow.axaml WebcamTracker.Remembered
L.guard CompanionApiKey DynamicWallpaperBase InstallerAssetsPath LockCardDeadManSwitch ScrolllerHead TcLegacySaveReader
L.guard HomeBrowserWebView2Settings SpiralWebView2Policy TrailerWebView2Settings CounterSheetView.Page DeeperEditorWindow.axaml
L.guard GameWindow.Tc.Import WebHost.Bounds WindowsPrograms WebcamDeviceScan WebViewCheck Win32PanicCheck
L.shared ShellVideoThumbnail VideoThumbnail SystemSound MessageDialog.axaml AssetsTabView.Wall AssetsTabView.axaml
L.shared AppFonts:38 ExternalOpener LocalAiSetupWizard.axaml TcExpoVirtualHost WebcamScreens LocalAiHardwareProbe
W.guard LinuxDependencies@17 LinuxWebKitEnv@17 LinuxPerf@18 LinuxThreadFacts@17 FramelessShadow@69
W.guard WebKitContextPin@11 WebKitGlibWait@47 WebProcessMemoryGuard@11 HeadlessSmoke AwarenessTabView.axaml
W.guard GameWindow.Tc.Media GameWindow.Tc GameWindow.GameShell@1 GameWindow.FirstRace@1 LinuxRaceHost@18 RaceEngineDownload@20 RaceEngineManifest@18 RaceShellProtocol@3
W.guard GameActivity+24 GameWindow.Glassroad
M.web GlassroadPictures+21 GlassroadHostRules WebViewCarrier+26
M.probe AudioProbe+47 OverlayCheck PanicCheck@26 TubeShapeProbe@28 X11OverlayProbe@40
?.fs PreviewProfile RainAssetInstaller LocalFileSafety KeptRecord SettingsService SingleInstance WebAssetServer BackRoomFlashBridge CloudSettingsBackup
?.perf AmbientFxCanvas+1519 FrameClock+938 PerformanceSettingsSection.axaml+114 SoftwareRender+91 UiHangWatchdog DressingRoomHost WinterLayer AvatarTubeWindow.LegacyGif MainShellWindow.axaml WatchdogClock
?.fit MainShellWindow.WorkAreaFit MainShellWindow.WindowChrome FirstShowStageWindow.Guide EnhancementPlayerWindow.Fullscreen FlashOverlayWindow StartupPlacement
?.ui App.axaml:1163 AppFonts SystemEmojiFontCollection ProfilePlate KeywordTriggersPanel.axaml BambiTakeoverTabView.axaml ProgramsTabView.Run LockdownTabView.axaml MainShellWindow.Settings
?.lib VideoTranscodeEngines DecodedLoopInput GameWindow.Arcademy AudioSettingsBinder DiscordRichPresenceService+6 SingleInstance:266
?.policy LeashHead Program:584 VrBridge VrBridgeCert IRaceEngineFetch+10
?.fs SeasonRecapWindow.axaml+216
M.av App.axaml:562 App.axaml:566 App.Awareness:30
W.guard Program+74 App.axaml:1212 X11Overlay:560
M.input App.axaml:1245 App.Awareness:29
L.guard App.axaml:1472 App.axaml:1513 App.axaml:2121 SettingsService:1190
W.data App.axaml:1499 App.axaml:2449
L.guard Program:317 Program:749 Program:1028 Program:1068
?.perf GameWindow.Glassroad:55 Program:748 Program:1026 LibVlcAudio:383
L.unix RaceEngineFetcher:104 RaceEngineFetcher:114
?.fs ReleaseContentService:1113 RaceEngineFetcher:168 SessionAutostart:42
M.shell ExternalOpener:128
M.state Win32Windows:90 Win32Windows:91 KeywordTriggerHead:170 KeywordTriggerHead:255 AvatarTubeWindow.Windowing:658
L.guard KeywordTriggerHead:58 WebHost.axaml:552 MemoryTrim:93 VideoTranscodeEngines:81
W.guard SingleInstance:322 SingleInstance:335 SingleInstance:400 MemoryTrim WebHost.axaml:1334
M.input StartupPlacement:116 MainShellWindow.WorkAreaFit:99 MainShellWindow.WorkAreaFit:100
M.capture MainShellWindow.BrowserFullscreen
?.fit MainShellWindow.BrowserFullscreen:55 MandatoryVideoOverlay GameWindow
M.av MandatoryVideoOverlay:543
W.guard WebHost.axaml:1325 GameWindow:450 fontconfig-no-type1.conf@4
M.build RaceEngineFetcher@112 linux-x64.pubxml@6
L.guard SystemSound:40 AppUpdater:686 GameWindow.FypGhost:270
"""

files = set(git("ls-tree", "-r", "--name-only", BASE))
active = ("CCP.Avalonia/", "CCP.Core/")
index = defaultdict(list)
for path in files:
    if path.startswith(active) and path.endswith((".cs", ".conf", ".pubxml", ".csproj")):
        index[Path(path).name.removesuffix(".cs")].append(path)

answers, anchors, sites = {}, {}, defaultdict(list)
for row in routes.strip().splitlines():
    route, *keys = row.split()
    for key in keys:
        stem, mark, number = re.fullmatch(r"([^@+:]+)([@+:]?)(\d*)", key).groups()
        path, = index[stem]
        if mark in ("@", "+"):
            anchors[path] = mark + number
        key = (path, number if mark == ":" else "")
        if key in answers:
            sys.exit(f"Duplicate route: {key}")
        answers[key] = route

# Include named Linux suites plus tests and build inputs whose names omit the backend.
suite = re.compile(r"Linux|X11|Wayland|Xdg|XScreenSaver|Mpris|Portal|PulseMic|WebKit|LibVlcNative|"
                   r"PanicRouteGate|RaceEngine|RaceShell|GameWindowTests\.(FirstRace|GameShell|WebMemoryGuard)|"
                   r"FramelessShadow|SoftwareRenderTier|LayeredAudioStartup|WallpaperHost|WebHostProbe")
native = (r'\.so("|\.[0-9])|"/proc/|/sys/|/dev/video|org\.freedesktop|XDG_[A-Z]|XOpenDisplay|DBusAddress|linux-(x64|arm64)|'
          r'"(pactl|parec|xdg-open|gsettings)"|class (X11|Linux|Portal|Wayland)|IGtkWebViewPlatformHandle|ILinuxWpePlatformHandle')
for hit in git("grep", "-nEm1", native, BASE, "--", "*.cs"):
    _, path, n, _ = hit.split(":", 3)
    if path.startswith("Tests/"):
        anchors[path] = "+" + n
    elif path not in anchors and (path, "") not in answers:
        sys.exit("Unreviewed native API: " + path)
suites = sorted(p for p in files if p.startswith("Tests/") and p.endswith(".cs") and suite.search(Path(p).name))
for hit in git("grep", "-nEm1", suite.pattern + "|GTK|ALSA|WebProcessMemoryGuard|Glib|linux|gsettings", BASE, "--", *suites):
    _, path, n, _ = hit.split(":", 3)
    anchors[path] = "@" + n
if set(suites) - anchors.keys():
    sys.exit("Missing Linux test evidence")
for path in files:
    if path.startswith(("packaging/", "scripts/secrets-roundtrip/", "CCP.LinuxSmoke/", "Assets/web/glassroad-shell/",
                        "Tests/CCP.Avalonia.Snapshot.Tests/")):
        anchors[path] = "@" if path.endswith(".png") else "@1"
    if path.startswith("scripts/") and path.endswith(".sh"):
        anchors[path] = "@2"

anchors.update({
    "Assets/web/backroom/room/screen-animation-budget.js": "+4", "Assets/web/backroom/room/render-budget.js": "+5",
    "Assets/web/backroom/room/tests/screen-animation-budget.test.mjs": "@4", ".github/workflows/snapshot-lock.yml": "@4",
    "Assets/web/shared/linux-render.js": "@6", "Assets/web/shared/carrier.js": "+2",
    "Assets/web/glassroad/tests/linux-pictures.test.mjs": "@8", "Assets/web/backroom/room/tests/linux-render.test.mjs": "@24",
    ".github/scripts/cloud-test-env.sh": "@22", ".github/scripts/glassroad-shell-packaging.test.cjs": "@10",
    ".github/workflows/distro-check.yml": "@3", ".github/workflows/build.yml": "+131",
    "Tests/CCP.Core.Tests/CCP.Core.Tests.csproj": "+73", "Tests/CCP.Avalonia.Tests/WebcamTrackerTests.cs": "+118",
    "docs/avalonia-linux-install.html": "@1", "docs/linux-beta1-gaps.html": "@1",
    "packaging/linux/rt-spike/run-windows.ps1": "+1", "Assets/web/glassroad-shell/tests/shell.test.cjs": "@45",
    "Assets/web/glassroad-shell/main.js": "@3", "Assets/web/glassroad-shell/preload.js": "@2",
    "CCP.LinuxSmoke/Program.cs": "@491", "CCP.LinuxSmoke/CCP.LinuxSmoke.csproj": "@4",
})
for path, anchor in anchors.items():
    if path not in files:
        sys.exit("Missing anchor: " + path)
    sites[path].append(("", anchor))

sources = "*.cs *.csproj *.props *.pubxml *.xaml *.axaml *.js *.cjs *.mjs *.html *.sh *.py *.ps1 *.yml *.yaml *.iss *.cmd *.bat".split()
counts = Counter()
direct = defaultdict(set)
for match in git("grep", "-nE", "IsWindows|IsLinux", BASE, "--", *sources):
    _, path, n, line = match.split(":", 3)
    for m in re.finditer(r"(OperatingSystem\.)?Is(Windows|Linux)(VersionAtLeast)?(\(\))?", line):
        oskey = m[2][0].lower()
        if m[1] and path.endswith(".cs"):
            direct[oskey].add(path)
        if line.lstrip().startswith(("//", "#")) or any(s in line for s in ('Assert.Contains("', "IsWindowsRooted", "IsWindowsOnly")):
            kind = "r"
        elif "$IsWindows" in line:
            kind = "p"
        elif not m[1]:
            kind = "s" if path.startswith("Tests/") or "OperatingSystem." in line else "a"
        else:
            kind = "v" if m[3] else "" if m[4] else "d"
        counts[path.split("/")[0], kind, oskey] += 1
        sites[path].append((n, kind + oskey + n))

# Cross-check multiplicity per file, line and OS using Git's match-only output.
expected = Counter()
for hit in git("grep", "-noE", "IsWindows|IsLinux", BASE, "--", *sources):
    _, path, n, word = hit.split(":")
    expected[path, n, word[2].lower()] += 1
actual = Counter((p, n, token.rstrip("0123456789")[-1]) for p in sites for n, token in sites[p] if n)
if expected != actual:
    sys.exit("OS references missing or duplicated")
if [len(direct[k]) for k in "wl"] != [284, 160]:
    sys.exit("Unexpected C# file counts")
for path in files:
    if re.search(r"linux|x11|wayland|xdg|pipewire|flatpak|^packaging/", path, re.I) and path not in anchors:
        sys.exit("Unreviewed Linux path: " + path)

rows = defaultdict(list)
choices = Counter()
used = set()
for path in sorted(sites):
    folder, name = path.rsplit("/", 1)
    group = folder.split("/")[0] if path.startswith((*active, "Tests/")) else "Other"
    default = "L.guard" if name.startswith(("Win32", "Windows", "WinMm")) else None
    if group == "Tests":
        default = "?.test"
    if group == "Other":
        default = "W.guard" if path.startswith("Assets/web/glassroad-shell/") or "linux-render.js" in path else "?.other"
    by_route = defaultdict(list)
    for n, token in sites[path]:
        key = (path, n) if (path, n) in answers else (path, "")
        route = answers.get(key, default)
        if not route:
            sys.exit("Unclassified: " + path)
        used.add(key)
        if path.startswith(active) and n and token[0] in "wlvad":
            choices[route[0]] += 1
        by_route[route].append(token)
    for route, tokens in by_route.items():
        rows[group, folder, route].append("`" + name + " " + " ".join(tokens) + "`")
if answers.keys() - used:
    sys.exit(f"Unused routes: {answers.keys() - used}")

heading = "## Locations"
out = [DOC.read_text(encoding="utf-8").split(heading)[0].rstrip(), "", heading]
for group in ("CCP.Avalonia", "CCP.Core", "Tests", "Other"):
    out.extend(["", "### " + group, "", "Folder | Mac | File and evidence", "---|---|---"])
    for section, folder, route in sorted(rows):
        if group != section:
            continue
        label = folder.removeprefix(group + "/") if group != "Other" else folder
        prefix = ("." if label == group else label) + " | " + route + " | "
        line = prefix
        for item in rows[section, folder, route]:
            if line != prefix and len(line + item) > 180:
                out.append(line)
                line = prefix
            line += (" " if line != prefix else "") + item
        out.append(line)

result = ("\n".join(out) + "\n").encode()
if sys.argv[1:] == ["--write"]:
    DOC.write_bytes(result)
elif sys.argv[1:] or DOC.read_bytes() != result:
    sys.exit("Run inventory.py --write and review the diff")
print("Active sites by Mac answer:", dict(choices))
print("Active Linux evidence:", Counter(a[0] for p, a in anchors.items() if p.startswith(active)))
print(len(sites), "files,", len(anchors), "anchors,", sum(counts.values()), "occurrences")
for group in sorted({k[0] for k in counts}):
    print(group, {kind + oskey: v for (g, kind, oskey), v in sorted(counts.items()) if g == group})
