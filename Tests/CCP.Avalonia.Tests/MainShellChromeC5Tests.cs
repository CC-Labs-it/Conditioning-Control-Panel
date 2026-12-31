using System;
using System.Linq;
using Avalonia.LogicalTree;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c5 (main window chrome) against WPF 7.4.5: the Start button's paint and label geometry, the
/// title-bar drag off a maximised window, the tray balloon's icon rule and the English chrome strings.</summary>
public sealed class MainShellChromeC5Tests
{
    private static Task Run(Action<MainShellWindow> test) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        (s.MotionLevel, s.PerformanceMode) = (MotionLevel.Full, false);
        s.OfflineMode = true;
        s.OfflineUsername = "chrome-c5-test";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            test(shell);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    /// <summary>Proof still for the hand-back: the region around <paramref name="target"/>, cut from a real render.</summary>
    private static void Still(Window window, Control target, string name, double pad = 12)
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y9");
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(window);
        using var ms = new System.IO.MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var full = SkiaSharp.SKBitmap.Decode(ms);
        var at = target.TranslatePoint(new Point(0, 0), window)!.Value;
        var r = new SkiaSharp.SKRectI((int)Math.Max(0, at.X - pad), (int)Math.Max(0, at.Y - pad),
            (int)Math.Min(full.Width, at.X + target.Bounds.Width + pad), (int)Math.Min(full.Height, at.Y + target.Bounds.Height + pad));
        using var crop = new SkiaSharp.SKBitmap();
        full.ExtractSubset(crop, r);
        using var img = SkiaSharp.SKImage.FromBitmap(crop);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        System.IO.File.WriteAllBytes($"C:/Projects/ccp-p9-proof/y9/{name}.png", png.ToArray());
    }

    /// <summary>Item 9: WPF StartStop.cs:1018/1037/1062/1086/1101 and :1028.</summary>
    [Fact]
    public Task StartButtonPaintsWpfsPinkAndHoldsTheLabelAtSixty() => Run(shell =>
    {
        var button = shell.FindControl<Button>("BtnStart")!;
        var icon = shell.FindControl<TextBlock>("TxtStartIcon")!;
        var label = shell.FindControl<TextBlock>("TxtStartLabel")!;
        shell.UpdateStartButton();
        Assert.Equal(60, label.Width);
        Assert.Equal(18, label.FontSize);
        Assert.Equal(20, icon.Width);
        Assert.Equal(new Thickness(0, 0, 10, 0), icon.Margin);
        Assert.Equal("▶", icon.Text);
        Dispatcher.UIThread.RunJobs();
        Still(shell, button, "c5-09-start-idle");

        button.IsEnabled = false;   // not idle: the charge is handed back to what UpdateStartButton painted
        Dispatcher.UIThread.RunJobs();
        Assert.Same(button.FindResource("PinkBrush"), button.Background);
        button.IsEnabled = true;

        shell.UpdateStartButtonForRemoteControl(true);
        Assert.True(double.IsNaN(label.Width));
        Assert.Equal(14, label.FontSize);
        Assert.Equal(24, icon.Width);
        Assert.Equal(new Thickness(0, 0, 8, 0), icon.Margin);
        Assert.Equal(Loc.Get("label_remote_connected"), label.Text);
        Dispatcher.UIThread.RunJobs();
        Still(shell, button, "c5-09-start-remote");

        shell.UpdateStartButtonForRemoteControl(false);
        Assert.Equal(60, label.Width);
        Assert.Equal(18, label.FontSize);
        Assert.Equal(20, icon.Width);
        Assert.Equal(Loc.Get("label_start"), label.Text);
    });

    /// <summary>Row B157: after a stop with a step that threw, the engine reads stopped but the Start button keeps
    /// offering Stop (a press then runs the stop again, never a start); a clean stop gives Start back.</summary>
    [Fact]
    public Task AStopThatDidNotFinishKeepsTheButtonOnStop() => Run(shell =>
    {
        var icon = shell.FindControl<TextBlock>("TxtStartIcon")!;
        var label = shell.FindControl<TextBlock>("TxtStartLabel")!;
        try
        {
            Assert.False(CoreEngine.IsRunning);
            CoreEngine.MarkStopIncomplete();
            shell.UpdateStartButton(force: true);
            Assert.Equal("■", icon.Text);
            Assert.Equal(Loc.Get("label_stop"), label.Text);

            CoreEngine.Stop();   // clean: the mark goes and the hook repaints Start
            Assert.False(CoreEngine.StopIncomplete);
            shell.UpdateStartButton(force: true);
            Assert.Equal("▶", icon.Text);
        }
        finally { if (CoreEngine.StopIncomplete) CoreEngine.Stop(); }
    });

    /// <summary>Rows C53 and C56: a step of the stopped hook that throws on every stop. The stopped event's subscribers
    /// already see the mark (C56); a press from the marked state runs the stop once more and gives Start back, so the
    /// member is never stuck with Stop (C53).</summary>
    [Fact]
    public Task AStopThatFailsEveryTime_IsRunOnceMoreThenStartIsOffered() => Run(shell =>
    {
        var icon = shell.FindControl<TextBlock>("TxtStartIcon")!;
        int stops = 0;
        var markSeenByEvent = false;
        Action thrower = () => throw new InvalidOperationException("a hook step that always throws");
        EventHandler counter = (_, _) => { stops++; markSeenByEvent = CoreEngine.StopIncomplete; };
        var oldHook = CoreEngine.StoppedHook;
        CoreEngine.StoppedHook = shell.OnEngineStopped;   // the app wires this at start-up
        global::ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AudioSettingsBinder.Changed += thrower;
        shell.EngineStopped += counter;
        try
        {
            Assert.False(CoreEngine.IsRunning);
            CoreEngine.Stop();
            Assert.Equal(1, stops);
            Assert.True(CoreEngine.StopIncomplete);
            Assert.True(markSeenByEvent);   // C56: marked inside the step's catch, before the stopped event

            shell.FindControl<Button>("BtnStart")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, stops);                    // the stop ran once more
            Assert.False(CoreEngine.StopIncomplete);   // and the mark is gone whatever its result
            Assert.False(CoreEngine.IsRunning);
            Assert.Equal("▶", icon.Text);              // the next press starts
        }
        finally
        {
            global::ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AudioSettingsBinder.Changed -= thrower;
            shell.EngineStopped -= counter;
            if (CoreEngine.StopIncomplete) CoreEngine.Stop();
            CoreEngine.StoppedHook = oldHook;
        }
    });

    /// <summary>Row C64: the scheduler's window end stopped the engine and kept the session running, and a step of that
    /// stop failed. The member's press on Start runs the engine's stop once more and never pauses the session: no
    /// pause is counted and the session runs on.</summary>
    [Fact]
    public Task TheRepeatedStop_NeverPausesARunningSession() => Run(shell =>
    {
        var oldSessions = global::ConditioningControlPanel.Avalonia.App.Sessions;
        var oldHook = CoreEngine.StoppedHook;
        var (oldRunningProvider, oldPausedProvider) = (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider);
        var runner = new SessionRunner(new SessionLogService());
        var isRunning = typeof(SessionRunner).GetProperty(nameof(SessionRunner.IsRunning))!;
        isRunning.SetValue(runner, true);   // a session running, not paused; its timeline never started
        typeof(SessionRunner).GetProperty(nameof(SessionRunner.CurrentSession))!.SetValue(runner, new Session { Name = "c64", DurationMinutes = 10 });
        try
        {
            global::ConditioningControlPanel.Avalonia.App.Sessions = runner;
            CoreEngine.StoppedHook = shell.OnEngineStopped;   // the app wires this at start-up
            Assert.False(CoreEngine.IsRunning);
            CoreEngine.MarkStopIncomplete();
            shell.FindControl<Button>("BtnStart")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(CoreEngine.StopIncomplete);   // the stop ran once more and the mark is gone
            Assert.Equal(0, runner.PauseCount);
            Assert.False(runner.IsPaused);
            Assert.True(runner.IsRunning);
        }
        finally
        {
            CoreEngine.StoppedHook = oldHook;
            isRunning.SetValue(runner, false);
            global::ConditioningControlPanel.Avalonia.App.Sessions = oldSessions;
            (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider) = (oldRunningProvider, oldPausedProvider);
            if (CoreEngine.StopIncomplete) CoreEngine.Stop();
        }
    });

    /// <summary>Row C65: the scheduler's window-end stop (it keeps the session) with a Dare interrupt that throws; the
    /// engine's own stop still runs.</summary>
    [Fact]
    public Task AKeepingSessionStopWhoseDareInterruptThrows_StillStopsTheEngine() => Run(_ =>
    {
        var oldInterrupt = MainShellWindow.KeepingSessionDareInterrupt;
        var running = typeof(CoreEngine).GetField("_running", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        try
        {
            MainShellWindow.KeepingSessionDareInterrupt = () => throw new InvalidOperationException("a stand-in interrupt that throws");
            running.SetValue(null, true);
            try { MainShellWindow.StopEngineKeepingSession(); } catch (InvalidOperationException) { }
            Assert.False(CoreEngine.IsRunning);   // the engine's stop ran
        }
        finally
        {
            MainShellWindow.KeepingSessionDareInterrupt = oldInterrupt;
            running.SetValue(null, false);
            if (CoreEngine.StopIncomplete) CoreEngine.Stop();
        }
    });

    /// <summary>Row C55: the session's pause throws inside StopEngine (a stand-in Brain Drain stop, which the pause
    /// calls bare); the engine's own stop still runs.</summary>
    [Fact]
    public Task AStopWhoseSessionPauseThrows_StillStopsTheEngine() => Run(_ =>
    {
        var oldSessions = global::ConditioningControlPanel.Avalonia.App.Sessions;
        // Row C66: the runner's constructor points the two shared session providers at itself; put back below.
        var (oldRunningProvider, oldPausedProvider) = (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider);
        var oldDrain = CoreEngine.StopBrainDrain;
        var running = typeof(CoreEngine).GetField("_running", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var runner = new SessionRunner(new SessionLogService());
        var isRunning = typeof(SessionRunner).GetProperty(nameof(SessionRunner.IsRunning))!;
        isRunning.SetValue(runner, true);   // a session running, not paused; its timeline never started
        typeof(SessionRunner).GetProperty(nameof(SessionRunner.CurrentSession))!.SetValue(runner, new Session { Name = "c55", DurationMinutes = 10 });
        try
        {
            global::ConditioningControlPanel.Avalonia.App.Sessions = runner;
            CoreEngine.StopBrainDrain = () => throw new InvalidOperationException("a stand-in stop that throws");
            running.SetValue(null, true);
            MainShellWindow.StopEngine();
            Assert.True(runner.IsPaused);         // the pause ran up to its throw
            Assert.False(CoreEngine.IsRunning);   // and the engine's stop still ran
        }
        finally
        {
            CoreEngine.StopBrainDrain = oldDrain;
            running.SetValue(null, false);
            isRunning.SetValue(runner, false);
            global::ConditioningControlPanel.Avalonia.App.Sessions = oldSessions;
            (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider) = (oldRunningProvider, oldPausedProvider);
            if (CoreEngine.StopIncomplete) CoreEngine.Stop();
        }
    });

    /// <summary>Row C53: under a Lockdown, a press from the marked state with nothing running is no escape attempt (the
    /// refusal is for a running engine); the stop runs once more and Start comes back.</summary>
    [Fact]
    public Task UnderLockdown_APressFromTheMarkedStateIsNoEscapeAttempt() => Run(shell =>
    {
        var s = CoreSettings.Current;
        var oldPath = LockdownService.RecoveryPathForTests;
        var prev = LockdownService.Current;
        var tmp = System.IO.Directory.CreateTempSubdirectory("ccp-c53-").FullName;
        var ld = new LockdownService();
        var attempts = 0;
        Action<global::ConditioningControlPanel.Services.Possession.EscapeAttempt> noted = _ => attempts++;
        try
        {
            LockdownService.RecoveryPathForTests = System.IO.Path.Combine(tmp, "lockdown_recovery.json");
            (s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownTripwiresEnabled) = (false, false, true);
            LockdownService.Current = ld;
            ld.EscapeAttempted += noted;
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(ld.IsActive);
            Assert.False(CoreEngine.IsRunning);
            CoreEngine.MarkStopIncomplete();

            shell.FindControl<Button>("BtnStart")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, attempts);
            Assert.False(CoreEngine.StopIncomplete);
        }
        finally
        {
            ld.EscapeAttempted -= noted;
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = prev;
            LockdownService.RecoveryPathForTests = oldPath;
            if (CoreEngine.StopIncomplete) CoreEngine.Stop();
            try { System.IO.Directory.Delete(tmp, true); } catch { }
        }
    });

    /// <summary>Item 8: WPF WindowChrome.cs:45-52 (Left = x - Width/2, Top = y - 15), in device pixels.</summary>
    [Theory]
    [InlineData(1.0, 400, -5)]    // 100 %: exactly WPF's numbers
    [InlineData(1.5, 150, -12)]   // 150 %: the same DIP geometry in device pixels
    public void TitleBarDragOffAMaximisedWindowLandsCentredUnderTheCursor(double scaling, int left, int top) =>
        Assert.Equal(new PixelPoint(left, top), MainShellWindow.MaximizedDragAnchor(new PixelPoint(900, 10), 1000, scaling));

    /// <summary>Item 1: WPF's balloon is drawn by a tray icon that is up only while the panel is tucked away or leashed.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void TheTrayBalloonFollowsWpfsIconRule(bool panelVisible, bool leashed, bool shows) =>
        Assert.Equal(shows, MainShellWindow.TrayBalloonShows(panelVisible, leashed));

    /// <summary>Unread file, WPF MainWindow.OnlineMeter.cs: the spent pill text in OnlineText2 (:31, :191), a click by the
    /// left button only (MainWindow.xaml:244), the hover card 6 px under the pill (:221), its "See plans" 10 below the
    /// text (:303) and the "?" at size * 0.62 (:322).</summary>
    [Fact]
    public Task OnlinePillAndSpentHoverMatchWpf() => Run(shell =>
    {
        var spent = ConditioningControlPanel.Services.Fyp.Online.OnlineMeterRules.For("mixed", true, true, 100, true,
            ConditioningControlPanel.Services.Fyp.Online.ScrolllerPlan.Free, false, false);
        shell.PaintOnlineMeterPill(spent);
        Assert.Equal(global::Avalonia.Media.Color.Parse("#CCCCE0"),
            Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(shell.OnlinePillText!.Foreground).Color);
        if (shell.OnlinePill is { } shown) { shown.IsVisible = true; Dispatcher.UIThread.RunJobs(); Still(shell, shown, "c5-online-pill-spent", 8); }
        shell.OpenOnlineHover(spent);
        var body = shell.OnlineHoverBody!;
        // WPF :221: the transparent holder's Padding 0,6,0,0 puts the card 6 px under the pill (audit-c23 3a44605381 moved
        // this head from a card Margin to WPF's holder Padding); WPF :298: "See plans" Margin 0,10,0,0.
        var card = Assert.IsType<Border>(body.Parent);
        Assert.Equal(new Thickness(0), card.Margin);
        Assert.Equal(new Thickness(0, 6, 0, 0), Assert.IsType<Border>(card.Parent).Padding);
        Assert.Equal(new Thickness(0, 10, 0, 0), Assert.Single(body.Children.OfType<Button>()).Margin);
        var help = body.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "online-help-open"));
        Assert.Equal(16 * 0.62, help.GetLogicalDescendants().OfType<TextBlock>().Single().FontSize, 3);

        shell.ShowTab("settings");
        var pill = shell.OnlinePill!;
        var pointer = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), global::Avalonia.Input.PointerType.Mouse, true);
        var right = new global::Avalonia.Input.PointerPressedEventArgs(pill, pointer, shell, new Point(5, 5), 0,
            new global::Avalonia.Input.PointerPointProperties(global::Avalonia.Input.RawInputModifiers.RightMouseButton,
                global::Avalonia.Input.PointerUpdateKind.RightButtonPressed), global::Avalonia.Input.KeyModifiers.None, 1);
        pill.RaiseEvent(right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(right.Handled);   // never a title-bar drag
        Assert.NotEqual("assets", shell.CurrentTab);
    });

    /// <summary>Unread file, WPF UpdateLevelDisplay (MainWindow.UiUpdates.cs:81-82): an XP repaint repaints the stat pills.</summary>
    [Fact]
    public Task AnXpRepaintShowsAStatPillBoughtSinceTheLastTick() => Run(shell =>
    {
        var s = CoreSettings.Current;
        s.UnlockedSkills.Remove("pink_hours");
        shell.UpdateStatPills();
        var pill = shell.FindControl<Border>("PillConditioningTime")!;
        Assert.False(pill.IsVisible);
        s.UnlockedSkills.Add("pink_hours");
        shell.UpdateLevelDisplay();
        Assert.True(pill.IsVisible);
    });

    /// <summary>Items 5, 6, 7: the English a WPF player reads (SectionChrome.cs:400, Remember.cs:109-111 and
    /// MainWindow.xaml:2329, UiUpdates.cs:632-634; the icon only shows with a shield left, so its tooltip is
    /// always the "available" line).</summary>
    [Fact]
    public Task ChromeStringsReadAsWpfsEnglish() => Run(shell =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Cloud sync issue", Loc.Get("cloud_sync_issue"));
            Assert.Equal("Remember my current setup", ToolTip.GetTip(shell.FindControl<Button>("BtnRemember")!));
            Assert.Equal("Recall my saved setup (right-click to re-save)", Loc.Get("tooltip_remember_recall"));
            Assert.Equal("Streak shield available — protects your streak if you miss a day",
                ToolTip.GetTip(shell.FindControl<Control>("TxtStreakShieldIcon")!));
        }
        finally { loc.SetLanguage(previous); }
    });
}
