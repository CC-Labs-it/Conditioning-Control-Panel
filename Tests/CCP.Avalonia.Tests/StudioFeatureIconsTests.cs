using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;
using IconVariant = FluentIcons.Common.IconVariant;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Fluent icons lane L2 (decision 2026-10-10): the Studio rack and the mini player draw
/// Fluent icons, chosen by Kind, where they used to draw emoji text.</summary>
public sealed class StudioFeatureIconsTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public Task RackRowsAndDetailHeaderDrawTheModuleIcon() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("studio");
            Dispatcher.UIThread.RunJobs();
            var rack = shell.StudioRack!;
            // The rows wear their neon signs instead (2026-12-24, StudioMenuTests); the detail header keeps the icon.
            // Every icon the rack and its hosted feature pages draw resolved to a Fluent icon, with no emoji fallback left.
            // The one there was, Flash's Hydra octopus (oracle table D4: "🐙 Hydra: keep"), went with the readable rows port
            // (lane R1 e328263a38, 2026-12-09): the Hydra row is now a rows:RowLabel with the Splits emblem, as WPF 7.4.5
            // FlashFeatureControl.xaml:207 draws it, so no IconGlyph carries it any more.
            Assert.Empty(rack.GetVisualDescendants().OfType<IconGlyph>().Where(g => g.IsFallback).Select(g => g.Emoji));

            rack.FocusRackEntry("mindwipe");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(IconKind.BrainCircuit, rack.FindControl<IconGlyph>("TxtDetailIcon")!.Kind);
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MiniPlayerTransportIsAPlayIconAndCloseIsNamed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var w = new MiniPlayerWindow();
        Assert.Equal(IconKind.Play, w.FindControl<IconGlyph>("IcoPlayPause")!.Kind);
        Assert.Same(w.FindControl<IconGlyph>("IcoPlayPause"), w.FindControl<Button>("BtnPlayPause")!.Content);
        var close = w.FindControl<Button>("BtnClose")!;
        Assert.Equal(IconKind.Dismiss, Assert.IsType<IconGlyph>(close.Content).Kind);
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(close)));
        return Task.CompletedTask;
    });
}
