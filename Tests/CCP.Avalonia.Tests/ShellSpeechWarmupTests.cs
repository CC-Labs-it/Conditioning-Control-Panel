using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ShellSpeechWarmupTests
{
    // WPF App.xaml.cs:3396-3416: the first Vosk load runs off the UI thread once the window is idle.
    [Fact]
    public Task OpenedWarmsSpeechOffTheUiThread() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var saved = CoreSpeech.IsAvailableProvider;
        var offUi = 0;
        CoreSpeech.IsAvailableProvider = () =>
        {
            if (!Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref offUi);
            return false;
        };
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var clock = Stopwatch.StartNew();
            while (Volatile.Read(ref offUi) == 0 && clock.ElapsedMilliseconds < 5000)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(20);
            }
            Assert.True(Volatile.Read(ref offUi) > 0);
        }
        finally
        {
            shell.RequestExit();
            for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
            CoreSpeech.IsAvailableProvider = saved;
        }
        // The idle refresh posted by the warm-up must not re-install the closed shell's handler.
        Assert.Null(X11PanicKey.PushToTalk);
    });
}
