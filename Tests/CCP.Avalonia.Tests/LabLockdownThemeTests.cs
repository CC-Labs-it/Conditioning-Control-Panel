using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LabLockdownThemeTests
{
    private static void Run(Action<MainShellWindow, LockdownService> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var (oldSettings, oldLockdown) = (CoreSettings.ServiceProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = CoreSettings.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = true;
        s.WhatMovedCardShown = 1;
        s.MotionLevel = MotionLevel.Off;
        s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
        s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
        using var ld = new LockdownService();
        LockdownService.Current = ld;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(shell, ld);
        }
        finally
        {
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            shell?.Close();
            (CoreSettings.ServiceProvider, LockdownService.Current) = (oldSettings, oldLockdown);
        }
    });

    [Fact]
    public void ActivationPaintsTheCardAndLevelGlow_ExitRestoresTheirOriginalBindings() => Run((shell, ld) =>
    {
        shell.ShowTab("lockdown");
        var tab = shell.Named<LockdownTabView>("LockdownTab")!;
        var card = tab.FindControl<Border>("LockdownCardBorder")!;
        var chip = shell.Named<Border>("LevelChip")!;
        Assert.Null(chip.Effect);
        var (background, border, color) = (card.Background, card.BorderBrush,
            ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
        ld.Activate(TimeSpan.FromMinutes(30));
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.LockdownThemed);
        Assert.Equal(Color.Parse("#1A0A0A"), Assert.IsType<SolidColorBrush>(card.Background).Color);
        Assert.Equal(Color.Parse("#DC143C"), Assert.IsType<SolidColorBrush>(card.BorderBrush).Color);
        Assert.Equal(Color.Parse("#DC143C"), ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
        Assert.Equal(Color.FromArgb(115, 0xDC, 0x14, 0x3C), chip.BoxShadow[0].Color);
        shell.PaintLockdownFlash(600);
        if (Environment.GetEnvironmentVariable("CCP_LAB_THEME_FRAMES") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.CaptureRenderedFrame()?.Save(Path.Combine(dir, "shell-lab-lockdown-active.png"));
        }
        var resources = Application.Current!.Resources;
        resources.TryGetValue("PinkColor", out var originalAccent);
        var nextAccent = Color.Parse("#3C88CC");
        try
        {
            resources["PinkColor"] = nextAccent;
            Assert.Equal(Color.Parse("#DC143C"), ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip)); // held while the theme is active
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.LockdownThemed);
            Assert.Same(background, card.Background);
            Assert.Same(border, card.BorderBrush);
            Assert.Equal(nextAccent, ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip)); // the binding, rather than an old colour, comes back
            Assert.Equal(Color.FromArgb(115, nextAccent.R, nextAccent.G, nextAccent.B), chip.BoxShadow[0].Color);
        }
        finally
        {
            if (originalAccent != null) resources["PinkColor"] = originalAccent;
            else resources.Remove("PinkColor");
        }
        Assert.Equal(color, ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
    });

    /// <summary>WPF PaintLevelChip -> PaintHudChipDepth (MainWindow.HeroFx.cs:557, HudDepth.cs:35-42): the LVL chip's
    /// drop band is its own colour's shadow, crimson under Lockdown, back to the mod accent's after.</summary>
    [Fact]
    public void LevelChipDropTakesTheChipColour() => Run((shell, ld) =>
    {
        var drop = shell.Named<Border>("LevelChipDrop")!;
        static Color Shadow(Color c) => Color.FromUInt32(ConditioningControlPanel.Services.UI.DepthLaw.ShadowColor(0xFF000000u | (c.ToUInt32() & 0xFFFFFFu)));
        var accent = Color.Parse("#3C88CC");
        shell.PaintHudChipDepth(accent);
        Assert.Equal(Shadow(accent), Assert.IsType<LinearGradientBrush>(drop.Background).GradientStops[0].Color);
        ld.Activate(TimeSpan.FromMinutes(30));
        Dispatcher.UIThread.RunJobs();
        var crimson = Assert.IsType<LinearGradientBrush>(drop.Background);
        Assert.Equal(Shadow(Color.Parse("#DC143C")), crimson.GradientStops[0].Color);
        Assert.Equal(0, crimson.GradientStops[1].Color.A);
        ld.Deactivate();
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(Shadow(Color.Parse("#DC143C")), (drop.Background as LinearGradientBrush)?.GradientStops[0].Color);
    });

    [Fact]
    public void XpFillIsCrimsonDuringLockdownAndRestoresTheCurrentAccent() => Run((shell, ld) =>
    {
        var xp = shell.Named<Border>("XPBar")!;
        var resources = Application.Current!.Resources;
        // The app's AccentGradientBrush lives in the merged Theme/Brushes.xaml until a mod theme writes a
        // top-level copy, and the indexer reads null for a key that is not top-level. Restoring that null
        // left a null AccentGradientBrush at the top of the app, shadowing the real brush for every later
        // test in the process (LauncherMediaDialogTests.DoneAndTheLinkKeepTheirPaintUnderThePointer failed
        // on CI shard avalonia-linux 1, 9 Dec, when the test order put it after this one). Remove the
        // top-level key instead when there was none, as the PinkColor test above does.
        bool hadPrevious = resources.TryGetValue("AccentGradientBrush", out var previous);
        try
        {
            var initial = new LinearGradientBrush();
            var changed = new SolidColorBrush(Color.Parse("#3C88CC"));
            resources["AccentGradientBrush"] = initial;
            Assert.Same(initial, xp.Background);
            ld.Activate(TimeSpan.FromMinutes(30));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.Parse("#DC143C"), Assert.IsType<SolidColorBrush>(xp.Background).Color);
            resources["AccentGradientBrush"] = changed;
            Assert.Equal(Color.Parse("#DC143C"), Assert.IsType<SolidColorBrush>(xp.Background).Color);
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(resources["AccentGradientBrush"], xp.Background);
            ld.Activate(TimeSpan.FromMinutes(30));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.Parse("#DC143C"), Assert.IsType<SolidColorBrush>(xp.Background).Color);
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(resources["AccentGradientBrush"], xp.Background);
        }
        finally
        {
            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            if (hadPrevious) resources["AccentGradientBrush"] = previous;
            else resources.Remove("AccentGradientBrush");
        }
    });

    [Fact]
    public void QueuedActivationCannotCreateAFlashAfterTheShellCloses() => Run((shell, ld) =>
    {
        ld.Activate(TimeSpan.FromMinutes(30));
        ld.Deactivate();
        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.LockdownFlash);
        Assert.False(shell.LockdownThemed);
    });

    // Review P3: close while Lockdown is still ACTIVE, so the queued Refresh would re-theme a closed shell.
    // The user's close is refused under Lockdown (Tray.cs OnClosing); only an OS/app shutdown gets through,
    // which headless cannot raise, so the test stands in for it with the shutdown flag.
    [Fact]
    public void QueuedRefreshCannotThemeAShellClosedDuringLockdown() => Run((shell, ld) =>
    {
        ld.Activate(TimeSpan.FromMinutes(30));
        shell.MarkExitRequestedForTest();
        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.LockdownThemed);
        Assert.Null(shell.LockdownFlash);
    });

    /// <summary>Row B81: the Lockdown refresh releases (or sets) the system-key block FIRST, in its own try, and before
    /// the closed-visuals return, so neither a failing paint nor a closed window leaves the keys blocked after the
    /// run. A source scan: the real block installs a keyboard hook, which a test must never do.</summary>
    [Fact]
    public void TheSystemKeyBlockIsReleasedBeforeTheVisualsAndOnItsOwn()
    {
        var src = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot,
            "CCP.Avalonia", "Views", "Windows", "MainShellWindow.Lockdown.cs")).ReplaceLineEndings("\n");
        var start = src.IndexOf("void Refresh() =>", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = src.IndexOf("\n            });\n", start, StringComparison.Ordinal);
        var body = src[start..end];
        var apply = body.IndexOf("Win32Input.ApplyLockdown(", StringComparison.Ordinal);
        Assert.True(apply >= 0, "the refresh no longer applies the system-key block");
        Assert.Equal(apply, body.LastIndexOf("Win32Input.ApplyLockdown(", StringComparison.Ordinal));
        var line = body[body.LastIndexOf('\n', apply)..body.IndexOf('\n', apply)];
        Assert.Contains("try {", line);
        Assert.Contains("catch", body[apply..body.IndexOf("_lockdownVisualsClosed", apply, StringComparison.Ordinal)]);
        Assert.True(apply < body.IndexOf("if (_lockdownVisualsClosed) return;", StringComparison.Ordinal), "the block must be released before the closed-visuals return");
        Assert.True(apply < body.IndexOf("PaintLockdownBadge()", StringComparison.Ordinal), "the block must be released before the visuals");
    }
}
