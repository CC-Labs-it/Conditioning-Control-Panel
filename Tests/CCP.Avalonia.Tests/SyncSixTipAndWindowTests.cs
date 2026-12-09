using System;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.JustDrop;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class SyncSixTipAndWindowTests
{
    private static void Platform()
    {
        AmbientBeatLoopsTests.Setup();
        LocalizationManager.Instance.SetLanguage("en");
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
    }

    [Fact]
    // Port of WPF 7.4.5 XpBarTipTests.NothingLightsTheTipOfTheFill (owner 2026-10-31, "the white dot is gone"):
    // the real XPBarTrack rendered at 4x, read along the tube's centre row. Past the fill's edge nothing may differ
    // from the empty groove, and the end of the fill may be no brighter than its body.
    public Task NothingLightsTheTipOfTheXpFill() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        const double trackWidth = 600, scale = 4, gutter = 20;
        var shell = new MainShellWindow { Width = 1400, Height = 900 };
        var track = shell.Named<Border>("XPBarTrack")!;
        ((Panel)track.Parent!).Children.Remove(track);
        track.Margin = new Thickness(gutter, 0, 0, 0);
        track.Width = trackWidth;
        track.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
        track.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
        var root = new Grid { Width = trackWidth + 2 * gutter, Height = 20, Background = new SolidColorBrush(Color.FromRgb(0x12, 0x0B, 0x1A)) };
        root.Children.Add(track);
        var host = new Window { Content = root, Width = root.Width, Height = root.Height };
        var bar = shell.Named<Border>("XPBar")!;
        bar.Transitions = null;
        Assert.Null(shell.Named<Control>("XPTubeBead"));
        Assert.Null(shell.Named<Control>("XPMeniscus"));
        Assert.Equal(new CornerRadius(5), shell.Named<Border>("XPBarFlashOverlay")!.CornerRadius);
        byte[] Row(double fraction)
        {
            bar.Width = fraction * trackWidth;
            host.UpdateLayout();
            int pw = (int)(root.Width * scale), ph = (int)(root.Height * scale);
            using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96 * scale, 96 * scale));
            rtb.Render(root);
            var row = new byte[pw * 4];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(row, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { rtb.CopyPixels(new PixelRect(0, ph / 2, pw, 1), pin.AddrOfPinnedObject(), row.Length, pw * 4); }
            finally { pin.Free(); }
            return row;
        }
        static double Lum(byte[] r, int x) => 0.114 * r[x * 4] + 0.587 * r[x * 4 + 1] + 0.299 * r[x * 4 + 2];
        static double Diff(byte[] a, byte[] b, int x) =>
            Math.Abs(a[x * 4] - b[x * 4]) + Math.Abs(a[x * 4 + 1] - b[x * 4 + 1]) + Math.Abs(a[x * 4 + 2] - b[x * 4 + 2]);
        try
        {
            host.Show();
            foreach (var f in new[] { 0.05, 0.5, 0.83 })
            {
                var empty = Row(0);
                var filled = Row(f);
                int tip = (int)((gutter + f * trackWidth) * scale);
                int body = tip - (int)(12 * scale);
                Assert.True(Diff(filled, empty, body) > 24, $"no fill at {f:P0}");
                for (int x = tip + (int)scale; x < filled.Length / 4; x++)
                    Assert.True(Diff(filled, empty, x) <= 6, $"at {f:P0} something lights {(x / scale) - gutter:F2} px, past the tip");
                double bodyLum = Lum(filled, body);
                for (int x = body; x < tip; x++)
                    Assert.True(Lum(filled, x) <= bodyLum + 2, $"at {f:P0} a hot spot at {(x / scale) - gutter:F2} px");
            }
        }
        finally { host.Close(); shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task JustDropPillAsksAndOnlyAnAffirmativeAnswerRequestsTheWindow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Platform();
        var enabled = typeof(JustDropService).GetField("ServerEnabled", BindingFlags.NonPublic | BindingFlags.Static)!;
        var before = enabled.GetValue(null);
        var canOpen = typeof(MainShellWindow).GetMethod("CanOpenNavTab", BindingFlags.NonPublic | BindingFlags.Static)!;
        var tab = new NavTab("justdrop", "jd_door_title", NavTabKind.Window);
        try
        {
            enabled.SetValue(null, true);
            Assert.True((bool)canOpen.Invoke(null, new object[] { tab })!);
            // Observe the strip's request without opening a web host.
            var isolated = new SectionTabStrip { MotionOverride = MotionLevel.Off };
            var host = new Window { Content = isolated, Width = 1400, Height = 160 };
            try
            {
                host.Show();
                // Declutter wave 2 took Just Drop's pill off Studio's strip (ShowTab("justdrop") still opens
                // the window); Play's Games pill is the window pill left, and asks the same way.
                isolated.Show(NavSections.Studio, "presets");
                host.UpdateLayout();
                Assert.NotNull(isolated.PillFor("presets"));
                Assert.Null(isolated.PillFor("justdrop"));
                isolated.Show(NavSections.Play, "playeyes");
                host.UpdateLayout();
                int requests = 0;
                isolated.TabRequested += _ => requests++;
                void Click() => isolated.PillFor("play")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click();
                Assert.Equal("play", isolated.ConfirmingKey);
                Assert.Equal(0, requests);
                isolated.AnswerConfirmForTests(false);
                Assert.Null(isolated.ConfirmingKey);
                Assert.Equal(0, requests);
                Click();
                isolated.AnswerConfirmForTests(true);
                Assert.Equal(1, requests);
                Assert.Equal("playeyes", isolated.ActivePillKey);
                Click();
                isolated.Rebuild();
                Assert.Null(isolated.ConfirmingKey);
                isolated.AnswerConfirmForTests(true);
                Assert.Equal(1, requests);
                Click();
                host.Content = null;
                Assert.Null(isolated.ConfirmingKey);
            }
            finally { host.Close(); }
            enabled.SetValue(null, false);
            Assert.False((bool)canOpen.Invoke(null, new object[] { tab })!);
        }
        finally { enabled.SetValue(null, before); }
        return Task.CompletedTask;
    });
}
