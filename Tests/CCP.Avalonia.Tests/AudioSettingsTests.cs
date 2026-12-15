using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Settings · Audio and the dashboard audio card, driven from the shell the user opens:
/// both surfaces write settings through one binder and repaint each other (WPF HomeAudio mirror).</summary>
public sealed class AudioSettingsTests
{
    private static readonly LibVlcAudio.OutputDevice Default = new("", "System default");
    private static readonly LibVlcAudio.OutputDevice Headset = new("alsa_output.usb-headset", "USB Headset");

    [Fact]
    public async Task SettingsAndDashboardShareTheDialsTheDeviceAndTheDiagnostics()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            s.MasterVolume = 37; s.VideoVolume = 22; s.DuckingLevel = 61;
            s.AudioDuckingEnabled = true; s.ExcludeBambiCloudFromDucking = true;
            s.AudioOutputDeviceId = "stale-id"; s.AudioOutputDeviceName = "usb headset";   // WPF falls back to the name
            s.Haptics.AudioSync.Enabled = true; s.Haptics.AudioSync.ManualLatencyOffsetMs = -40;
            var (oldEnumerate, oldShow, oldPlay) = (AudioSettingsBinder.Enumerate, AudioSettingsBinder.ShowDiagnostics, CoreAudio.PlayOneShotProvider);
            var oldWindowsText = AudioSettingsBinder.DiagnosticsIsWindows;
            AudioSettingsBinder.DiagnosticsIsWindows = false;   // the Linux text (the Windows half: DiagnosticsReadAsWpfsOnWindows)
            AudioSettingsBinder.Enumerate = () => new[] { Default, Headset };
            string? shown = null;
            var dialog = new TaskCompletionSource();
            AudioSettingsBinder.ShowDiagnostics = (_, text, _) => { shown = text; dialog.TrySetResult(); return Task.CompletedTask; };
            var played = new List<(string Path, float Volume)>();
            CoreAudio.PlayOneShotProvider = (p, v, _, _, done) => { played.Add((p, v)); done?.Invoke(); };

            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                // The user opens Settings: a hidden tab's ScrollViewer has no content until it is laid out.
                shell.ShowTab("appsettings");
                Dispatcher.UIThread.RunJobs();
                var audio = shell.AppSettingsPage!.FindControl<AudioSettingsSection>("SectionAudio")!;
                var home = shell.Named<SettingsTabView>("SettingsTab")!;
                T A<T>(string n) where T : Control => audio.FindControl<T>(n)!;
                T H<T>(string n) where T : Control => home.FindControl<T>(n)!;

                // The ↻ button re-enumerates for every surface (the list may be cached from startup).
                Click(H<Button>("HomeBtnAudioOutputRefresh"));
                await AudioSettingsBinder.RefreshTask.WaitAsync(System.TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(37, A<Slider>("SliderMaster").Value);
                Assert.Equal("37%", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtMaster").Text);
                Assert.Equal("22%", H<TextBlock>("HomeTxtVideoVolume").Text);
                Assert.Equal("61%", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtDuck").Text);
                Assert.Same(Headset, A<ComboBox>("CmbAudioOutputDevice").SelectedItem);
                Assert.Same(Headset, H<ComboBox>("HomeCmbAudioOutputDevice").SelectedItem);
                Assert.True(A<Border>("AudioSyncLatencyPanel").IsVisible);
                Assert.Equal("-40ms", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtAudioSyncLatency").Text);
                Assert.Equal("stale-id", s.AudioOutputDeviceId);   // painting writes nothing

                // Settings slider -> settings + the dashboard copy.
                A<Slider>("SliderMaster").Value = 64;
                Assert.Equal(64, s.MasterVolume);
                Assert.Equal(64, H<Slider>("HomeSliderMaster").Value);
                Assert.Equal("64%", H<TextBlock>("HomeTxtMaster").Text);

                // Dashboard edits -> settings + the Settings copy.
                H<Slider>("HomeSliderVideoVolume").Value = 80;
                H<Slider>("HomeSliderDuck").Value = 45;
                H<CheckBox>("HomeChkAudioDuck").IsChecked = false;
                H<CheckBox>("HomeChkExcludeBambiCloudDucking").IsChecked = false;
                Assert.Equal((80, 45, false, false), (s.VideoVolume, s.DuckingLevel, s.AudioDuckingEnabled, s.ExcludeBambiCloudFromDucking));
                Assert.Equal("80%", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtVideoVolume").Text);
                Assert.Equal("45%", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtDuck").Text);
                Assert.False(A<CheckBox>("ChkAudioDuck").IsChecked);
                Assert.False(A<CheckBox>("ChkExcludeBambiCloudDucking").IsChecked);

                H<ComboBox>("HomeCmbAudioOutputDevice").SelectedItem = Default;
                Assert.Equal(("", "System default"), (s.AudioOutputDeviceId, s.AudioOutputDeviceName));
                Assert.Same(Default, A<ComboBox>("CmbAudioOutputDevice").SelectedItem);
                A<ComboBox>("CmbAudioOutputDevice").SelectedItem = Headset;
                Assert.Equal(Headset.Id, s.AudioOutputDeviceId);

                A<Slider>("SliderAudioSyncLatency").Value = 120;
                Assert.Equal(120, s.Haptics.AudioSync.ManualLatencyOffsetMs);
                Assert.Equal("+120ms", A<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtAudioSyncLatency").Text);

                // Test Audio: the WPF diagnostics text in WPF's dialog title, built off the UI thread.
                Click(H<Button>("HomeBtnTestAudio"));
                await dialog.Task.WaitAsync(System.TimeSpan.FromSeconds(30));
                Assert.StartsWith("=== Audio Diagnostics ===", shown);
                Assert.Contains("Audio device: OK (USB Headset)", shown);
                Assert.Contains("Master Volume: 64%", shown);
                Assert.NotEmpty(played);
                Assert.All(played, p => Assert.Equal(0.5f, p.Volume));

                // The "?" opens the Audio help card, as WPF MainWindow.Presets.cs:54.
                var help = A<Button>("HelpBtnAudio");
                Click(help);
                Assert.True(HelpPopover.IsPinned(help));
                Assert.Contains(Descendants(HelpPopover.PopupContent(help)!).OfType<TextBlock>(),
                    t => t.Text == HelpContentService.GetContent("Audio").Title);
                HelpPopover.CloseActive();
            }
            finally
            {
                shell.Close();
                CoreSettings.ServiceProvider = null;
                (AudioSettingsBinder.Enumerate, AudioSettingsBinder.ShowDiagnostics, CoreAudio.PlayOneShotProvider) = (oldEnumerate, oldShow, oldPlay);
                AudioSettingsBinder.DiagnosticsIsWindows = oldWindowsText;
            }
        });
    }

    /// <summary>Audit c22 #13: on Windows the Test Audio text reads as WPF AudioService.TestAudioPlayback
    /// (:592, :626-627): the waveOut device number the chosen output maps to (-1 = default, WPF :312-315)
    /// and "check Windows volume mixer."; the matching is WPF's ResolvePreferredWaveOutDeviceNumber (:350-376).</summary>
    [Fact]
    public void DiagnosticsReadAsWpfsOnWindows()
    {
        var products = new[] { "Speakers (Realtek(R) Audio)", "Headset Earphone (HyperX Virtu", "" };
        Assert.Equal(-1, AudioSettingsBinder.WaveOutDeviceNumber("", "Speakers (Realtek(R) Audio)", products));   // no choice: default
        Assert.Equal(1, AudioSettingsBinder.WaveOutDeviceNumber("{0.0.0.00000000}.{guid}", "Headset Earphone (HyperX Virtual Surround Sound)", products));
        Assert.Equal(-1, AudioSettingsBinder.WaveOutDeviceNumber("{id}", "Nothing Like It", products));

        var s = CoreSettings.Current;
        var saved = (s.AudioOutputDeviceId, s.AudioOutputDeviceName, AudioSettingsBinder.DiagnosticsIsWindows, AudioSettingsBinder.WaveOutProducts, CoreAudio.PlayOneShotProvider);
        try
        {
            (s.AudioOutputDeviceId, s.AudioOutputDeviceName) = ("{id}", "Headset Earphone (HyperX Virtual Surround Sound)");
            AudioSettingsBinder.WaveOutProducts = () => products;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, done) => done?.Invoke();
            AudioSettingsBinder.DiagnosticsIsWindows = true;
            var text = AudioSettingsBinder.BuildDiagnostics();
            Assert.Contains("Audio device: OK (device #1)\n", text.Replace("\r\n", "\n"));
            if (System.IO.Directory.Exists("C:/Projects")) { System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y22"); System.IO.File.WriteAllText("C:/Projects/ccp-p9-proof/y22/07-audio-diagnostics-windows.txt", text); }
            if (text.Contains("Playing: "))
            {
                Assert.Contains("at 50% volume (device #1)", text);
                Assert.Contains("If you can't hear this, check Windows volume mixer.", text);
            }
            AudioSettingsBinder.DiagnosticsIsWindows = false;
            text = AudioSettingsBinder.BuildDiagnostics();
            Assert.Contains("Audio device: OK (Headset Earphone (HyperX Virtual Surround Sound))", text);
            Assert.DoesNotContain("device #", text);
        }
        finally
        {
            (s.AudioOutputDeviceId, s.AudioOutputDeviceName, AudioSettingsBinder.DiagnosticsIsWindows, AudioSettingsBinder.WaveOutProducts, CoreAudio.PlayOneShotProvider) = saved;
        }
    }

    [Fact]
    public async Task LoadingPresetRepaintsBothAudioSurfaces()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            s.MasterVolume = 37; s.AudioDuckingEnabled = true; s.DuckingLevel = 61;
            var preset = ConditioningControlPanel.Models.Preset.FromSettings(s, "audio");
            s.MasterVolume = 80; s.AudioDuckingEnabled = false; s.DuckingLevel = 20;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                shell.ShowTab("appsettings");
                Dispatcher.UIThread.RunJobs();
                var audio = shell.AppSettingsPage!.FindControl<AudioSettingsSection>("SectionAudio")!;
                var home = shell.Named<SettingsTabView>("SettingsTab")!;
                Assert.True(shell.Named<PresetsTabView>("PresetsTab")!.LoadPreset(preset));
                Assert.Equal(37, audio.FindControl<Slider>("SliderMaster")!.Value);
                Assert.Equal(61, audio.FindControl<Slider>("SliderDuck")!.Value);
                Assert.True(audio.FindControl<CheckBox>("ChkAudioDuck")!.IsChecked);
                Assert.Equal(37, home.FindControl<Slider>("HomeSliderMaster")!.Value);
                Assert.Equal(61, home.FindControl<Slider>("HomeSliderDuck")!.Value);
                Assert.True(home.FindControl<CheckBox>("HomeChkAudioDuck")!.IsChecked);
            }
            finally { shell.Close(); CoreSettings.ServiceProvider = null; }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void UntickingDashboardDuckRestoresDuckedAppsNow()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.AudioDuckingEnabled = true;
            CoreSettings.Current.MasterVolume = 50;
            var oldInstance = LibVlcAudio.Instance;
            var audio = new LibVlcAudio(_ => "[]");   // pactl stubbed: no sink-inputs, no real mixer
            LibVlcAudio.Instance = audio;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                var duck = shell.Named<SettingsTabView>("SettingsTab")!.FindControl<CheckBox>("HomeChkAudioDuck")!;
                Assert.True(duck.IsChecked);
                audio.Duck(80);
                Assert.True(audio.IsDucked);
                duck.IsChecked = false;
                Assert.False(audio.IsDucked);
                audio.Drain();
            }
            finally
            {
                shell.Close();
                LibVlcAudio.Instance = oldInstance;
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    private static IEnumerable<global::Avalonia.Visual> Descendants(global::Avalonia.Visual v) =>
        global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v);

    [Fact]
    public void SinksEnumerateAfterTheSystemDefaultAndOnlyALiveSavedDeviceIsApplied()
    {
        var list = LibVlcAudio.EnumerateOutputDevices(_ =>
            """[{"name":"alsa_output.pci","description":"Built-in Audio"},{"name":"bt.sink","description":""}]""");
        Assert.Equal(new[] { "", "alsa_output.pci", "bt.sink" }, list.Select(d => d.Id));
        Assert.Equal(new[] { "Built-in Audio", "bt.sink" }, list.Skip(1).Select(d => d.Name));
        Assert.Single(LibVlcAudio.EnumerateOutputDevices(_ => throw new System.InvalidOperationException("no pactl")));

        var live = new[] { "a", "b" };
        Assert.Equal("b", LibVlcAudio.PreferredDevice("b", "a", live));
        Assert.Null(LibVlcAudio.PreferredDevice("", "a", live));       // system default: leave it
        Assert.Null(LibVlcAudio.PreferredDevice("b", "b", live));      // already there
        Assert.Null(LibVlcAudio.PreferredDevice("gone", "a", live));   // stale id would route to nowhere
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
