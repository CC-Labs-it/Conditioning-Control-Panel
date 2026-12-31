using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace CCP.Avalonia.Tests;

/// <summary>Points CorePaths.UserData at a throwaway folder before any test touches it, so no
/// test reads or writes the real profile (e.g. SessionLogService's session_logs).</summary>
internal static class TestUserDataProfile
{
    internal static readonly string Root = Path.Combine(
        Path.GetTempPath(), "ccp-avalonia-tests-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(Root);
        // Awareness polls the foreground window title; no test may ever read the real desktop.
        ConditioningControlPanel.Avalonia.Platform.X11ActiveWindow.Disabled = true;
        // A chaos run must never grab the desk's right button (X11 grab / Windows low-level hook).
        ConditioningControlPanel.Avalonia.Platform.RipplePointer.Disabled = true;
        // The lock card dead-man's switch ends the process at 40 s of a busy dispatcher with a card up: in a
        // test host that would be a long test beside a leftover card, so the kill only logs here.
        ConditioningControlPanel.Avalonia.Platform.LockCardDeadManSwitch.ProcessKill =
            message => Serilog.Log.Warning("Test host: dead-man's switch kill suppressed ({M})", message);
        ConditioningControlPanel.Avalonia.Platform.Win32Windows.AwarenessDisabled = true;
        // EMI's gaze polls the desktop cursor every 100 ms: on a Windows runner the real cursor sat over a headless desk,
        // started an approach perk, and that live chain kept the glass shut (EmiGlassSpiral, EmiGlassBurstRain, EmiRainReview)
        // and left a chain live after the QA chord (EmiDeskOnboardingReset). EmiDeskAliveTests drive their own pointer.
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskWindow.OsPointer = () => null;
        // Every glass channel exit rolls the "wrong" channel at 1 in 40 (AfterChannelExit -> MaybeLandWrong); a test that
        // closes channels and never stubbed the roll found a wrong layer on the glass about one run in fifteen
        // (EmiRainReviewTests.IdleFlipGlitchesAndPointerActivityClosesIt, lines 65 and 71). Wrong-channel tests set it true.
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskWindow.GlassRollWrong = () => false;
        // A fixed day outside the winter window: from 15 Dec to 6 Jan every shown shell otherwise wears snow, and on a CPU-drawn
        // runner those frames outlast their own 33 ms beat, so a headless mouse event never runs out of work (15 Dec 2026:
        // six shards went red on a date). Tests about winter set their own clock.
        ConditioningControlPanel.Services.Season.WinterSeason.Clock = () => new System.DateTime(2026, 6, 15, 12, 0, 0);
        // In the winter window a shown shell would offer the holiday card; HolidayCardTests drive it themselves.
        ConditioningControlPanel.Avalonia.Platform.HolidayCardHead.Disabled = true;
        ConditioningControlPanel.Avalonia.Platform.YearOneCardHead.Disabled = true;
        // Every shell on an upgraded profile would open the neon icons hint; NeonIconsTests drive it themselves.
        ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.NeonNudgeDisabled = true;
        // The 3D companion's encrypted pack: a cut PC's build carries it in Resources/avatar3d, CI's does not. Every test
        // sees the build without her unless it builds its own pack (Avatar3dTestPack), so both read the same.
        ConditioningControlPanel.Avalonia.Helpers.Avatar3dShipped.PackFolder = () => Path.Combine(Root, "no-avatar3d-pack");
        // Her look bake renders in a hidden web view with the asset server: only Avatar3dLookBakerTests drive it, by hand.
        ConditioningControlPanel.Avalonia.Platform.Avatar3dLookBaker.Disabled = true;
        ConditioningControlPanel.Services.SyncPush.Spread = static () => 0;   // retries and first heartbeats, pinned
        // The runner's Windows "Animation effects" flag (off on CI) must not cap every motion test to Reduced.
        ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.OsProbe = () => true;
        // The CPU-path lighter tier is Linux-only (no row and no tier on Windows, as WPF); its tests drive
        // the Linux tier on every runner. SoftwareRenderTierTests pins the Windows half itself.
        ConditioningControlPanel.Avalonia.Platform.SoftwareRender.LinuxTier = true;
        // The first-run wizard opens in the OS display language; on a non-English runner that would
        // switch the whole test process's strings.
        ConditioningControlPanel.Avalonia.Views.Windows.FirstRunWizard.SystemUiCulture =
            () => System.Globalization.CultureInfo.InvariantCulture;
        // The owner's popup switches (WPF PopupSwitches) are off in shipped builds; the popup tests drive
        // the doors behind them. PopupSwitchesTests runs alone and checks the shipped values.
        ConditioningControlPanel.Avalonia.Platform.PopupSwitches.SetAllForTests(true);
        // A camera start names the camera for the gaze dot's memory: no test asks this PC for its real ones.
        ConditioningControlPanel.Avalonia.Platform.WebcamTracker.CameraName = () => "test camera";
        Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", Root);
        _ = ConditioningControlPanel.CorePaths.UserData;   // installs the SandboxNet guard before any test runs
        // Strings load once, as App.Initialize does, so a test that calls Loc.Get before any test
        // app exists sees text, not raw keys, whatever the run order. Keeps any language already set.
        var loc = ConditioningControlPanel.Localization.LocalizationManager.Instance;
        loc.SetLanguage(loc.CurrentLanguage);
        // Every one-shot feature card already spent: a shown shell lands on the Dashboard, whose card
        // would otherwise open (and stay open as a passive surface) in whichever test shows a shell
        // first. FeatureIntroWiringTests un-spends the keys it drives.
        ConditioningControlPanel.CoreSettings.Current.SeenFeatureIntros.AddRange(
            ConditioningControlPanel.Avalonia.Views.Windows.FeatureIntros.All.Keys);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        };
    }
}
