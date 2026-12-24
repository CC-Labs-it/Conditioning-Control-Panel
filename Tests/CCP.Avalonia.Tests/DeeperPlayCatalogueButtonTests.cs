using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Member ask (tier 2, 2026-12-18): Play > Deeper carries a button to the web enhancements catalogue, so a
/// member no longer has to open the full layout to find it. It is the same door as the full layout's
/// BtnDeeperCatalogue: same link, same label, same tooltip, and it goes through the one launcher.
/// </summary>
public sealed class DeeperPlayCatalogueButtonTests
{
    private sealed class RefusedOpenSink : ILogEventSink
    {
        public readonly List<string> Hosts = new();
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.MessageTemplate.Text.Contains("Sandbox: refused to open", StringComparison.Ordinal)
                && logEvent.Properties.TryGetValue("Host", out var prop)
                && prop is ScalarValue { Value: string host })
                lock (Hosts) Hosts.Add(host);
        }
    }

    [Fact]
    public Task PlayViewOpensTheCataloguePageOnTheEnhancementsAndNeverTheBrowser() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        MainShellWindow? shell = null;
        var oldShell = ExternalOpener.Shell;
        var previousLog = Serilog.Log.Logger;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();

            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            Assert.True(shell.DeeperPlayOnly);
            Assert.True(tab.DeeperPlayView.IsVisible);

            // The button lives inside the play-only view and is shown there.
            var button = tab.BtnDeeperPlayCatalogue;
            Assert.Contains(button, tab.DeeperPlayView.GetVisualDescendants().OfType<Button>());
            Assert.True(button.IsEffectivelyVisible);
            Assert.True(button.IsEnabled);
            Assert.Equal(Loc.Get("nav_help_catalogue"), ToolTip.GetTip(button));
            Assert.Contains(button.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == Loc.Get("deeper_hub_catalogue_btn"));

            // The page opens inside CCP (owner 2026-12-24): nothing asks the one launcher for the website.
            string? shellTarget = null;
            ExternalOpener.Shell = t => { shellTarget = t; return true; };
            var sink = new RefusedOpenSink();
            using (var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger())
            {
                Serilog.Log.Logger = logger;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Serilog.Log.Logger = previousLog;
            }
            lock (sink.Hosts) Assert.Empty(sink.Hosts);
            Assert.Null(shellTarget);
            Assert.Equal("catalogue", shell.CurrentTab);
            Assert.Equal(ConditioningControlPanel.Services.CatalogueKind.Enhancements, shell.Named<CatalogueTabView>("CatalogueTab")!.Kind);
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();
            Assert.True(button.IsEffectivelyVisible);

            // The full layout keeps its own catalogue button; the play-view one leaves with the play view.
            shell.SetDeeperPlayOnly(false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(button.IsEffectivelyVisible);
            Assert.NotNull(tab.FindControl<Button>("BtnDeeperCatalogue"));
        }
        finally
        {
            Serilog.Log.Logger = previousLog;
            ExternalOpener.Shell = oldShell;
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        return Task.CompletedTask;
    });
}
