using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings
{
    /// <summary>
    /// The global audio dials, bound once for each surface that shows them: Settings · Audio and the
    /// dashboard's audio card. WPF keeps one canonical set of controls in Settings and mirrors the
    /// dashboard through it (MainWindow.HomeAudio.cs) so there is one code path that changes master
    /// volume. Here that one path is this class: every surface writes settings through it, and every
    /// attached surface repaints from settings when any of them changes - the same single owner,
    /// without the echo guards. Handlers are WPF's MainWindow.UiUpdates.cs:1022-1176.
    /// </summary>
    internal sealed class AudioSettingsBinder
    {
        /// <summary>Raised on the UI thread after any surface writes an audio setting.</summary>
        internal static event Action? Changed;

        /// <summary>For a surface outside this binder that writes an audio setting (the Haptics page's
        /// sync delay/power, which WPF mirrors into Settings, MainWindow.Haptics.cs SliderVideoHaptic*).</summary>
        internal static void RaiseChanged() => Changed?.Invoke();

        internal static Func<IReadOnlyList<LibVlcAudio.OutputDevice>> Enumerate = () => LibVlcAudio.EnumerateOutputDevices();
        internal static Func<Window?, string, Dialogs.MessageIcon, Task> ShowDiagnostics = (owner, text, icon) =>
            owner is null ? Task.CompletedTask : Dialogs.MessageDialog.ShowAsync(owner, "Audio Diagnostics", text, icon);

        private static IReadOnlyList<LibVlcAudio.OutputDevice>? _devices;
        private static int _refreshGeneration;
        private static Task _refreshTask = Task.CompletedTask;
        private static bool _testingAudio; // WPF: a second click while the probe runs is ignored

        /// <summary>The latest in-flight output-device enumeration (tests await it).</summary>
        internal static Task RefreshTask => _refreshTask;

        /// <summary>Tests: clear cached output devices between isolated runs.</summary>
        internal static void ResetDevicesForTests()
        {
            Interlocked.Increment(ref _refreshGeneration);
            _devices = null;
            _refreshTask = Task.CompletedTask;
        }

        private readonly Control _owner;
        private readonly Slider _master, _video, _duck;
        private readonly Control _txtMaster, _txtVideo, _txtDuck;
        private readonly CheckBox _duckOn, _exclude;
        private readonly ComboBox _output;
        private SettingsService? _service;
        private bool _syncing;

        // Settings shows its values in a RowValue (Readable Rows), the Home audio card still in a TextBlock.
        private static void SetValueText(Control target, string text)
        {
            if (target is global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue row) row.Text = text;
            else if (target is TextBlock block) block.Text = text;
        }

        internal AudioSettingsBinder(Control owner, Slider master, Control txtMaster, Slider video, Control txtVideo,
            CheckBox duckOn, Slider duck, Control txtDuck, CheckBox exclude, ComboBox output, Button refresh, Button test)
        {
            (_owner, _master, _txtMaster, _video, _txtVideo, _duckOn, _duck, _txtDuck, _exclude, _output) =
                (owner, master, txtMaster, video, txtVideo, duckOn, duck, txtDuck, exclude, output);

            master.ValueChanged += (_, e) => Edit(s => s.MasterVolume = (int)e.NewValue, () =>
            {
                LayeredAudio.Instance?.SetMasterVolumeLive();
                MandatoryVideoOverlay.Instance.UpdateVolume();
            });
            video.ValueChanged += (_, e) => Edit(s => s.VideoVolume = (int)e.NewValue, MandatoryVideoOverlay.Instance.UpdateVolume);
            duck.ValueChanged += (_, e) => Edit(s => s.DuckingLevel = (int)e.NewValue);
            duckOn.IsCheckedChanged += (_, _) => Edit(s => s.AudioDuckingEnabled = duckOn.IsChecked ?? true, () =>
            {
                // WPF: turning ducking off restores every app we ducked, now.
                if (duckOn.IsChecked == false) LibVlcAudio.Instance?.ForceUnduck();
            });
            exclude.IsCheckedChanged += (_, _) => Edit(s => s.ExcludeBambiCloudFromDucking = exclude.IsChecked ?? true);
            output.SelectionChanged += (_, _) => SelectDevice();
            refresh.Click += (_, _) => _ = RefreshDevicesAsync(force: true);
            test.Click += async (_, _) => await TestAudioAsync(TopLevel.GetTopLevel(_owner) as Window);

            owner.AttachedToVisualTree += (_, _) =>
            {
                Changed += Sync;
                _service = CoreSettings.Service;
                if (_service != null) _service.CurrentReplaced += OnReplaced;
                Sync();
                if (_devices is null) _ = RefreshDevicesAsync(force: false);
            };
            owner.DetachedFromVisualTree += (_, _) =>
            {
                Changed -= Sync;
                if (_service != null) _service.CurrentReplaced -= OnReplaced;
                _service = null;
            };
        }

        private void OnReplaced() => Dispatcher.UIThread.Post(Sync);

        /// <summary>Paints every control from settings without raising an edit.</summary>
        internal void Sync()
        {
            var s = CoreSettings.Current;
            _syncing = true;
            try
            {
                // Only move a slider that disagrees, so a drag in progress is never yanked back.
                if ((int)_master.Value != s.MasterVolume) _master.Value = s.MasterVolume;
                if ((int)_video.Value != s.VideoVolume) _video.Value = s.VideoVolume;
                if ((int)_duck.Value != s.DuckingLevel) _duck.Value = s.DuckingLevel;
                SetValueText(_txtMaster, $"{s.MasterVolume}%");
                SetValueText(_txtVideo, $"{s.VideoVolume}%");
                SetValueText(_txtDuck, $"{s.DuckingLevel}%");
                _duckOn.IsChecked = s.AudioDuckingEnabled;
                _exclude.IsChecked = s.ExcludeBambiCloudFromDucking;

                var devices = _devices ?? Array.Empty<LibVlcAudio.OutputDevice>();
                if (!ReferenceEquals(_output.ItemsSource, devices)) _output.ItemsSource = devices;
                // An AUHAL selection requires its exact live identifier and label.
                // Keep the WPF fallback by name for other device lists.
                var mac = OperatingSystem.IsMacOS() &&
                    (MacOutputDevices.IsMacId(s.AudioOutputDeviceId) || devices.Any(d => MacOutputDevices.IsMacId(d.Id)));
                _output.SelectedItem = mac
                    ? MacOutputDevices.Selection(devices, s.AudioOutputDeviceId, s.AudioOutputDeviceName)
                    : devices.FirstOrDefault(d => s.AudioOutputDeviceId.Length > 0 && d.Id == s.AudioOutputDeviceId)
                    ?? devices.FirstOrDefault(d => s.AudioOutputDeviceName.Length > 0
                                                   && string.Equals(d.Name, s.AudioOutputDeviceName, StringComparison.OrdinalIgnoreCase))
                    ?? devices.FirstOrDefault();
            }
            finally { _syncing = false; }
        }

        private void Edit(Action<Models.AppSettings> write, Action? live = null)
        {
            if (_syncing) return;
            write(CoreSettings.Current);
            CoreSettings.Save(); // debounced, so per slider tick is fine (WPF ApplySettingsLive)
            try { live?.Invoke(); } catch (Exception ex) { Log.Debug(ex, "[Audio] live apply"); }
            Changed?.Invoke();
        }

        private void SelectDevice()
        {
            if (_syncing || _output.SelectedItem is not LibVlcAudio.OutputDevice dev) return;
            var s = CoreSettings.Current;
            if (s.AudioOutputDeviceId == dev.Id && s.AudioOutputDeviceName == dev.Name) return;
            s.AudioOutputDeviceId = dev.Id;
            s.AudioOutputDeviceName = dev.Name;
            CoreSettings.Save();
            if (!OperatingSystem.IsMacOS())
                Log.Information("Audio output device set to '{Name}' (id={Id})", dev.Name, dev.Id.Length == 0 ? "(default)" : dev.Id);
            Changed?.Invoke();
        }

        /// <summary>The refresh button, and the first time any surface is shown. Runs off the UI thread so
        /// a slow or wedged pactl never freezes Settings; every surface shares the latest list.</summary>
        private static Task RefreshDevicesAsync(bool force)
        {
            if (!force && !_refreshTask.IsCompleted) return _refreshTask;
            var gen = Interlocked.Increment(ref _refreshGeneration);
            var enumerate = Enumerate;
            var task = RunRefreshAsync(gen, enumerate);
            _refreshTask = task;
            return task;
        }

        private static async Task RunRefreshAsync(int gen, Func<IReadOnlyList<LibVlcAudio.OutputDevice>> enumerate)
        {
            IReadOnlyList<LibVlcAudio.OutputDevice> list;
            try
            {
                list = await Task.Run(enumerate).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!OperatingSystem.IsMacOS())
                    Log.Debug(ex, "[Audio] output device enumeration failed");
                return;
            }
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (gen != Volatile.Read(ref _refreshGeneration)) return;
                    _devices = list;
                    if (OperatingSystem.IsMacOS()) AwaitLiveOutputs(gen, list);
                    Changed?.Invoke();
                });
            }
            catch (OperationCanceledException) { }
        }

        private static void AwaitLiveOutputs(int gen, IReadOnlyList<LibVlcAudio.OutputDevice> list)
        {
            MacOutputDevices.Shared.OnNextList(null);
            if (list.Count != 1 || list[0].Id.Length != 0) return;
            MacOutputDevices.Shared.OnNextList(outputs => Dispatcher.UIThread.Post(() =>
            {
                if (gen != Volatile.Read(ref _refreshGeneration) || !ReferenceEquals(_devices, list)) return;
                _devices = list.Concat(outputs).ToArray();
                Changed?.Invoke();
            }));
        }

        internal static async Task TestAudioAsync(Window? owner)
        {
            if (_testingAudio) return;
            _testingAudio = true;
            try
            {
                // Off the UI thread, as WPF (#686): the probe walks folders and asks the sound server.
                var result = await Task.Run(BuildDiagnostics);
                if (!OperatingSystem.IsMacOS())
                    Log.Information("[AudioDiag] Test requested:\n{Result}", result);
                await ShowDiagnostics(owner, result, Dialogs.MessageIcon.Information);
            }
            catch (Exception ex)
            {
                if (!OperatingSystem.IsMacOS())
                    Log.Warning(ex, "[AudioDiag] Test failed");
                await ShowDiagnostics(owner, $"Audio diagnostics failed: {ex.Message}", Dialogs.MessageIcon.Warning);
            }
            finally { _testingAudio = false; }
        }

        /// <summary>WPF AudioService.TestAudioPlayback, with LibVLC in place of WaveOut.</summary>
        internal static string BuildDiagnostics()
        {
            var baseDir = AppContext.BaseDirectory;
            var soundsDir = Path.Combine(baseDir, "Resources", "sounds");
            var sb = new StringBuilder("=== Audio Diagnostics ===\n");
            CountLine(sb, soundsDir, "Resources/sounds/", SearchOption.AllDirectories);
            CountLine(sb, Path.Combine(baseDir, "Resources", "sub_audio"), "Resources/sub_audio/", SearchOption.TopDirectoryOnly);

            if (CoreAudio.PlayOneShotProvider is null)
            {
                sb.AppendLine("Audio device: FAILED (LibVLC is not loaded - install libvlc / VLC)");
                return sb.ToString();
            }
            var s = CoreSettings.Current;
            // On Windows the lines read as WPF's (AudioService.cs:592, 626-627): the waveOut device number the
            // chosen output maps to (-1 = the default device), and "Windows volume mixer". Linux has no waveOut
            // numbers, so it names the device instead (a platform limit, named in the parity log).
            int? deviceNumber = DiagnosticsIsWindows ? WaveOutDeviceNumber(s.AudioOutputDeviceId, s.AudioOutputDeviceName, WaveOutProducts()) : null;
            sb.AppendLine(deviceNumber is { } n
                ? $"Audio device: OK (device #{n})"
                : $"Audio device: OK ({(s.AudioOutputDeviceName.Length > 0 ? s.AudioOutputDeviceName : "system default")})");

            var playFile = new[] { "chime1.mp3", "lvup.mp3", Path.Combine("bubbles", "Pop.mp3") }
                .Select(f => Path.Combine(soundsDir, f)).FirstOrDefault(File.Exists);
            if (playFile is null)
            {
                sb.AppendLine("WARNING: No test sound files found to play");
                return sb.ToString();
            }
            CoreAudio.PlayOneShot(playFile, 0.5f, "audio-test"); // fixed 50%, bypasses the master curve
            if (deviceNumber is { } d)
            {
                sb.AppendLine($"Playing: {Path.GetFileName(playFile)} at 50% volume (device #{d})");
                sb.AppendLine("If you can't hear this, check Windows volume mixer.");
            }
            else
            {
                sb.AppendLine($"Playing: {Path.GetFileName(playFile)} at 50% volume");
                sb.AppendLine("If you can't hear this, check your system volume mixer.");
            }

            sb.AppendLine($"\nMaster Volume: {s.MasterVolume}%");
            sb.AppendLine($"Whispers Enabled: {s.SubAudioEnabled}");
            sb.AppendLine($"Whispers Muted: {s.SubAudioMuted}");
            sb.AppendLine($"Whisper Volume: {s.SubAudioVolume}%");
            sb.AppendLine($"Flash Audio Enabled: {s.FlashAudioEnabled}");
            var effectiveWhisperVol = Math.Pow((s.SubAudioVolume / 100.0) * (s.MasterVolume / 100.0), 1.5) * 100;
            sb.AppendLine($"Effective Whisper Volume: {effectiveWhisperVol:F1}%");
            return sb.ToString();
        }

        /// <summary>Seam: the diagnostics read as WPF's Windows text (tests drive both halves).</summary>
        internal static bool DiagnosticsIsWindows = OperatingSystem.IsWindows();

        /// <summary>Seam: the legacy waveOut product names, in driver-number order (winmm on Windows).</summary>
        internal static Func<IReadOnlyList<string>> WaveOutProducts = ReadWaveOutProducts;

        /// <summary>
        /// WPF AudioService.ResolvePreferredWaveOutDeviceNumber (:307-383), the number its diagnostics print: no
        /// chosen output is -1 (WAVE_MAPPER); otherwise the bracketed driver part of the friendly name, matched by
        /// prefix either way against each waveOut product name (truncated to 31 characters by the legacy API),
        /// or the whole friendly name containing it; no match is -1.
        /// </summary>
        internal static int WaveOutDeviceNumber(string? chosenId, string? friendly, IReadOnlyList<string> products)
        {
            if (string.IsNullOrEmpty(chosenId) || string.IsNullOrEmpty(friendly)) return -1;
            string driverName = friendly;
            int open = friendly.IndexOf('(');
            int close = friendly.LastIndexOf(')');
            if (open >= 0 && close > open) driverName = friendly.Substring(open + 1, close - open - 1).Trim();
            for (int i = 0; i < products.Count; i++)
            {
                var product = products[i] ?? "";
                if (product.Length == 0) continue;
                if (driverName.StartsWith(product, StringComparison.OrdinalIgnoreCase)
                    || product.StartsWith(driverName, StringComparison.OrdinalIgnoreCase)
                    || friendly.IndexOf(product, StringComparison.OrdinalIgnoreCase) >= 0)
                    return i;
            }
            return -1;
        }

        private static IReadOnlyList<string> ReadWaveOutProducts()
        {
            var list = new List<string>();
            if (!OperatingSystem.IsWindows()) return list;
            try
            {
                uint count = waveOutGetNumDevs();
                for (uint i = 0; i < count; i++)
                {
                    var caps = new WaveOutCaps();
                    list.Add(waveOutGetDevCapsW((UIntPtr)i, ref caps, (uint)System.Runtime.InteropServices.Marshal.SizeOf<WaveOutCaps>()) == 0
                        ? caps.szPname ?? "" : "");
                }
            }
            catch (Exception ex) { Log.Debug("[AudioDiag] waveOut enumeration: {E}", ex.Message); }
            return list;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct WaveOutCaps
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
            public uint dwSupport;
        }

        [System.Runtime.InteropServices.DllImport("winmm.dll")]
        private static extern uint waveOutGetNumDevs();

        [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint waveOutGetDevCapsW(UIntPtr uDeviceID, ref WaveOutCaps pwoc, uint cbwoc);

        private const int FileCountProbeCap = 5000; // diagnostic only: never walk a whole tree (#686)

        private static void CountLine(StringBuilder sb, string dir, string label, SearchOption option)
        {
            if (!Directory.Exists(dir)) { sb.AppendLine($"WARNING: {label} directory MISSING"); return; }
            var n = Directory.EnumerateFiles(dir, "*", option).Take(FileCountProbeCap + 1).Count();
            sb.AppendLine($"{label}: {(n > FileCountProbeCap ? $"{FileCountProbeCap}+" : n.ToString())} files");
        }
    }
}
