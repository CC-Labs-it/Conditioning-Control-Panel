using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Serilog;

namespace ConditioningControlPanel.Services
{
    public enum HapticTestResult
    {
        Success,
        NotConnected,
        Unreachable
    }

    /// <summary>
    /// Facade over the v2 haptics engine.
    ///
    /// Every public method that existed before v6.7 still exists with the same signature, so all
    /// ~25 consumer call sites compile untouched — but none of them talk to a device any more.
    /// They post SEMANTIC events (<see cref="PostEvent"/>) or set CONTINUOUS layers
    /// (<see cref="SetLayer"/>) on <see cref="HapticMixer"/>, which owns mixing, safety and the
    /// single 10 Hz output loop.
    ///
    /// Bugs this rewrite closes:
    ///  - ConnectAsync used to force <c>Settings.Enabled = true</c> behind the user's back.
    ///  - Two CancellationTokenSources (flash decay, video vibe) were cancelled and disposed from
    ///    fire-and-forget continuations, throwing ObjectDisposedException into
    ///    UnobservedTaskException. The mixer schedules everything on its own loop, so both are gone.
    ///  - <c>_currentEventType</c> was a single unsynchronized string shared by every feature.
    ///  - <c>Dispose</c> did <c>DisconnectAsync().Wait(1000)</c> on the UI thread during shutdown.
    ///  - <c>RampUpAsync</c> had no callers and drove the device directly (kept as a thin shim).
    ///  - The premium/enabled gate was re-checked (inconsistently) in every method; it is now
    ///    evaluated once, inside the mixer.
    /// </summary>
    public class HapticService : IDisposable
    {
        private readonly HapticDeviceManager _deviceManager;
        private readonly HapticMixer _mixer;
        private bool _disposed;

        private System.Threading.Timer? _pingTimer;
        private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);
        // A single failed ping used to drop the device immediately, so one transient blip
        // (Wi-Fi hiccup, device momentarily busy) killed the connection until the user manually
        // reconnected (#302). Require several consecutive failures (~90s) before giving up.
        private int _consecutivePingFailures;
        private const int MaxConsecutivePingFailures = 3;

        /// <summary>Latest sequence per event kind, so flipping a feature toggle off mid-pattern
        /// still stops that pattern (and only that one).</summary>
        private readonly Dictionary<HapticEventKind, HapticSequence> _liveByKind = new();
        private readonly object _liveGate = new();

        public event EventHandler<bool>? ConnectionChanged;

        /// <summary>Head seam for EMI Desk moments (WPF: App.EmiDesk.Fire). Null = no desk.</summary>
        public static Action<string, object?>? EmiDeskFire;
        public event EventHandler<string>? DeviceDiscovered;
        public event EventHandler<string>? Error;
        public event EventHandler<string>? HapticTriggered;

        public HapticSettings Settings { get; }

        /// <summary>The mixer. New code should prefer PostEvent/SetLayer on this service.</summary>
        public HapticMixer Mixer => _mixer;
        /// <summary>Device registry (roles, trims, battery, capabilities) for the Phase E UI.</summary>
        public HapticDeviceManager DeviceManager => _deviceManager;

        /// <summary>PHASE F: two-way toy input (buttons, user-override back-off). Never null.
        /// Constructed here rather than in App.OnStartup because Phase F does not touch
        /// App.xaml.cs — see docs/HAPTICS_OVERHAUL_PLAN.md.</summary>
        public ToyInputService ToyInput { get; }

        /// <summary>PHASE F: .funscript auto-load + playback. Never null; VideoService drives it
        /// through <c>App.Haptics.FunScript</c>.</summary>
        public FunScriptService FunScript { get; }

        public bool IsConnected => _deviceManager.IsConnected;
        public string ProviderName => _deviceManager.ProviderNames;
        public bool IsButtplugProvider => Settings.Provider == HapticProviderType.Buttplug
            || Settings.V2.Provider("buttplug").Enabled;

        /// <summary>
        /// Pure anticipation rule (#1052). The delay exists ONLY to give a real motor its spin-up
        /// head start: Buttplug.io round-trips at roughly 1.3s, a direct provider at roughly 250ms,
        /// and SubliminalService waits it out BEFORE drawing the card so the pulse and the text
        /// land together. With no toy connected there is nothing to spin up, so every one of those
        /// milliseconds was pure lag - a subliminal that is instant with haptics OFF arrived 1.3s
        /// late with haptics merely ENABLED, which is what the lag repro shows.
        /// Gated on the master toggle, an actually-connected device, AND the subliminal routing row
        /// (a disabled row means PostEvent returns Completed without touching a motor).
        /// </summary>
        internal static int ResolveSubliminalAnticipationMs(bool hapticsEnabled, bool deviceConnected,
            bool subliminalRuleEnabled, bool isButtplugProvider)
        {
            if (!subliminalRuleEnabled) return 0;
            return ResolveProviderLatencyMs(hapticsEnabled, deviceConnected, isButtplugProvider);
        }

        /// <summary>
        /// Pure TRANSPORT-latency rule: how far ahead of the moment a command must leave here to
        /// reach a real motor on time. Buttplug.io round-trips at roughly 1.3s, a direct provider at
        /// roughly 250ms, and nothing at all is in flight with no device connected.
        /// This is deliberately independent of any routing row - <see cref="AudioSyncService"/>
        /// uses it as the look-ahead for the audio/funscript-synced track, which has nothing to do
        /// with whether the user routes SUBLIMINALS to their toy (the two were briefly conflated
        /// while fixing #1052).
        /// </summary>
        internal static int ResolveProviderLatencyMs(bool hapticsEnabled, bool deviceConnected,
            bool isButtplugProvider)
        {
            if (!hapticsEnabled || !deviceConnected) return 0;
            return isButtplugProvider ? 1300 : 250;
        }

        /// <summary>
        /// Transport latency to a connected toy, in ms. The look-ahead the audio-synced haptic
        /// track runs on. 0 when nothing is connected. See <see cref="ResolveProviderLatencyMs"/>.
        /// </summary>
        public int ProviderLatencyMs => ResolveProviderLatencyMs(
            Settings.Enabled, IsConnected, IsButtplugProvider);

        /// <summary>
        /// Head start the subliminal visual gives the toy so the pulse and the card land together.
        /// 0 unless a device is actually connected and routed - see
        /// <see cref="ResolveSubliminalAnticipationMs"/>.
        /// </summary>
        public int SubliminalAnticipationMs => ResolveSubliminalAnticipationMs(
            Settings.Enabled, IsConnected,
            Settings.V2.Rule(HapticEventKind.SubliminalTrigger).Enabled, IsButtplugProvider);

        public List<string> ConnectedDevices
        {
            get
            {
                var list = new List<string>();
                foreach (var d in _deviceManager.Devices)
                    list.Add(string.IsNullOrWhiteSpace(d.Nickname) ? d.Name : d.Nickname);
                return list;
            }
        }

        public HapticService(HapticSettings settings)
        {
            Settings = settings;
            Settings.EnsureV2Migrated();

            _deviceManager = new HapticDeviceManager(settings);
            _mixer = new HapticMixer(_deviceManager, settings);

            _deviceManager.ConnectionChanged += (s, connected) =>
            {
                try { ConnectionChanged?.Invoke(this, connected); } catch { }

                // EMI Desk (MOMENTS `hapticsConnected`). The CONNECTING edge only - the providers
                // raise this event for both edges, and "it went away" is not a beat anybody wrote
                // lines for. The name is whatever the device registry calls it (nickname first),
                // lowercase like every other {target}; with none to hand the ctx is omitted and the
                // one line in the pool that names a toy is skipped by the engine.
                if (!connected) return;
                try
                {
                    var devices = ConnectedDevices;
                    var name = devices.Count > 0 ? devices[0]?.ToLowerInvariant() : null;
                    EmiDeskFire?.Invoke("hapticsConnected",
                        string.IsNullOrWhiteSpace(name) ? null : new { target = name });
                }
                catch { }
            };
            _deviceManager.DeviceDiscovered += (s, name) => { try { DeviceDiscovered?.Invoke(this, name); } catch { } };
            _deviceManager.Error += (s, error) => { try { Error?.Invoke(this, error); } catch { } };
            _mixer.Activity += (s, msg) => { try { HapticTriggered?.Invoke(this, msg); } catch { } };

            // Phase F services. Self-initialised here on purpose: App.xaml.cs belongs to the UI
            // rebuild, so nothing in Phase F may register services there. Both are inert until a
            // provider raises an input event / a video with a script starts.
            ToyInput = new ToyInputService(_deviceManager, _mixer, settings);
            FunScript = new FunScriptService(this, settings);

            Settings.PropertyChanged += OnSettingsChanged;
            _mixer.Start();
        }

        private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            // Master toggle off => everything stops right now.
            if (e.PropertyName == nameof(HapticSettings.Enabled) && !Settings.Enabled)
            {
                // Device tests can write directly to providers outside the mixer.
                PanicStop();
                return;
            }

            // A feature turned off mid-pattern stops THAT pattern (the old code stopped the
            // device outright, which also killed unrelated features).
            switch (e.PropertyName)
            {
                case nameof(HapticSettings.BubblePopEnabled) when !Settings.BubblePopEnabled: CancelKind(HapticEventKind.BubblePop); break;
                case nameof(HapticSettings.FlashDisplayEnabled) when !Settings.FlashDisplayEnabled: CancelKind(HapticEventKind.FlashDecay); break;
                case nameof(HapticSettings.FlashClickEnabled) when !Settings.FlashClickEnabled: CancelKind(HapticEventKind.FlashClick); break;
                case nameof(HapticSettings.TargetHitEnabled) when !Settings.TargetHitEnabled: CancelKind(HapticEventKind.VideoTargetHit); break;
                case nameof(HapticSettings.SubliminalEnabled) when !Settings.SubliminalEnabled: CancelKind(HapticEventKind.SubliminalTrigger); break;
                case nameof(HapticSettings.LevelUpEnabled) when !Settings.LevelUpEnabled: CancelKind(HapticEventKind.LevelUp); break;
                case nameof(HapticSettings.AchievementEnabled) when !Settings.AchievementEnabled:
                    CancelKind(HapticEventKind.Achievement);
                    CancelKind(HapticEventKind.QuestComplete);
                    CancelKind(HapticEventKind.AvatarEasterEgg);
                    break;
                case nameof(HapticSettings.BouncingTextEnabled) when !Settings.BouncingTextEnabled: CancelKind(HapticEventKind.BouncingTextBounce); break;
                case nameof(HapticSettings.BlinkEnabled) when !Settings.BlinkEnabled: CancelKind(HapticEventKind.BlinkPulse); break;
                case nameof(HapticSettings.VideoEnabled) when !Settings.VideoEnabled: _mixer.SetLayer(HapticLayer.Video, 0); break;
            }
        }

        /// <summary>
        /// The v2 routing rows are plain POCOs and raise no PropertyChanged, so
        /// <see cref="OnSettingsChanged"/> only ever sees the LEGACY properties. The routing UI must
        /// call this after it edits a row: turning a row off has to cancel anything of that kind
        /// still playing, exactly like flipping the old toggle did.
        /// Safe to call from the UI thread; never throws.
        /// </summary>
        public void NotifyRuleChanged(HapticEventKind kind)
        {
            try
            {
                if (_disposed) return;
                if (Settings.V2.Rule(kind).Enabled) return;

                CancelKind(kind);
                // The avatar easter egg rides the Achievement row (it has no row of its own),
                // so silencing that row must silence it too. Quests now post QuestComplete and
                // have their own row, so they cancel via their own kind.
                if (kind == HapticEventKind.Achievement)
                {
                    CancelKind(HapticEventKind.AvatarEasterEgg);
                }
            }
            catch (Exception ex) { Log.Debug("NotifyRuleChanged({Kind}) failed: {E}", kind, ex.Message); }
        }

        // ================================================================== connection

        public async Task<bool> ConnectAsync()
        {
            await DisconnectAsync();

            // NOTE: deliberately does NOT set Settings.Enabled = true. Connecting a toy is not
            // consent to start buzzing; the master toggle is the user's.
            Log.Information("Connecting haptic providers");
            var result = await _deviceManager.ConnectAsync(CancellationToken.None);
            if (result)
            {
                _mixer.Start();
                StartPingTimer();
            }
            else
            {
                Error?.Invoke(this, "No haptic provider connected");
            }
            return result;
        }

        public async Task DisconnectAsync()
        {
            StopPingTimer();
            _mixer.ClearAll();
            await _deviceManager.DisconnectAsync();
        }

        private void StartPingTimer()
        {
            _consecutivePingFailures = 0;
            _pingTimer?.Dispose();
            _pingTimer = new System.Threading.Timer(_ => _ = PingTickAsync(), null, PingInterval, PingInterval);
        }

        private void StopPingTimer()
        {
            _pingTimer?.Dispose();
            _pingTimer = null;
        }

        private async Task PingTickAsync()
        {
            try
            {
                if (!_deviceManager.IsConnected) return;

                var ok = await _deviceManager.PingAsync();
                if (ok)
                {
                    _consecutivePingFailures = 0;
                    return;
                }

                _consecutivePingFailures++;
                if (_consecutivePingFailures < MaxConsecutivePingFailures)
                {
                    Log.Warning("Haptic ping failed ({Count}/{Max}) — device briefly unreachable, will retry before disconnecting",
                        _consecutivePingFailures, MaxConsecutivePingFailures);
                    return;
                }

                Log.Warning("Haptic ping failed {Max}x consecutively — device unreachable, marking disconnected", MaxConsecutivePingFailures);
                _consecutivePingFailures = 0;
                await _deviceManager.DisconnectAsync();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Haptic ping tick error (non-fatal)");
            }
        }

        // ================================================================== new first-class API

        /// <summary>
        /// Fire a semantic event. The routing matrix decides whether it plays, how hard, with
        /// which pattern and at which toy role. This is the API new consumers should call.
        /// </summary>
        public HapticSequence PostEvent(HapticEventKind kind, double? intensityOverride = null)
            => PostEvent(kind, intensityOverride, null, null, 0);

        /// <summary>Set a continuous 0..1 source. Layers combine by MAX; transients ride over them.
        /// <paramref name="autoZeroMs"/> makes the layer self-clear (live sliders).</summary>
        public void SetLayer(HapticLayer layer, double value, int autoZeroMs = 0)
            => _mixer.SetLayer(layer, value, autoZeroMs);

        public double GetLayer(HapticLayer layer) => _mixer.GetLayer(layer);

        // ---------------------------------------------------------------- Phase F additions

        /// <summary>
        /// PHASE F: set a continuous layer as a per-vibration-motor breakdown (audio band-split).
        /// Toys with fewer than two Vibrate actuators transparently fall back to
        /// <c>max(perMotor)</c>, i.e. exactly today's behaviour. Null clears the breakdown.
        /// </summary>
        public void SetLayerPerActuator(HapticLayer layer, double[]? perMotor)
            => _mixer.SetLayerPerActuator(layer, perMotor);

        /// <summary>PHASE F: back the continuous layers off for a while (the user reached for the
        /// toy themselves). Transient events still fire.</summary>
        public void SuppressContinuousLayers(int seconds)
            => _mixer.SuppressLayersUntil(DateTime.UtcNow.AddSeconds(Math.Max(0, seconds)));

        /// <summary>Highest number of Vibrate actuators on any connected, enabled toy
        /// (Edge = 2, Lapis = 3). 0 when nothing vibrating is connected.</summary>
        public int MaxVibrateMotors
        {
            get
            {
                int best = 0;
                try
                {
                    foreach (var d in _deviceManager.Devices)
                    {
                        if (!d.Enabled || !d.IsConnected) continue;
                        int n = 0;
                        foreach (var a in d.Actuators) if (a.Type == ActuatorType.Vibrate) n++;
                        if (n > best) best = n;
                    }
                }
                catch { }
                return best;
            }
        }

        /// <summary>True when at least one connected toy has an absolute Position actuator
        /// (Solace Pro). FunScript uses this to decide position vs. vibration rendering.</summary>
        public bool HasPositionActuator
        {
            get
            {
                try
                {
                    foreach (var d in _deviceManager.Devices)
                    {
                        if (!d.Enabled || !d.IsConnected) continue;
                        foreach (var a in d.Actuators) if (a.Type == ActuatorType.Position) return true;
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>
        /// PHASE F: absolute stroke placement, 0..1, on every connected toy that has a Position
        /// actuator. An active script takes priority over automatically generated strokes.
        /// </summary>
        public Task SetPositionAsync(double position01, CancellationToken ct = default)
            => SetPositionFrameAsync(position01, null, ct);

        internal async Task SetPositionFrameAsync(double position01, Dictionary<string, ScriptFrame>? frames,
                                                  CancellationToken ct = default)
        {
            var panic = Volatile.Read(ref _panicCount);
            List<HapticDevice>? targets = null;
            try
            {
                foreach (var d in _deviceManager.Devices)
                {
                    if (!d.Enabled || !d.IsConnected) continue;
                    foreach (var a in d.Actuators)
                    {
                        if (a.Type != ActuatorType.Position) continue;
                        (targets ??= new List<HapticDevice>()).Add(d);
                        break;
                    }
                }
            }
            catch { }

            if (targets == null) return;
            // Dispatch the same frame to all devices now. A slow acknowledgement
            // on one must never delay an old frame until after the video stopped.
            var sends = new List<Task>(targets.Count);
            foreach (var d in targets)
            {
                if (ct.IsCancellationRequested || panic != Volatile.Read(ref _panicCount)) break;
                // Only touch the script's dictionary synchronously under its render
                // lock. A busy toy must not repeat placements on the other toys.
                ScriptFrame? frame = null;
                if (frames != null)
                {
                    if (frames.TryGetValue(d.DeviceKey, out var previous) && !previous.Retry) continue;
                    frames[d.DeviceKey] = frame = new ScriptFrame();
                }
                sends.Add(SendFrameAsync(d, frame));
            }
            await Task.WhenAll(sends).ConfigureAwait(false);

            async Task SendFrameAsync(HapticDevice d, ScriptFrame? frame)
            {
                try { await _mixer.SetPositionFrameAsync(d.DeviceKey, position01, frame, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Log.Debug("SetPositionAsync failed for {Key}: {E}", d.DeviceKey, ex.Message); }
            }
        }

        // A suspend flush is temporary. ShutdownStopBlocking would disable the mixer permanently.
        public void FlushForSuspend()
        {
            FunScript.OnVideoStopped();
            var budget = TimeSpan.FromMilliseconds(1500);
            try { Task.Run(() => _mixer.FlushStopAsync(budget)).Wait(budget); }
            catch (Exception ex) { Log.Debug(ex, "Haptic suspend flush failed"); }
        }

        /// <summary>Everything off NOW, bypassing throttles and unchanged-send suppression.</summary>
        public void PanicStop()
        {
            Interlocked.Increment(ref _panicCount);   // row B91: a Test waiting on its ping reads this
            _mixer.PanicStop();
            FunScript.OnVideoStopped();
            // A per-toy test drives the provider AROUND the mixer, so the mixer's stop cannot end it:
            // Cancel level output here. A position test must not move again to park.
            try { System.Threading.Interlocked.Exchange(ref _aroundMixerCts, new CancellationTokenSource()).Cancel(); } catch { }
        }

        private CancellationTokenSource _aroundMixerCts = new();

        /// <summary>Row B91: how many haptics panic stops ran (the panic pass's toy row and the Haptics page's own
        /// PANIC STOP both land in <see cref="PanicStop"/>).</summary>
        private int _panicCount;

        private readonly object _companionGate = new();
        private HapticSequence? _companionSequence;

        // A new companion command replaces its predecessor, even across replies. Never cancel other effects.
        internal async Task PlayCompanionAsync(double intensity, int durationMs, CancellationToken token)
        {
            HapticSequence sequence;
            lock (_companionGate)
            {
                if (token.IsCancellationRequested || _disposed) return;
                _companionSequence?.Cancel();
                _companionSequence = null;
                if (durationMs <= 0 || !(intensity > 0)) return;
                var steps = HapticPatterns.Render(VibrationMode.Pulse, intensity, durationMs, HapticMixer.CompanionPriority);
                sequence = _companionSequence = _mixer.Play(steps);
            }
            using var registration = token.Register(sequence.Cancel);
            try { await sequence.Completion.ConfigureAwait(false); }
            finally
            {
                lock (_companionGate)
                    if (ReferenceEquals(_companionSequence, sequence)) _companionSequence = null;
            }
        }

        /// <summary>Play a rendered pattern with an explicit priority (the DtRH director's tiers).</summary>
        public async Task PlayPatternAsync(double intensity, int durationMs, VibrationMode mode,
                                           int priority, ToyRole target = ToyRole.All,
                                           CancellationToken token = default)
        {
            var steps = HapticPatterns.Render(mode, intensity, durationMs, priority, target);
            var seq = _mixer.Play(steps);
            if (!token.CanBeCanceled) { await seq.Completion; return; }
            using var reg = token.Register(seq.Cancel);
            try { await seq.Completion; } catch (OperationCanceledException) { }
        }

        /// <summary>
        /// The pattern lab's Play on "All toys". Same contract as TestAsync/TestDeviceAsync: the
        /// master toggle is waived for the length of the pattern, premium is not. False means
        /// nothing played.
        /// </summary>
        public async Task<bool> TestPatternAsync(double intensity, int durationMs, VibrationMode mode, CancellationToken token = default)
        {
            if (_disposed || token.IsCancellationRequested || !double.IsFinite(intensity) || intensity <= 0) return false;
            var devices = _deviceManager.Devices;
            if (devices.Count > 0 && !devices.Any(d => d.IsConnected && d.Enabled
                    && (HasLevelActuator(d) || HapticMixer.IsStrokeOnly(d.Actuators)))) return false;
            durationMs = Math.Clamp(durationMs, 100, 8000);
            _mixer.AllowTestWindow(durationMs + 2000);
            if (!_mixer.IsGateOpen) return false;

            var steps = HapticPatterns.Render(mode, Math.Min(intensity, 1.0),
                                              durationMs, priority: 5);
            var seq = _mixer.Play(steps, isTest: true);
            using var reg = token.Register(seq.Cancel);
            try { await seq.Completion.ConfigureAwait(false); } catch (OperationCanceledException) { return false; }
            return !token.IsCancellationRequested;
        }

        /// <summary>True when only the Test buttons can reach a toy: the master toggle is off.</summary>
        public bool IsMasterOff => !Settings.Enabled;

        private HapticSequence PostEvent(HapticEventKind kind, double? intensityOverride,
                                         int? durationOverride, VibrationMode? modeOverride, int priority)
        {
            var rule = Settings.V2.Rule(kind);
            if (!rule.Enabled) return HapticSequence.Completed();

            // A slider at 0 means SILENCE for this event. Clamping up to the perceptible floor
            // turned a zeroed routing row (or a zeroed per-action config) into a 6% pulse.
            var requested = intensityOverride ?? rule.Intensity;
            if (requested <= 0.01) return HapticSequence.Completed();

            var intensity = Math.Clamp(requested, MinPerceptibleIntensity, 1.0);
            var mode = modeOverride ?? rule.Mode;
            var duration = durationOverride ?? DefaultDurationMs(kind);

            var steps = HapticPatterns.Render(mode, intensity, duration, priority, rule.Target);
            var seq = _mixer.Play(steps);
            TrackKind(kind, seq);
            Announce(kind.ToString(), intensity);
            return seq;
        }

        private static int DefaultDurationMs(HapticEventKind kind) => kind switch
        {
            HapticEventKind.BubblePop => 100,
            HapticEventKind.BouncingTextBounce => 60,
            HapticEventKind.BlinkPulse => 150,
            HapticEventKind.VideoTargetHit => 100,
            HapticEventKind.SubliminalTrigger => 150,
            HapticEventKind.KeywordTrigger => 150,
            HapticEventKind.GazeReward => 150,
            HapticEventKind.AiCommand => 800,
            HapticEventKind.ToyButtonReward => 250,
            _ => 300
        };

        private void TrackKind(HapticEventKind kind, HapticSequence seq)
        {
            lock (_liveGate) _liveByKind[kind] = seq;
        }

        private void CancelKind(HapticEventKind kind)
        {
            HapticSequence? seq;
            lock (_liveGate)
            {
                _liveByKind.TryGetValue(kind, out seq);
                _liveByKind.Remove(kind);
            }
            seq?.Cancel();
        }

        private void Announce(string label, double intensity)
        {
            try { HapticTriggered?.Invoke(this, $"{label}: {(int)(intensity * 100)}%"); } catch { }
        }

        // ================================================================== legacy shims

        /// <summary>
        /// Lowest intensity that still maps to a real vibration level (#516). Mirrors
        /// <see cref="HapticMixer.MinPerceptibleIntensity"/>.
        /// </summary>
        private const double MinPerceptibleIntensity = HapticMixer.MinPerceptibleIntensity;

        /// <summary>Slider value -> intensity. A slider at 0 means SILENCE (the user asked for
        /// none); only a genuinely non-zero request is lifted to the perceptible floor.</summary>
        private static double GetSliderIntensity(double sliderValue)
            => sliderValue <= 0.01 ? 0 : Math.Clamp(sliderValue, MinPerceptibleIntensity, 1.0);

        /// <summary>
        /// Legacy entry point: renders <paramref name="mode"/> as a mixer envelope sequence and
        /// awaits it. The six modes now actually feel different (see <see cref="HapticPatterns"/>).
        /// </summary>
        public Task ApplyVibrationModeAsync(double intensity, int durationMs, VibrationMode mode,
                                            CancellationToken? token = null)
            => PlayPatternAsync(intensity, durationMs, mode, priority: 0, target: ToyRole.All,
                                token: token ?? CancellationToken.None);

        public Task TriggerAsync(string eventType, double sliderIntensity, int durationMs)
        {
            var kind = MapEventType(eventType);
            Log.Debug("TriggerAsync: {Event} -> {Kind} at {Intensity}% for {Duration}ms",
                eventType, kind, (int)(sliderIntensity * 100), durationMs);
            var seq = PostEvent(kind, GetSliderIntensity(sliderIntensity), durationMs, null, 0);
            return seq.Completion;
        }

        private static HapticEventKind MapEventType(string eventType) => eventType switch
        {
            "BubblePop" => HapticEventKind.BubblePop,
            "FlashDisplay" => HapticEventKind.FlashDecay,
            "FlashClick" => HapticEventKind.FlashClick,
            "TargetHit" => HapticEventKind.VideoTargetHit,
            "Subliminal" => HapticEventKind.SubliminalTrigger,
            "Keyword" => HapticEventKind.KeywordTrigger,
            "LevelUp" => HapticEventKind.LevelUp,
            "Achievement" => HapticEventKind.Achievement,
            "Quest" => HapticEventKind.QuestComplete,
            "BouncingText" => HapticEventKind.BouncingTextBounce,
            "Blink" => HapticEventKind.BlinkPulse,
            "Gaze" => HapticEventKind.GazeReward,
            "Dtrh" => HapticEventKind.DtrhAccent,
            _ => HapticEventKind.AiCommand      // remote_control, AI commands, anything ad-hoc
        };

        public async Task<HapticTestResult> TestAsync()
        {
            if (!_deviceManager.IsConnected)
            {
                Log.Warning("TestAsync: Not connected");
                Error?.Invoke(this, "Not connected to any device");
                return HapticTestResult.NotConnected;
            }

            // IsConnected can stay true after a VPN flip breaks routing, so confirm on the wire.
            var panicsBefore = Volatile.Read(ref _panicCount);
            var reachable = await _deviceManager.PingAsync();
            if (!reachable)
            {
                Log.Warning("TestAsync: Device unreachable — likely VPN/network change");
                await _deviceManager.DisconnectAsync();
                Error?.Invoke(this, "Device unreachable");
                return HapticTestResult.Unreachable;
            }
            // Row B91: a panic (or the exit stop) that came while the ping was out wins; the pulses are not played.
            // Reported as an ordinary end so no dialog opens over the stop.
            if (panicsBefore != Volatile.Read(ref _panicCount) || _mixer.IsDraining)
            {
                Log.Information("TestAsync: a stop came during the ping; the test pattern is not played");
                return HapticTestResult.Success;
            }

            Log.Information("TestAsync: Starting test pattern");
            // The test must work even if the user has not flipped the master toggle on yet.
            _mixer.AllowTestWindow(4000);
            // Three steps up the range, on a high priority so ambient layers can't mask them.
            var steps = new List<HapticPulseStep>
            {
                new(0,    new HapticPulse(0.3, 60, 440, 100, 5)),
                new(1100, new HapticPulse(0.6, 60, 440, 100, 5)),
                new(2200, new HapticPulse(1.0, 60, 740, 120, 5)),
            };
            await _mixer.Play(steps, isTest: true).Completion;
            Log.Information("TestAsync: Test pattern completed");
            return HapticTestResult.Success;
        }

        /// <summary>
        /// Play a rendered pattern at ONE device (the Phase E toy-card Test button and the
        /// pattern lab's "play on this toy"). Levels go directly to that device.
        /// Timed positions share the mixer's stroke drive and yield to video scripts.
        /// </summary>
        public Task<bool> TestDeviceAsync(string deviceKey,
                                          VibrationMode mode = VibrationMode.Constant,
                                          double intensity = 0.6, int durationMs = 700,
                                          CancellationToken token = default)
        {
            var run = TestDeviceCoreAsync(deviceKey, mode, intensity, durationMs, token);
            if (run.IsCompleted) return run;
            // Row C40: the exit stop waits for a running Test, so the Test's own final zero lands before the mixer's.
            lock (_runningTests) _runningTests.Add(run);
            run.ContinueWith(t => { lock (_runningTests) _runningTests.Remove(t); }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return run;
        }

        /// <summary>Row C40: the per-toy Tests playing now (they drive the provider around the mixer).</summary>
        private readonly HashSet<Task<bool>> _runningTests = new();

        /// <summary>Row C40: how long the exit stop waits for a running per-toy Test to end with its own zero.</summary>
        internal const int TestExitWaitMs = 1000;

        private async Task<bool> TestDeviceCoreAsync(string deviceKey, VibrationMode mode, double intensity,
                                                     int durationMs, CancellationToken token)
        {
            // Row B91: after the exit stop began a Test never starts (it drives the provider past the mixer's refusal).
            if (_disposed || _mixer.IsDraining || string.IsNullOrEmpty(deviceKey)) return false;

            var device = _deviceManager.Find(deviceKey);
            if (device == null || !device.IsConnected || !device.Enabled) return false;
            if (token.IsCancellationRequested || !double.IsFinite(intensity) || intensity <= 0) return false;
            var positionOnly = !HasLevelActuator(device);
            if (positionOnly && !HapticMixer.IsStrokeOnly(device.Actuators)) return false;

            using var panicLinked = CancellationTokenSource.CreateLinkedTokenSource(token, _aroundMixerCts.Token);
            token = panicLinked.Token;
            durationMs = Math.Clamp(durationMs, 100, 8000);
            // Same contract as TestAsync: works with the master toggle off (AllowTestWindow only
            // waives Settings.Enabled), but premium is still required.
            _mixer.AllowTestWindow(durationMs + 2000);
            if (!_mixer.IsGateOpen) return false;

            if (positionOnly)
            {
                var preview = HapticPatterns.Render(mode, Math.Min(intensity, 1), durationMs, priority: 5);
                var sent = await _mixer.TestPositionPatternAsync(deviceKey, preview,
                    Math.Max(durationMs, HapticPatterns.TotalMs(preview)), token).ConfigureAwait(false);
                if (sent) Announce("Test " + (string.IsNullOrWhiteSpace(device.Nickname) ? device.Name : device.Nickname), intensity);
                return sent;
            }

            var steps = HapticPatterns.Render(mode, Math.Clamp(intensity, MinPerceptibleIntensity, 1.0),
                                              durationMs, priority: 5);
            var total = Math.Max(durationMs, HapticPatterns.TotalMs(steps));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (sw.ElapsedMilliseconds <= total)
                {
                    if (_mixer.IsDraining) break;   // row B91: no level after the exit stop began; the finally sends the zero
                    var raw = HapticPatterns.SampleAt(steps, (int)sw.ElapsedMilliseconds);
                    var level = _mixer.FinishLevel(raw, device.IntensityTrim);
                    await SendDeviceLevelAsync(device, level, token).ConfigureAwait(false);
                    await Task.Delay(HapticMixer.DefaultTickMs, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Debug("TestDeviceAsync failed: {E}", ex.Message); }
            finally
            {
                try { await SendDeviceLevelAsync(device, 0, CancellationToken.None).ConfigureAwait(false); }
                catch { }
                // This test drove the provider AROUND the mixer, so the mixer's idea of what the toy
                // is doing is now fiction — and a single zero can be dropped (Lovense discards a
                // command while an earlier POST is in flight). Invalidating makes the loop re-stamp
                // the real target, which is the only thing that catches a lost final zero.
                try { _mixer.InvalidateDeviceCache(); } catch { }
            }

            Announce("Test " + (string.IsNullOrWhiteSpace(device.Nickname) ? device.Name : device.Nickname), intensity);
            return true;
        }

        /// <summary>True when the toy has at least one actuator the intensity path can actually
        /// drive. Position and Stroke are placement/range, not levels — a toy with nothing but
        /// those requires a single timed position axis for preview.</summary>
        private static bool HasLevelActuator(HapticDevice device)
        {
            foreach (var a in device.Actuators)
                if (a.Type != ActuatorType.Position && a.Type != ActuatorType.Stroke) return true;
            return false;
        }

        private Task SendDeviceLevelAsync(HapticDevice device, double level, CancellationToken token)
        {
            // Row C40: once the exit stop began only a zero goes out (the Test's loop checks too; this closes the gap
            // between its check and its send).
            if (level > 0 && _mixer.IsDraining) return Task.CompletedTask;
            var outputs = new List<ActuatorOutput>(device.Actuators.Count);
            foreach (var a in device.Actuators)
            {
                // Position is placement and Stroke is a range pair — neither is a level.
                if (a.Type == ActuatorType.Position || a.Type == ActuatorType.Stroke) continue;
                var stepCount = Math.Max(1, a.Steps);
                var q = HapticMixer.QuantizeLevel(level, stepCount, _mixer.MasterCap * Math.Clamp(device.IntensityTrim, 0, 1));
                outputs.Add(new ActuatorOutput(a.Type, a.Index, q / (double)stepCount));
            }
            if (outputs.Count == 0) return Task.CompletedTask;
            return _deviceManager.SendAsync(device, outputs, token);
        }

        /// <summary>Stop everything currently playing (transients AND continuous layers).</summary>
        public Task StopAsync()
        {
            FunScript.OnVideoStopped();
            _mixer.ClearAll();
            return Task.CompletedTask;
        }

        /// <summary>
        /// Live intensity control from the slider. Holds the Manual layer at the requested level
        /// and self-clears after 1.5s, matching the old "send a 1.5s vibrate" feel without
        /// leaving the toy running if the user walks away mid-drag.
        /// </summary>
        public Task LiveIntensityUpdateAsync(double intensity)
        {
            if (intensity <= 0)
            {
                _mixer.SetLayer(HapticLayer.Manual, 0);
                Announce("Live", 0);
                return Task.CompletedTask;
            }
            var clamped = Math.Clamp(intensity, 0.01, 1.0);
            _mixer.SetLayer(HapticLayer.Manual, clamped, autoZeroMs: 1500);
            Announce("Live", clamped);
            return Task.CompletedTask;
        }

        /// <summary>
        /// ccp-bugs #1900: how long an audio-sync level holds without a fresh update. The page reports
        /// playback about 30 times a second while it is visible (BrowserAudioSyncScript, 33 ms) and a
        /// background tab's timers run once a second at worst, so 2 s is far above any normal gap; a page
        /// that stops reporting with no pause or end message (a hidden page stops its animation frames)
        /// no longer leaves the toy running at its last level. Per instance for tests.
        /// </summary>
        internal const int DefaultAudioSyncHoldMs = 2000;
        internal int AudioSyncHoldMs { get; set; } = DefaultAudioSyncHoldMs;

        /// <summary>
        /// Continuous intensity for audio-synced playback. Called at 20-50 Hz by AudioSyncService;
        /// this now costs a lock and an array write — the 10 Hz mixer loop does the sending.
        /// </summary>
        public Task SetSyncIntensityAsync(double intensity)
        {
            if (!Settings.AudioSync.Enabled)
            {
                _mixer.SetLayer(HapticLayer.AudioSync, 0);
                return Task.CompletedTask;
            }
            _mixer.SetLayer(HapticLayer.AudioSync, SyncLevel(intensity), AudioSyncHoldMs);
            return Task.CompletedTask;
        }

        /// <summary>The min/max range for a level that is there. Silence stays 0: lifted to the minimum, the
        /// toy never rested, not even with Live power at 0 (ccp-bugs #2052).</summary>
        private double SyncLevel(double v) => v <= 0
            ? 0
            : Math.Clamp(v, Settings.AudioSync.MinIntensity, Settings.AudioSync.MaxIntensity);

        /// <summary>
        /// PHASE F: band-split audio sync. <paramref name="lowBand"/> drives vibration motor 0,
        /// <paramref name="highBand"/> motor 1 (and any further motors repeat the high band).
        /// A single-motor toy hears <c>max(low, high)</c>, so it is unaffected by the mode.
        /// </summary>
        public Task SetSyncIntensityAsync(double lowBand, double highBand)
        {
            if (!Settings.AudioSync.Enabled)
            {
                _mixer.SetLayerPerActuator(HapticLayer.AudioSync, null);
                _mixer.SetLayer(HapticLayer.AudioSync, 0);
                return Task.CompletedTask;
            }

            _mixer.SetLayerPerActuator(HapticLayer.AudioSync, new[] { SyncLevel(lowBand), SyncLevel(highBand) }, AudioSyncHoldMs);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Preview bug 42: the toys whose Timing is not "on time", with their timing in ms (positive =
        /// earlier). Only connected, enabled toys; empty in the common case, which costs nothing.
        /// </summary>
        public IReadOnlyList<(string DeviceKey, int LeadMs)> SyncLeads
        {
            get
            {
                List<(string, int)>? leads = null;
                foreach (var d in _deviceManager.Devices)
                    if (d.IsConnected && d.Enabled && d.LeadMs != 0)
                        (leads ??= new List<(string, int)>()).Add((d.DeviceKey, d.LeadMs));
                return (IReadOnlyList<(string DeviceKey, int LeadMs)>?)leads ?? Array.Empty<(string, int)>();
            }
        }

        /// <summary>True while a connected toy gets its level as strokes (ccp-bugs #1971).</summary>
        public bool HasStrokingToy
        {
            get
            {
                foreach (var d in _deviceManager.Devices)
                    if (d.IsConnected && d.Enabled && HapticMixer.IsStrokeOnly(d.Actuators)) return true;
                return false;
            }
        }

        /// <summary>The coming beats of the synced video, in milliseconds from now, ascending. Only toys
        /// that stroke use them, and only to time their turns: they never drive a toy by themselves.</summary>
        public void SetSyncBeats(IReadOnlyList<double> msFromNow)
        {
            if (Settings.AudioSync.Enabled) _mixer.SetStrokeBeats(msFromNow);
        }

        /// <summary>
        /// Audio sync with per-toy timing: <paramref name="intensity"/> for every toy, and
        /// <paramref name="byToy"/> (DeviceKey to level) for toys read at their own time. Same
        /// clamping as <see cref="SetSyncIntensityAsync(double)"/>.
        /// </summary>
        public Task SetSyncIntensityByToyAsync(double intensity, IReadOnlyDictionary<string, double>? byToy)
        {
            if (!Settings.AudioSync.Enabled || byToy == null || byToy.Count == 0) return SetSyncIntensityAsync(intensity);
            var own = new Dictionary<string, ToyLayerValue>(StringComparer.Ordinal);
            foreach (var (key, level) in byToy) own[key] = new ToyLayerValue(SyncLevel(level), null);
            _mixer.SetLayerByToy(HapticLayer.AudioSync, SyncLevel(intensity), null, own, AudioSyncHoldMs);
            return Task.CompletedTask;
        }

        /// <summary>Band-split audio sync with per-toy timing; see the two overloads above.</summary>
        public Task SetSyncIntensityByToyAsync(double lowBand, double highBand,
                                               IReadOnlyDictionary<string, (double Low, double High)>? byToy)
        {
            if (!Settings.AudioSync.Enabled || byToy == null || byToy.Count == 0) return SetSyncIntensityAsync(lowBand, highBand);
            var own = new Dictionary<string, ToyLayerValue>(StringComparer.Ordinal);
            foreach (var (key, bands) in byToy)
                own[key] = new ToyLayerValue(0, new[] { SyncLevel(bands.Low), SyncLevel(bands.High) });
            _mixer.SetLayerByToy(HapticLayer.AudioSync, 0, new[] { SyncLevel(lowBand), SyncLevel(highBand) }, own, AudioSyncHoldMs);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Play an authored keyframe envelope (Deeper runtime + its editor preview).
        /// Deliberately NOT gated on Settings.AudioSync.Enabled — that default-OFF toggle belongs
        /// to a different feature and would drop every Deeper haptic.
        /// </summary>
        public Task SetSyncPatternAsync(float[] intensities, int totalDurationMs)
            => SetSyncPatternAsync(intensities, totalDurationMs, null);

        /// <summary>
        /// As above, with <paramref name="target"/> routing this envelope by toy role for as long
        /// as it plays. Null keeps the Pattern layer's configured routing.
        /// </summary>
        public Task SetSyncPatternAsync(float[] intensities, int totalDurationMs, ToyRole? target)
        {
            if (intensities == null || intensities.Length == 0 || totalDurationMs <= 0) return Task.CompletedTask;

            var values = new double[intensities.Length];
            for (int i = 0; i < intensities.Length; i++)
                values[i] = Math.Clamp(intensities[i], 0f, 1f);

            // Authored intensities are used as-is: the audio-sync min/max sliders tune a different
            // feature and would distort the pattern.
            _mixer.PlayLayerEnvelope(HapticLayer.Pattern, values, totalDurationMs, target);
            return Task.CompletedTask;
        }

        /// <summary>
        /// The Deeper editor's Test button. Same contract as TestAsync/TestDeviceAsync: the master
        /// toggle is waived for the length of the preview, premium is not. With the master toggle
        /// off the preview is the ONLY continuous source that sounds — every held layer stays muted.
        /// False means nothing played — an empty envelope, or no premium — and the caller owes the
        /// user a message.
        /// </summary>
        public Task<bool> PreviewSyncPatternAsync(float[] intensities, int totalDurationMs, ToyRole? target = null)
        {
            if (_disposed || intensities == null || intensities.Length == 0 || totalDurationMs <= 0)
                return Task.FromResult(false);

            _mixer.AllowTestWindow(Math.Min(totalDurationMs + 2000, 10_000));
            if (!_mixer.IsGateOpen) return Task.FromResult(false);

            var values = new double[intensities.Length];
            for (int i = 0; i < intensities.Length; i++)
                values[i] = Math.Clamp(intensities[i], 0f, 1f);

            _mixer.PlayLayerEnvelope(HapticLayer.Pattern, values, totalDurationMs, target, isTest: true);
            return Task.FromResult(true);
        }

        // === SPECIAL PATTERNS ===

        public Task LevelUpPatternAsync()
        {
            var rule = Settings.V2.Rule(HapticEventKind.LevelUp);
            if (!rule.Enabled) return Task.CompletedTask;

            var intensity = GetSliderIntensity(rule.Intensity);
            // Celebration: same intensity, building durations (the original ladder).
            var seq = PlayLadder(HapticEventKind.LevelUp, intensity, rule.Mode,
                new[] { (0, 100), (250, 150), (600, 200), (1050, 300), (1700, 150), (2050, 100) });
            Announce("LevelUp", intensity);
            return seq.Completion;
        }

        public Task AchievementPatternAsync()
        {
            var rule = Settings.V2.Rule(HapticEventKind.Achievement);
            if (!rule.Enabled) return Task.CompletedTask;

            var intensity = GetSliderIntensity(rule.Intensity);
            var seq = PlayLadder(HapticEventKind.Achievement, intensity, rule.Mode,
                new[] { (0, 100), (250, 200), (700, 100), (950, 300), (1600, 150) });
            Announce("Achievement", intensity);
            return seq.Completion;
        }

        private HapticSequence PlayLadder(HapticEventKind kind, double intensity, VibrationMode mode,
                                          (int offsetMs, int durationMs)[] rungs, int priority = 2)
        {
            var steps = new List<HapticPulseStep>();
            var target = Settings.V2.Rule(kind).Target;
            foreach (var (offset, duration) in rungs)
                HapticPatterns.Append(steps, HapticPatterns.Render(mode, intensity, duration, priority, target), offset);
            var seq = _mixer.Play(steps);
            TrackKind(kind, seq);
            return seq;
        }

        /// <summary>
        /// Ramp the video background layer between two fractions of the Video slider.
        /// No production caller as of v6.7 — kept so nothing breaks if one returns.
        /// </summary>
        public Task RampUpAsync(double startPercent, double endPercent, int totalDurationMs, int steps = 5)
        {
            if (!Settings.VideoEnabled) return Task.CompletedTask;

            var maxIntensity = GetSliderIntensity(Settings.VideoIntensity);
            steps = Math.Clamp(steps, 1, 64);
            var values = new double[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                var percent = startPercent + (endPercent - startPercent) * (i / (double)steps);
                values[i] = Math.Clamp(maxIntensity * percent, 0, 1);
            }
            _mixer.PlayLayerEnvelope(HapticLayer.Video, values, Math.Max(1, totalDurationMs));
            return Task.CompletedTask;
        }

        // === FLASH DECAY SYSTEM ===

        /// <summary>Vibe that decays over ~2s. The slider sets the starting intensity; the decay
        /// curve (0.7^n over 8 rungs) is ours and is preserved exactly.</summary>
        public Task FlashDecayVibeAsync() => PlayDecayLadder(HapticEventKind.FlashDecay);

        /// <summary>Flash click — same decay shape, its own routing row. Refreshes (replaces) any
        /// decay already running so a click ladder can't stack on itself.</summary>
        public Task FlashClickVibeAsync() => PlayDecayLadder(HapticEventKind.FlashClick);

        private Task PlayDecayLadder(HapticEventKind kind)
        {
            var rule = Settings.V2.Rule(kind);
            if (!rule.Enabled) return Task.CompletedTask;

            // Replace whatever decay is running (both flash kinds share the visual moment).
            CancelKind(HapticEventKind.FlashDecay);
            CancelKind(HapticEventKind.FlashClick);

            var start = GetSliderIntensity(rule.Intensity);
            if (start <= 0) return Task.CompletedTask;   // slider at 0 = silence, not a floor buzz

            var steps = new List<HapticPulseStep>();
            for (int i = 0; i < 8; i++)
            {
                var intensity = Math.Max(start * Math.Pow(0.7, i), MinPerceptibleIntensity);
                HapticPatterns.Append(steps,
                    HapticPatterns.Render(rule.Mode, intensity, 250, priority: 1, target: rule.Target),
                    offsetMs: i * 450);
            }
            var seq = _mixer.Play(steps);
            TrackKind(kind, seq);
            Announce(kind == HapticEventKind.FlashClick ? "Flash Click" : "Flash", start);
            return seq.Completion;
        }

        // === BUBBLE COMBO SYSTEM ===
        private DateTime _lastBubblePop = DateTime.MinValue;
        private int _bubbleCombo = 0;

        public Task BubblePopAsync()
        {
            var rule = Settings.V2.Rule(HapticEventKind.BubblePop);
            if (!rule.Enabled) return Task.CompletedTask;

            var now = DateTime.Now;
            lock (_liveGate)
            {
                if ((now - _lastBubblePop).TotalMilliseconds > 2000) _bubbleCombo = 0;   // 2s combo window
                _bubbleCombo++;
                _lastBubblePop = now;
            }

            var seq = PostEvent(HapticEventKind.BubblePop, GetSliderIntensity(rule.Intensity), 100, null, 1);
            HapticTriggered?.Invoke(this, $"Bubble: {_bubbleCombo}x ({(int)(rule.Intensity * 100)}%)");
            return seq.Completion;
        }

        // === BOUNCING TEXT ===

        /// <summary>Brief sharp pulse when bouncing text hits a screen edge.</summary>
        public Task BouncingTextBounceAsync()
            => PostEvent(HapticEventKind.BouncingTextBounce, null, 60, null, 0).Completion;

        // === BLINK TRAINER ===

        /// <summary>Short pulse on each blink detected by the Lab "Blink Trainer".</summary>
        public Task BlinkPulseAsync()
            => PostEvent(HapticEventKind.BlinkPulse, null, 150, null, 0).Completion;

        // === VIDEO BACKGROUND VIBE ===
        private int _videoTargetHits = 0;

        public Task StartVideoBackgroundVibeAsync()
        {
            if (!Settings.VideoEnabled) { _mixer.SetLayer(HapticLayer.Video, 0); return Task.CompletedTask; }

            // Slider at 0 means "no background vibe, target-hit spikes only" — the perceptible
            // floor must not turn 0 into a constant buzz.
            if (Settings.VideoIntensity <= 0)
            {
                _mixer.SetLayer(HapticLayer.Video, 0);
                _videoTargetHits = 0;
                return Task.CompletedTask;
            }

            _videoTargetHits = 0;
            // Background vibe is 10% of the slider so target hits feel impactful.
            var level = Math.Max(Settings.VideoIntensity * 0.1, MinPerceptibleIntensity);
            _mixer.SetLayer(HapticLayer.Video, level);
            Announce("Video Background", level);
            return Task.CompletedTask;
        }

        public Task StopVideoBackgroundVibeAsync()
        {
            _videoTargetHits = 0;
            _mixer.SetLayer(HapticLayer.Video, 0);
            return Task.CompletedTask;
        }

        public Task VideoTargetHitAsync()
        {
            var rule = Settings.V2.Rule(HapticEventKind.VideoTargetHit);
            if (!rule.Enabled) return Task.CompletedTask;

            var hit = ++_videoTargetHits;
            // Priority 3: the spike rides OVER the video floor instead of replacing it, so the
            // old "resume the background afterwards" dance (and the race between overlapping
            // hits that flattened each other, #516) is gone.
            var seq = PostEvent(HapticEventKind.VideoTargetHit, GetSliderIntensity(rule.Intensity), 100, null, 3);
            HapticTriggered?.Invoke(this, $"Target Hit #{hit}: {(int)(rule.Intensity * 100)}%");
            return seq.Completion;
        }

        // === SUBLIMINAL PATTERN SYSTEM ===

        /// <summary>Short pulse for subliminal text; duration is keyed off the trigger's wording.</summary>
        public Task TriggerSubliminalPatternAsync(string triggerText)
        {
            var duration = TriggerDurationMs(triggerText);
            return PostEvent(HapticEventKind.SubliminalTrigger, null, duration, null, 1).Completion;
        }

        // === AWARENESS KEYWORD PATTERN ===

        /// <summary>
        /// Pulse for an Awareness keyword hit. Intensity is the trigger's own action config (the
        /// per-action slider in the preset editor) SCALED BY the Keyword routing row — the row's
        /// slider used to be dead because the override always won outright. It must not depend on
        /// the Subliminal feature's toggle.
        /// </summary>
        public Task TriggerKeywordPatternAsync(string triggerText, double intensity)
        {
            var duration = TriggerDurationMs(triggerText);
            var rule = Settings.V2.Rule(HapticEventKind.KeywordTrigger);
            var scaled = Math.Clamp(intensity, 0, 1) * Math.Clamp(rule.Intensity, 0, 1);
            return PostEvent(HapticEventKind.KeywordTrigger, GetSliderIntensity(scaled), duration, null, 1).Completion;
        }

        private int TriggerDurationMs(string triggerText)
        {
            var textLower = (triggerText ?? "").ToLowerInvariant();
            // Buttplug.io needs longer durations due to protocol overhead.
            var multiplier = IsButtplugProvider ? 2.0 : 1.0;
            if (textLower.Contains("cum") || textLower.Contains("collapse") || textLower.Contains("drop"))
                return (int)(250 * multiplier);      // slightly longer for intense triggers
            if (textLower.Contains("freeze") || textLower.Contains("zap"))
                return (int)(120 * multiplier);      // sharp quick burst
            return (int)(150 * multiplier);          // default: quick pulse
        }

        // === AVATAR EASTER EGG PATTERN ===

        /// <summary>Long vibe (~8s) for the avatar 20-click easter egg.</summary>
        public Task AvatarEasterEggPatternAsync()
        {
            var rule = Settings.V2.Rule(HapticEventKind.AvatarEasterEgg);
            // The egg has no UI row of its own: v6.6.3 checked Settings.AchievementEnabled live on
            // every call, while the v2 row was seeded once at migration and then froze, so turning
            // Achievements off stopped silencing it. Gate on the Achievement row's LIVE state too.
            if (!rule.Enabled || !Settings.V2.Rule(HapticEventKind.Achievement).Enabled) return Task.CompletedTask;

            var intensity = GetSliderIntensity(rule.Intensity);
            if (intensity <= 0) return Task.CompletedTask;

            var steps = new List<HapticPulseStep>();
            for (int i = 0; i < 16; i++)
                steps.Add(new HapticPulseStep(i * 500, new HapticPulse(intensity, 20, 430, 50, 2, rule.Target)));
            steps.Add(new HapticPulseStep(8000, new HapticPulse(intensity, 20, 280, 50, 2, rule.Target)));
            steps.Add(new HapticPulseStep(8400, new HapticPulse(intensity, 20, 380, 60, 2, rule.Target)));

            var seq = _mixer.Play(steps);
            TrackKind(HapticEventKind.AvatarEasterEgg, seq);
            HapticTriggered?.Invoke(this, $"Avatar: Easter Egg! {(int)(intensity * 100)}%");
            return seq.Completion;
        }

        /// <summary>Startup auto-connect (WPF App.AutoConnectHapticsAsync). Mock is the legacy enum's
        /// default, so only a REAL provider (Lovense and/or Buttplug) justifies connecting at launch;
        /// a short delay lets the app finish starting. Never throws: the user can connect by hand.</summary>
        /// <summary>A CCP_USERDATA_DIR sandbox, as DiscordRichPresenceService.Sandboxed. Test seam.</summary>
        internal static Func<bool> AutoConnectSandboxed = () =>
            SandboxNet.Active || Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") != null;

        public async Task AutoConnectOnStartupAsync(int delayMs = 2000)
        {
            try
            {
                var v2 = Settings.V2;
                if (!Settings.AutoConnect || !(v2.Provider("lovense").Enabled || v2.Provider("buttplug").Enabled)) return;
                // A sandboxed run (tests, a copied real profile) must never dial the user's own Intiface/Lovense
                // on localhost, which SandboxNet lets through. Connecting by hand still works.
                if (AutoConnectSandboxed()) { Log.Information("Haptics auto-connect skipped: sandboxed run"); return; }
                await Task.Delay(delayMs);
                Log.Information("Auto-connecting haptics: Provider={Provider}", Settings.Provider);
                if (await ConnectAsync()) Log.Information("Haptics auto-connected successfully to {Provider}", ProviderName);
                else Log.Warning("Haptics auto-connect failed for {Provider}", Settings.Provider);
            }
            catch (Exception ex) { Log.Warning(ex, "Haptics auto-connect error"); }
        }

        /// <summary>
        /// Zero every toy NOW, synchronously, with a hard ~2s cap. Call this on the deterministic
        /// shutdown path (App.OnExit) BEFORE anything is disposed: a Lovense level has no
        /// server-side watchdog, so a toy we never countermand keeps running after the app is gone,
        /// and OnExit ends in TerminateProcess, which skips the ProcessExit watchdog by design.
        /// One-shot and never throws, so calling it again from <see cref="Dispose"/> is free.
        /// </summary>
        public void ShutdownStop()
        {
            // Row C15: the drain flag first, before anything that can block, so no drive call (the Test's loop
            // included) sends a level from here on. Then the per-toy Test's token is cancelled FROM THE POOL: a
            // cancel runs the Test's cleanup inline, and that cleanup takes the device manager's lock, which a
            // frozen holder would keep from this (possibly last-stop) thread. Then the blocking mixer stop.
            try { _mixer.BeginDrain(); } catch { }
            Task<bool>[] tests;
            lock (_runningTests) { tests = new Task<bool>[_runningTests.Count]; _runningTests.CopyTo(tests); }
            try
            {
                var test = Interlocked.Exchange(ref _aroundMixerCts, new CancellationTokenSource());
                _ = Task.Run(() => { try { test.Cancel(); } catch { } });
            }
            catch { }
            if (Array.TrueForAll(tests, t => t.IsCompleted)) { try { _mixer.ShutdownStopBlocking(); } catch { } return; }
            // Row C40: a Test's level can already be in flight, and Lovense drops a command sent while an earlier one is
            // in flight, so the mixer's zero sent now could be lost behind it. Every layer is cleared at once, as the
            // mixer's stop does first; then, OFF the caller's thread, the running Tests are waited for (at most
            // TestExitWaitMs; each ends with its own zero after its last level), and only then the mixer's stop. The
            // caller waits no longer than it waited for the mixer's stop alone.
            try { _mixer.ClearAll(); } catch { }
            // Row C54: the all-stop also goes out NOW, not waited for: a last stop that gives up after 500 ms (a crash,
            // the dead-man switch) would otherwise end the process before any stop was sent. Not the one-shot below.
            _ = Task.Run(async () => { try { await _mixer.FlushStopAsync(HapticMixer.ShutdownFlushCap).ConfigureAwait(false); } catch { } });
            var stop = Task.Run(() =>
            {
                try { Task.WaitAll(tests, TestExitWaitMs); } catch { }
                try { _mixer.ShutdownStopBlocking(); } catch { }
            });
            try { stop.Wait(HapticMixer.ShutdownFlushCap + TimeSpan.FromMilliseconds(250)); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Settings.PropertyChanged -= OnSettingsChanged;
            try { FunScript.Dispose(); } catch { }
            try { ToyInput.Dispose(); } catch { }
            StopPingTimer();
            // The all-stop must REACH the toys before the providers (and their HttpClients) are
            // torn down two lines below — the old code only scheduled it on a background task and
            // disposal won that race every time. Bounded (~2s) and one-shot, so when App.OnExit
            // already flushed on the deterministic path this returns immediately.
            ShutdownStop();
            _mixer.Dispose();
            _deviceManager.Dispose();
        }
    }
}
