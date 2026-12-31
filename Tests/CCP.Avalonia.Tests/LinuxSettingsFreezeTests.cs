using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Regression tests for the Linux freeze while Settings is open: bounded pactl subprocess handling
/// (timeout + concurrent stdout/stderr draining) and off-UI-thread device/window probes in Settings.
/// </summary>
public sealed class LinuxSettingsFreezeTests
{
    private static void EnsureAvalonia()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public void RunBoundedProcess_TimesOutAndKillsHungProcess()
    {
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
            : new ProcessStartInfo("/bin/sh", "-c \"sleep 30\"");
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;

        var sw = Stopwatch.StartNew();
        Assert.Throws<TimeoutException>(() => LibVlcAudio.RunBoundedProcess(psi, 150, "hung-probe"));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Timed-out probe took {sw.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void RunBoundedProcess_DrainsLargeStderrWithoutDeadlocking()
    {
        if (OperatingSystem.IsWindows()) return;

        // Write >128 KB to stderr (larger than the 64 KB Linux pipe buffer) before printing to stdout.
        // Reading stderr only after WaitForExit deadlocks this child.
        var psi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("head -c 131072 /dev/zero | tr '\\0' 'e' >&2; printf 'ok-stdout'");

        var output = LibVlcAudio.RunBoundedProcess(psi, 5000, "large-stderr-probe");
        Assert.Equal("ok-stdout", output);
    }

    [Fact]
    public Task OpeningSettings_DoesNotBlockUiThreadWhenAudioAndMicProbesBlock() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var root = Directory.CreateTempSubdirectory("ccp-settings-nonblock-").FullName;
        var oldSettings = CoreSettings.ServiceProvider;
        var oldEnumerate = AudioSettingsBinder.Enumerate;
        var oldMics = CoreSpeech.EnumerateInputDevicesProvider;
        var oldCameras = V4l2Cameras.Root;
        var oldAvailable = CoreWebcam.IsAvailableProvider;

        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;

        using var audioEntered = new ManualResetEventSlim(false);
        using var audioRelease = new ManualResetEventSlim(false);
        using var micEntered = new ManualResetEventSlim(false);
        using var micRelease = new ManualResetEventSlim(false);
        bool audioOffUi = false;
        bool micOffUi = false;

        var defaultOut = new LibVlcAudio.OutputDevice("", "System default");
        var headsetOut = new LibVlcAudio.OutputDevice("alsa_output.headset", "USB Headset");

        MainShellWindow? shell = null;
        try
        {
            AudioSettingsBinder.ResetDevicesForTests();
            V4l2Cameras.Root = root;
            CoreWebcam.IsAvailableProvider = () => true;

            AudioSettingsBinder.Enumerate = () =>
            {
                audioOffUi = !Dispatcher.UIThread.CheckAccess();
                audioEntered.Set();
                audioRelease.Wait(TimeSpan.FromSeconds(10));
                return new[] { defaultOut, headsetOut };
            };
            CoreSpeech.EnumerateInputDevicesProvider = () =>
            {
                micOffUi = !Dispatcher.UIThread.CheckAccess();
                micEntered.Set();
                micRelease.Wait(TimeSpan.FromSeconds(10));
                return new[] { new SpeechInputDevice(-1, "System default"), new SpeechInputDevice(1, "Studio Mic") };
            };

            shell = new MainShellWindow();
            shell.Show();
            var sw = Stopwatch.StartNew();
            shell.ShowTab("appsettings");
            Dispatcher.UIThread.RunJobs();
            sw.Stop();

            // Opening Settings must return immediately even while both probes are still blocked.
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"ShowTab(appsettings) blocked for {sw.Elapsed.TotalMilliseconds:F0} ms");
            Assert.True(audioEntered.Wait(TimeSpan.FromSeconds(5)), "Audio probe did not start off the UI thread");
            Assert.True(micEntered.Wait(TimeSpan.FromSeconds(5)), "Microphone probe did not start off the UI thread");
            Assert.True(audioOffUi, "Audio output enumeration ran on the UI thread");
            Assert.True(micOffUi, "Microphone enumeration ran on the UI thread");

            // UI controls and settings edits stay responsive while probes are blocked.
            var page = shell.Named<AppSettingsTabView>("AppSettingsTab")!;
            var audio = page.FindControl<AudioSettingsSection>("SectionAudio")!;
            var devices = page.FindControl<DevicesSettingsSection>("SectionDevices")!;
            audio.FindControl<Slider>("SliderMaster")!.Value = 55;
            Assert.Equal(55, CoreSettings.Current.MasterVolume);

            // Release both probes and verify both pickers populate on the UI thread.
            audioRelease.Set();
            micRelease.Set();
            await AudioSettingsBinder.RefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            await devices.MicRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(audio.FindControl<ComboBox>("CmbAudioOutputDevice")!.Items.Cast<LibVlcAudio.OutputDevice>(),
                d => d.Id == headsetOut.Id);
            Assert.Contains(devices.FindControl<ComboBox>("CmbMicDevice")!.Items.Cast<ComboBoxItem>(),
                i => Equals(i.Content, "Studio Mic"));
        }
        finally
        {
            audioRelease.Set();
            micRelease.Set();
            shell?.Close();
            AudioSettingsBinder.ResetDevicesForTests();
            AudioSettingsBinder.Enumerate = oldEnumerate;
            CoreSpeech.EnumerateInputDevicesProvider = oldMics;
            V4l2Cameras.Root = oldCameras;
            CoreWebcam.IsAvailableProvider = oldAvailable;
            CoreSettings.ServiceProvider = oldSettings;
            try { Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public Task RapidSettingsRefreshes_KeepNewestDevicesAndIgnoreStaleResults() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldEnumerate = AudioSettingsBinder.Enumerate;
        var oldMics = CoreSpeech.EnumerateInputDevicesProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;

        using var slowAudioEntered = new ManualResetEventSlim(false);
        using var slowAudioRelease = new ManualResetEventSlim(false);
        using var slowMicEntered = new ManualResetEventSlim(false);
        using var slowMicRelease = new ManualResetEventSlim(false);

        var staleOut = new LibVlcAudio.OutputDevice("stale.sink", "Stale Output");
        var freshOut = new LibVlcAudio.OutputDevice("fresh.sink", "Fresh Output");

        Window? host = null;
        try
        {
            AudioSettingsBinder.ResetDevicesForTests();
            int audioCall = 0;
            AudioSettingsBinder.Enumerate = () =>
            {
                if (Interlocked.Increment(ref audioCall) == 1)
                {
                    slowAudioEntered.Set();
                    slowAudioRelease.Wait(TimeSpan.FromSeconds(10));
                    return new[] { staleOut };
                }
                return new[] { freshOut };
            };

            int micCall = 0;
            CoreSpeech.EnumerateInputDevicesProvider = () =>
            {
                if (Interlocked.Increment(ref micCall) == 1)
                {
                    slowMicEntered.Set();
                    slowMicRelease.Wait(TimeSpan.FromSeconds(10));
                    return new[] { new SpeechInputDevice(-1, "System default"), new SpeechInputDevice(1, "Stale Mic") };
                }
                return new[] { new SpeechInputDevice(-1, "System default"), new SpeechInputDevice(2, "Fresh Mic") };
            };

            var audio = new AudioSettingsSection();
            var devices = new DevicesSettingsSection();
            host = new Window { Content = new StackPanel { Children = { audio, devices } }, Width = 800, Height = 800 };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(slowAudioEntered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(slowMicEntered.Wait(TimeSpan.FromSeconds(5)));

            // Trigger newer refreshes while the initial slow scans are still blocked.
            audio.FindControl<Button>("BtnAudioOutputRefresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            devices.FindControl<Button>("BtnMicRefresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await AudioSettingsBinder.RefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            await devices.MicRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            // Unblock the older scans and verify they do not clobber the newer lists.
            slowAudioRelease.Set();
            slowMicRelease.Set();
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            var audioItems = audio.FindControl<ComboBox>("CmbAudioOutputDevice")!.Items.Cast<LibVlcAudio.OutputDevice>().ToList();
            Assert.Contains(audioItems, d => d.Id == freshOut.Id);
            Assert.DoesNotContain(audioItems, d => d.Id == staleOut.Id);

            var micItems = devices.FindControl<ComboBox>("CmbMicDevice")!.Items.Cast<ComboBoxItem>().ToList();
            Assert.Contains(micItems, i => Equals(i.Content, "Fresh Mic"));
            Assert.DoesNotContain(micItems, i => Equals(i.Content, "Stale Mic"));
        }
        finally
        {
            slowAudioRelease.Set();
            slowMicRelease.Set();
            host?.Close();
            AudioSettingsBinder.ResetDevicesForTests();
            AudioSettingsBinder.Enumerate = oldEnumerate;
            CoreSpeech.EnumerateInputDevicesProvider = oldMics;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Fact]
    public Task DndAppPicker_EnumeratesOffUiThreadAndOpensWhenProbeCompletes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldApps = PerformanceSettingsSection.RunningApps;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        bool offUi = false;

        Window? host = null;
        try
        {
            PerformanceSettingsSection.RunningApps = () =>
            {
                offUi = !Dispatcher.UIThread.CheckAccess();
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                return new List<string> { "firefox", "mpv" };
            };

            var section = new PerformanceSettingsSection();
            host = new Window { Content = section, Width = 700, Height = 1200 };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var sw = Stopwatch.StartNew();
            section.FindControl<Button>("BtnDndPickApp")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(offUi, "DND app enumeration ran on the UI thread");

            release.Set();
            await section.DndPickerTask.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();

            var items = section.PickerMenu!.Items.Cast<MenuItem>().Select(i => ((TextBlock)i.Header!).Text).ToArray();
            Assert.Equal(new[] { "firefox", "mpv" }, items);
            section.PickerMenu.Close();
        }
        finally
        {
            release.Set();
            host?.Close();
            PerformanceSettingsSection.RunningApps = oldApps;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });
}
