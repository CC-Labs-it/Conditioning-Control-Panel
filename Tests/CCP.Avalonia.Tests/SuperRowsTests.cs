using System;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>A gold box's own rows: the body itself, or the rows heading a body panel (the BubblePop page since
/// WPF 7.4.5 puts the Froth rows and the Bubbles v2 rows in one gold body).</summary>
internal static class SuperBodyRows
{
    internal static SuperOptionRows Of(SuperBox box) => box.Body as SuperOptionRows
        ?? Assert.Single(Assert.IsAssignableFrom<Panel>(box.Body).Children.OfType<SuperOptionRows>());
}

public class SuperRowsTests
{
    [Fact]
    public void FrothRowsFollowSwitchAndWriteClampedSettings() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldService = CoreSettings.ServiceProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldTrying = SuperAccess.TryingProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.TryingProvider = () => null;
            var page = new BubblePopFeatureControl();
            window = new Window { Content = page, Width = 800, Height = 800 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var box = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            var rows = SuperBodyRows.Of(box);
            SuperAccess.Set(SuperEffect.InnerBloom, false);
            Assert.False(rows.IsVisible);
            Assert.Equal(0.45, rows.Opacity);
            Assert.False(rows.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(rows));
            SuperAccess.Set(SuperEffect.InnerBloom, true);
            Assert.True(rows.IsVisible);
            Assert.Equal(1, rows.Opacity);
            Assert.True(rows.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.Continue, KeyboardNavigation.GetTabNavigation(rows));
            var sliders = rows.GetLogicalDescendants().OfType<Slider>().ToArray();
            Assert.Equal(3, sliders.Length);
            Assert.True(sliders[0].Focus());
            Assert.Equal(4.5, sliders[0].Value);
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, "");
            Assert.Equal(5.0, sliders[0].Value);
            Assert.Equal(5.0, service.Current.FrothMaxSize);
            window.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, "");
            Assert.Equal(5.5, sliders[0].Value);
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "");
            Assert.Equal(5.0, sliders[0].Value);
            window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, "");
            Assert.Equal(4.5, sliders[0].Value);
            Assert.Equal(4.5, service.Current.FrothMaxSize);
            sliders[0].Value = 5.7;
            sliders[1].Value = 0;
            sliders[2].Value = 0;
            Assert.Equal(5.5, service.Current.FrothMaxSize);
            Assert.Equal(0, service.Current.FrothPopReach);
            Assert.Equal(0, service.Current.FrothCursorPush);
            Assert.Equal(2, rows.GetLogicalDescendants().OfType<TextBlock>().Count(t => t.Text == Loc.Get("super_opt_off")));
            sliders[1].Value = 137;
            Assert.Equal(140, service.Current.FrothPopReach);
        }
        finally
        {
            window?.Close(); CoreSettings.ServiceProvider = oldService;
            CoreEntitlement.HasPremiumProvider = oldPremium; SuperAccess.TryingProvider = oldTrying;
            service.SealForReset();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    /// <summary>WPF 7.4.5 BubblePopFeatureControl.xaml:312-387: Froth lit and both v2 motions owned, the gold box
    /// carries the Froth rows, then the Bubbles v2 heading and the motion picker. The proof render (1100 px wide)
    /// goes to C:/Projects/ccp-p9-proof/g3/ when C:/Projects exists.</summary>
    [Fact]
    public void BubblesV2RowsSitInTheGoldBoxUnderFroth() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldService = CoreSettings.ServiceProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldTrying = SuperAccess.TryingProvider;
        var oldGranted = ConditioningControlPanel.Avalonia.Platform.PrizeOwnership.IsGranted;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.TryingProvider = () => null;
            ConditioningControlPanel.Avalonia.Platform.PrizeOwnership.IsGranted = _ => true;
            SuperAccess.Set(SuperEffect.InnerBloom, true);
            var page = new BubblePopFeatureControl();
            window = new Window { Content = new ScrollViewer { Content = page }, Width = 1100, Height = 2000 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var box = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            var rows = SuperBodyRows.Of(box);
            var v2 = page.FindControl<Border>("V2Box")!;
            Assert.True(rows.IsVisible);
            Assert.True(v2.IsVisible);
            Assert.True(page.FindControl<Control>("MotionRow")!.IsVisible);
            Assert.Contains(v2, box.GetLogicalDescendants());   // inside the gold box, not the main card
            var body = Assert.IsAssignableFrom<Panel>(box.Body);
            Assert.True(body.Children.IndexOf(rows) < body.Children.IndexOf(v2));
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                window.Height = Math.Min(2000, page.Bounds.Height + 20);
                Dispatcher.UIThread.RunJobs();
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/g3");
                var size = new global::Avalonia.PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size, new global::Avalonia.Vector(96, 96));
                rtb.Render(window);
                rtb.Save("C:/Projects/ccp-p9-proof/g3/BubblePopFeatureControl-goldbox.png");
            }
        }
        finally
        {
            window?.Close(); CoreSettings.ServiceProvider = oldService;
            CoreEntitlement.HasPremiumProvider = oldPremium; SuperAccess.TryingProvider = oldTrying;
            ConditioningControlPanel.Avalonia.Platform.PrizeOwnership.IsGranted = oldGranted;
            service.SealForReset();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    [Fact]
    public void PanicReturnsFrothRowsToLockedState() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldService = CoreSettings.ServiceProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldTrying = SuperAccess.TryingProvider;
        var oldEnded = SuperPreview.EndedByPanic;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => false;
            SuperAccess.TryingProvider = () => SuperPreview.Trying;
            var page = new BubblePopFeatureControl();
            window = new Window { Content = page, Width = 800, Height = 800 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var rows = SuperBodyRows.Of(Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>()));
            Assert.True(rows.IsVisible);
            Assert.Equal(0.45, rows.Opacity);
            Assert.False(rows.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(rows));
            typeof(SuperPreview).GetField("_trying", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, SuperEffect.InnerBloom);
            typeof(SuperPreview).GetField("_startedTick", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, Environment.TickCount64);
            SuperAccess.RaiseChanged(SuperEffect.InnerBloom);
            Assert.True(rows.IsVisible);
            Assert.Equal(1, rows.Opacity);
            Assert.True(rows.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.Continue, KeyboardNavigation.GetTabNavigation(rows));
            PanicSurfaces.All.Single(s => s.Id == "super-preview").Stop(null);
            Assert.True(rows.IsVisible);
            Assert.Equal(0.45, rows.Opacity);
            Assert.False(rows.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(rows));
            Assert.True(SuperPreview.EndedByPanic);
        }
        finally
        {
            SuperPreview.End(false);
            typeof(SuperPreview).GetProperty(nameof(SuperPreview.EndedByPanic))!.SetValue(null, oldEnded);
            window?.Close(); CoreSettings.ServiceProvider = oldService;
            CoreEntitlement.HasPremiumProvider = oldPremium; SuperAccess.TryingProvider = oldTrying;
            service.SealForReset();
        }
    });

    [Fact]
    public void FrothRowsRelocalizeAndStopListeningWhenDetached() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var loc = LocalizationManager.Instance;
        var oldLanguage = loc.CurrentLanguage;
        var oldService = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            service.Current.FrothPopReach = 0;
            service.Current.FrothCursorPush = 0;
            loc.SetLanguage("en");
            var page = new BubblePopFeatureControl();
            window = new Window { Content = page, Width = 800, Height = 800 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var rows = SuperBodyRows.Of(Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>()));
            var row = rows.GetLogicalDescendants().OfType<Grid>().First();
            var title = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.Rows.RowLabel>(row.Children[0]);
            string englishTitle = title.Text!;
            string englishTip = Assert.IsType<string>(ToolTip.GetTip(row));
            loc.SetLanguage("de"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("super_froth_size"), title.Text);
            Assert.NotEqual(englishTitle, title.Text);
            Assert.Equal(Loc.Get("tooltip_super_froth_size"), ToolTip.GetTip(row));
            Assert.NotEqual(englishTip, ToolTip.GetTip(row));
            Assert.Equal(2, rows.GetLogicalDescendants().OfType<TextBlock>().Count(t => t.Text == Loc.Get("super_opt_off")));
            window.Content = null; Dispatcher.UIThread.RunJobs();
            string detachedTitle = title.Text!;
            loc.SetLanguage("en"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(detachedTitle, title.Text);
            window.Content = page; Dispatcher.UIThread.RunJobs();
            Assert.Equal(englishTitle, title.Text);
        }
        finally
        {
            window?.Close(); CoreSettings.ServiceProvider = oldService;
            service.SealForReset(); loc.SetLanguage(oldLanguage);
        }
    });


    [Fact]
    public void RowTestRestoresLanguage() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var loc = LocalizationManager.Instance;
        var language = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("de");
            FrothRowsFollowSwitchAndWriteClampedSettings();
            Assert.Equal("de", loc.CurrentLanguage);
        }
        finally { loc.SetLanguage(language); }
    });

    [Fact]
    public void PanicTestRestoresPanicState() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var ended = SuperPreview.EndedByPanic;
        var property = typeof(SuperPreview).GetProperty(nameof(SuperPreview.EndedByPanic))!;
        try
        {
            property.SetValue(null, false);
            PanicReturnsFrothRowsToLockedState();
            Assert.False(SuperPreview.EndedByPanic);
        }
        finally { property.SetValue(null, ended); }
    });

}
