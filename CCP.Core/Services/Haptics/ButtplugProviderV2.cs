using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Buttplug.Client;
using Buttplug.Core.Messages;
using ConditioningControlPanel.Services.Haptics.Core;
using Serilog;

namespace ConditioningControlPanel.Services.Haptics
{
    /// <summary>
    /// Buttplug / Intiface Central provider for the v2 haptics engine.
    /// </summary>
    /// <remarks>
    /// <para><b>Message spec: v4.</b> The <c>Buttplug</c> 5.0.1 NuGet package (BSD-3, pure .NET,
    /// one package containing Core + Client + WebSocket connector) speaks Buttplug message spec
    /// v4. There is no <c>ScalarCmd</c>/<c>VibrateCmd</c> and no <c>device.VibrateAsync()</c>;
    /// everything goes through <c>OutputCmd</c>, surfaced in C# as
    /// <c>ButtplugClientDeviceFeature.RunOutputAsync(DeviceOutputCommand)</c>. Capabilities are
    /// per-FEATURE: a device exposes <c>Features</c> (index -&gt; feature), each feature carries a
    /// set of <see cref="OutputType"/>s (Vibrate/Oscillate/Rotate/Position/HwPositionWithDuration/
    /// Led/Temperature/Constrict/Spray) and <see cref="InputType"/>s (Battery/RSSI/Button/Pressure/
    /// Depth/Position). Input is <c>InputCmd</c> (Read/Subscribe/Unsubscribe).</para>
    ///
    /// <para><b>Level-set semantics.</b> Buttplug outputs latch: a value holds until the next
    /// command for that feature. No keep-alive refresh is needed (unlike the Lovense LAN API with
    /// <c>timeSec</c>), so <see cref="SetOutputsAsync"/> only writes when the quantized step value
    /// actually changed.</para>
    ///
    /// <para><b>Not available via Buttplug</b> (dual-path with LovenseProviderV2 exists for this):
    /// Solace depth, thrust/finger/suction/pump as distinct output types, toy button presets, and
    /// Lovense pattern messages. Buttplug's closest equivalents are Position / Oscillate.</para>
    /// </remarks>
    public sealed class ButtplugProviderV2 : IHapticProviderV2
    {
        private const string DefaultServerUrl = "ws://127.0.0.1:12345";

        /// <summary>Timeout for the ping round-trip and for the shutdown-safe stop-all.</summary>
        private static readonly TimeSpan WireTimeout = TimeSpan.FromSeconds(3);

        /// <summary>Fallback duration for HwPositionWithDuration moves, in ms (one 10 Hz tick).</summary>
        private const uint DefaultMoveDurationMs = 100;

        /// <summary>Minimum gap between Error events raised from the 10 Hz output path.</summary>
        private static readonly TimeSpan OutputErrorThrottle = TimeSpan.FromSeconds(5);

        /// <summary>Upper bound on consecutive latest-pending drain rounds inside one
        /// <see cref="SetOutputsAsync"/> call, so a wedged wire plus a 10 Hz producer can never
        /// spin here forever.</summary>
        private const int MaxDrainRounds = 8;

        private readonly object _sync = new();

        private DateTime _lastOutputErrorUtc = DateTime.MinValue;
        private ButtplugClient? _client;
        private IButtplugClientConnector? _connector;
        private ButtplugV3Session? _v3;
        private string? _urlOverride;
        private bool _disposed;
        private long _connectionEpoch;
        internal TimeSpan ConnectionTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>Per-device dispatch state, keyed by our stable provider-scoped device id.</summary>
        private sealed class Entry
        {
            public HapticDevice Device = null!;
            public ButtplugClientDevice? Native;
            public uint V3DeviceIndex;
            public uint V3TimingGap;
            /// <summary>(actuator type, per-type ordinal) -&gt; the Buttplug v4 feature that drives it.</summary>
            public readonly Dictionary<(ActuatorType Type, int Index), Target> Targets = new();
            /// <summary>(actuator type, per-type ordinal) -&gt; the Buttplug v3 command target that drives it.</summary>
            public readonly Dictionary<(ActuatorType Type, int Index), ButtplugV3Session.V3Target> V3Targets = new();
            /// <summary>Last quantized step value written per actuator (unchanged-send suppression).</summary>
            public readonly Dictionary<(ActuatorType Type, int Index), int> LastSent = new();
            /// <summary>ccp-bugs #1971: where each hardware-timed position output can be, so a move
            /// gets the time its pace needs. A missing entry means "unknown".</summary>
            public readonly Dictionary<(ActuatorType Type, int Index), MovePacer> Pacers = new();
        }

        private readonly struct Target
        {
            public Target(uint featureIndex, OutputType outputType, int min, int max)
            {
                FeatureIndex = featureIndex; OutputType = outputType; Min = min; Max = max;
            }
            public uint FeatureIndex { get; }
            public OutputType OutputType { get; }
            public int Min { get; }
            public int Max { get; }
        }

        /// <summary>
        /// Per-device wire serialization for <see cref="SetOutputsAsync"/>. Kept OUT of
        /// <see cref="Entry"/> on purpose: the registry rebuilds a fresh Entry whenever a device is
        /// added or removed, and the in-flight flag has to outlive that or two writes for the same
        /// toy could overlap across the rebuild.
        /// </summary>
        internal sealed class SendState
        {
            /// <summary>True while this device has a write on the wire.</summary>
            public bool InFlight;
            /// <summary>Newest target parked while <see cref="InFlight"/>; only the latest survives.</summary>
            public IReadOnlyList<ActuatorOutput>? Pending;
            public long Epoch { get; private set; }
            private bool _automatic;
            private int _haltsOnWire;

            public void Invalidate()
            {
                Epoch++;
                Pending = null;
                _automatic = false;
            }

            // Caller holds the provider lock. An automatic move can still be
            // travelling after acknowledgement. Interrupt it on script takeover.
            public bool TryBegin(IReadOnlyList<ActuatorOutput> outputs, Func<Task> interrupt)
            {
                var first = outputs[0];
                var position = first.Type == ActuatorType.Position;
                if (_automatic && position && first.Pace == 0) _ = interrupt();
                if (InFlight || _haltsOnWire != 0)
                {
                    Park(outputs);
                    return false;
                }
                if (position)
                {
                    Invalidate();   // a retry from an older hold cannot stop this move
                    _automatic = first.Pace > 0;
                }
                InFlight = true;
                Pending = null;
                return true;
            }

            // Stop commands bypass a blocked move. A failed stop is retried only
            // while the same device is still idle under this stop's ownership.
            public async Task HaltAsync(object gate, Func<bool> current, Func<CancellationToken, Task> stop)
            {
                long epoch;
                lock (gate)
                {
                    Invalidate();
                    epoch = Epoch;
                }
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt != 0) await Task.Delay(150).ConfigureAwait(false);
                    using var timeout = new CancellationTokenSource(WireTimeout);
                    bool started = false;
                    try
                    {
                        Task halt;
                        lock (gate)
                        {
                            if (Epoch != epoch || !current()) return;
                            _haltsOnWire++;
                            started = true;
                            halt = stop(timeout.Token);
                        }
                        await halt.ConfigureAwait(false);
                        return;
                    }
                    catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: position halt failed"); }
                    finally
                    {
                        if (started) lock (gate) _haltsOnWire--;
                    }
                }
            }

            // A timed move is meaningful only on the tick that produced it. Never
            // drain one later, when the layer, preview or script may have ended.
            public void Park(IReadOnlyList<ActuatorOutput> newer)
            {
                foreach (var output in newer)
                    if (output.Frame != null) output.Frame.Retry = true;
                var levels = newer.Where(o => o.Type != ActuatorType.Position).ToArray();
                if (levels.Length > 0) Pending = MergePending(Pending, levels);
            }

            public IReadOnlyList<ActuatorOutput>? TakePending(long epoch)
            {
                if (epoch != Epoch) return null;
                var next = Pending;
                Pending = null;
                return next;
            }
        }

        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SendState> _sendStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<uint, string> _idByNativeIndex = new();
        private IReadOnlyList<HapticDevice> _snapshot = Array.Empty<HapticDevice>();

        // ------------------------------------------------------------------ contract

        public string Key => "buttplug";
        public string DisplayName => "Intiface / Buttplug";

        public bool IsConnected => _client?.Connected == true || _v3?.IsConnected == true;

        /// <summary>Snapshot list; rebuilt on every change so callers never enumerate live state.</summary>
        public IReadOnlyList<HapticDevice> Devices
        {
            get { lock (_sync) { return _snapshot; } }
        }

        public event EventHandler? DevicesChanged;
        public event EventHandler<HapticToyEvent>? ToyEvent;
        public event EventHandler<string>? Error;

        /// <summary>
        /// Optional explicit server URL. When unset the legacy <c>Haptics.ButtplugUrl</c> setting is
        /// used, falling back to <c>ws://127.0.0.1:12345</c> (Intiface Central's default).
        /// </summary>
        public void SetUrl(string? url) => _urlOverride = string.IsNullOrWhiteSpace(url) ? null : url.Trim();

        private string ResolveUrl()
        {
            if (!string.IsNullOrWhiteSpace(_urlOverride)) return _urlOverride!;
            try
            {
                var fromSettings = CoreSettings.Current.Haptics?.ButtplugUrl;
                if (!string.IsNullOrWhiteSpace(fromSettings)) return fromSettings!.Trim();
            }
            catch { /* settings not up yet */ }
            return DefaultServerUrl;
        }

        public async Task<bool> ConnectAsync(CancellationToken ct)
        {
            if (_disposed) return false;

            var epoch = Interlocked.Increment(ref _connectionEpoch);
            await DisconnectClientAsync().ConfigureAwait(false);
            if (_disposed || epoch != Volatile.Read(ref _connectionEpoch)) return false;

            var typed = ResolveUrl();
            // #1310: "localhost.12345" never linked. Clean the address up (dot before a port,
            // missing ws://) and name what is wrong when it cannot be made valid.
            var url = ButtplugUrl.Normalize(typed, out var urlProblem) ?? typed;
            ButtplugClient? client = null;
            ButtplugDirectWebsocketConnector? connector = null;
            ButtplugV3Session? v3 = null;
            try
            {
                if (urlProblem != null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    throw new UriFormatException($"the Intiface address is not valid ({urlProblem ?? "unreadable"}). Try ws://127.0.0.1:12345.");

                Log.Information("ButtplugProviderV2: connecting to {Host}", Logging.UrlLog.Host(url));

                client = new ButtplugClient("Conditioning Control Panel");
                connector = new ButtplugDirectWebsocketConnector(uri);
                // One deadline for handshake and discovery, including clients that ignore cancellation.
                // The worker never publishes a client. A late reply cannot reconnect after timeout or stop.
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = lifetime.Token;
                try
                {
                    await Task.Run(async () =>
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            await client.ConnectAsync(connector, token).ConfigureAwait(false);
                        }
                        catch (Exception v4Ex) when (!token.IsCancellationRequested && ShouldFallbackToV3(v4Ex, connector.ConnectedUri != null))
                        {
                            Log.Information("ButtplugProviderV2: spec v4 handshake rejected ({Reason}); falling back to Buttplug spec v3", v4Ex.Message);
                            var staleClient = client;
                            var staleConnector = connector;
                            client = null;
                            connector = null;
                            UnhookAndDispose(staleClient, staleConnector);

                            var candidateV3 = new ButtplugV3Session();
                            v3 = candidateV3;
                            await candidateV3.ConnectAsync(uri, token).ConfigureAwait(false);
                            return;
                        }

                        token.ThrowIfCancellationRequested();
                        try { await client.StartScanningAsync(token).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is not OperationCanceledException && ex is not TimeoutException)
                        { Log.Debug(ex, "ButtplugProviderV2: StartScanning failed (server may already be scanning)"); }
                    }, token).WaitAsync(ConnectionTimeout, ct).ConfigureAwait(false);
                }
                catch
                {
                    _ = lifetime.CancelAsync();
                    throw;
                }

                if (v3 != null)
                {
                    lock (_sync)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (_disposed || epoch != _connectionEpoch) throw new OperationCanceledException();
                        _v3 = v3;
                    }
                    v3.DevicesChanged += OnV3DevicesChanged;
                    v3.ToyEvent += OnV3ToyEvent;
                    v3.ServerDisconnected += OnV3ServerDisconnected;
                    v3.Error += OnV3Error;
                    if (!v3.IsConnected) throw new InvalidOperationException("Intiface server disconnected.");
                    RebuildV3Devices();

                    Log.Information("ButtplugProviderV2: connected (spec v3 fallback), {Count} device(s) known", Devices.Count);
                    RaiseDevicesChanged();
                    return true;
                }

                lock (_sync)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_disposed || epoch != _connectionEpoch) throw new OperationCanceledException();
                    _client = client;
                    _connector = connector;
                }
                client!.DeviceAdded += OnDeviceAdded;
                client.DeviceRemoved += OnDeviceRemoved;
                client.ServerDisconnect += OnServerDisconnect;
                client.ErrorReceived += OnErrorReceived;
                client.InputReadingReceived += OnInputReadingReceived;
                client.ScanningFinished += OnScanningFinished;
                if (!client.Connected) throw new InvalidOperationException("Intiface server disconnected.");
                RebuildDevices();
                foreach (var device in client.Devices ?? Array.Empty<ButtplugClientDevice>())
                {
                    _ = RefreshBatteryAsync(device);
                    _ = SubscribeInputsAsync(device);
                }

                Log.Information("ButtplugProviderV2: connected (spec v4), {Count} device(s) known", Devices.Count);
                RaiseDevicesChanged();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "ButtplugProviderV2: connect failed ({Host})", Logging.UrlLog.Host(url));
                RaiseError($"Intiface connection failed: {ex.Message}");
                var cleared = false;
                lock (_sync)
                {
                    if (client != null && ReferenceEquals(client, _client))
                    {
                        _client = null;
                        _connector = null;
                        cleared = true;
                    }
                    if (v3 != null && ReferenceEquals(v3, _v3))
                    {
                        _v3 = null;
                        cleared = true;
                    }
                    if (cleared) ClearDevicesLocked();
                }
                if (v3 != null)
                {
                    UnhookV3(v3);
                    _ = Task.Run(() => { try { v3.Dispose(); } catch { } });
                }
                if (client != null || connector != null)
                    UnhookAndDispose(client, connector);
                return false;
            }
        }

        internal static bool ShouldFallbackToV3(Exception ex, bool socketOpened)
        {
            if (!socketOpened) return false;
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is Buttplug.Core.ButtplugHandshakeException ||
                    e is Buttplug.Core.ButtplugMessageException ||
                    e is Buttplug.Core.ButtplugException ||
                    e is ButtplugClientConnectorException)
                    return true;
            }
            return false;
        }

        public Task DisconnectAsync()
        {
            Interlocked.Increment(ref _connectionEpoch);
            return DisconnectClientAsync();
        }

        private async Task DisconnectClientAsync()
        {
            ButtplugClient? client;
            IButtplugClientConnector? connector;
            ButtplugV3Session? v3;
            lock (_sync)
            {
                client = _client;
                connector = _connector;
                v3 = _v3;
                _client = null;
                _connector = null;
                _v3 = null;
                ClearDevicesLocked();
            }

            if (client == null && v3 == null) return;

            if (client != null)
            {
                Unhook(client);
                try
                {
                    await Task.Run(async () =>
                    {
                        if (client.Connected) await client.DisconnectAsync().ConfigureAwait(false);
                    }).WaitAsync(ConnectionTimeout).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugProviderV2: disconnect threw (ignored)");
                }
                DisposeInBackground(client, connector);
            }
            else
            {
                try { (connector as IDisposable)?.Dispose(); } catch { }
            }

            if (v3 != null)
            {
                UnhookV3(v3);
                try
                {
                    await v3.DisconnectAsync().WaitAsync(ConnectionTimeout).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugProviderV2: v3 disconnect threw (ignored)");
                }
                try { v3.Dispose(); } catch { }
            }

            RaiseDevicesChanged();
        }

        /// <summary>
        /// Level-set write for one device. Quantizes each 0..1 intensity onto the feature's own
        /// native step range and skips any actuator whose quantized value is unchanged (Buttplug
        /// latches values, so silence == "hold what you have").
        /// </summary>
        /// <remarks>
        /// <para><b>Serialized per device (latest-pending).</b> The mixer abandons its
        /// <c>Task.WhenAll</c> after one tick's grace and then issues the next tick's call, so two
        /// calls for the same toy overlap routinely. Because outputs LATCH, an overtaken write is
        /// not merely late - if tick N (0.5) lands after tick N+1 (0), the toy holds 0.5 forever
        /// while every cache says 0. So only one write per device is ever on the wire: a call that
        /// arrives while one is in flight parks its targets and returns immediately, and the
        /// in-flight caller delivers them when it is done. Parking keeps only the NEWEST target per
        /// actuator - for a level-set nothing older matters, and a zero can never be lost that way
        /// because a zero IS the newest thing anyone asked for.</para>
        /// </remarks>
        public async Task SetOutputsAsync(string deviceId, IReadOnlyList<ActuatorOutput> outputs, CancellationToken ct)
        {
            if (_disposed || outputs == null || outputs.Count == 0) return;

            var id = deviceId ?? "";
            if (outputs[0].Hold)
            {
                await HaltPositionAsync(id).ConfigureAwait(false);
                return;
            }
            SendState state;
            long epoch;
            lock (_sync)
            {
                if (!_entries.ContainsKey(id)) return;
                if (!_sendStates.TryGetValue(id, out var found) || found == null)
                {
                    found = new SendState();
                    _sendStates[id] = found;
                }
                state = found;

                if (!state.TryBegin(outputs, () => HaltPositionAsync(id))) return;
                epoch = state.Epoch;
            }

            try
            {
                var batch = outputs;
                for (var round = 0; round < MaxDrainRounds; round++)
                {
                    if (_disposed || ct.IsCancellationRequested || !IsConnected) return;

                    // Re-resolve every round: a device add/remove replaces the Entry (and with it
                    // the native handle and the target map) underneath us.
                    Entry? entry;
                    lock (_sync) { _entries.TryGetValue(id, out entry); }
                    if (entry == null) return;

                    await SendBatchAsync(entry, batch, state, epoch, ct).ConfigureAwait(false);

                    if (_disposed || ct.IsCancellationRequested) return;

                    lock (_sync)
                    {
                        var next = state.TakePending(epoch);
                        if (next == null) return;
                        batch = next;
                    }
                }

                // Bound reached: the wire is slower than the 10 Hz producer. Drop the tail instead
                // of spinning - the mixer re-asserts held levels (and zeros) on a later tick.
                lock (_sync) { state.Pending = null; }
                Log.Debug("ButtplugProviderV2: output drain bound hit for {Device} (wire slower than the mixer)", id);
            }
            finally
            {
                lock (_sync) { state.InFlight = false; }
            }
        }

        /// <summary>
        /// Fold a newer target batch over a parked one: the newer value wins for every actuator it
        /// mentions, and an actuator only the parked batch mentions is carried over. Straight
        /// replacement could lose a zero for another actuator. Positions are never parked.
        /// </summary>
        private static IReadOnlyList<ActuatorOutput> MergePending(
            IReadOnlyList<ActuatorOutput>? parked, IReadOnlyList<ActuatorOutput> newer)
        {
            if (parked == null || parked.Count == 0) return newer;

            List<ActuatorOutput>? merged = null;
            foreach (var old in parked)
            {
                var superseded = false;
                for (var i = 0; i < newer.Count; i++)
                {
                    if (newer[i].Type != old.Type || newer[i].Index != old.Index) continue;
                    superseded = true;
                    break;
                }
                if (superseded) continue;
                (merged ??= new List<ActuatorOutput>(newer)).Add(old);
            }
            return merged ?? newer;
        }

        /// <summary>One pass over a target batch. Caller holds the device's in-flight slot.</summary>
        private async Task SendBatchAsync(Entry entry, IReadOnlyList<ActuatorOutput> outputs,
                                          SendState state, long epoch, CancellationToken ct)
        {
            foreach (var output in outputs)
            {
                if (_disposed || ct.IsCancellationRequested) return;

                var key = (output.Type, output.Index);
                Target target = default;
                ButtplugV3Session.V3Target v3Target = default;
                var useV3 = false;
                int steps;
                lock (_sync)
                {
                    if (state.Epoch != epoch || ct.IsCancellationRequested) return;
                    if (entry.Native != null)
                    {
                        if (!entry.Targets.TryGetValue(key, out target)) continue;
                        steps = Quantize(output.Intensity, target);
                        if (output.Pace > 0 && (target.OutputType != OutputType.HwPositionWithDuration
                            || !HapticMixer.IsStrokeOnly(entry.Device.Actuators)
                            || steps > output.Intensity * target.Max + 1e-9)) continue;
                        // A hardware minimum must never turn a capped level into a stronger output.
                        if (output.Type is not ActuatorType.Position and not ActuatorType.Stroke
                            && steps > output.Intensity * target.Max + 1e-9) steps = 0;
                    }
                    else
                    {
                        if (!entry.V3Targets.TryGetValue(key, out v3Target)) continue;
                        useV3 = true;
                        steps = QuantizeSteps(output.Intensity, 0, v3Target.Steps);
                        if (output.Pace > 0 && (v3Target.Kind != ButtplugV3Session.V3CommandKind.Linear
                            || !HapticMixer.IsStrokeOnly(entry.Device.Actuators)
                            || steps > output.Intensity * v3Target.Steps + 1e-9)) continue;
                    }
                    if (entry.LastSent.TryGetValue(key, out var last) && last == steps) continue;
                }

                uint moveMs = 0;
                MovePacer? pacer = null;
                if (!useV3 && target.OutputType == OutputType.HwPositionWithDuration)
                {
                    // One output tick (or the toy's own message gap) as before, and longer when the
                    // writer named a pace and the toy may stand further from the target than one
                    // tick covers at that pace (ccp-bugs #1971).
                    var floorMs = (int)Math.Max(entry.Native!.MessageTimingGap, DefaultMoveDurationMs);
                    lock (_sync)
                    {
                        if (!entry.Pacers.TryGetValue(key, out pacer)) entry.Pacers[key] = pacer = new MovePacer();
                        moveMs = (uint)pacer.DurationFor(steps, target.Max, output.Pace, floorMs, Environment.TickCount64);
                    }
                }
                else if (useV3 && v3Target.Kind == ButtplugV3Session.V3CommandKind.Linear)
                {
                    var floorMs = (int)Math.Max(entry.V3TimingGap, DefaultMoveDurationMs);
                    lock (_sync)
                    {
                        if (!entry.Pacers.TryGetValue(key, out pacer)) entry.Pacers[key] = pacer = new MovePacer();
                        moveMs = (uint)pacer.DurationFor(steps, v3Target.Steps, output.Pace, floorMs, Environment.TickCount64);
                    }
                }

                try
                {
                    Task write;
                    ButtplugV3Session? v3 = null;
                    lock (_sync)
                    {
                        // Close the gap between taking a pending batch and putting
                        // its next command on the wire. Never await inside _sync.
                        if (state.Epoch != epoch || ct.IsCancellationRequested || _disposed)
                        {
                            pacer?.Forget();
                            return;
                        }
                        if (useV3)
                        {
                            v3 = _v3;
                            if (v3 == null || !v3.IsConnected)
                            {
                                pacer?.Forget();
                                return;
                            }
                            write = v3.WriteOutputAsync(entry.V3DeviceIndex, v3Target, steps, moveMs, ct);
                        }
                        else
                        {
                            write = WriteAsync(entry.Native!, target, steps, moveMs, ct);
                        }
                    }
                    await write.ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (state.Epoch == epoch) { entry.LastSent[key] = steps; continue; }
                        pacer?.Forget();
                    }
                    // A move already on the wire may have overtaken the halt.
                    // The in-flight slot still excludes new commands to this device.
                    if (output.Type == ActuatorType.Position)
                    {
                        if (useV3)
                        {
                            if (HapticMixer.IsStrokeOnly(entry.Device.Actuators))
                                await HaltPositionAsync(entry.Device.Id).ConfigureAwait(false);
                            else if (v3 != null)
                                await StopV3DeviceAsync(v3, entry.V3DeviceIndex).ConfigureAwait(false);
                        }
                        else
                        {
                            if (HapticMixer.IsStrokeOnly(entry.Device.Actuators))
                                await HaltPositionAsync(entry.Device.Id, entry.Native).ConfigureAwait(false);
                            else await StopNativeAsync(entry.Native!).ConfigureAwait(false);
                        }
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    lock (_sync) { pacer?.Forget(); }   // it may never have left: the place is unknown
                    return;
                }
                catch (Exception ex)
                {
                    // Device loss must never throw out of the mixer loop.
                    if (output.Frame != null) output.Frame.Retry = true;
                    lock (_sync) { entry.LastSent.Remove(key); pacer?.Forget(); }
                    Log.Debug(ex, "ButtplugProviderV2: output write failed on {Device} {Type}#{Index}",
                        entry.Device.Name, output.Type, output.Index);

                    // The mixer calls this ~10x/sec per device; a dead toy would otherwise
                    // machine-gun the Error event into the UI.
                    var now = DateTime.UtcNow;
                    if (now - _lastOutputErrorUtc >= OutputErrorThrottle)
                    {
                        _lastOutputErrorUtc = now;
                        RaiseError($"{entry.Device.Name}: {ex.Message}");
                    }
                }
            }
        }

        private Task HaltPositionAsync(string id, ButtplugClientDevice? expected = null)
        {
            lock (_sync)
            {
                if (!_entries.TryGetValue(id, out var entry) || !HapticMixer.IsStrokeOnly(entry.Device.Actuators)
                    || (expected != null && !ReferenceEquals(expected, entry.Native))
                    || !_sendStates.TryGetValue(id, out var state))
                    return Task.CompletedTask;
                entry.LastSent.Clear();
                foreach (var pacer in entry.Pacers.Values) pacer.Halt(Environment.TickCount64);
                if (entry.Native != null)
                {
                    var native = entry.Native;
                    return state.HaltAsync(_sync,
                        () => !_disposed && _entries.TryGetValue(id, out var active)
                            && ReferenceEquals(active.Native, native) && HapticMixer.IsStrokeOnly(active.Device.Actuators),
                        ct => native.StopAsync(ct));
                }
                var v3 = _v3;
                var v3Index = entry.V3DeviceIndex;
                if (v3 == null) return Task.CompletedTask;
                return state.HaltAsync(_sync,
                    () => !_disposed && ReferenceEquals(_v3, v3) && _entries.TryGetValue(id, out var active)
                        && active.Native == null && active.V3DeviceIndex == v3Index && HapticMixer.IsStrokeOnly(active.Device.Actuators),
                    ct => v3.StopDeviceAsync(v3Index, ct));
            }
        }

        private static async Task StopV3DeviceAsync(ButtplugV3Session v3, uint deviceIndex)
        {
            try
            {
                using var cts = new CancellationTokenSource(WireTimeout);
                await v3.StopDeviceAsync(deviceIndex, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: v3 position halt failed"); }
        }

        private static async Task StopNativeAsync(ButtplugClientDevice native)
        {
            try
            {
                using var cts = new CancellationTokenSource(WireTimeout);
                await native.StopAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: position halt failed"); }
        }

        /// <summary>
        /// Immediate all-stop. Bypasses unchanged-send suppression (the cache is cleared so the
        /// next SetOutputsAsync re-sends), and is safe to call during shutdown - it never throws
        /// and it never waits longer than <see cref="WireTimeout"/>.
        /// </summary>
        public async Task StopAllAsync()
        {
            long stopAt;
            ButtplugV3Session? v3;
            ButtplugClient? client;
            lock (_sync)
            {
                // Every halt below counts from here, when the stop set out, however late its reply comes.
                stopAt = Environment.TickCount64;
                ForgetSentLocked(stopAt);
                // Anything parked by a tick that lost the race must not out-live the stop.
                foreach (var s in _sendStates.Values) s.Invalidate();
                v3 = _v3;
                client = _client;
            }

            if (v3?.IsConnected == true)
            {
                await v3.StopAllAsync(WireTimeout).ConfigureAwait(false);
                lock (_sync) ForgetSentLocked(stopAt);
                return;
            }

            if (client?.Connected != true) return;

            try
            {
                using var cts = new CancellationTokenSource(WireTimeout);
                await client.StopAllDevicesAsync(cts.Token).ConfigureAwait(false);
                // Again once the stop has landed: a move written while it was on its way was cut
                // short by it too.
                lock (_sync) ForgetSentLocked(stopAt);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugProviderV2: StopAllDevices failed");
                // Best-effort per-device fallback so a single bad device can't leave toys running.
                ButtplugClientDevice[] natives;
                lock (_sync) { natives = _entries.Values.Where(e => e.Native != null).Select(e => e.Native!).ToArray(); }
                foreach (var native in natives)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(WireTimeout);
                        await native.StopAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch { /* shutdown-safe */ }
                }
                lock (_sync) ForgetSentLocked(stopAt);
            }
        }

        /// <summary>Caller holds <c>_sync</c>. A stop set out at <paramref name="stopAt"/>: the next
        /// write is never suppressed as unchanged, and a position move under way was either cut short
        /// or ran on, so the rest of it counts as slack for the next move (ccp-bugs #1971).</summary>
        private void ForgetSentLocked(long stopAt)
        {
            foreach (var e in _entries.Values)
            {
                e.LastSent.Clear();
                foreach (var pacer in e.Pacers.Values) pacer.Halt(stopAt);
            }
        }

        /// <summary>
        /// Real wire round-trip: sends a <c>RequestDeviceList</c> through our own connector and
        /// waits for the server's reply. (<c>ButtplugClient</c> exposes no public ping, and
        /// <c>Connected</c> can stay true after the route dies; RequestDeviceList is the cheapest
        /// message every Buttplug server answers at any time after the handshake, with no side
        /// effects on the toys.)
        /// </summary>
        public async Task<bool> PingAsync()
        {
            if (_disposed) return false;

            var v3 = _v3;
            if (v3 != null)
            {
                return await v3.PingAsync(WireTimeout).ConfigureAwait(false);
            }

            var connector = _connector;
            if (connector == null || _client?.Connected != true) return false;

            try
            {
                using var cts = new CancellationTokenSource(WireTimeout);
                var reply = await connector.SendAsync(new RequestDeviceList(), cts.Token).ConfigureAwait(false);
                return reply != null;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugProviderV2: ping round-trip failed");
                return false;
            }
        }

        public void Dispose()
        {
            ButtplugClient? client;
            IButtplugClientConnector? connector;
            ButtplugV3Session? v3;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                client = _client;
                connector = _connector;
                v3 = _v3;
                _client = null;
                _connector = null;
                _v3 = null;
                ClearDevicesLocked();
            }
            if (v3 != null)
            {
                UnhookV3(v3);
                _ = Task.Run(() => { try { v3.Dispose(); } catch { } });
            }
            UnhookAndDispose(client, connector);
        }

        private static void DisposeInBackground(ButtplugClient? client, IButtplugClientConnector? connector)
        {
            // ButtplugClient.Dispose() disconnects synchronously; keep it off the caller's thread
            // so app shutdown can never block on a dead socket.
            _ = Task.Run(() =>
            {
                if (client != null)
                {
                    try { client.Dispose(); }
                    catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: dispose threw (ignored)"); }
                }
                try { (connector as IDisposable)?.Dispose(); } catch { }
            });
        }

        // ------------------------------------------------------------------ output plumbing

        /// <summary>0..1 -&gt; native step value, honouring the feature's advertised [min,max].</summary>
        private static int Quantize(double intensity, in Target target)
            => QuantizeSteps(intensity, target.Min, target.Max);

        private static int QuantizeSteps(double intensity, int min, int max)
        {
            if (double.IsNaN(intensity) || intensity <= 0) return 0;
            var clamped = Math.Clamp(intensity, 0.0, 1.0);
            var steps = (int)Math.Round(clamped * max, MidpointRounding.AwayFromZero);
            if (steps <= 0) steps = 1;                      // never silently swallow a live level
            if (min > 0 && steps < min) steps = min;
            return Math.Clamp(steps, 0, max);
        }

        private static Task WriteAsync(ButtplugClientDevice device, in Target target, int steps, uint moveMs, CancellationToken ct)
        {
            DeviceOutputCommand cmd;
            if (target.OutputType == OutputType.HwPositionWithDuration)
            {
                // Hardware-timed move: the toy takes moveMs to get there. The caller sized it
                // (MovePacer): one output-loop tick or the toy's own message gap at least.
                cmd = new DeviceOutputCommand(target.OutputType, PercentOrSteps.FromSteps(steps), moveMs);
            }
            else
            {
                cmd = new DeviceOutputCommand(target.OutputType, PercentOrSteps.FromSteps(steps), null);
            }
            return device.RunOutputAsync(target.FeatureIndex, cmd, ct);
        }

        // ------------------------------------------------------------------ device registry

        private bool IsActiveSource(object? sender)
        {
            lock (_sync)
            {
                return _client != null && (ReferenceEquals(sender, _client) || ReferenceEquals(sender, _connector));
            }
        }

        private void OnDeviceAdded(object? sender, DeviceAddedEventArgs e)
        {
            if (!IsActiveSource(sender)) return;
            try
            {
                Log.Information("ButtplugProviderV2: device added: {Name}", e.Device.Name);
                RebuildDevices();
                RaiseDevicesChanged();
                _ = RefreshBatteryAsync(e.Device);
                _ = SubscribeInputsAsync(e.Device);
            }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: OnDeviceAdded failed"); }
        }

        private void OnDeviceRemoved(object? sender, DeviceRemovedEventArgs e)
        {
            if (!IsActiveSource(sender)) return;
            try
            {
                Log.Information("ButtplugProviderV2: device removed: {Name}", e.Device.Name);
                RebuildDevices();
                RaiseDevicesChanged();
            }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: OnDeviceRemoved failed"); }
        }

        private void OnServerDisconnect(object? sender, EventArgs e)
        {
            ButtplugClient? client;
            IButtplugClientConnector? connector;
            lock (_sync)
            {
                if (_client == null || (!ReferenceEquals(sender, _client) && !ReferenceEquals(sender, _connector)))
                    return;
                client = _client;
                connector = _connector;
                _client = null;
                _connector = null;
                ClearDevicesLocked();
            }
            Log.Warning("ButtplugProviderV2: Intiface server disconnected");
            UnhookAndDispose(client, connector);
            RaiseError("Intiface server disconnected.");
            RaiseDevicesChanged();
        }

        private void OnV3DevicesChanged(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _v3)) return;
            RebuildV3Devices();
            RaiseDevicesChanged();
        }

        private void OnV3ToyEvent(object? sender, (uint DeviceIndex, ToyEventKind Kind, double Value) ev)
        {
            if (!ReferenceEquals(sender, _v3)) return;
            string? deviceId;
            lock (_sync)
            {
                if (!_idByNativeIndex.TryGetValue(ev.DeviceIndex, out deviceId)) return;
            }
            RaiseToyEvent(deviceId!, ev.Kind, ev.Value);
        }

        private void OnV3ServerDisconnected(object? sender, EventArgs e)
        {
            ButtplugV3Session? v3;
            lock (_sync)
            {
                if (_v3 == null || !ReferenceEquals(sender, _v3)) return;
                v3 = _v3;
                _v3 = null;
                ClearDevicesLocked();
            }
            Log.Warning("ButtplugProviderV2: Intiface v3 server disconnected");
            UnhookV3(v3);
            _ = Task.Run(() => { try { v3.Dispose(); } catch { } });
            RaiseError("Intiface server disconnected.");
            RaiseDevicesChanged();
        }

        private void OnV3Error(object? sender, string message)
        {
            if (!ReferenceEquals(sender, _v3)) return;
            Log.Debug("ButtplugProviderV2: v3 server error: {Message}", message);
            RaiseError(message);
        }

        private void RebuildV3Devices()
        {
            var current = _v3;
            var natives = current?.SnapshotDevices() ?? Array.Empty<ButtplugV3Session.V3Device>();

            lock (_sync)
            {
                if (!ReferenceEquals(current, _v3)) return;
                var kept = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                var byIndex = new Dictionary<uint, string>();
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var native in natives)
                {
                    var id = MakeStableId(native.DisplayName, native.Name, used);
                    _entries.TryGetValue(id, out var existing);

                    var entry = new Entry
                    {
                        Native = null,
                        V3DeviceIndex = native.Index,
                        V3TimingGap = native.MessageTimingGap,
                        Device = existing?.Device ?? new HapticDevice { Id = id, ProviderKey = Key }
                    };

                    entry.Device.Id = id;
                    entry.Device.ProviderKey = Key;
                    entry.Device.Name = string.IsNullOrWhiteSpace(native.Name) ? "Unknown device" : native.Name;
                    entry.Device.Nickname = string.IsNullOrWhiteSpace(native.DisplayName) ? "" : native.DisplayName;
                    entry.Device.IsConnected = true;
                    entry.Device.Actuators = native.Actuators
                        .Select(a => new HapticActuator { Type = a.Type, Index = a.Index, Steps = a.Steps })
                        .ToList();
                    entry.Device.BatteryPercent = native.BatteryPercent ?? existing?.Device.BatteryPercent;

                    foreach (var kv in native.Targets) entry.V3Targets[kv.Key] = kv.Value;
                    if (existing != null && existing.Native == null && existing.V3DeviceIndex == native.Index)
                        foreach (var kv in existing.Pacers) entry.Pacers[kv.Key] = kv.Value;
                    else if (_sendStates.TryGetValue(id, out var stale)) stale.Invalidate();

                    kept[id] = entry;
                    byIndex[native.Index] = id;
                }

                _entries.Clear();
                foreach (var kv in kept) _entries[kv.Key] = kv.Value;
                _idByNativeIndex.Clear();
                foreach (var kv in byIndex) _idByNativeIndex[kv.Key] = kv.Value;

                PruneSendStatesLocked();
                _snapshot = _entries.Values.Select(x => x.Device).ToList();
            }
        }

        private void UnhookV3(ButtplugV3Session v3)
        {
            try
            {
                v3.DevicesChanged -= OnV3DevicesChanged;
                v3.ToyEvent -= OnV3ToyEvent;
                v3.ServerDisconnected -= OnV3ServerDisconnected;
                v3.Error -= OnV3Error;
            }
            catch { }
        }

        private void OnScanningFinished(object? sender, EventArgs e)
            => Log.Debug("ButtplugProviderV2: scanning finished");

        private void OnErrorReceived(object? sender, Buttplug.Core.ButtplugExceptionEventArgs e)
        {
            if (!IsActiveSource(sender)) return;
            var message = e?.Exception?.Message ?? "Unknown Buttplug error";
            Log.Debug("ButtplugProviderV2: server error: {Message}", message);
            RaiseError(message);
        }

        /// <summary>
        /// Rebuild the device registry from <c>client.Devices</c>. Existing <see cref="HapticDevice"/>
        /// instances are reused so per-toy config the device manager mirrored onto them survives.
        /// </summary>
        private void RebuildDevices()
        {
            // Ordered by the server's device index so the #n suffixes MakeStableId hands out are at
            // least reproducible within a session (client.Devices is an array whose order follows
            // whatever arrived first).
            var current = _client;
            var natives = (current?.Devices ?? Array.Empty<ButtplugClientDevice>())
                .OrderBy(d => d.Index)
                .ToList();

            lock (_sync)
            {
                if (!ReferenceEquals(current, _client)) return;
                var kept = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                var byIndex = new Dictionary<uint, string>();
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var native in natives)
                {
                    string id;
                    try { id = MakeStableId(native, used); }
                    catch { continue; }

                    _entries.TryGetValue(id, out var existing);
                    var entry = new Entry
                    {
                        Native = native,
                        Device = existing?.Device ?? new HapticDevice { Id = id, ProviderKey = Key }
                    };

                    entry.Device.Id = id;
                    entry.Device.ProviderKey = Key;
                    entry.Device.Name = native.Name ?? "Unknown device";
                    entry.Device.Nickname = string.IsNullOrWhiteSpace(native.DisplayName) ? "" : native.DisplayName;
                    entry.Device.IsConnected = true;
                    entry.Device.Actuators = BuildActuators(native, entry.Targets);
                    if (existing != null) entry.Device.BatteryPercent = existing.Device.BatteryPercent;
                    // The same connected toy (another device came or went): it still stands where it stood.
                    if (existing != null && ReferenceEquals(existing.Native, native))
                        foreach (var kv in existing.Pacers) entry.Pacers[kv.Key] = kv.Value;
                    else if (_sendStates.TryGetValue(id, out var stale)) stale.Invalidate();

                    kept[id] = entry;
                    byIndex[native.Index] = id;
                }

                _entries.Clear();
                foreach (var kv in kept) _entries[kv.Key] = kv.Value;
                _idByNativeIndex.Clear();
                foreach (var kv in byIndex) _idByNativeIndex[kv.Key] = kv.Value;

                PruneSendStatesLocked();

                _snapshot = _entries.Values.Select(x => x.Device).ToList();
            }
        }

        private void ClearDevicesLocked()
        {
            foreach (var entry in _entries.Values) entry.Device.IsConnected = false;
            _entries.Clear();
            _idByNativeIndex.Clear();
            PruneSendStatesLocked();
            _snapshot = Array.Empty<HapticDevice>();
        }

        /// <summary>
        /// Drop dispatch state for ids that are gone. A state with a write still on the wire is
        /// KEPT: dropping it would let the same id (after a reconnect) start a second write that
        /// could overtake the first one and latch a stale level. It clears itself when the drain
        /// finishes and is pruned on the next pass. Caller holds <see cref="_sync"/>.
        /// </summary>
        private void PruneSendStatesLocked()
        {
            if (_sendStates.Count == 0) return;
            List<string>? dead = null;
            foreach (var kv in _sendStates)
            {
                if (_entries.ContainsKey(kv.Key)) continue;
                kv.Value.Invalidate();
                if (kv.Value.InFlight) continue;
                (dead ??= new List<string>()).Add(kv.Key);
            }
            if (dead == null) return;
            foreach (var key in dead) _sendStates.Remove(key);
        }

        /// <summary>
        /// Provider-scoped id that survives reconnects. Buttplug's numeric device index is
        /// session-scoped, so we key off the name (Intiface display name wins when the user set
        /// one) and disambiguate duplicates with a #n suffix. ':' is stripped because
        /// <c>HapticDevice.DeviceKey</c> is "provider:id".
        /// </summary>
        /// <remarks>
        /// KNOWN LIMITATION - two toys of the SAME name. Buttplug 5.0.1 / message spec v4 exposes
        /// no stable hardware identity to the client: <c>ButtplugClientDevice</c> carries only
        /// Index, Name, DisplayName, MessageTimingGap and Features, and the wire's
        /// <c>DeviceInfo</c> has no address/serial field either - the server keeps the Bluetooth
        /// address to itself. So for two identically-named toys (say a pair of Lushes) the #2
        /// suffix is decided by device INDEX, which follows connect order and can differ between
        /// sessions; their Role / IntensityTrim / Nickname can therefore swap. Sorting by index
        /// at least makes it deterministic within a session. The user-facing fix is to give each
        /// toy its own display name in Intiface Central - Intiface persists that per hardware
        /// address, and a distinct DisplayName removes the ambiguity here completely.
        /// </remarks>
        private static string MakeStableId(ButtplugClientDevice native, HashSet<string> used)
            => MakeStableId(native.DisplayName, native.Name, used);

        private static string MakeStableId(string? displayName, string? name, HashSet<string> used)
        {
            var baseName = string.IsNullOrWhiteSpace(displayName) ? name : displayName;
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "device";
            baseName = baseName.Replace(':', '-').Trim();

            var id = baseName;
            var n = 2;
            while (!used.Add(id))
            {
                id = baseName + "#" + n;
                n++;
            }
            return id;
        }

        /// <summary>
        /// spec v4 feature -&gt; actuator mapping. Each feature can carry several output types; each
        /// (device, actuator type) pair gets a 0-based ordinal so multi-motor toys (Edge = 2 vibes,
        /// Lapis = 3) are individually addressable. Step counts come from the feature's own
        /// advertised range, which is the native resolution the mixer quantizes to.
        /// </summary>
        private static List<HapticActuator> BuildActuators(
            ButtplugClientDevice native,
            Dictionary<(ActuatorType, int), Target> targets)
        {
            targets.Clear();
            var actuators = new List<HapticActuator>();
            var ordinals = new Dictionary<ActuatorType, int>();

            IEnumerable<ButtplugClientDeviceFeature> features;
            try { features = native.Features.OrderBy(kv => kv.Key).Select(kv => kv.Value); }
            catch { return actuators; }

            foreach (var feature in features)
            {
                // ONE actuator per (feature, actuator type). A feature that advertises both
                // Position and HwPositionWithDuration is a single physical axis, and mapping both
                // would publish two rival Position actuators pointing at the same FeatureIndex with
                // different command shapes - whichever the position consumer's FirstOrDefault
                // happened to pick would win. OutputMap is ordered preferred-first, so the first
                // match for a type is the one we keep.
                var boundTypes = new HashSet<ActuatorType>();

                foreach (var (outputType, actuatorType) in OutputMap)
                {
                    bool has;
                    try { has = feature.HasOutput(outputType); } catch { has = false; }
                    if (!has) continue;
                    if (!boundTypes.Add(actuatorType)) continue;

                    int min = 0, max = 0;
                    try
                    {
                        if (!feature.TryGetOutputRange(outputType, out min, out max) || max <= 0)
                        {
                            min = 0;
                            max = DefaultSteps(actuatorType);
                        }
                    }
                    catch { min = 0; max = DefaultSteps(actuatorType); }

                    ordinals.TryGetValue(actuatorType, out var index);
                    ordinals[actuatorType] = index + 1;

                    actuators.Add(new HapticActuator
                    {
                        Type = actuatorType, Index = index, Steps = max,
                        TimedMoves = outputType == OutputType.HwPositionWithDuration
                    });
                    targets[(actuatorType, index)] = new Target(feature.FeatureIndex, outputType, min, max);
                }
            }

            return actuators;
        }

        /// <summary>
        /// Buttplug v4 <see cref="OutputType"/> -&gt; contract <see cref="ActuatorType"/>.
        /// Led / Temperature / Spray have no haptic-contract equivalent and are ignored.
        /// Buttplug has no Thrust / Finger / Suction / Pump / Depth / Stroke output type -
        /// those are Lovense-only and live on LovenseProviderV2.
        ///
        /// ORDER MATTERS: two output types map to Position, and <see cref="BuildActuators"/> keeps
        /// only the FIRST match per feature. HwPositionWithDuration is listed first because a
        /// duration-aware move is strictly better for a stroker - the toy paces itself to the
        /// target instead of slamming to it.
        /// </summary>
        private static readonly (OutputType Output, ActuatorType Actuator)[] OutputMap =
        {
            (OutputType.Vibrate, ActuatorType.Vibrate),
            (OutputType.Rotate, ActuatorType.Rotate),
            (OutputType.Oscillate, ActuatorType.Oscillate),
            (OutputType.HwPositionWithDuration, ActuatorType.Position),
            (OutputType.Position, ActuatorType.Position),
            (OutputType.Constrict, ActuatorType.Constrict),
        };

        private static int DefaultSteps(ActuatorType type) => type switch
        {
            ActuatorType.Position => 100,
            _ => 20
        };

        // ------------------------------------------------------------------ inputs (best-effort)

        /// <summary>Best-effort battery read; null stays null when the toy has no battery sensor.</summary>
        private async Task RefreshBatteryAsync(ButtplugClientDevice native)
        {
            try
            {
                if (!native.HasInput(InputType.Battery)) return;

                var level = await native.BatteryAsync(WireTimeout).ConfigureAwait(false);
                var percent = (int)Math.Round(Math.Clamp(level, 0.0, 1.0) * 100);

                string? deviceId;
                lock (_sync)
                {
                    if (!_idByNativeIndex.TryGetValue(native.Index, out deviceId) ||
                        !_entries.TryGetValue(deviceId, out var entry)) return;
                    entry.Device.BatteryPercent = percent;
                }

                RaiseDevicesChanged();
                RaiseToyEvent(deviceId!, ToyEventKind.BatteryChanged, percent);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugProviderV2: battery read failed for {Name}", native.Name);
            }
        }

        /// <summary>
        /// Best-effort subscription to button input so toy buttons can become app input
        /// (Phase F). Only features that advertise Subscribe are touched; every failure is
        /// swallowed - plenty of toys report a button feature they cannot stream.
        /// </summary>
        private async Task SubscribeInputsAsync(ButtplugClientDevice native)
        {
            try
            {
                foreach (var feature in native.GetFeaturesWithInput(InputType.Button))
                {
                    try
                    {
                        var def = feature.FeatureDefinition?.GetInput(InputType.Button);
                        if (def?.Command == null || !def.Command.Contains(InputCommandType.Subscribe)) continue;
                        await feature.RunInputAsync(DeviceInput.Button.Subscribe()).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.Debug(ex, "ButtplugProviderV2: button subscribe failed on {Name}", native.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugProviderV2: input subscribe pass failed for {Name}", native.Name);
            }
        }

        private void OnInputReadingReceived(object? sender, InputReadingEventArgs e)
        {
            if (!IsActiveSource(sender)) return;
            try
            {
                string? deviceId;
                lock (_sync)
                {
                    if (!_idByNativeIndex.TryGetValue(e.DeviceIndex, out deviceId)) return;
                }

                var reading = e.Reading;
                if (reading == null) return;

                var button = reading.GetValue(InputType.Button);
                if (button.HasValue)
                {
                    RaiseToyEvent(deviceId!, button.Value > 0 ? ToyEventKind.ButtonDown : ToyEventKind.ButtonUp, button.Value);
                    return;
                }

                if (reading.BatteryLevel.HasValue)
                {
                    var percent = (int)Math.Round(Math.Clamp(reading.BatteryLevel.Value, 0.0, 1.0) * 100);
                    lock (_sync)
                    {
                        if (_entries.TryGetValue(deviceId!, out var entry)) entry.Device.BatteryPercent = percent;
                    }
                    RaiseDevicesChanged();
                    RaiseToyEvent(deviceId!, ToyEventKind.BatteryChanged, percent);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugProviderV2: input reading failed");
            }
        }

        // ------------------------------------------------------------------ plumbing

        private void Unhook(ButtplugClient client)
        {
            try
            {
                client.DeviceAdded -= OnDeviceAdded;
                client.DeviceRemoved -= OnDeviceRemoved;
                client.ServerDisconnect -= OnServerDisconnect;
                client.ErrorReceived -= OnErrorReceived;
                client.InputReadingReceived -= OnInputReadingReceived;
                client.ScanningFinished -= OnScanningFinished;
            }
            catch { }
        }

        private void UnhookAndDispose(ButtplugClient? client, IButtplugClientConnector? connector = null)
        {
            if (client != null) Unhook(client);
            if (client != null || connector != null) DisposeInBackground(client, connector);
        }

        private void RaiseDevicesChanged()
        {
            try { DevicesChanged?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: DevicesChanged handler threw"); }
        }

        private void RaiseError(string message)
        {
            try { Error?.Invoke(this, message); }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: Error handler threw"); }
        }

        private void RaiseToyEvent(string deviceId, ToyEventKind kind, double value)
        {
            try
            {
                ToyEvent?.Invoke(this, new HapticToyEvent
                {
                    DeviceKey = Key + ":" + deviceId,
                    Kind = kind,
                    Value = value
                });
            }
            catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: ToyEvent handler threw"); }
        }
    }
}
