using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c10 items 4 to 7 (WPF Windows/LockCardWindow.xaml.cs): a cheat shakes every card,
/// mirrors included (:325-332); only an auto-repeat skips the shake (:260 e.IsRepeat), never a quick
/// second press; a refused Esc repaints the hint on every card (:711-714); a second show takes the
/// cards on screen down and shows the new one (:1683-1694), except that an unsolved strict card is
/// never swapped for a card that is not strict (stricter here).</summary>
public sealed class LockCardFanoutTests
{
    private static Screen MakeScreen(PixelRect bounds, bool primary)
    {
        // Same Avalonia 12.1 internals as LockCardMultiMonitorTests.MakeScreen.
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(bounds.X + 1), "headless-test") })!;
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, 1.0);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    private static void Run(Action<List<LockCardWindow>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var left = MakeScreen(new PixelRect(0, 0, 1280, 720), primary: false);
        var right = MakeScreen(new PixelRect(1280, 0, 1280, 720), primary: true);
        var oldQuery = ScreenList.QueryOverride;
        var s = CoreSettings.Current;
        var (oldEnabled, oldKey) = (s.PanicKeyEnabled, s.PanicKey);
        ScreenList.QueryOverride = _ => new[] { left, right };
        var shown = new List<LockCardWindow>();
        using var hook = Window.WindowOpenedEvent.AddClassHandler<LockCardWindow>((w, _) => shown.Add(w));
        try { body(shown); }
        finally
        {
            LockCardWindow.ForceCloseAll();
            LockCardWindow.PanicLiveForTest = null;
            ScreenList.QueryOverride = oldQuery;
            (s.PanicKeyEnabled, s.PanicKey) = (oldEnabled, oldKey);
        }
    });

    [Fact]
    public void A_cheat_shakes_every_card_and_only_a_held_key_skips_the_shake() => Run(shown =>
    {
        LockCardWindow.ShowOnAllMonitors("obey", 2, strictMode: false, isTest: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, shown.Count);
        var primary = LockCardWindow.Primary!;
        var mirror = shown.Single(w => w != primary);
        primary.FindControl<TextBox>("TxtInput")!.Focus();

        primary.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, primary.ShakeCount);
        Assert.Equal(1, mirror.ShakeCount);          // WPF shakes the mirrors too

        primary.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");   // auto-repeat: no shake
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, primary.ShakeCount);

        primary.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        primary.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");   // a new press at once: shakes
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, primary.ShakeCount);
        Assert.Equal(2, mirror.ShakeCount);
    });

    [Fact]
    public void A_refused_escape_repaints_the_hint_on_every_card() => Run(shown =>
    {
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true;
        s.PanicKey = "F11";
        LockCardWindow.PanicLiveForTest = true;
        LockCardWindow.ShowOnAllMonitors("obey", 2, strictMode: true, isTest: true);
        Dispatcher.UIThread.RunJobs();
        var primary = LockCardWindow.Primary!;
        var mirror = shown.Single(w => w != primary);
        Assert.Contains("F11", mirror.EscHintShown);

        s.PanicKey = "F12";   // the gate moved after the hint was painted
        primary.FindControl<TextBox>("TxtInput")!.Focus();
        primary.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        Dispatcher.UIThread.RunJobs();
        Assert.True(LockCardWindow.IsAnyOpen());     // strict with a live panic: refused
        Assert.Contains("F12", primary.EscHintShown);
        Assert.Contains("F12", mirror.EscHintShown);
    });

    [Fact]
    public void A_second_card_takes_the_place_of_the_one_on_screen() => Run(shown =>
    {
        var closedAll = 0;
        void OnAll() => closedAll++;
        LockCardWindow.AllClosed += OnAll;
        try
        {
            LockCardWindow.ShowOnAllMonitors("first", 2, strictMode: false, isTest: true);
            Dispatcher.UIThread.RunJobs();
            var first = shown.ToList();
            LockCardWindow.ShowOnAllMonitors("second", 2, strictMode: false, isTest: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("second", LockCardWindow.Primary!.PhraseShown);
            Assert.All(first, w => Assert.False(w.IsVisible));
            Assert.Equal(0, closedAll);              // the slot passes to the new card, never released
            Assert.True(LockCardWindow.IsAnyOpen());
        }
        finally { LockCardWindow.AllClosed -= OnAll; }
    });

    [Fact]
    public void An_unsolved_strict_card_is_never_swapped_for_an_easier_one() => Run(shown =>
    {
        LockCardWindow.ShowOnAllMonitors("strict one", 2, strictMode: true, isTest: true);
        Dispatcher.UIThread.RunJobs();
        LockCardWindow.ShowOnAllMonitors("easy one", 2, strictMode: false, isTest: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("strict one", LockCardWindow.Primary!.PhraseShown);
        Assert.True(LockCardWindow.Primary!.IsStrict);

        LockCardWindow.ShowOnAllMonitors("strict two", 2, strictMode: true, isTest: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("strict two", LockCardWindow.Primary!.PhraseShown);
    });
}
