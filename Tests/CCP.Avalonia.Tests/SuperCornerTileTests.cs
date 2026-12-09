using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The gold cut corner on dashboard tiles (WPF Controls/SuperCorner + FeatureCard/SplitFeatureCard.ApplySuper)
/// and the weekly try's hosted-only rule.</summary>
public sealed class SuperCornerTileTests
{
    private static void Isolated(bool premium, Action<SettingsService, Func<int>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var provider = CoreSettings.ServiceProvider;
        var hasPremium = CoreEntitlement.HasPremiumProvider;
        var denied = CoreEntitlement.ShowDeniedHandler;
        var trying = SuperAccess.TryingProvider;
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var hosted = SuperBox.HostedOnThisHead.ToArray();
        var ended = SuperPreview.EndedByPanic;
        var service = new SettingsService();
        int refusals = 0;
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            CoreEntitlement.ShowDeniedHandler = _ => refusals++;
            SuperAccess.TryingProvider = () => SuperPreview.Trying;
            body(service, () => refusals);
        }
        finally
        {
            SuperPreview.End(panic: false);
            typeof(SuperPreview).GetProperty(nameof(SuperPreview.EndedByPanic))!.SetValue(null, ended);
            SuperBox.HostedOnThisHead.Clear();
            SuperBox.HostedOnThisHead.UnionWith(hosted);
            SuperAccess.TryingProvider = trying;
            CoreEntitlement.ShowDeniedHandler = denied;
            CoreEntitlement.HasPremiumProvider = hasPremium;
            CoreSettings.ServiceProvider = provider;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            service.SealForReset();
        }
    });

    // On the dispatcher: the first touch runs SuperBox/SuperCorner's static brushes, which Avalonia 12 binds to that thread.
    [Fact]
    public void OnlyAHostedEffectGetsACorner() => AvaloniaTestDispatcher.Run(() =>
    {
        Assert.NotNull(SuperCorner.For("Scrawl", false, () => false));
        // Lane G7: Undertow is hosted where the Brain Drain blur carries frames (Windows), not on Linux.
        Assert.Equal(OperatingSystem.IsWindows(), SuperCorner.For("Undertow", true, () => false) != null);
        Assert.Null(SuperCorner.For(null, false, () => false));
        Assert.Null(SuperCorner.For("NotAnEffect", false, () => false));
    });

    /// <summary>WPF Controls/SuperCorner.cs:57-59, 162-167: the slip is dark glass with a 1 px gold edge, padding 10,8,
    /// shows after 350 ms and closes after 20 s.</summary>
    [Fact]
    public void TheCornerTipIsTheDarkGoldSlipForTwentySeconds() => AvaloniaTestDispatcher.Run(() =>
    {
        var corner = new SuperCorner(SuperEffect.Scrawl, bottomRight: false);
        Assert.Equal(350, ToolTip.GetShowDelay(corner));
        Assert.Equal(20000, global::ConditioningControlPanel.Avalonia.Controls.ToolTipLifetime.GetDuration(corner));
        var tip = Assert.IsType<ToolTip>(corner.BuildTip());
        Assert.Equal(new Thickness(10, 8, 10, 8), tip.Padding);
        Assert.Equal(new Thickness(1), tip.BorderThickness);
        Assert.Equal(global::Avalonia.Media.Color.FromArgb(0xF5, 0x1A, 0x1A, 0x2E),
            Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(tip.Background).Color);
        Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xFF, 0xCF, 0x6B),
            Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(tip.BorderBrush).Color);
    });

    /// <summary>The slip under the LIVE tooltip theme (Theme/Styles.xaml:104-121, the WPF MainWindow.xaml:22 twin): the
    /// slip's own glass, gold edge and padding win over the theme's pink defaults, and the theme's square corner is the
    /// one a WPF player sees (a shadowless tip sits in a non-layered popup, which draws CornerRadius as square).</summary>
    [Fact]
    public void TheCornerTipKeepsItsLookUnderTheLiveTooltipTheme() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = global::ConditioningControlPanel.Localization.LocalizationManager.Instance.CurrentLanguage;
        global::ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage("en");
        Window? w = null;
        try
        {
            var tip = Assert.IsType<ToolTip>(new SuperCorner(SuperEffect.Scrawl, bottomRight: false).BuildTip());
            tip.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            tip.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
            tip.Margin = new Thickness(20);
            w = new Window
            {
                Width = 320, Height = 200, Content = tip,
                Background = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(global::Avalonia.Media.Color.FromRgb(0x24, 0x20, 0x30)),
            };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            var chrome = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(tip).OfType<global::Avalonia.Controls.Border>().First();
            Assert.Equal(global::Avalonia.Media.Color.FromArgb(0xF5, 0x1A, 0x1A, 0x2E),
                Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(chrome.Background).Color);
            Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xFF, 0xCF, 0x6B),
                Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(chrome.BorderBrush).Color);
            Assert.Equal(new Thickness(1), chrome.BorderThickness);
            Assert.Equal(new Thickness(10, 8, 10, 8), chrome.Padding);
            Assert.Equal(new CornerRadius(0), chrome.CornerRadius);
            // The text wraps at 250; the slip adds its 10 + 10 padding and the 1 + 1 edge.
            Assert.True(chrome.Bounds.Width > 100 && chrome.Bounds.Width <= 272.5, $"the slip wraps at 250 + 22: {chrome.Bounds.Width}");
            if (Environment.GetEnvironmentVariable("CCP_Y27_PROOF") is { Length: > 0 } dir)
            {
                System.IO.Directory.CreateDirectory(dir);
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 200), new Vector(96, 96));
                rtb.Render(w);
                rtb.Save(System.IO.Path.Combine(dir, "corner-tip-live-theme.png"));
            }
        }
        finally
        {
            w?.Close();
            global::ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    [Fact]
    public void TheCornerIsTheCutTriangleOnly() => AvaloniaTestDispatcher.Run(() =>
    {
        var tl = new SuperCorner(SuperEffect.Scrawl, bottomRight: false);
        Assert.True(tl.HitTest(new Point(4, 4)));
        Assert.False(tl.HitTest(new Point(26, 26)));
        var br = new SuperCorner(SuperEffect.Creep, bottomRight: true);
        Assert.True(br.HitTest(new Point(26, 26)));
        Assert.False(br.HitTest(new Point(4, 4)));
    });

    [Fact]
    public void AFreeAccountSeesTheCornerLockedAndAPressRefuses() => Isolated(false, (service, refusals) =>
    {
        var corner = new SuperCorner(SuperEffect.Scrawl, bottomRight: false);
        var w = new Window { Content = new Grid { Children = { corner } }, Width = 200, Height = 200 };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(corner.IsVisible);
            Assert.False(corner.Lit);
            corner.Press();
            Assert.Equal(1, refusals());
            Assert.Empty(service.Current.SuperModes);
            CoreEntitlement.HasPremiumProvider = () => true;
            Assert.True(corner.Lit);
            corner.Press();
            Assert.False(corner.Lit);
            Assert.Equal(1, refusals());
        }
        finally { w.Close(); }
    });

    [Fact]
    public void TilesWearTheirCornersAndStepTheirMarksAside() => Isolated(true, (_, _) =>
    {
        var card = new FeatureCard { Super = "FlickerDeck" };
        Assert.NotNull(card.SuperCornerControl);
        Assert.Equal(SuperEffect.FlickerDeck, card.SuperCornerControl!.Kind);
        Assert.Equal(SuperCorner.Leg + 2, card.FindControl<StackPanel>("BadgeColumn")!.Margin.Left);
        card.Super = null;
        Assert.Null(card.SuperCornerControl);
        Assert.Equal(8, card.FindControl<StackPanel>("BadgeColumn")!.Margin.Left);

        var split = new SplitFeatureCard { SuperA = "Vortex", SuperB = "Creep" };
        Assert.Equal(SuperEffect.Vortex, split.CornerA!.Kind);
        Assert.True(split.CornerB!.BottomRight);
        Assert.Equal(SuperCorner.Leg + 2, split.FindControl<Border>("TitlePillA")!.Margin.Left);
        var drain = new SplitFeatureCard { SuperB = "Undertow" };
        if (OperatingSystem.IsWindows())
            Assert.Equal(SuperEffect.Undertow, drain.CornerB!.Kind);   // lane G7: the Brain Drain blur hosts it here
        else
        {
            Assert.Null(drain.CornerB);   // Linux: KWin's blur has no frames to cut, so no corner
            Assert.Equal(8, drain.FindControl<Border>("TitlePillB")!.Margin.Right);
        }
    });

    [Fact]
    public void TheWeeklyTryIsOnlyForAnEffectThisHeadHosts() => Isolated(false, (service, _) =>
    {
        var week = SuperPreview.ThisWeek;
        SuperBox.HostedOnThisHead.Remove(week);
        Assert.False(SuperPreview.CanTry(week));
        Assert.False(SuperPreview.TryStart(week));
        Assert.Equal(SuperPreviewRule.NeverUsed, service.Current.SuperPreviewUsedWeek);   // nothing spent
        SuperBox.HostedOnThisHead.Add(week);
        Assert.True(SuperPreview.CanTry(week));
        Assert.True(SuperPreview.TryStart(week));
        Assert.Equal(week, SuperPreview.Trying);
        PanicSurfaces.All.Single(s => s.Id == "super-preview").Stop(null);   // panic ends the try on every press
        Assert.Null(SuperPreview.Trying);
        Assert.True(SuperPreview.EndedByPanic);
    });
}
