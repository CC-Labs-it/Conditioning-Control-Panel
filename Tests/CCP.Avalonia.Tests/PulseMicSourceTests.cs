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
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Services.Speech;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The mic picker's Linux list: OS default first, real sources by name, no sink monitors
/// (a monitor is other apps' output, not a microphone).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class PulseMicSourceTests
{
    [Fact]
    public void Lists_default_then_real_sources_without_monitors()
    {
        const string pactl =
            "55\talsa_output.usb-BEACN.pro-output-0.monitor\tPipeWire\ts32le 2ch 48000Hz\tSUSPENDED\n" +
            "56\talsa_input.usb-BEACN.pro-input-0\tPipeWire\ts32le 2ch 48000Hz\tSUSPENDED\n" +
            "57\tbluez_input.headset\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";
        var devices = PulseMicSource.ParseSources(pactl);
        Assert.Equal(new[] { "System default", "alsa_input.usb-BEACN.pro-input-0", "bluez_input.headset" },
            devices.Select(d => d.Name));
        Assert.Equal(new[] { -1, 0, 1 }, devices.Select(d => d.Index));
    }

    [Fact]
    public void ParseSources_handles_crlf_whitespace_and_all_source_states()
    {
        const string pactl =
            "55\talsa_output.hdmi.MONITOR \r\n" +
            "56\t alsa_input.usb-mic \tPipeWire\ts16le 1ch 16000Hz\tSUSPENDED\r\n" +
            "\r\n" +
            "57\tbluez_input.headset\tPipeWire\ts16le 1ch 16000Hz\tIDLE\r\n" +
            "58\talsa_input.builtin\tPipeWire\ts32le 2ch 48000Hz\tRUNNING\r\n";
        var devices = PulseMicSource.ParseSources(pactl);
        Assert.Equal(
            new[] { "System default", "alsa_input.usb-mic", "bluez_input.headset", "alsa_input.builtin" },
            devices.Select(d => d.Name));
        Assert.Equal(new[] { -1, 0, 1, 2 }, devices.Select(d => d.Index));
    }

    /// <summary>Distro-check F6: no pactl -> fail open without spawning it; with pactl the list decides.</summary>
    [Fact]
    public void Microphone_probe_without_pactl_fails_open_without_spawning()
    {
        Assert.True(PulseMicSource.MicrophonePresent(false, () => throw new InvalidOperationException("spawned pactl")));
        Assert.False(PulseMicSource.MicrophonePresent(true, () => "55\tx.monitor\tPipeWire\ts32le\tIDLE\n"));

        var dir = Directory.CreateTempSubdirectory("ccp-path-").FullName;
        try
        {
            Assert.False(LibVlcAudio.OnPath("pactl", dir));
            File.WriteAllText(Path.Combine(dir, "pactl"), "");
            Assert.True(LibVlcAudio.OnPath("pactl", "/nonexistent" + Path.PathSeparator + dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>WPF App.xaml.cs:527: on Windows the quest probe counts waveIn devices instead of asking pactl,
    /// and a throw still reaches the gate's CachedProbe (fail open there, not absent here).</summary>
    [Fact]
    public void Windows_quest_microphone_probe_counts_wavein_devices()
    {
        Assert.False(PulseMicSource.QuestMicrophoneProbe(true, () => 0)());
        Assert.True(PulseMicSource.QuestMicrophoneProbe(true, () => 1)());
        Assert.Throws<InvalidOperationException>(() =>
            PulseMicSource.QuestMicrophoneProbe(true, () => throw new InvalidOperationException("winmm"))());
    }

    [Fact]
    public void Failed_pactl_probe_is_never_cached_and_retries_immediately()
    {
        PulseMicSource.InvalidateCache();
        try
        {
            int calls = 0;
            var mic = new PulseMicSource(
                sourceOverride: null,
                pactl: _ =>
                {
                    if (++calls == 1) throw new InvalidOperationException("transient pipewire restart");
                    return "56\talsa_input.usb-mic\tPipeWire\ts16le 1ch 16000Hz\tSUSPENDED\n";
                },
                pactlInstalled: () => true,
                onPath: _ => true);

            Assert.Empty(mic.ListDevices());
            var second = mic.ListDevices();
            Assert.Equal(2, calls);
            Assert.Equal(new[] { "System default", "alsa_input.usb-mic" }, second.Select(d => d.Name));

            // Subsequent successful read hits the 5 s cache.
            var third = mic.ListDevices();
            Assert.Equal(2, calls);
            Assert.Equal(second, third);
        }
        finally { PulseMicSource.InvalidateCache(); }
    }

    [Fact]
    public void InvalidateCache_and_forceRefresh_bypass_cached_device_list()
    {
        PulseMicSource.InvalidateCache();
        try
        {
            int calls = 0;
            string current = "56\talsa_input.mic_a\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";
            var mic = new PulseMicSource(
                sourceOverride: null,
                pactl: _ => { calls++; return current; },
                pactlInstalled: () => true,
                onPath: _ => true);

            Assert.Equal(new[] { "System default", "alsa_input.mic_a" }, mic.ListDevices().Select(d => d.Name));
            Assert.Equal(new[] { "System default", "alsa_input.mic_a" }, mic.ListDevices().Select(d => d.Name));
            Assert.Equal(1, calls);

            current = "56\talsa_input.mic_b\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";
            Assert.Equal(new[] { "System default", "alsa_input.mic_b" }, mic.ListDevices(forceRefresh: true).Select(d => d.Name));
            Assert.Equal(2, calls);

            current = "56\talsa_input.mic_c\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";
            PulseMicSource.InvalidateCache();
            Assert.Equal(new[] { "System default", "alsa_input.mic_c" }, mic.ListDevices().Select(d => d.Name));
            Assert.Equal(3, calls);
        }
        finally { PulseMicSource.InvalidateCache(); }
    }

    [Fact]
    public void HasDevice_handles_pw_record_only_and_default_and_card_fallbacks()
    {
        PulseMicSource.InvalidateCache();
        try
        {
            // 1. pw-record-only without pactl -> true without running pactl.
            var pwOnly = new PulseMicSource(
                sourceOverride: null,
                pactl: _ => throw new InvalidOperationException("should not run pactl"),
                pactlInstalled: () => false,
                onPath: tool => tool == "pw-record");
            Assert.True(pwOnly.HasDevice);

            // 2. Neither pactl nor pw-record/parec -> false.
            var noTools = new PulseMicSource(
                sourceOverride: null,
                pactl: _ => throw new InvalidOperationException("should not run pactl"),
                pactlInstalled: () => false,
                onPath: _ => false);
            Assert.False(noTools.HasDevice);

            // 3. pactl present, short sources returns only monitor, get-default-source has real source -> true.
            var defaultSourceMic = new PulseMicSource(
                sourceOverride: null,
                pactl: args => args switch
                {
                    "list short sources" => "55\talsa_output.spk.monitor\tPipeWire\ts32le\tSUSPENDED\n",
                    "get-default-source" => "alsa_input.suspended_mic\n",
                    _ => ""
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.True(defaultSourceMic.HasDevice);

            // 4. Short sources throws transiently, get-default-source has real source -> true.
            PulseMicSource.InvalidateCache();
            var transientShortSources = new PulseMicSource(
                sourceOverride: null,
                pactl: args => args switch
                {
                    "list short sources" => throw new InvalidOperationException("transient error"),
                    "get-default-source" => "bluez_input.headset.0\n",
                    _ => ""
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.True(transientShortSources.HasDevice);

            // 5. Bare HDMI / speaker-only cards must NEVER count as capture inputs.
            PulseMicSource.InvalidateCache();
            const string hdmiAndSpeakerCards =
                "Card #43\n" +
                "\tName: alsa_card.pci-0000_01_00.1\n" +
                "\tProfiles:\n" +
                "\t\toff: Off (sinks: 0, sources: 0, priority: 0, available: yes)\n" +
                "\t\toutput:hdmi-stereo: Digital Stereo (HDMI) Output (sinks: 1, sources: 0, priority: 5900, available: yes)\n" +
                "\t\tpro-audio: Pro Audio (sinks: 4, sources: 0, priority: 1, available: yes)\n" +
                "\tActive Profile: output:hdmi-stereo\n" +
                "\tPorts:\n" +
                "\t\thdmi-output-0: HDMI / DisplayPort (type: HDMI, priority: 5900, available)\n" +
                "\t\t\tPart of profile(s): output:hdmi-stereo\n" +
                "Card #44\n" +
                "\tName: alsa_card.pci-0000_00_1f.3\n" +
                "\tProfiles:\n" +
                "\t\toutput:analog-stereo: Analog Stereo Output (sinks: 1, sources: 0, priority: 6500, available: yes)\n" +
                "\t\toutput:analog-stereo+input:analog-stereo: Analog Stereo Duplex (sinks: 1, sources: 1, priority: 6565, available: no)\n" +
                "\tActive Profile: output:analog-stereo\n" +
                "\tPorts:\n" +
                "\t\tanalog-output-speaker: Speakers (type: Speaker, priority: 10000, available)\n" +
                "\t\t\tProperties:\n" +
                "\t\t\t\tdevice.icon_name = \"audio-speakers\"\n" +
                "\t\t\tPart of profile(s): output:analog-stereo, output:analog-stereo+input:analog-stereo\n" +
                "\t\tanalog-input-rear-mic: Rear Microphone (type: Mic, priority: 8200, not available)\n";

            var hdmiOnly = new PulseMicSource(
                sourceOverride: null,
                pactl: args => args switch
                {
                    "list short sources" => "55\talsa_output.hdmi.monitor\tPipeWire\ts32le\tIDLE\n",
                    "get-default-source" => "alsa_output.hdmi.monitor\n",
                    "list cards" => hdmiAndSpeakerCards,
                    _ => ""
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.False(hdmiOnly.HasDevice);

            // 6. Card with available input profile -> true.
            PulseMicSource.InvalidateCache();
            const string inputProfileCard =
                "Card #45\n" +
                "\tName: alsa_card.usb-Webcam\n" +
                "\tProfiles:\n" +
                "\t\tinput:analog-stereo: Analog Stereo Input (sinks: 0, sources: 1, priority: 65, available: yes)\n" +
                "\tActive Profile: off\n";
            var cardProfileMic = new PulseMicSource(
                sourceOverride: null,
                pactl: args => args switch
                {
                    "list short sources" => "",
                    "get-default-source" => "",
                    "list cards" => inputProfileCard,
                    _ => ""
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.True(cardProfileMic.HasDevice);

            // 7. Card with available input port -> true.
            PulseMicSource.InvalidateCache();
            const string inputPortCard =
                "Card #46\n" +
                "\tName: alsa_card.pci-mic\n" +
                "\tActive Profile: off\n" +
                "\tPorts:\n" +
                "\t\tanalog-input-front-mic: Front Microphone (type: Mic, priority: 8500, available)\n";
            var cardPortMic = new PulseMicSource(
                sourceOverride: null,
                pactl: args => args switch
                {
                    "list short sources" => "",
                    "get-default-source" => "",
                    "list cards" => inputPortCard,
                    _ => ""
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.True(cardPortMic.HasDevice);

            // 8. Transient pactl failures in fallback are NOT cached: next check succeeds immediately.
            PulseMicSource.InvalidateCache();
            int phase = 0;
            var recoveringMic = new PulseMicSource(
                sourceOverride: null,
                pactl: args =>
                {
                    if (phase == 0) throw new InvalidOperationException("pactl unavailable");
                    return args == "get-default-source" ? "alsa_input.recovered\n" : "";
                },
                pactlInstalled: () => true,
                onPath: _ => true);
            Assert.False(recoveringMic.HasDevice);
            phase = 1;
            Assert.True(recoveringMic.HasDevice);
        }
        finally { PulseMicSource.InvalidateCache(); }
    }

    [Fact]
    public void Stop_sends_sigterm_gracefully_before_fallback_kill_and_is_idempotent()
    {
        if (!OperatingSystem.IsLinux()) return;

        // 1. Child handles SIGTERM cleanly: Stop sends SIGTERM once, waits for exit, never calls Kill.
        using (var graceful = StartReadyShellProcess("trap 'exit 0' TERM; echo ready; while :; do sleep 0.05; done"))
        {
            var signals = new List<int>();
            var stop = new PulseMicSource.Stop(graceful, (pid, sig) =>
            {
                signals.Add(sig);
                using var killer = Process.Start(new ProcessStartInfo("kill", $"-{sig} {pid}") { UseShellExecute = false });
                killer?.WaitForExit(1000);
                return killer?.ExitCode == 0 ? 0 : -1;
            }, graceMs: 2000);

            stop.Dispose();
            Assert.Equal(new[] { 15 }, signals);
            // Second Dispose() must be an idempotent no-op (must not touch disposed Process or resend signal).
            stop.Dispose();
            Assert.Single(signals);
        }

        // 2. Child ignores SIGTERM: Stop sends SIGTERM, waits grace window, then falls back to Kill.
        using (var stubborn = StartReadyShellProcess("trap '' TERM; echo ready; while :; do sleep 0.05; done"))
        {
            var signals = new List<int>();
            var stop = new PulseMicSource.Stop(stubborn, (pid, sig) =>
            {
                signals.Add(sig);
                using var killer = Process.Start(new ProcessStartInfo("kill", $"-{sig} {pid}") { UseShellExecute = false });
                killer?.WaitForExit(1000);
                return killer?.ExitCode == 0 ? 0 : -1;
            }, graceMs: 100);

            stop.Dispose();
            Assert.Equal(new[] { 15 }, signals);
            stop.Dispose();
        }
    }

    private static Process StartReadyShellProcess(string script)
    {
        var p = Process.Start(new ProcessStartInfo("/bin/sh", new[] { "-c", script })
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        Assert.Equal("ready", p.StandardOutput.ReadLine());
        return p;
    }

    [Fact]
    public async Task Devices_picker_matches_name_first_then_index_then_default_and_refresh_bypasses_cache()
    {
        PulseMicSource.InvalidateCache();
        try
        {
            int pactlCalls = 0;
            string currentSources =
                "56\talsa_input.usb-mic\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n" +
                "57\talsa_input.webcam-mic\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";
            var fakeMic = new PulseMicSource(
                sourceOverride: null,
                pactl: _ => { Interlocked.Increment(ref pactlCalls); return currentSources; },
                pactlInstalled: () => true,
                onPath: _ => true);

            using var engine = new SpeechEngine(fakeMic, Array.Empty<string>());
            PulseMicSource.Use(engine, fakeMic);

            var s = CoreSettings.Current;
            // Saved name is at index 0 now, while saved index (1) points to a different mic.
            s.SpeechInputDeviceName = "alsa_input.webcam-mic";
            s.SpeechInputDeviceIndex = 0;

            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();

                var section = new DevicesSettingsSection();
                var window = new Window { Content = section };
                window.Show();
                try
                {
                    await section.MicRefreshTask;
                    var cmb = section.FindControl<ComboBox>("CmbMicDevice")!;
                    var selected = Assert.IsType<ComboBoxItem>(cmb.SelectedItem);
                    Assert.Equal("alsa_input.webcam-mic", selected.Content);
                    Assert.Equal(1, selected.Tag);
                    Assert.Equal(1, pactlCalls);

                    // Reshuffle indices: saved name moved to index 0, another mic sits at index 1.
                    s.SpeechInputDeviceName = "alsa_input.webcam-mic";
                    s.SpeechInputDeviceIndex = 1;
                    currentSources =
                        "60\talsa_input.webcam-mic\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n" +
                        "61\talsa_input.headset-mic\tPipeWire\ts16le 1ch 16000Hz\tIDLE\n";

                    // Refresh button must bypass the 5 s cache.
                    section.FindControl<Button>("BtnMicRefresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await section.MicRefreshTask;
                    Assert.Equal(2, pactlCalls);
                    selected = Assert.IsType<ComboBoxItem>(cmb.SelectedItem);
                    Assert.Equal("alsa_input.webcam-mic", selected.Content);
                    Assert.Equal(0, selected.Tag);
                    Assert.Contains(cmb.Items.Cast<ComboBoxItem>(), i => Equals(i.Content, "alsa_input.headset-mic"));

                    // Missing name falls back to saved index if valid, else System default (-1).
                    s.SpeechInputDeviceName = "alsa_input.missing-mic";
                    s.SpeechInputDeviceIndex = 1;
                    section.FindControl<Button>("BtnMicRefresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await section.MicRefreshTask;
                    selected = Assert.IsType<ComboBoxItem>(cmb.SelectedItem);
                    Assert.Equal("alsa_input.headset-mic", selected.Content);
                    Assert.Equal(1, selected.Tag);

                    s.SpeechInputDeviceName = "alsa_input.missing-mic";
                    s.SpeechInputDeviceIndex = 99;
                    section.FindControl<Button>("BtnMicRefresh")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await section.MicRefreshTask;
                    selected = Assert.IsType<ComboBoxItem>(cmb.SelectedItem);
                    Assert.Equal(-1, selected.Tag);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            PulseMicSource.Wake?.Dispose();
            PulseMicSource.InvalidateCache();
        }
    }
}
