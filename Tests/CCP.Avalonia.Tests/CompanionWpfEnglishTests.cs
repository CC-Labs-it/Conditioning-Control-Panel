using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c19 (Companion): English this head shows through a loc key where WPF 7.4.5 shows a literal
/// reads WPF's text character for character. Stills go to CCP_TEST_EVIDENCE_DIR when it is set.</summary>
public sealed class CompanionWpfEnglishTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CCP.Core", "CCP.Core.csproj")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate repo root");
        return dir!.FullName;
    }

    private static string English(string key) =>
        (string?)JObject.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages", "en.json")))[key] ?? key;

    /// <summary>WPF MainWindow.Companion.cs:302 WakeBambiUp: <c>Giggle("Good morning~!")</c>.</summary>
    [Fact]
    public void WakeGreetingReadsAsWpf() => Assert.Equal("Good morning~!", English("companion_wake_greeting"));

    /// <summary>The tray wake line as the tube's bubble draws it (a still for the reviewer).</summary>
    [Fact]
    public Task WakeGreetingBubbleShowsWpfText() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settingsDir = Path.Combine(Path.GetTempPath(), "ccp-wake-greeting-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var service = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AvatarTubeDetached = false;
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            var greeting = English("companion_wake_greeting");
            tube.GigglePriority(greeting, playSound: false, aiGenerated: false);
            Dispatcher.UIThread.RunJobs();
            for (int i = 0; i < 100_000 && tube.TypewriterFrame is { } step; i++) step();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(greeting, tube.FindControl<TextBlock>("TxtSpeech")!.Text);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir && tube.BubbleWindow is { } bubble)
            {
                Directory.CreateDirectory(dir);
                for (int i = 0; i < 3; i++) { bubble.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                HeadlessRendering.RenderLiveTree(bubble);
                using var frame = bubble.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, "wake-greeting-bubble.png"));
            }
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
