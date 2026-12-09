using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.TakeoverUi.cs:22-32 subscribes the speech engine's LevelChanged and PartialTranscript
/// for good, so the Takeover orb blooms and "I heard" fills on ANY capture (a wake word, a voice command, a lock
/// card), not only inside a spoken mantra prompt. LISTENING is painted in FxTheme.GlowColor (:103).</summary>
public sealed class TakeoverVoiceLevelTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public Task TheOrbFollowsACaptureThatIsNotAMantraPrompt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var (prevSpeech, prevMic) = (PulseMicSource.Speech, PulseMicSource.Mic);
        var mic = new LockCardVoiceTests.WavMicSource(Array.Empty<byte>());
        using var engine = new SpeechEngine(mic, new[] { Path.Combine(Path.GetTempPath(), "ccp-no-vosk-model") });
        PulseMicSource.Use(engine, mic);
        var resources = Application.Current!.Resources;
        var hadGlow = resources.TryGetValue("FxGlowColor", out var oldGlow);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();
            var tab = shell.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>().Single();
            var orb = tab.FindControl<TakeoverOrb>("TakeoverOrbFx")!;
            var energy = typeof(TakeoverOrb).GetField("_energy", Hidden)!;
            Assert.Equal(0f, (float)energy.GetValue(orb)!);

            // A level and a partial from the engine with no mantra prompt running (a voice command, a lock card).
            typeof(SpeechEngine).GetMethod("RaiseLevel", Hidden)!.Invoke(engine, new object[] { 0.2 });
            typeof(SpeechEngine).GetMethod("RaisePartial", Hidden)!.Invoke(engine, new object[] { "good girl" });
            Dispatcher.UIThread.RunJobs();
            Assert.True((float)energy.GetValue(orb)! > 0.5f, "the orb blooms off any capture's level");
            Assert.Equal("I heard: good girl", tab.FindControl<TextBlock>("TxtVoiceHeard")!.Text);
            Assert.Equal(1.0, Assert.IsType<ScaleTransform>(tab.FindControl<Border>("VoiceLevelFill")!.RenderTransform).ScaleX, 3);

            // LISTENING wears her glow from the mod palette (WPF FxTheme.GlowColor), not the accent.
            resources["FxGlowColor"] = Colors.Lime;
            shell.ShowVoicePrompt("say it");
            Assert.Equal(Colors.Lime, Assert.IsAssignableFrom<ISolidColorBrush>(tab.FindControl<TextBlock>("TxtTakeoverStatus")!.Foreground).Color);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            // A closed shell lets go of the engine.
            Assert.Null(typeof(SpeechEngine).GetField("LevelChanged", Hidden)!.GetValue(engine));
            if (hadGlow) resources["FxGlowColor"] = oldGlow; else resources.Remove("FxGlowColor");
            if (prevSpeech != null && prevMic != null) PulseMicSource.Use(prevSpeech, prevMic);
            else
            {
                CoreSpeech.IsAvailableProvider = null;
                CoreSpeech.HasCaptureDeviceProvider = null;
                CoreSpeech.ModelStatusProvider = null;
                CoreSpeech.EnumerateInputDevicesProvider = null;
            }
        }
        return Task.CompletedTask;
    });
}
