using System;
using System.IO;
using System.Linq;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Views.Windows;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Localization;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class TubeAvatarClickTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public Task DoubleClickOpensChatOrShowsMutedForTwoSeconds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        var oldProvider = CoreAi.IsAvailableProvider;
        var settings = CoreSettings.Current;
        var old = (settings.AiChatEnabled, settings.AvatarMuted);
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousEngine = property.GetValue(null);
        var dir = Directory.CreateTempSubdirectory("tube-click-isolation-");
        var sentinel = new AchievementEngine(new AchievementStore(Path.Combine(dir.FullName, "achievements.json")));
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, sentinel);
            property.SetValue(null, null);
            LocalizationManager.Instance.SetLanguage("en");
            settings.AiChatEnabled = true; settings.AvatarMuted = false;
            CoreAi.IsAvailableProvider = () => true;
            var clock = new Clock(); tube.SpeechClock = clock;
            tube.HandleAvatarClick(); clock.Now += TimeSpan.FromMilliseconds(200); tube.HandleAvatarClick();
            Assert.True(tube.FindControl<Border>("InputPanel")!.IsVisible);
            tube.FindControl<Border>("InputPanel")!.IsVisible = false;
            settings.AvatarMuted = true;
            Action? fire = null; TimeSpan delay = default;
            tube.SpeechDelayScheduler = (d, f) => { delay = d; fire = f; return () => { }; };
            clock.Now += TimeSpan.FromSeconds(1); tube.HandleAvatarClick();
            clock.Now += TimeSpan.FromMilliseconds(200); tube.HandleAvatarClick();
            Assert.False(tube.FindControl<Border>("InputPanel")!.IsVisible);
            Assert.Equal("MUTED 🔉", MutedText(tube));   // WPF Speech.cs:846, a grey run
            Assert.Equal(TimeSpan.FromSeconds(2), delay);
            Assert.True(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
            fire!(); Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        }
        finally
        {
            tube.Close();
            property.SetValue(null, previousEngine);
            CoreAi.IsAvailableProvider = oldProvider;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
            (settings.AiChatEnabled, settings.AvatarMuted) = old;
            dir.Delete(true);
        }
        Assert.Equal(0, sentinel.Progress.AvatarClickCount);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OnlyLeftPressesReachClickBehavior() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var dir = Directory.CreateTempSubdirectory("tube-pointer-");
        var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir.FullName, "achievements.json")));
        var settings = CoreSettings.Current;
        var old = (settings.AiChatEnabled, settings.AvatarMuted, CoreAi.IsAvailableProvider);
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, engine);
            settings.AiChatEnabled = true; settings.AvatarMuted = false;
            CoreAi.IsAvailableProvider = () => true;
            var clock = new Clock(); tube.SpeechClock = clock;
            var avatar = tube.FindControl<Border>("AvatarBorder")!;
            var pointer = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
            void Press(RawInputModifiers modifiers, PointerUpdateKind kind) => avatar.RaiseEvent(
                new PointerPressedEventArgs(avatar, pointer, tube, default, 0,
                    new PointerPointProperties(modifiers, kind), KeyModifiers.None));
            settings.AvatarMuted = true;
            Press(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            Press(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
            settings.AvatarMuted = false;
            Press(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
            Press(RawInputModifiers.LeftMouseButton | RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed);
            Assert.Equal(0, engine.Progress.AvatarClickCount);
            Assert.False(tube.FindControl<Border>("InputPanel")!.IsVisible);
            Press(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            Assert.Equal(1, engine.Progress.AvatarClickCount);
            clock.Now += TimeSpan.FromMilliseconds(200);
            Press(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            Assert.Equal(2, engine.Progress.AvatarClickCount);
            Assert.True(tube.FindControl<Border>("InputPanel")!.IsVisible);
        }
        finally
        {
            tube.Close(); property.SetValue(null, previous);
            (settings.AiChatEnabled, settings.AvatarMuted, CoreAi.IsAvailableProvider) = old;
            dir.Delete(true);
        }
        return Task.CompletedTask;
    });

    private static string MutedText(AvatarTubeWindow tube)
    {
        var text = tube.FindControl<TextBlock>("TxtSpeech")!;
        var run = Assert.IsType<global::Avalonia.Controls.Documents.Run>(Assert.Single(text.Inlines!));
        Assert.Equal(global::Avalonia.Media.Color.FromRgb(180, 180, 200), Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(run.Foreground).Color);
        return run.Text ?? "";
    }

    [Theory]
    [InlineData("en", "MUTED 🔉")]
    [InlineData("de", "STUMMGESCHALTET")]
    [InlineData("es", "SILENCIADO")]
    [InlineData("fr", "SON COUPÉ")]
    [InlineData("it", "AUDIO DISATTIVATO")]
    [InlineData("ja", "ミュート中")]
    [InlineData("ko", "음소거됨")]
    [InlineData("pt-BR", "SOM DESATIVADO")]
    [InlineData("ru", "ЗВУК ВЫКЛЮЧЕН")]
    [InlineData("zh-CN", "已静音")]
    public Task MutedIndicatorUsesSelectedLanguage(string language, string expected) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var loc = LocalizationManager.Instance;
        var oldLanguage = loc.CurrentLanguage;
        var muted = CoreSettings.Current.AvatarMuted;
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, null);
            loc.SetLanguage(language); CoreSettings.Current.AvatarMuted = true;
            var clock = new Clock(); tube.SpeechClock = clock;
            tube.HandleAvatarClick(); clock.Now += TimeSpan.FromMilliseconds(200); tube.HandleAvatarClick();
            Assert.Equal(expected, MutedText(tube));
        }
        finally
        {
            tube.Close(); property.SetValue(null, previous);
            CoreSettings.Current.AvatarMuted = muted; loc.SetLanguage(oldLanguage);
        }
        return Task.CompletedTask;
    });

    // WPF AvatarTubeWindow.ChatInput.cs:104-111, 189-213: AI off, a double-click says a trigger or a preset.
    [Fact]
    public Task DoubleClickSaysTriggerOrPresetAndPanicQuietSilencesIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var settings = CoreSettings.Current;
        var old = (settings.AiChatEnabled, settings.AvatarMuted, settings.TriggerModeEnabled, settings.CustomTriggers);
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, null);
            settings.AiChatEnabled = false; settings.AvatarMuted = false;
            settings.TriggerModeEnabled = true;
            settings.CustomTriggers = new System.Collections.Generic.List<string> { "test trigger" };
            var clock = new Clock(); tube.SpeechClock = clock;
            void DoubleClick() { clock.Now += TimeSpan.FromSeconds(2); tube.HandleAvatarClick(); clock.Now += TimeSpan.FromMilliseconds(200); tube.HandleAvatarClick(); }
            DoubleClick();
            Assert.Equal("test trigger", Assert.Single(tube.ChatHistory).Text);
            tube.PanicSilence();
            var count = tube.ChatHistory.Count;
            ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
            DoubleClick();
            Assert.Equal(count, tube.ChatHistory.Count);
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            settings.TriggerModeEnabled = false;
            DoubleClick();
            Assert.Equal(count + 1, tube.ChatHistory.Count);
            Assert.NotEqual("test trigger", tube.ChatHistory[^1].Text);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            tube.Close(); property.SetValue(null, previous);
            (settings.AiChatEnabled, settings.AvatarMuted, settings.TriggerModeEnabled, settings.CustomTriggers) = old;
        }
        return Task.CompletedTask;
    });

    // WPF GetRandomBambiPhrase (Speech.cs:2255): disabled built-ins never play, custom phrases do.
    [Fact]
    public void RandomBambiPhraseSkipsDisabledAndPlaysCustom()
    {
        var settings = CoreSettings.Current;
        var old = (settings.DisabledPhraseIds, settings.CustomCompanionPhrases);
        try
        {
            settings.DisabledPhraseIds = new System.Collections.Generic.HashSet<string>();
            foreach (var category in new[] { "Generic", "RandomFloating" })
                for (var i = 0; i < (CoreMods.GetPhrases(category)?.Length ?? 0); i++)
                    settings.DisabledPhraseIds.Add($"{category}:{i}");
            settings.CustomCompanionPhrases = new System.Collections.Generic.List<ConditioningControlPanel.Models.CustomCompanionPhrase>
                { new() { Category = "Generic", Text = "custom only", Enabled = true } };
            for (var i = 0; i < 20; i++) Assert.Equal("custom only", AvatarTubeWindow.RandomBambiPhrase());
        }
        finally { (settings.DisabledPhraseIds, settings.CustomCompanionPhrases) = old; }
    }

    [Fact]
    public Task ClickBounceSettlesAndPanicStopsIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var tube = new AvatarTubeWindow(null);
        var old = AvatarTubeWindow.TestLive;
        try
        {
            AvatarTubeWindow.TestLive = tube;
            tube.Show();
            tube.HandleAvatarClick();
            var host = tube.FindControl<Grid>("ClickBounceHost")!;
            var scale = Assert.IsType<ScaleTransform>(host.RenderTransform);
            tube.StepClickBounce(80);
            Assert.Equal(1.015, scale.ScaleX, 5);
            Assert.Equal(scale.ScaleX, scale.ScaleY);
            tube.PlayDoubleBounce();
            Assert.NotNull(tube.FindControl<Grid>("AvatarBounceHost")!.RenderTransform);
            tube.StepClickBounce(300);
            Assert.Null(host.RenderTransform);
            tube.HandleAvatarClick();
            Assert.NotNull(host.RenderTransform);
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(null);
            Assert.Null(host.RenderTransform);
            tube.StepClickBounce(80);
            Assert.Null(host.RenderTransform);
        }
        finally { AvatarTubeWindow.TestLive = old; tube.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ClickBouncesDuringPanicQuietAndPanicStillStopsIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var tube = new AvatarTubeWindow(null);
        var old = AvatarTubeWindow.TestLive;
        try
        {
            AvatarTubeWindow.TestLive = tube;
            tube.Show();
            ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
            Assert.True(ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced());
            tube.HandleAvatarClick();
            var host = tube.FindControl<Grid>("ClickBounceHost")!;
            var scale = Assert.IsType<ScaleTransform>(host.RenderTransform);
            tube.StepClickBounce(80);
            Assert.Equal(1.015, scale.ScaleX, 5);
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(null);
            Assert.Null(host.RenderTransform);
            tube.StepClickBounce(80);
            Assert.Null(host.RenderTransform);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            AvatarTubeWindow.TestLive = old;
            tube.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TwentyClicksReachAchievementEngine() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var old = property.GetValue(null);
        var dir = Directory.CreateTempSubdirectory("tube-click-");
        var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir.FullName, "achievements.json")));
        property.SetValue(null, engine);
        var tube = new AvatarTubeWindow(null);
        try
        {
            for (var i = 0; i < 20; i++) tube.HandleAvatarClick();
            Assert.True(engine.Progress.IsUnlocked("neon_obsession"));
        }
        finally { tube.Close(); property.SetValue(null, old); dir.Delete(true); }
        return Task.CompletedTask;
    });

    private sealed class ZeroRandom : Random { public override int Next(int maxValue) => 0; }

    // The headless tube is off screen, so the line lands in the chat log but not the bubble.
    private static int ClickAndCountCollapse(AvatarTubeWindow tube, Clock clock, int clicks, string line = "BAMBI CUM AND COLLAPSE")
    {
        for (var i = 0; i < clicks; i++) { clock.Now += TimeSpan.FromSeconds(1); tube.HandleAvatarClick(); }
        return tube.ChatHistory.Count(m => m.Text == line);
    }

    private static readonly PropertyInfo ModsProperty = typeof(AvApp).GetProperty(nameof(AvApp.Mods), BindingFlags.Static | BindingFlags.NonPublic)!;

    // Row B261: on CCP Default the fifty-click bubble carries CCP Default's own line, never the Bambi name.
    [Fact]
    public Task FiftyClicksOnCcpDefaultNeverShowTheBambiLine() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var oldMods = ModsProperty.GetValue(null);
        var settings = CoreSettings.Current;
        var old = (settings.AiChatEnabled, settings.AvatarMuted);
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, null);
            var mods = new ModService();
            Assert.Equal(ConditioningControlPanel.Models.BuiltInMods.CCPDefaultId, mods.ActiveModId);
            ModsProperty.SetValue(null, mods);
            settings.AiChatEnabled = false; settings.AvatarMuted = false;
            var clock = new Clock(); tube.SpeechClock = clock;
            var line = ConditioningControlPanel.Models.BuiltInMods.CCPDefault.Triggers!.CumAndCollapse!;
            Assert.Equal(1, ClickAndCountCollapse(tube, clock, 50, line));
            Assert.DoesNotContain(tube.ChatHistory, m => m.Text?.Contains("BAMBI", StringComparison.OrdinalIgnoreCase) == true);
        }
        finally
        {
            tube.Close(); property.SetValue(null, previous); ModsProperty.SetValue(null, oldMods);
            (settings.AiChatEnabled, settings.AvatarMuted) = old;
        }
        return Task.CompletedTask;
    });

    // WPF AvatarTubeWindow.ChatInput.cs:59-69, Speech.cs:2635-2665. Row B261: the line is the active mod's, so this
    // test wears Bambi Sleep, which keeps its own line.
    [Fact]
    public Task FiftyClicksInAMinuteFireCollapseOnceAndPanicQuietSilencesIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var oldMods = ModsProperty.GetValue(null);
        var settings = CoreSettings.Current;
        var old = (settings.AiChatEnabled, settings.AvatarMuted);
        var tube = new AvatarTubeWindow(null);
        var mods = new ModService();
        try
        {
            property.SetValue(null, null);
            mods.ActivateMod(ConditioningControlPanel.Models.BuiltInMods.BambiSleepId);
            ModsProperty.SetValue(null, mods);
            settings.AiChatEnabled = false; settings.AvatarMuted = false;
            var clock = new Clock(); tube.SpeechClock = clock;
            ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
            Assert.Equal(0, ClickAndCountCollapse(tube, clock, 50));
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            Assert.Equal(0, ClickAndCountCollapse(tube, clock, 49));
            Assert.Equal(1, ClickAndCountCollapse(tube, clock, 1));
            Assert.Equal(1, ClickAndCountCollapse(tube, clock, 49));
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            tube.Close(); property.SetValue(null, previous);
            ModsProperty.SetValue(null, oldMods);
            mods.ActivateMod(ConditioningControlPanel.Models.BuiltInMods.CCPDefaultId);
            (settings.AiChatEnabled, settings.AvatarMuted) = old;
        }
        return Task.CompletedTask;
    });

    // WPF AvatarTubeWindow.ChatInput.cs:81-85, Speech.cs:2611-2630.
    [Fact]
    public Task WinningRollPlaysAvatarPop() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var property = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = property.GetValue(null);
        var oldProvider = CoreAudio.PlayOneShotProvider;
        var tags = new System.Collections.Generic.List<string>();
        var tube = new AvatarTubeWindow(null);
        try
        {
            property.SetValue(null, null);
            typeof(AvatarTubeWindow).GetField("_random", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(tube, new ZeroRandom());
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => tags.Add(tag);
            tube.HandleAvatarClick();
            Assert.Contains("avatar-pop", tags);
        }
        finally { CoreAudio.PlayOneShotProvider = oldProvider; tube.Close(); property.SetValue(null, previous); }
        return Task.CompletedTask;
    });
}
