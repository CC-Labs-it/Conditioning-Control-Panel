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

        /// <summary>Bounded connect/handshake budget so an unreachable or stalled server cannot
        /// leave the Connect button disabled indefinitely.</summary>
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);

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
        /// <summary>Bumped by every all-stop; a write batch parked before the stop is not delivered after it.</summary>
        private long _stopEpoch;
        private ButtplugClient? _client;
        private IButtplugClientConnector? _connector;
        private ButtplugV3Session? _v3;
        private string? _urlOverride;
        private bool _disposed;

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
        private sealed class SendState
        {
            /// <summary>True while this device has a write on the wire.</summary>
            public bool InFlight;
            /// <summary>Newest target parked while <see cref="InFlight"/>; only the latest survives.</summary>
            public IReadOnlyList<ActuatorOutput>? Pending;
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

            await DisconnectAsync().ConfigureAwait(false);

            var typed = ResolveUrl();
            // #1310: "localhost.12345" never linked. Clean the address up (dot before a port,
            // missing ws://) and name what is wrong when it cannot be made valid.
            var url = ButtplugUrl.Normalize(typed, out var urlProblem) ?? typed;
            ButtplugClient? client = null;
            ButtplugDirectWebsocketConnector? connector = null;
            try
            {
                if (urlProblem != null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    throw new UriFormatException($"the Intiface address is not valid ({urlProblem ?? "unreadable"}). Try ws://127.0.0.1:12345.");

                Log.Information("ButtplugProviderV2: connecting to {Host}", Logging.UrlLog.Host(url));

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(ConnectTimeout);

                client = new ButtplugClient("Conditioning Control Panel");
                client.DeviceAdded += OnDeviceAdded;
                client.DeviceRemoved += OnDeviceRemoved;
                client.ServerDisconnect += OnServerDisconnect;
                client.ErrorReceived += OnErrorReceived;
                client.InputReadingReceived += OnInputReadingReceived;
                client.ScanningFinished += OnScanningFinished;

                connector = new ButtplugDirectWebsocketConnector(uri);
                try
                {
                    await client.ConnectAsync(connector, connectCts.Token).ConfigureAwait(false);
                }
                catch (Exception v4Ex) when (!ct.IsCancellationRequested && ShouldFallbackToV3(v4Ex, connector.ConnectedUri != null))
                {
                    Log.Information("ButtplugProviderV2: spec v4 handshake rejected ({Reason}); falling back to Buttplug spec v3", v4Ex.Message);
                    UnhookAndDispose(client);
                    client = null;
                    try { connector.Dispose(); } catch { }
                    connector = null;

                    using var v3Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    v3Cts.CancelAfter(ConnectTimeout);
                    return await ConnectV3Async(uri, v3Cts.Token).ConfigureAwait(false);
                }

                _client = client;
                _connector = connector;

                RebuildDevices();

                // Devices already paired in Intiface arrive during ConnectAsync before _client is
                // assigned, so prime their battery and button subscriptions here.
                foreach (var existing in client.Devices ?? Array.Empty<ButtplugClientDevice>())
                {
                    _ = RefreshBatteryAsync(existing);
                    _ = SubscribeInputsAsync(existing);
                }

                // Kick off discovery; devices arrive asynchronously via DeviceAdded.
                try { await client.StartScanningAsync(connectCts.Token).ConfigureAwait(false); }
                catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: StartScanning failed (server may already be scanning)"); }

                Log.Information("ButtplugProviderV2: connected (spec v4), {Count} device(s) known", Devices.Count);
                RaiseDevicesChanged();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "ButtplugProviderV2: connect failed ({Host})", Logging.UrlLog.Host(url));
                RaiseError($"Intiface connection failed: {ex.Message}");
                if (!ReferenceEquals(client, _client))
                {
                    UnhookAndDispose(client);
                    try { connector?.Dispose(); } catch { }
                }
                else
                {
                    await DisconnectAsync().ConfigureAwait(false);
                }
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

        private async Task<bool> ConnectV3Async(Uri uri, CancellationToken ct)
        {
            ButtplugV3Session? v3 = null;
            try
            {
                v3 = new ButtplugV3Session();
                v3.DevicesChanged += OnV3DevicesChanged;
                v3.ToyEvent += OnV3ToyEvent;
                v3.ServerDisconnected += OnV3ServerDisconnected;
                v3.Error += OnV3Error;

                await v3.ConnectAsync(uri, ct).ConfigureAwait(false);
                _v3 = v3;
                RebuildV3Devices();

                Log.Information("ButtplugProviderV2: connected (spec v3 fallback), {Count} device(s) known", Devices.Count);
                RaiseDevicesChanged();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "ButtplugProviderV2: spec v3 fallback connect failed ({Host})", Logging.UrlLog.Host(uri.AbsoluteUri));
                RaiseError($"Intiface connection failed: {ex.Message}");
                if (v3 != null && !ReferenceEquals(v3, _v3))
                {
                    UnhookV3(v3);
                    try { v3.Dispose(); } catch { }
                }
                else
                {
                    await DisconnectAsync().ConfigureAwait(false);
                }
                return false;
            }
        }

        public async Task DisconnectAsync()
        {
            var client = _client;
            var connector = _connector;
            var v3 = _v3;
            _client = null;
            _connector = null;
            _v3 = null;

            ClearDevices();

            var hadAny = client != null || v3 != null;

            if (client != null)
            {
                Unhook(client);
                try
                {
                    if (client.Connected) await client.DisconnectAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugProviderV2: disconnect threw (ignored)");
                }
                try { client.Dispose(); } catch { }
            }
            try { (connector as IDisposable)?.Dispose(); } catch { }

            if (v3 != null)
            {
                UnhookV3(v3);
                try { await v3.DisconnectAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: v3 disconnect threw (ignored)"); }
                try { v3.Dispose(); } catch { }
            }

            if (hadAny) RaiseDevicesChanged();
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

                if (state.InFlight)
                {
                    state.Pending = MergePending(state.Pending, outputs);
                    return;                     // the in-flight call delivers it
                }
                state.InFlight = true;
                state.Pending = null;           // our batch is newer than anything parked earlier
                epoch = _stopEpoch;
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

                    await SendBatchAsync(entry, batch, ct).ConfigureAwait(false);

                    if (_disposed || ct.IsCancellationRequested) return;

                    lock (_sync)
                    {
                        var next = state.Pending;
                        state.Pending = null;
                        // An all-stop happened while we were on the wire: whatever was parked
                        // before it must never be delivered after it.
                        if (next == null || _stopEpoch != epoch) return;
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
        /// replacement would be wrong because the mixer's level tick and FunScript's position tick
        /// are SEPARATE calls for the same device that touch disjoint actuators - one would silently
        /// swallow the other. Both lists are actuator-count sized, so the nested scan is trivial.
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
        private async Task SendBatchAsync(Entry entry, IReadOnlyList<ActuatorOutput> outputs, CancellationToken ct)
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
                    if (entry.Native != null)
                    {
                        if (!entry.Targets.TryGetValue(key, out target)) continue;
                        steps = Quantize(output.Intensity, target);
                    }
                    else
                    {
                        if (!entry.V3Targets.TryGetValue(key, out v3Target)) continue;
                        useV3 = true;
                        steps = QuantizeSteps(output.Intensity, 0, v3Target.Steps);
                    }
                    if (entry.LastSent.TryGetValue(key, out var last) && last == steps) continue;
                }

                try
                {
                    if (useV3)
                    {
                        var v3 = _v3;
                        if (v3 == null || !v3.IsConnected) return;
                        await v3.WriteOutputAsync(entry.V3DeviceIndex, v3Target, steps, entry.V3TimingGap, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteAsync(entry.Native!, target, steps, ct).ConfigureAwait(false);
                    }
                    lock (_sync) { entry.LastSent[key] = steps; }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Device loss must never throw out of the mixer loop.
                    lock (_sync) { entry.LastSent.Remove(key); }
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

        /// <summary>
        /// Immediate all-stop. Bypasses unchanged-send suppression (the cache is cleared so the
        /// next SetOutputsAsync re-sends), and is safe to call during shutdown - it never throws
        /// and it never waits longer than <see cref="WireTimeout"/>.
        /// </summary>
        public async Task StopAllAsync()
        {
            lock (_sync)
            {
                foreach (var e in _entries.Values) e.LastSent.Clear();
                // Anything parked by a tick that lost the race must not out-live the stop.
                _stopEpoch++;
                foreach (var s in _sendStates.Values) s.Pending = null;
            }

            var v3 = _v3;
            if (v3?.IsConnected == true)
            {
                await v3.StopAllAsync(WireTimeout).ConfigureAwait(false);
                return;
            }

            var client = _client;
            if (client?.Connected != true) return;

            try
            {
                using var cts = new CancellationTokenSource(WireTimeout);
                await client.StopAllDevicesAsync(cts.Token).ConfigureAwait(false);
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
            if (_disposed) return;
            _disposed = true;

            var client = _client;
            var connector = _connector;
            var v3 = _v3;
            _client = null;
            _connector = null;
            _v3 = null;
            ClearDevices();

            if (v3 != null)
            {
                UnhookV3(v3);
                try { v3.Dispose(); } catch { }
            }

            if (client == null)
            {
                try { (connector as IDisposable)?.Dispose(); } catch { }
                return;
            }
            Unhook(client);

            // ButtplugClient.Dispose() disconnects synchronously; keep it off the caller's thread
            // so app shutdown can never block on a dead socket.
            _ = Task.Run(() =>
            {
                try { client.Dispose(); }
                catch (Exception ex) { Log.Debug(ex, "ButtplugProviderV2: dispose threw (ignored)"); }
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

        private static Task WriteAsync(ButtplugClientDevice device, in Target target, int steps, CancellationToken ct)
        {
            DeviceOutputCommand cmd;
            if (target.OutputType == OutputType.HwPositionWithDuration)
            {
                // Hardware-timed move: the mixer only supplies a target level, so we give the toy
                // one output-loop tick (or its own message timing gap, whichever is longer) to get there.
                var duration = Math.Max(device.MessageTimingGap, DefaultMoveDurationMs);
                cmd = new DeviceOutputCommand(target.OutputType, PercentOrSteps.FromSteps(steps), duration);
            }
            else
            {
                cmd = new DeviceOutputCommand(target.OutputType, PercentOrSteps.FromSteps(steps), null);
            }
            return device.RunOutputAsync(target.FeatureIndex, cmd, ct);
        }

        // ------------------------------------------------------------------ device registry

        private void OnDeviceAdded(object? sender, DeviceAddedEventArgs e)
        {
            if (!ReferenceEquals(sender, _client)) return;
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
            if (!ReferenceEquals(sender, _client)) return;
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
            if (!ReferenceEquals(sender, _client)) return;
            Log.Warning("ButtplugProviderV2: Intiface server disconnected");
            ClearDevices();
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
            if (!ReferenceEquals(sender, _v3)) return;
            Log.Warning("ButtplugProviderV2: Intiface v3 server disconnected");
            ClearDevices();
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
            var natives = _v3?.SnapshotDevices() ?? Array.Empty<ButtplugV3Session.V3Device>();

            lock (_sync)
            {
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
            var natives = (_client?.Devices ?? Array.Empty<ButtplugClientDevice>())
                .OrderBy(d => d.Index)
                .ToList();

            lock (_sync)
            {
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

        private void ClearDevices()
        {
            lock (_sync)
            {
                foreach (var entry in _entries.Values) entry.Device.IsConnected = false;
                _entries.Clear();
                _idByNativeIndex.Clear();
                PruneSendStatesLocked();
                _snapshot = Array.Empty<HapticDevice>();
            }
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
                if (_entries.ContainsKey(kv.Key) || kv.Value.InFlight) continue;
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

                    actuators.Add(new HapticActuator { Type = actuatorType, Index = index, Steps = max });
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

        private void UnhookAndDispose(ButtplugClient? client)
        {
            if (client == null) return;
            Unhook(client);
            try { client.Dispose(); } catch { }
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
