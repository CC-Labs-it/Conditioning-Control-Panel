using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.Presets.cs:1800-1848: a recap that is not passive is always <c>ShowDialog</c>, the shell in
/// the tray included (its Owner is the loaded, hidden main window; WPF shows the dialog anyway, topmost for one frame,
/// then activated). On this head the hidden shell is swapped for a visible window by <c>ShowDialogSafe</c>, so the
/// recap is still a modal and still on screen, never a dialog hidden behind a hidden owner (audit c4 item 13).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class SessionSummaryTrayTests
{
    [Fact]
    public Task ARecapWithTheShellInTheTrayIsStillAModalOnScreen() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var wpf = WpfMotionParityTests.Wpf("MainWindow/MainWindow.Presets.cs");
        Assert.Contains("Owner = IsLoaded ? this : null,", wpf);
        Assert.Contains("dialog.ShowDialog();", wpf);

        var app = Application.Current!;
        var oldLifetime = app.ApplicationLifetime;
        var lifetimeField = typeof(Application).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => typeof(IApplicationLifetime).IsAssignableFrom(f.FieldType));
        using var desktop = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var shell = new MainShellWindow();
        var visible = new Window { Width = 200, Height = 120 };
        var opened = new List<SessionCompleteWindow>();
        using var hook = Window.WindowOpenedEvent.AddClassHandler<SessionCompleteWindow>((w, _) => opened.Add(w));
        try
        {
            lifetimeField.SetValue(app, desktop);
            desktop.MainWindow = shell;
            shell.Show();
            visible.Show();
            if (!desktop.Windows.Contains(visible))
            {
                // a lifetime that was never started does not track opened windows: list them as a running app has them
                var list = typeof(ClassicDesktopStyleApplicationLifetime).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Select(f => f.GetValue(desktop)).OfType<IList<Window>>().First();
                list.Add(shell); list.Add(visible);
            }
            Assert.Contains(visible, desktop.Windows);
            shell.Hide();                                                  // the panel sits in the tray

            shell.OnSessionLogReady(null, new SessionLogReadyEventArgs(new SessionLog { SessionName = "Tray Recap" }));
            Dispatcher.UIThread.RunJobs();
            var recap = Assert.Single(opened);
            Assert.True(recap.IsVisible);
            Assert.True(recap.IsDialog);                                   // modal, as WPF's ShowDialog
            Assert.Same(visible, recap.Owner);                             // never the hidden shell
            Assert.Null(shell._liveSessionRecap);                          // not the passive card
            Assert.True(recap.ShowActivated);
            Assert.False(recap.Topmost);                                   // the one-frame pulse is dropped once shown
            recap.Close();
        }
        finally
        {
            foreach (var r in opened) r.Close();
            visible.Close();
            shell.Close();
            lifetimeField.SetValue(app, oldLifetime);
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });
}
