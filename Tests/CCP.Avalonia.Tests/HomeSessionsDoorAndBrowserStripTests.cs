using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Home, owner's round of 2026-12-24: the browser strip is bare while the browser is folded, and the lower
/// half of the FREE TODAY column is a door to Presets and sessions. Stills land in CCP_ROWS_DUMP.</summary>
public sealed class HomeSessionsDoorAndBrowserStripTests
{
    private static readonly string[] Tools =
        { "BrowserSites", "BrowserPageTools", "BtnPopOutBrowser", "BtnWebcamTracking", "BtnMuteBrowser", "BrowserStatusSlot" };

    private static string[] Shown(SettingsTabView home) =>
        Tools.Where(n => home.FindControl<Control>(n)!.IsEffectivelyVisible).ToArray();

    [Fact]
    public Task AFoldedStripKeepsOnlyTheLabelTheHelpAndThePill() => Shell((shell, home) =>
    {
        Assert.True(shell.BrowserFolded);
        Assert.Empty(Shown(home));
        Assert.True(home.FindControl<Button>("HelpBtnBrowser")!.IsEffectivelyVisible);
        var pill = home.FindControl<Button>("BtnFoldBrowser")!;
        Assert.True(pill.IsEffectivelyVisible);
        // The pill stands in the middle of what the label leaves.
        var header = home.FindControl<Grid>("BrowserHeader")!;
        double left = header.Children[0].Bounds.Right, centre = pill.TranslatePoint(new Point(pill.Bounds.Width / 2, 0), header)!.Value.X;
        Assert.InRange(Math.Abs(centre - (left + header.Bounds.Width) / 2), 0, 2);

        // A mod that hides BambiCloud still hides it after the strip comes back, and the badge keeps its own rule.
        home.FindControl<RadioButton>("RbBambiCloud")!.IsVisible = false;
        home.FindControl<Border>("DeeperBrowserBadge")!.IsVisible = true;
        Click(pill);
        Settle(shell);
        Assert.Equal(Tools, Shown(home));
        Assert.False(home.FindControl<RadioButton>("RbBambiCloud")!.IsVisible);
        Assert.True(home.FindControl<RadioButton>("RbHypnoTube")!.IsEffectivelyVisible);
        Assert.True(home.FindControl<Border>("DeeperBrowserBadge")!.IsEffectivelyVisible);
        Assert.False(home.FindControl<TextBlock>("TxtBrowserStatus")!.IsVisible);

        Click(pill);
        Settle(shell);
        Assert.Empty(Shown(home));
        shell.RevealDashboardBrowser("test");   // the app calls the browser: its buttons come with it
        Settle(shell);
        Assert.Equal(Tools, Shown(home));
    });

    [Fact]
    public Task MuteStaysOnAFoldedStripWhileThePageIsHeard() => Shell((shell, home) =>
    {
        var web = home.FindControl<WebHost>("BrowserWebHost")!;
        string? id = null;
        web.ScriptInvoker = script =>
        {
            if (script.Contains("ccpRemixMedia")) id = Regex.Match(script, "const id = \"([^\"]+)\"").Groups[1].Value;
            return Task.FromResult<string?>("true");
        };
        void Report(bool heard) => web.OnWebMessage(JsonSerializer.Serialize(
            new { type = "ccpRemixMedia", id, active = true, interrupting = heard }));
        web.OnNavigationCompleted(new Uri("https://example.com/"));
        Assert.Empty(Shown(home));      // a page alone makes no sound
        Report(false);
        Assert.Empty(Shown(home));      // a muted picture neither
        Report(true);
        Assert.Equal(new[] { "BtnMuteBrowser" }, Shown(home));

        var mute = home.FindControl<Button>("BtnMuteBrowser")!;
        Click(mute);
        Assert.True(CoreSettings.Current.BrowserVideoMuted);
        Report(false);
        Assert.Equal(new[] { "BtnMuteBrowser" }, Shown(home));   // the same button undoes it
        Click(mute);
        Assert.False(CoreSettings.Current.BrowserVideoMuted);

        Click(home.FindControl<Button>("BtnFoldBrowser")!);
        Click(home.FindControl<Button>("BtnFoldBrowser")!);
        Settle(shell);
        Assert.Empty(Shown(home));      // folded again in silence
        Report(true);
        web.OnNavigationCompleted(new Uri("https://example.com/next"));
        Assert.Empty(Shown(home));
    });

    [Fact]
    public Task ARunningWebcamAndAPoppedOutBrowserStayReachable() => Shell((shell, home) =>
    {
        var run = typeof(WebcamTracker).GetField("_run", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(run.GetValue(WebcamTracker.Instance));
        try
        {
            run.SetValue(WebcamTracker.Instance, RuntimeHelpers.GetUninitializedObject(run.FieldType));
            home.RefreshBrowserWebcamButton();   // what the tracker's own StateChanged calls
            Assert.Equal(new[] { "BtnWebcamTracking" }, Shown(home));
        }
        finally { run.SetValue(WebcamTracker.Instance, null); }
        home.RefreshBrowserWebcamButton();
        Assert.Empty(Shown(home));

        shell.BtnPopOutBrowser_Click(home, new RoutedEventArgs());   // opening the window shows the card too
        Settle(shell);
        Click(home.FindControl<Button>("BtnFoldBrowser")!);
        Settle(shell);
        Assert.True(shell.BrowserFolded);
        Assert.Equal(new[] { "BtnPopOutBrowser" }, Shown(home));
        Assert.Equal(IconText.BareLoc("btn_focus"), home.FindControl<TextBlock>("TxtPopOutBrowser")!.Text);
        shell.BrowserPopoutWindow!.Close();   // the page comes home, and the card opens for it
        Settle(shell);
        Assert.Equal(Tools, Shown(home));
    });

    [Fact]
    public Task TheDoorSharesTheFreeCardsColumnAndOpensPresetsAndSessions() => Shell((shell, home) =>
    {
        var door = home.CardSessions;
        var free = home.FindControl<Grid>("MysteryFlipHost")!;
        Assert.Equal((2, 0, 1), (Grid.GetRow(door), Grid.GetColumn(door), Grid.GetRowSpan(door)));
        foreach (var other in new Control[] { free, home.CardFlash, home.ComboMindDrain })
        {
            Assert.InRange(Math.Abs(door.Bounds.Width - other.Bounds.Width), 0, 1);
            Assert.InRange(Math.Abs(door.Bounds.Height - other.Bounds.Height), 0, 1);
        }
        // Never a switch: a left click opens it, also with the clicks swapped, and a right click changes nothing.
        foreach (bool swapped in new[] { false, true })
            Assert.False(DashboardClickRules.IsToggle(false, door.DashboardDepth, door.DimWhenInactive, swapped));
        door.RaiseEvent(new RoutedEventArgs(FeatureCard.ToggleRequestedEvent, door));
        Assert.Equal("settings", shell.CurrentTab);
        Assert.False(door.IsActive);
        door.RaiseEvent(new RoutedEventArgs(FeatureCard.ClickEvent, door));
        Assert.Equal("presets", shell.CurrentTab);
        shell.ShowTab("settings");
        Settle(shell);

        Assert.Equal("session", door.GetVisualDescendants().OfType<NeonTile>().Single().Key);
        foreach (var language in new[] { "en", "de", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" })
        {
            LocalizationManager.Instance.SetLanguage(language);
            Settle(shell);
            Assert.Equal(Loc.Get("sd_page_title"), door.Title);
            var title = door.FindControl<TextBlock>("TxtTitle")!;
            Assert.True(title.TextLayout.TextLines.Count <= 2, $"{language} takes {title.TextLayout.TextLines.Count} lines");
            if (language is "de" or "it") Proof(shell, "door-" + language, door);
        }
    });

    [Fact]
    public Task Stills() => Shell((shell, home) =>
    {
        if (ProofDir == null) return;
        Proof(shell, "home-folded");
        Proof(shell, "strip-folded", home.FindControl<Border>("BrowserCardFrame")!);
        Click(home.FindControl<Button>("BtnFoldBrowser")!);
        Settle(shell);
        Proof(shell, "home-shown");
        Proof(shell, "strip-shown", home.FindControl<Grid>("BrowserHeader")!);
        Click(home.FindControl<Button>("BtnFoldBrowser")!);
        Settle(shell);

        var free = home.FindControl<Grid>("MysteryFlipHost")!;
        var today = CoreEntitlement.DailyFreeKeyProvider;
        var premium = CoreEntitlement.HasPremiumProvider;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => false;
            CoreSettings.Current.DailyGiftLastRevealDate = "";
            home.ApplyDashboardDecoration(false, false);
            Settle(shell);
            Proof(shell, "free-front", free);
            foreach (var key in new[] { "dtrh", "takeover", "awareness", "haptics", "fyp", "remote", "voice" })
            {
                CoreEntitlement.DailyFreeKeyProvider = () => key;
                home.ApplyDashboardDecoration(false, false);
                home.RequestMysteryFace(true);
                Settle(shell);
                Proof(shell, "free-reveal-" + key, free);
                home.RequestMysteryFace(false);
            }
        }
        finally { CoreEntitlement.DailyFreeKeyProvider = today; CoreEntitlement.HasPremiumProvider = premium; }

        NeonIcons.Set(false);
        Settle(shell);
        Proof(shell, "home-pictures");
        foreach (var mod in new[] { BuiltInMods.BambiSleepId, BuiltInMods.LockedId })
        {
            shell.SwitchActiveModFromLauncher(mod);
            Assert.Equal(mod, CoreMods.ActiveModId);
            shell.ShowTab("settings");
            Settle(shell);
            Assert.False(NeonIcons.IsOn);
            Proof(shell, "home-pictures-" + mod);
        }
        shell.SwitchActiveModFromLauncher(BuiltInMods.CCPDefaultId);
        NeonIcons.Set(true);
        shell.Width = 1131; shell.Height = 620;   // the smallest window
        shell.ShowTab("settings");
        Settle(shell);
        Proof(shell, "home-small");
    });

    // ------------------------------------------------------------------ helpers

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++) HeadlessFrame.Publish(window);
    }

    private static string? ProofDir => Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is { Length: > 0 } dir ? dir : null;

    /// <summary>The composed frame at 2x: the whole window, or one control cut out of it.</summary>
    private static void Proof(Window window, string name, Control? part = null)
    {
        if (ProofDir is not { } dir) return;
        Directory.CreateDirectory(dir);
        window.SetRenderScaling(2);
        Settle(window);
        using var whole = window.CaptureRenderedFrame()!;
        double scale = whole.PixelSize.Width / window.Bounds.Width;
        var area = part == null ? new Rect(window.Bounds.Size)
            : new Rect(part.Bounds.Size).TransformToAABB(part.TransformToVisual(window)!.Value).Inflate(6);
        using var cut = new RenderTargetBitmap(PixelSize.FromSize(area.Size, scale));
        using (var dc = cut.CreateDrawingContext())
            dc.DrawImage(whole, area * scale, new Rect(area.Size * scale));
        cut.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
        window.SetRenderScaling(1);
        Settle(window);
    }

    private static Task Shell(Action<MainShellWindow, SettingsTabView> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var settings = CoreSettings.ServiceProvider;
        var media = (SettingsTabView.RemixBrowserMediaBusy, SettingsTabView.InterruptingBrowserMedia, SettingsTabView.RemixMediaTick);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = s.FirstRunAssetsPromptShown = s.StartHereShown = s.AssetsNudgeShown = true;
        s.ActiveModId = BuiltInMods.CCPDefaultId;
        s.NeonIconsOnDefault = s.DashboardBrowserCollapsed = true;
        s.MotionLevel = MotionLevel.Off;   // the fold settles at once
        s.OfflineMode = s.BrowserVideoMuted = false;
        var mods = new CoreModsSnapshot();
        MainShellWindow? shell = null;
        try
        {
            AvApp.StartMods();
            AvApp.Mods!.ActivateMod(BuiltInMods.CCPDefaultId);
            shell = new MainShellWindow { Width = 1661, Height = 1002 };
            shell.Show();
            shell.ShowTab("settings");
            Settle(shell);
            body(shell, shell.FindControl<SettingsTabView>("SettingsTab")!);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            mods.Dispose();
            LockCardWindow.EndWebVideo();
            (SettingsTabView.RemixBrowserMediaBusy, SettingsTabView.InterruptingBrowserMedia, SettingsTabView.RemixMediaTick) = media;
            CoreSettings.ServiceProvider = settings;
            LocalizationManager.Instance.SetLanguage(language);
        }
        return Task.CompletedTask;
    });
}
