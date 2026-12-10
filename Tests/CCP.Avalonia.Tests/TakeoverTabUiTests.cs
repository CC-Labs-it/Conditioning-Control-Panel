using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>rows-takeover-ui: the Takeover tab's WPF pieces this head was missing, driven from the
/// shell the way a user reaches them - open the tab, read the copy, click the buttons.</summary>
public sealed class TakeoverTabUiTests
{
    private sealed class ChantVoice : MindWipePlayer.IVoice
    {
        internal double Level;
        internal volatile bool Disposed;
        public double Volume { set => Level = value; }
        public void Dispose() => Disposed = true;
    }

    [Fact]   // WPF MainWindow.Autonomy.cs:354-360: the wallpaper folder refusal, word for word on Windows
    public void PersonalFolderRefusalReadsAsWpfOnWindows()
    {
        var nl = Environment.NewLine;
        Assert.Equal("That folder is one of Windows' own - your Desktop, Documents, Pictures, Downloads, " +
                     "your user folder or a whole drive." + nl + nl +
                     "Every image sitting in it would become a wallpaper she can put on your screen, so pick a folder " +
                     "you filled with wallpapers on purpose instead.",
            ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView.PersonalFolderRefusal(windows: true));
        Assert.DoesNotContain("Windows", ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView.PersonalFolderRefusal(windows: false));
    }

    [Fact]
    public Task WatchdogSilencesChantBeforeLoopLockAndKeepsOptIn() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        // The shared dispatcher is enough: no window or audio device is needed.
        var chant = global::ConditioningControlPanel.Avalonia.App.MantraChant;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var loop = typeof(MantraChantHost).GetField("_loop", flags)!.GetValue(chant)!;
        var gate = loop.GetType().GetField("_gate", flags)!.GetValue(loop)!;
        var old = CoreSettings.Current.MantraChantEnabled;
        var voice = new ChantVoice();
        var oldAudio = LibVlcAudio.Instance; var oldStop = CoreMindWipe.StopProvider; var mindWipes = 0;
        Task? teardown = null;
        try
        {
            CoreSettings.Current.MantraChantEnabled = true;
            LibVlcAudio.Instance = new LibVlcAudio(_ => ""); CoreMindWipe.StopProvider = () => System.Threading.Interlocked.Increment(ref mindWipes);
            typeof(MantraChantHost).GetField("_voice", flags)!.SetValue(chant, voice);
            lock (gate)
            {
                teardown = Task.Run(PanicWatchdog.Teardown);
                Assert.True(System.Threading.SpinWait.SpinUntil(() => voice.Disposed, TimeSpan.FromSeconds(2)), "audio stops while the UI owns the loop lock");
                teardown.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.True(teardown.IsCompletedSuccessfully);
                Assert.Equal(1, mindWipes);
                Assert.Equal(1L, typeof(LibVlcAudio).GetField("_duckGeneration", flags)!.GetValue(LibVlcAudio.Instance));
                Assert.False(chant.IsRunning);
            }
            Assert.True(CoreSettings.Current.MantraChantEnabled);
        }
        finally { teardown?.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); chant.Stop(); LibVlcAudio.Instance = oldAudio; CoreMindWipe.StopProvider = oldStop; CoreSettings.Current.MantraChantEnabled = old; ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ChantControlsMinimizeRestoreAndPanicFollowSettings() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .With(new global::Avalonia.Media.FontManagerOptions {
                    DefaultFamilyName = global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter,
                    FontFamilyMappings = new System.Collections.Generic.Dictionary<string, global::Avalonia.Media.FontFamily> {
                        ["Segoe UI"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter),
                        ["Segoe UI Black"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter) } })
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.MantraChantEnabled, s.MantraChantVolume, s.MantraChantGapSeconds, s.MasterVolume);
        var old = (CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, LibVlcAudio.Instance);
        var id = "chant-" + Guid.NewGuid().ToString("N");
        var root = Path.Combine(Path.GetTempPath(), id);
        var dir = Path.Combine(root, "resources", "sounds", "companion_audio");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "p.mp3"), "audio");
        File.WriteAllText(Path.Combine(dir, "r.mp3"), "audio");
        File.WriteAllText(Path.Combine(dir, "mantras.json"),
            "{\"mantras\":[{\"id\":\"a\",\"phrase\":\"Obey\",\"promptAudio\":\"p.mp3\",\"responseAudio\":\"r.mp3\"}]}");
        var oldLifetime = Application.Current!.ApplicationLifetime;
        using var lifetime = new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime {
            ShutdownMode = ShutdownMode.OnExplicitShutdown };
        lifetime.GetType().GetMethod("SubscribeGlobalEvents", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(lifetime, null);
        var lifetimeField = typeof(Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        lifetimeField.SetValue(Application.Current, lifetime);
        var shell = new MainShellWindow();
        try
        {
            s.MantraChantEnabled = false;
            shell.Show();
            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();
            LibVlcAudio.Instance = null; // exercise the real loop without an audio device
            CoreMods.ActiveModIdProvider = () => id;
            CoreMods.ActiveModPackageProvider = () => new ConditioningControlPanel.Models.ModPackage(
                new ConditioningControlPanel.Models.ModManifest { Id = id }, root, false);
            var tab = shell.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>().Single();
            tab.FindControl<CheckBox>("ChkMantraChant")!.IsChecked = true;
            Assert.True(s.MantraChantEnabled);
            Assert.True(global::ConditioningControlPanel.Avalonia.App.MantraChant.IsRunning);
            tab.FindControl<CheckBox>("ChkMantraChant")!.IsChecked = false;
            Assert.False(global::ConditioningControlPanel.Avalonia.App.MantraChant.IsRunning);
            tab.FindControl<CheckBox>("ChkMantraChant")!.IsChecked = true;
            var voice = new ChantVoice();
            typeof(MantraChantHost).GetField("_voice", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(global::ConditioningControlPanel.Avalonia.App.MantraChant, voice);
            s.MasterVolume = 80;
            tab.FindControl<Slider>("SldMantraChantVolume")!.Value = 37;
            tab.FindControl<Slider>("SldMantraChantGap")!.Value = 7;
            Assert.Equal(.296, voice.Level, 8);
            Assert.Equal(37, s.MantraChantVolume);
            Assert.Equal(7, s.MantraChantGapSeconds);
            Assert.Equal("37%", tab.FindControl<ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtMantraChantVolume")!.Text);
            Assert.Equal("7s", tab.FindControl<ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtMantraChantGap")!.Text);
            // WPF MantraChantService.cs:185-193,231-253: live minimize mute, then a fresh pair.
            s.AvatarMuted = false;
            s.AvatarEnabled = true;
            s.AvatarTubeDetached = false;
            shell.ShowAvatarTube();
            var tube = global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.Live!;
            Assert.NotNull(tube);
            tube.Attach();
            var chant = global::ConditioningControlPanel.Avalonia.App.MantraChant;
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var loop = (ConditioningControlPanel.Services.MantraChantLoop)typeof(MantraChantHost).GetField("_loop", flags)!.GetValue(chant)!;
            var pending = (Queue<string>)loop.GetType().GetField("_pending", flags)!.GetValue(loop)!;
            Assert.EndsWith("r.mp3", Assert.Single(pending));
            shell.WindowState = WindowState.Minimized;
            Assert.True(tube.IsMuted);
            Assert.False(s.AvatarMuted);
            chant.ApplyVolume();
            Assert.Equal(0, voice.Level);
            loop.Tick(TimeSpan.Zero);
            Assert.True(voice.Disposed);
            Assert.Empty(pending);
            loop.Tick(TimeSpan.FromSeconds(100));
            Assert.Empty(pending); // stays silent while minimized
            shell.WindowState = WindowState.Normal;
            Assert.False(tube.IsMuted);
            loop.Tick(TimeSpan.FromSeconds(101));
            Assert.EndsWith("r.mp3", Assert.Single(pending)); // prompt consumed, affirmation still owed
            voice = new ChantVoice(); // keep the original panic teardown assertion independent of minimize
            typeof(MantraChantHost).GetField("_voice", flags)!.SetValue(chant, voice);
            PanicSurfaces.All.Single(x => x.Id == "mantra-chant").Stop(shell);
            Assert.False(s.MantraChantEnabled);
            Assert.False(global::ConditioningControlPanel.Avalonia.App.MantraChant.IsRunning);
            Assert.True(voice.Disposed);
            tab.IsVisible = false;
            tab.IsVisible = true;
            Assert.False(tab.FindControl<CheckBox>("ChkMantraChant")!.IsChecked);
            global::ConditioningControlPanel.Avalonia.App.MantraChant.StopAndDisarm(); // idempotent
        }
        finally
        {
            global::ConditioningControlPanel.Avalonia.App.MantraChant.Stop();
            (s.MantraChantEnabled, s.MantraChantVolume, s.MantraChantGapSeconds, s.MasterVolume) = saved;
            (CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, LibVlcAudio.Instance) = old;
            shell.Close();
            lifetimeField.SetValue(Application.Current, oldLifetime);
            Directory.Delete(root, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WallpaperCreditRechecksConsentAndKeepOffRestores() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var shell = new MainShellWindow();
        var previous = WallpaperHead.Service;
        var (keepBefore, originalBefore) = (s.WallpaperEnabled, s.WallpaperOriginalPath);
        try
        {
            shell.Show();
            shell.ShowTab("bambitakeover");
            var tab = shell.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>().Single();
            foreach (var (source, consent, visible) in new[] { ("local", true, false), ("online", false, false), ("online", true, true), ("mixed", true, true) })
            {
                shell.ShowTab("settings");
                (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = (source, consent, false);
                shell.ShowTab("bambitakeover");
                Assert.Equal(visible, tab.FindControl<global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditLine>("TxtWallpaperCredit")!.IsVisible);
            }
            var desktop = new CreditDesktop();
            WallpaperHead.Service = new global::ConditioningControlPanel.Services.WallpaperHost(desktop);
            tab.FindControl<CheckBox>("ChkWallpaperKeep")!.IsChecked = true;
            s.WallpaperOriginalPath = "original";
            tab.FindControl<CheckBox>("ChkWallpaperKeep")!.IsChecked = false;
            await WallpaperHead.Service.WhenIdle;
            Assert.True(desktop.Restored);
        }
        finally
        {
            shell.RequestExit();
            WallpaperHead.Service = previous;
            (s.WallpaperEnabled, s.WallpaperOriginalPath) = (keepBefore, originalBefore);
        }
    });

    private sealed class CreditDesktop : global::ConditioningControlPanel.Services.IWallpaperPlatform
    {
        public bool Restored;
        public string? Capture() => null;
        public bool Apply(string path) => false;
        public bool Restore(string snapshot) { Restored = snapshot == "original"; return true; }
    }

    [Fact]
    public Task TabShowsWpfCopyAndItsButtonsGoWhereWpfsDo() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .With(new global::Avalonia.Media.FontManagerOptions {
                    DefaultFamilyName = global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter,
                    FontFamilyMappings = new System.Collections.Generic.Dictionary<string, global::Avalonia.Media.FontFamily> {
                        ["Segoe UI"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter),
                        ["Segoe UI Black"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter) } })
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled);
        var speech = (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider);
        var opener = ExternalOpener.Shell;
        var preexisting = SpeechEngine.DefaultModelRoots.Where(Directory.Exists).ToHashSet();
        var launched = new List<string>();
        var shell = new MainShellWindow();
        try
        {
            ExternalOpener.Shell = t => { launched.Add(t); return true; };
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = (true, true, false, false);
            // A mic is there, the model is not: the model is the problem.
            CoreSpeech.HasCaptureDeviceProvider = () => true;
            CoreSpeech.IsAvailableProvider = () => false;
            CoreSpeech.ModelStatusProvider = () => CoreSpeechModelStatus.NoModelFound;

            shell.Show();
            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();
            var tab = shell.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>().Single();
            T Named<T>(string n) where T : Control => tab.FindControl<T>(n)!;

            // State hero sub line is WPF's Loc copy, both ways.
            shell.SetTakeoverActiveUi(true);
            Assert.Equal(Loc.Get("takeover_status_sub_active"), Named<TextBlock>("TxtTakeoverStatusSub").Text);
            shell.SetTakeoverActiveUi(false);
            Assert.Equal(Loc.Get("takeover_status_sub_dormant"), Named<TextBlock>("TxtTakeoverStatusSub").Text);

            // Mantra Chant hint: no voiced mantras in this mod -> say so (WPF RefreshMantraChantHint).
            Assert.False(global::ConditioningControlPanel.Avalonia.App.MantraVoice.HasVoicedMantras());
            Assert.Equal(Loc.Get("desc_mantra_chant_none"), Named<TextBlock>("TxtMantraChantHint").Text);

            // Model missing: the hint says so and the folder button is up; clicking it opens a model root.
            var models = Named<Button>("BtnAutonomyOpenModels");
            Assert.Equal(Loc.Get("takeover_voice_hint_model_missing"), Named<TextBlock>("TxtAutonomyVoiceHint").Text);
            Assert.True(models.IsVisible);
            models.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(launched, p => SpeechEngine.DefaultModelRoots.Contains(p));

            // audit #1974: a language switch re-translates the code-set hints instead of leaving them stale.
            try
            {
                LocalizationManager.Instance.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Loc.Get("takeover_voice_hint_model_missing"), Named<TextBlock>("TxtAutonomyVoiceHint").Text);
                Assert.Equal(Loc.Get("desc_mantra_chant_none"), Named<TextBlock>("TxtMantraChantHint").Text);
            }
            finally { LocalizationManager.Instance.SetLanguage("en"); Dispatcher.UIThread.RunJobs(); }

            // No mic: a folder will not help, so the button goes (WPF ShowSpeechModelFolderButton).
            CoreSpeech.HasCaptureDeviceProvider = () => false;
            tab.RefreshAutonomyVoiceHint();
            Assert.False(models.IsVisible);

            // "Configure in Settings" lands on Settings -> Devices, as WPF OpenDeviceSettings.
            Named<Button>("BtnOpenDeviceSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.GetLogicalDescendants().OfType<Control>().First(c => c.Name == "AppSettingsTab").IsVisible);
            Assert.True(shell.AppSettingsPage!.FindControl<RadioButton>("SectionPillDevices")!.IsChecked);
        }
        finally
        {
            shell.Close();
            ExternalOpener.Shell = opener;
            (CoreSpeech.IsAvailableProvider, CoreSpeech.HasCaptureDeviceProvider, CoreSpeech.ModelStatusProvider) = speech;
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven, s.SpeechWakeWordEnabled, s.SpeechPushToTalkEnabled) = saved;
            foreach (var root in SpeechEngine.DefaultModelRoots)
                if (!preexisting.Contains(root) && Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root);
        }
        return Task.CompletedTask;
    });

    // restack b186 (#3969): WPF MainWindow.Autonomy.cs:466-492 asks even when a stale saved voice setting is on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SurpriseMantraRequiresConsentEvenWithAStaleSetting(bool savedOn) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .With(new global::Avalonia.Media.FontManagerOptions {
                    DefaultFamilyName = global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter,
                    FontFamilyMappings = new System.Collections.Generic.Dictionary<string, global::Avalonia.Media.FontFamily> {
                        ["Segoe UI"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter),
                        ["Segoe UI Black"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter) } })
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven) = (savedOn, false);
            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();
            var tab = shell.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>().Single();
            tab.SyncFromSettings();
            var toggle = tab.FindControl<CheckBox>("ChkAutonomyVoice")!;
            Assert.False(toggle.IsChecked);

            toggle.IsChecked = true;
            var dialog = Assert.Single(shell.OwnedWindows.OfType<global::ConditioningControlPanel.Avalonia.Views.Dialogs.MicConsentDialog>());
            Assert.False(s.MicConsentGiven);
            dialog.FindControl<Button>("BtnCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();
            Assert.False(toggle.IsChecked);
            Assert.False(s.MicConsentGiven);
            Assert.Equal(savedOn, s.AutonomyCanTriggerVoiceCommand);

            toggle.IsChecked = true;
            dialog = Assert.Single(shell.OwnedWindows.OfType<global::ConditioningControlPanel.Avalonia.Views.Dialogs.MicConsentDialog>());
            var next = dialog.FindControl<Button>("BtnNext")!;
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var name in new[] { "ChkConsent1", "ChkConsent2", "ChkConsent3" })
                dialog.FindControl<CheckBox>(name)!.IsChecked = true;
            dialog.FindControl<TextBox>("TxtConfirm")!.Text = "ENABLE";
            Dispatcher.UIThread.RunJobs();
            var enable = dialog.FindControl<Button>("BtnEnable")!;
            Assert.True(enable.IsEnabled);
            enable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();
            Assert.True(s.MicConsentGiven);
            Assert.True(s.AutonomyCanTriggerVoiceCommand);
            Assert.True(toggle.IsChecked);
        }
        finally
        {
            foreach (var window in shell.OwnedWindows.ToArray()) window.Close();
            shell.Close();
            (s.AutonomyCanTriggerVoiceCommand, s.MicConsentGiven) = saved;
        }
    });
}
