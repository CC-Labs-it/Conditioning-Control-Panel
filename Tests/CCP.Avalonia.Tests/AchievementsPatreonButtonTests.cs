using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Every button on the achievements page against its WPF handler: "Visit Patreon" on the locked patron overlay
/// (WPF AchievementsTabView.xaml:65-67 -> MainWindow.Patreon.cs BtnVisitPatreon_Click), the filter chips
/// (AchievementFilterChip_Changed) and the help button (wired by the shell, MainShellWindow.HelpButtons).</summary>
public sealed class AchievementsPatreonButtonTests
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
    public Task VisitPatreonOpensTheCreatorPageThroughTheOneLauncher() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-ach-patreon-").FullName;
        Window? host = null;
        var oldShell = ExternalOpener.Shell;
        var previousLog = Serilog.Log.Logger;
        try
        {
            var view = new AchievementsTabView(new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json"))));
            host = new Window { Width = 1200, Height = 900, Content = view };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var button = view.FindControl<Button>("BtnVisitPatreon");
            Assert.NotNull(button);
            Assert.Equal(new Cursor(StandardCursorType.Hand).ToString(), button!.Cursor?.ToString());
            Assert.Equal("https://www.patreon.com/CodeBambi", AchievementsTabView.PatreonUrl);

            // The test process is a CCP_USERDATA_DIR sandbox, so the one launcher refuses the site and logs its host:
            // the press reached ExternalOpener with the Patreon link and never reached the shell.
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
            lock (sink.Hosts) Assert.Contains("www.patreon.com", sink.Hosts);
            Assert.Null(shellTarget);

            // Filter chips: radio-style, the active chip cannot be cleared (WPF AchievementFilterChip_Changed).
            var chips = view.FindControl<WrapPanel>("AchievementFilters")!.Children.OfType<ToggleButton>().ToArray();
            Assert.Equal(4, chips.Length);
            chips[2].IsChecked = true;
            Assert.Equal(AchievementsTabView.FilterLocked, view.Filter);
            Assert.Single(chips, c => c.IsChecked == true);
            chips[2].IsChecked = false;
            Assert.True(chips[2].IsChecked);
            Assert.Equal(AchievementsTabView.FilterLocked, view.Filter);

            // The help button carries WPF's Tag; the shell's HelpButtons map gives it its content.
            Assert.Equal("Achievements", view.FindControl<Button>("HelpBtnAchievements")!.Tag);
        }
        finally
        {
            Serilog.Log.Logger = previousLog;
            ExternalOpener.Shell = oldShell;
            host?.Close();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
