using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using CCP.Avalonia.Testing;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-counter-sheet: the Prize Counter sheet inside a door window (WPF Controls/CounterSheetView.cs).
/// It drops from under the wallet bar inset by the Core frame rules, the scrim asks to close and leaves the chip
/// clear, the slide eases down with its settle, and a hidden door cuts it.</summary>
public sealed class CounterSheetViewTests
{
    internal static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    internal sealed record Door(Window Window, Panel Root, Border Bar, Button Chip);

    internal static Door MakeDoor(double width = 1000, double height = 700)
    {
        var chip = new Button { Content = "123", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 60, 0), Width = 90, Height = 30 };
        var bar = new Border { Height = 48, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Child = chip };
        var root = new Panel { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x0C, 0x1E)) };
        root.Children.Add(new TextBlock { Text = "launcher", Margin = new Thickness(80, 120, 0, 0), Foreground = Brushes.White, FontSize = 40 });
        root.Children.Add(bar);
        var w = new Window { Width = width, Height = height, Content = root };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return new Door(w, root, bar, chip);
    }

    private static void WithMotion(MotionLevel level, Action body)
    {
        var s = CoreSettings.Current;
        var (oldLevel, oldGentle) = (s.MotionLevel, s.GentleVisuals);
        try
        {
            (s.MotionLevel, s.GentleVisuals) = (level, false);
            body();
        }
        finally { (s.MotionLevel, s.GentleVisuals) = (oldLevel, oldGentle); }
    }

    [Fact]
    public void TheSheetDropsInsetUnderTheBarAndTheScrimAsksToClose() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        WithMotion(MotionLevel.Off, () =>
        {
            var d = MakeDoor();
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
            Dispatcher.UIThread.RunJobs();
            Assert.False(sheet.IsVisible);   // up: nothing of it paints or takes input
            var asked = new List<string>();
            int session = sheet.Open(asked.Add);
            Assert.True(session > 0);
            Assert.True(sheet.IsDown);
            Assert.Equal(1, sheet.Progress);   // Off cuts: down at once
            var slot = (Panel)sheet.Children[2];
            Assert.Equal(CounterSheetRules.SideInsetDip, slot.Margin.Left);
            Assert.Equal(48, slot.Margin.Top);
            Assert.Equal(1000 - 2 * CounterSheetRules.SideInsetDip, slot.Width);
            Assert.Equal(700 - 48 - CounterSheetRules.BottomInsetDip, slot.Height);
            // The wallet chip stays clear of the scrim: it is the door, its press is the second press.
            var scrim = (Border)sheet.Children[0];
            Assert.NotNull(scrim.Clip);
            Assert.False(scrim.Clip!.FillContains(d.Chip.TranslatePoint(new Point(45, 15), scrim)!.Value));
            Assert.True(scrim.Clip.FillContains(new Point(500, 400)));
            scrim.RaiseEvent(new PointerPressedEventArgs(scrim, new Pointer(1, PointerType.Mouse, true), d.Window, new Point(500, 400),
                0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            Assert.Equal(new[] { "scrim" }, asked);
            sheet.Close(session, animate: true);
            Assert.False(sheet.IsDown);
            Assert.False(sheet.IsVisible);
            d.Window.Close();
        });
    });

    [Fact]
    public void AWindowTooSmallForTheSheetRefusesIt() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        WithMotion(MotionLevel.Off, () =>
        {
            var d = MakeDoor(400, 300);
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromWallet, () => d.Chip);
            Assert.Equal(0, sheet.Open(_ => { }));
            Assert.False(sheet.IsVisible);
            d.Window.Close();
        });
    });

    [Fact]
    public void TheSlideEasesDownWithASettleAndHidingTheDoorCutsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        WithMotion(MotionLevel.Full, () =>
        {
            var d = MakeDoor();
            var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
            var asked = new List<string>();
            int session = sheet.Open(asked.Add);
            sheet.Step(CounterSheetRules.SlideMs * 0.3);
            Assert.InRange(sheet.Progress, 0.3, 0.99);
            ShootIf(d.Window, "sheet-mid-slide.png");
            sheet.Step(CounterSheetRules.SlideMs);
            Assert.Equal(1, sheet.Progress);
            d.Window.Hide();
            Assert.Equal(new[] { "door-hidden" }, asked);
            Assert.False(sheet.IsDown);
            _ = session;
            d.Window.Close();
        });
    });

    /// <summary>WPF CounterSheetView.cs:666 and :833-840: a closed sheet keeps its page for the next press, and while the engine,
    /// a session or a Lockdown runs that page is hidden to its browser, which stops painting it; the show's end shows it again
    /// and an open always shows it at once.</summary>
    [Fact]
    public void AClosedSheetsPageStopsPaintingWhileTheShowRuns() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        WithMotion(MotionLevel.Off, () =>
        {
            var (oldTell, oldPage) = (CounterSheetView.PageBrowserVisibility, CounterSheetView.PageFactory);
            var told = new List<bool>();
            var d = MakeDoor();
            try
            {
                CounterSheetView.PageFactory = _ => new Border();
                CounterSheetView.PageBrowserVisibility = (_, shown) => told.Add(shown);
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip);
                int s1 = sheet.Open(_ => { });
                Assert.Equal(new[] { true }, told);
                sheet.Close(s1, animate: true);
                Assert.Equal(new[] { true }, told);   // no show running: the closed page stays warm, as WPF keeps it
                ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetShowRunning(true);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new[] { true, false }, told);   // the engine started: the closed page stops painting
                Assert.False(sheet.PageShownToBrowserNow);
                int s2 = sheet.Open(_ => { });
                Assert.Equal(new[] { true, false, true }, told);   // an open shows it at once
                sheet.Close(s2, animate: true);
                Assert.Equal(new[] { true, false, true, false }, told);   // closed while the show runs: hidden again
                ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetShowRunning(false);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new[] { true, false, true, false, true }, told);   // the show ended: warm again
                Assert.True(CounterSheetRulesHead.PageShownToBrowser(down: true, panelQuiet: true));
                Assert.False(CounterSheetRulesHead.PageShownToBrowser(down: false, panelQuiet: true));
                Assert.True(CounterSheetRulesHead.PageShownToBrowser(down: false, panelQuiet: false));
            }
            finally
            {
                ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetShowRunning(false);
                (CounterSheetView.PageBrowserVisibility, CounterSheetView.PageFactory) = (oldTell, oldPage);
                d.Window.Close();
            }
        });
    });

    /// <summary>GUARD (audit c27 item 8, WPF LauncherWindow.xaml.cs:71-72): a sheet mounted under a Lockdown veil keeps no
    /// z-index of its own, so the veil stays the top layer over its scrim, frame and card; and while the veil is up the sheet's
    /// page (a native view that would draw over any managed layer) is hidden and hidden to its browser, then back when it falls.</summary>
    [Fact]
    public void ASheetUnderTheLockdownVeilNeverDrawsOrShowsItsPageOverIt() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        WithMotion(MotionLevel.Off, () =>
        {
            var (oldTell, oldPage) = (CounterSheetView.PageBrowserVisibility, CounterSheetView.PageFactory);
            var told = new List<bool>();
            var d = MakeDoor();
            try
            {
                CounterSheetView.PageFactory = _ => new Border { Background = Brushes.Transparent };
                CounterSheetView.PageBrowserVisibility = (_, shown) => told.Add(shown);
                var veil = new Border { Background = Brushes.Black, IsVisible = false };
                d.Root.Children.Add(veil);
                var sheet = CounterSheetView.Mount(d.Window, d.Root, d.Bar, CounterSheetRules.FromLauncher, () => d.Chip,
                    insertAt: d.Root.Children.IndexOf(veil));
                Assert.Equal(0, sheet.ZIndex);   // only the panel asks for 9990
                Assert.True(d.Root.Children.IndexOf(sheet) < d.Root.Children.IndexOf(veil));
                int session = sheet.Open(_ => { });
                sheet.Load(session, new Uri("http://127.0.0.1:9/prizecounter/sheet.html"), () => { }, _ => { });
                sheet.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
                Dispatcher.UIThread.RunJobs();
                sheet.Reveal();   // the page has painted (WPF Reveal)
                Assert.True(sheet.PageOnScreen);

                veil.IsVisible = true;
                sheet.SetVeiled(true);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                Assert.False(sheet.PageOnScreen);
                Assert.False(told[^1]);
                // What the window shows where the sheet is: the veil's own black, never the sheet's scrim, ground or card.
                HeadlessRendering.RenderLiveTree(d.Window);
                using (var frame = d.Window.CaptureRenderedFrame()!)
                using (var fb = frame.Lock())
                {
                    int at = 400 * fb.RowBytes + 500 * 4;
                    var px = (System.Runtime.InteropServices.Marshal.ReadByte(fb.Address, at), System.Runtime.InteropServices.Marshal.ReadByte(fb.Address, at + 1),
                        System.Runtime.InteropServices.Marshal.ReadByte(fb.Address, at + 2));
                    Assert.Equal(((byte)0, (byte)0, (byte)0), px);
                }
                ShootIf(d.Window, "sheet-under-veil.png");

                veil.IsVisible = false;
                sheet.SetVeiled(false);
                Assert.True(sheet.PageOnScreen);
                Assert.True(told[^1]);
                sheet.Close(session, animate: false);
            }
            finally
            {
                (CounterSheetView.PageBrowserVisibility, CounterSheetView.PageFactory) = (oldTell, oldPage);
                d.Window.Close();
            }
        });
    });

    /// <summary>Headless render evidence (CCP_TEST_EVIDENCE_DIR): nobody has seen this sheet in the real app.</summary>
    internal static void ShootIf(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(w);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }
}
