using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using BindingFlags = System.Reflection.BindingFlags;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The tube's right-click menu (WPF AvatarTubeWindow.ChatInput.cs:867-1538): every item acts
/// through the shell, so what it starts panic stops; resize/dismiss, the input-panel close rule and the
/// close-time cleanup (no voice, no singleton hook left behind).</summary>
public sealed class TubeQuickMenuTests
{
    [Theory]
    [InlineData("MenuRed")]
    [InlineData("MenuGreen")]
    [InlineData("MenuPatreon")]
    [InlineData("MenuLocked")]
    public async Task SharedMenuBrushesCanCrossTheWorkerAndRenderThreads(string field)
    {
        var brush = await Task.Run(() => typeof(AvatarTubeWindow).GetField(field,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null));
        // A cached brush may be initialized by a pure tube helper on any thread.
        var colour = Assert.IsAssignableFrom<global::Avalonia.Media.IImmutableSolidColorBrush>(brush);
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var host = new Window { Width = 100, Height = 100,
                Content = new TextBlock { Text = "menu", Foreground = colour } };
            try
            {
                host.Show();
                using var frame = host.CaptureRenderedFrame();
                Assert.NotNull(frame);
            }
            finally { host.Close(); }
            return Task.CompletedTask;
        });
    }

    private static void Click(AvatarTubeWindow tube, string name) =>
        tube.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static string? HeaderKey(AvatarTubeWindow tube, string name) =>
        (tube.FindControl<MenuItem>(name)!.Header as IconLabel)?.Key;

    private static Task WithShell(Action<MainShellWindow, AvatarTubeWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.AvatarEnabled, s.AvatarMuted, s.SubAudioMuted, s.TriggerModeEnabled, s.AutonomyModeEnabled,
            s.AutonomyConsentGiven, s.AvatarTubeDetached, s.AvatarTubeScale, s.FlashEnabled, s.PanicKeyEnabled, s.PanicKey, s.AutonomyResumeOnStartup);
        s.AvatarEnabled = true; s.AvatarTubeDetached = false; s.AvatarTubeScale = 1.0;
        s.AutonomyModeEnabled = s.AutonomyConsentGiven = false; s.AutonomyResumeOnStartup = false;
        s.PanicKeyEnabled = true; s.PanicKey = "F8";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            Assert.NotNull(shell.Tube);
            body(shell, shell.Tube!);
        }
        finally
        {
            shell.Autonomy.Stop();
            LockdownService.Current?.Dispose();
            LockdownService.Current = null;
            CoreEntitlement.HasPremiumProvider = null;
            CoreEntitlement.IsFreeTodayProvider = null;
            CoreEngine.Stop();
            CoreEngine.StoppedHook = null;
            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            (s.AvatarEnabled, s.AvatarMuted, s.SubAudioMuted, s.TriggerModeEnabled, s.AutonomyModeEnabled,
                s.AutonomyConsentGiven, s.AvatarTubeDetached, s.AvatarTubeScale, s.FlashEnabled, s.PanicKeyEnabled, s.PanicKey, s.AutonomyResumeOnStartup) = saved;
        }
        return Task.CompletedTask;
    });

    private sealed class EmoteHandler : HttpMessageHandler
    {
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/remote/emote", StringComparison.Ordinal)) Body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":\"ABCDEF\"}") };
        }
    }

    [Fact]
    public Task RemotePresetsReplaceControlsAndSendThroughRelay() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChatThresholdLinksTests.Setup();
        var tube = new AvatarTubeWindow(null);
        var old = RemoteControlTabView.Relay;
        var handler = new EmoteHandler();
        using var relay = new RemoteRelay(() => null, () => "test-user", "test", (_, _) => null, _ => { }, handler) { AutoPoll = false };
        var preset = CoreSettings.Current.RemoteEmotePresets[0];
        var (text, icon) = (preset.Text, preset.Icon);
        try
        {
            RemoteControlTabView.Relay = new Lazy<RemoteRelay>(() => relay);
            _ = RemoteControlTabView.Relay.Value;
            Assert.Equal("ABCDEF", await relay.StartAsync("light"));   // a reply belongs to a session that was really opened
            typeof(RemoteRelay).GetProperty(nameof(RemoteRelay.ControllerConnected))!.SetValue(relay, true);
            preset.Text = "Hello controller"; preset.Icon = "★";
            tube.UpdateQuickMenuState();
            foreach (var name in new[] { "MenuItemEngine", "MenuItemTriggerMode", "MenuItemBambiTakeover", "MenuItemPersonality", "MenuItemMute" })
                Assert.False(tube.FindControl<MenuItem>(name)!.IsVisible);
            for (var i = 1; i <= 5; i++) Assert.True(tube.FindControl<MenuItem>($"MenuItemEmote{i}")!.IsVisible);
            Assert.Equal("★  Hello controller", tube.FindControl<MenuItem>("MenuItemEmote1")!.Header);
            preset.Text = "  ";
            Click(tube, "MenuItemEmote1");
            Assert.Null(handler.Body);
            Assert.False(relay.IsWithinDebounceWindow);
            preset.Text = "Hello controller";
            Click(tube, "MenuItemEmote1");
            for (var i = 0; handler.Body == null && i < 200; i++) await Task.Delay(10);
            Assert.NotNull(handler.Body);
            var body = Newtonsoft.Json.Linq.JObject.Parse(handler.Body!);
            Assert.Equal("Hello controller", (string?)body["text"]);
            Assert.Equal("★", (string?)body["icon"]);
            Assert.Equal("preset", (string?)body["kind"]);
            typeof(RemoteRelay).GetProperty(nameof(RemoteRelay.ControllerConnected))!.SetValue(relay, false);
            tube.UpdateQuickMenuState();
            Assert.True(tube.FindControl<MenuItem>("MenuItemEngine")!.IsVisible);
            for (var i = 1; i <= 5; i++) Assert.False(tube.FindControl<MenuItem>($"MenuItemEmote{i}")!.IsVisible);
        }
        finally
        {
            (preset.Text, preset.Icon) = (text, icon);
            await relay.StopAsync();
            RemoteControlTabView.Relay = old;
            tube.Close();
        }
    });

    [Fact]
    public void SharedMenuBrushesCanBeUsedAcrossThreads()
    {
        // Static tube helpers can initialize the window type on a worker before the UI opens it.
        foreach (var name in new[] { "MenuRed", "MenuGreen", "MenuPatreon", "MenuLocked" })
        {
            var field = typeof(AvatarTubeWindow).GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            Assert.IsType<global::Avalonia.Media.Immutable.ImmutableSolidColorBrush>(field.GetValue(null));
        }
    }

    [Fact]
    public Task EngineItemStartsAndPanicStopsWhatItStarted() => WithShell((shell, tube) =>
    {
        CoreSettings.Current.FlashEnabled = true;
        Click(tube, "MenuItemEngine");
        Assert.True(CoreEngine.IsRunning);
        tube.UpdateQuickMenuState();
        Assert.Equal("menu_stop_engine", HeaderKey(tube, "MenuItemEngine"));

        // #479: under Lockdown the tube's Stop is refused and counted as the main Stop's escape.
        var ld = LockdownService.Current = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        var escapes = 0;
        ld.EscapeAttempted += _ => escapes++;
        tube.UpdateQuickMenuState();
        Assert.False(tube.FindControl<MenuItem>("MenuItemEngine")!.IsEnabled);
        tube.OnMenuEngine();
        Assert.True(CoreEngine.IsRunning);
        Assert.Equal(1, escapes);
        ld.Deactivate();

        // Safety: panic stops the engine the tube started.
        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.False(CoreEngine.IsRunning);

        Click(tube, "MenuItemEngine");
        Assert.True(CoreEngine.IsRunning);
        Click(tube, "MenuItemEngine");
        Assert.False(CoreEngine.IsRunning);
    });

    [Fact]
    public Task TakeoverItemNeedsEntitlementHoldsUnderLockdownAndPanicStopsIt() => WithShell((shell, tube) =>
    {
        var s = CoreSettings.Current;
        CoreEntitlement.HasPremiumProvider = () => false;
        CoreEntitlement.IsFreeTodayProvider = _ => false;   // not the ? box's free day either
        tube.UpdateQuickMenuState();
        Assert.Equal("menu_takeover_locked_format", HeaderKey(tube, "MenuItemBambiTakeover"));
        tube.OnMenuTakeover();
        Assert.False(s.AutonomyModeEnabled);

        CoreEntitlement.HasPremiumProvider = () => true;
        Click(tube, "MenuItemBambiTakeover");
        Assert.True(s.AutonomyConsentGiven);   // choosing it from her menu is the consent
        Assert.True(s.AutonomyModeEnabled);
        Assert.True(shell.Autonomy.IsEnabled);

        var ld = LockdownService.Current = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        tube.OnMenuTakeover();   // #514
        Assert.True(shell.Autonomy.IsEnabled);
        ld.Deactivate();

        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.Autonomy.IsEnabled);

        tube.OnMenuTakeover();   // the saved switch was on: this click turns it off
        Assert.False(s.AutonomyModeEnabled);
    });

    [Fact]
    public Task TogglesFlipTheirSettingsAndHeaders() => WithShell((_, tube) =>
    {
        var s = CoreSettings.Current;
        (s.AvatarMuted, s.SubAudioMuted, s.TriggerModeEnabled) = (false, false, false);
        Click(tube, "MenuItemMute");
        Click(tube, "MenuItemMuteWhispers");
        Click(tube, "MenuItemTriggerMode");
        Assert.True(s.AvatarMuted && s.SubAudioMuted && s.TriggerModeEnabled);
        Assert.Equal("menu_mute_avatar_on", HeaderKey(tube, "MenuItemMute"));
        Assert.Equal("menu_mute_whispers_on", HeaderKey(tube, "MenuItemMuteWhispers"));
        Assert.Equal("menu_trigger_mode_on", HeaderKey(tube, "MenuItemTriggerMode"));
        Click(tube, "MenuItemMute");
        Assert.False(s.AvatarMuted);
        Assert.True(tube.FindControl<MenuItem>("MenuItemPauseBrowser")!.IsVisible);
    });

    [Fact]
    public Task FreeTubeShrinksGrowsSavesAndAttachResets() => WithShell((shell, tube) =>
    {
        Assert.False(tube.FindControl<MenuItem>("MenuItemShrink")!.IsVisible);
        var baseWidth = tube.Width;
        tube.Detach();
        Assert.True(tube.FindControl<MenuItem>("MenuItemShrink")!.IsVisible);
        Click(tube, "MenuItemShrink");
        Click(tube, "MenuItemShrink");
        Click(tube, "MenuItemShrink");   // already at the floor
        Assert.Equal(0.5, tube.CurrentScale);
        Assert.Equal(baseWidth * 0.5, tube.Width, 3);
        Assert.Equal(0.5, CoreSettings.Current.AvatarTubeScale);
        Assert.False(tube.FindControl<MenuItem>("MenuItemShrink")!.IsEnabled);
        Assert.Equal("menu_shrink_min", HeaderKey(tube, "MenuItemShrink"));
        for (var i = 0; i < 5; i++) Click(tube, "MenuItemGrow");
        Assert.Equal(1.5, tube.CurrentScale);
        Assert.Equal("menu_grow_max", HeaderKey(tube, "MenuItemGrow"));

        tube.Attach();   // WPF resets her to the base size, unsaved
        Assert.Equal(1.0, tube.CurrentScale);
        Assert.Equal(baseWidth, tube.Width, 3);
        Assert.Equal(1.5, CoreSettings.Current.AvatarTubeScale);
        Assert.False(tube.FindControl<MenuItem>("MenuItemGrow")!.IsVisible);
    });

    [Fact]
    public Task DismissSavesHidesAndReattaches() => WithShell((shell, tube) =>
    {
        tube.Detach();
        Click(tube, "MenuItemDismiss");
        Dispatcher.UIThread.RunJobs();
        Assert.False(CoreSettings.Current.AvatarEnabled);
        Assert.False(tube.IsDetached);
        Assert.False(tube.IsVisible);
    });

    [Fact]
    public Task MuteWhispersRepaintsTheWorkshopMuteBox() => WithShell((shell, tube) =>
    {
        // WPF ChatInput.cs:1375-1380 SyncWhispersUI: the Workshop box follows the menu, and the
        // repaint never writes the setting back.
        var s = CoreSettings.Current;
        s.SubAudioMuted = false;
        var cell = shell.RoomView()!.WorkshopParts!.Behavior;
        cell.SyncFromSettings();
        var box = cell.FindControl<CheckBox>("ChkMuteWhispersCompanion")!;
        Assert.False(box.IsChecked);
        Click(tube, "MenuItemMuteWhispers");
        Assert.True(s.SubAudioMuted);
        Assert.True(box.IsChecked);
        Click(tube, "MenuItemMuteWhispers");
        Assert.False(s.SubAudioMuted);
        Assert.False(box.IsChecked);
    });

    [Fact]
    public Task DismissReReadsTheWholeCompanionRoom() => WithShell((shell, tube) =>
    {
        // WPF ChatInput.cs:434-438 SyncCompanionRoom = CompanionRoomRuntimeVm.Sync: every zone re-reads,
        // so the engine room's daily-limit line follows a value written behind its back.
        var prompt = CoreSettings.Current.CompanionPrompt!;
        var limit = prompt.DailyRequestLimit;
        try
        {
            var engine = (ConditioningControlPanel.Avalonia.Views.Controls.Companion.EngineRoomVm)shell.RoomView()!
                .FindControl<ConditioningControlPanel.Avalonia.Views.Controls.Companion.EngineRoomDrawer>("EngineZone")!.DataContext!;
            prompt.DailyRequestLimit = 0;
            engine.Sync();
            var before = engine.DailyLimitLabel;
            prompt.DailyRequestLimit = 4321;
            Click(tube, "MenuItemDismiss");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(before, engine.DailyLimitLabel);
            Assert.Contains("4321", engine.DailyLimitLabel);
        }
        finally { prompt.DailyRequestLimit = limit; }
    });

    [Fact]
    public Task PressOutsideTheInputPanelClosesIt() => WithShell((_, tube) =>
    {
        var panel = tube.FindControl<Border>("InputPanel")!;
        tube.OpenChatInput();
        Dispatcher.UIThread.RunJobs();
        Assert.True(panel.IsVisible);
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        PointerPressedEventArgs Press(Visual source) => new(source, pointer, tube, default, 0,
            new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None);
        tube.FindControl<TextBox>("TxtUserInput")!.RaiseEvent(Press(tube.FindControl<TextBox>("TxtUserInput")!));
        Assert.True(panel.IsVisible);
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        avatar.RaiseEvent(Press(avatar));   // WPF ImgAvatar_MouseRightButtonDown
        Assert.False(panel.IsVisible);
    });

    /// <summary>With the panel over nearly the whole screen the bubble is a narrow column: a long answer wraps inside its
    /// button and no button is cut at the bubble's edge.</summary>
    [Theory]
    [InlineData(120)]
    [InlineData(340)]
    public Task AnswerButtonsStayInsideTheBubble(double width) => WithShell((shell, tube) =>
    {
        var bubble = tube.FindControl<Border>("SpeechBubble")!;
        ConditioningControlPanel.Services.Companion.Asks.AskChoice Choice(string id, string label, ConditioningControlPanel.Services.Companion.Asks.AskTone tone) =>
            new(id, label, tone, ConditioningControlPanel.Services.Companion.Asks.AskAction.Loved);
        tube.ShowAskCard(new ConditioningControlPanel.Services.Companion.Asks.AskCard(
            ConditioningControlPanel.Services.Companion.Asks.AskKind.Feedback, "you look like you need a session. which one?",
            new[]
            {
                Choice("b", "Look, Don't Touch", ConditioningControlPanel.Services.Companion.Asks.AskTone.Yes),
                Choice("c", "Something else...", ConditioningControlPanel.Services.Companion.Asks.AskTone.Yes),
                Choice("d", "Not now", ConditioningControlPanel.Services.Companion.Asks.AskTone.No),
            }, DateTime.UtcNow));
        bubble.MaxWidth = width;   // a new line resets it
        Dispatcher.UIThread.RunJobs();
        while (tube.TypewriterFrame is { } type) type();   // the whole question: every letter can widen the bubble
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        var buttons = tube.FindControl<WrapPanel>("AskButtons")!;
        Assert.True(buttons.IsVisible);
        var window = tube.BubbleWindow!;
        if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"answers-{width}.png"));
        }
        Assert.True(bubble.Bounds.Width <= width + 1);
        foreach (var chip in buttons.Children.OfType<Border>())
        {
            var text = ((ConditioningControlPanel.Avalonia.Controls.IconLabel)chip.Child!).Label;
            var right = text.TranslatePoint(new Point(text.TextLayout.WidthIncludingTrailingWhitespace, 0), buttons)!.Value.X;
            Assert.True(right <= chip.Bounds.Right - 5, $"'{text.Text}' ends at {right}, its button at {chip.Bounds.Right}");
            Assert.True(chip.Bounds.Right <= buttons.Bounds.Width + 0.5, $"'{text.Text}' button ends at {chip.Bounds.Right} of {buttons.Bounds.Width}");
            Assert.True(text.TextLayout.Height <= chip.Bounds.Height - 8, $"'{text.Text}' is cut at the bottom");
            if (width > 300) Assert.Single(text.TextLayout.TextLines);
            foreach (var line in text.TextLayout.TextLines.SkipLast(1))   // between words, never inside one
                Assert.True(char.IsWhiteSpace(text.Text![line.FirstTextSourceIndex + line.Length - 1]), $"'{text.Text}' breaks inside a word");
        }
    });

    [Fact]
    public Task ClosingTheTubeStopsHerVoice() => WithShell((shell, tube) =>
    {
        var s = CoreSettings.Current;
        var (volume, voMuted) = (s.MasterVolume, s.CompanionVoiceLinesMuted);
        var provider = CoreAudio.PlayStoppableProvider;
        var clip = Path.GetTempFileName();
        var live = 0;
        try
        {
            s.MasterVolume = 80; s.AvatarMuted = false; s.CompanionVoiceLinesMuted = false;
            CoreAudio.PlayStoppableProvider = (_, _, _, _, _) => { live++; return () => live--; };
            int Hooks() => (typeof(ConditioningControlPanel.Services.Companion.Asks.CompanionAskService)
                .GetField("CardChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance) as Delegate)?.GetInvocationList().Length ?? 0;
            var hooksBefore = Hooks();
            tube.ShowAskCard(new ConditioningControlPanel.Services.Companion.Asks.AskCard(
                ConditioningControlPanel.Services.Companion.Asks.AskKind.Feedback, "ok?",
                new[] { new ConditioningControlPanel.Services.Companion.Asks.AskChoice("y", "Yes",
                    ConditioningControlPanel.Services.Companion.Asks.AskTone.Yes,
                    ConditioningControlPanel.Services.Companion.Asks.AskAction.Loved) }, DateTime.UtcNow));
            Assert.Equal(hooksBefore + 1, Hooks());
            tube.GigglePriority("hi", phraseAudioPath: clip, barkVoice: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, live);
            tube.Close();   // WPF OnClosed (Windowing.cs:1517) StopVoiceLineAudio
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, live);
            Assert.Equal(hooksBefore, Hooks());   // the singleton no longer holds the closed tube
        }
        finally
        {
            CoreAudio.PlayStoppableProvider = provider;
            (s.MasterVolume, s.CompanionVoiceLinesMuted) = (volume, voMuted);
            File.Delete(clip);
        }
    });
}
