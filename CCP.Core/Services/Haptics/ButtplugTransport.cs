using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Buttplug.Client;
using Buttplug.Core;
using Buttplug.Core.Messages;
using ConditioningControlPanel.Services.Haptics.Core;
using Serilog;

namespace ConditioningControlPanel.Services.Haptics
{
    /// <summary>
    /// Direct WebSocket connector for <see cref="ButtplugClient"/> (spec v4) that avoids two common
    /// Linux desktop failure modes in the stock <see cref="ButtplugWebsocketConnector"/>:
    /// 1) bypasses system proxy env vars (http_proxy / ALL_PROXY) for loopback and private LAN hosts;
    /// 2) falls back from ws://localhost to ws://127.0.0.1 (and [::1]) when /etc/hosts prefers IPv6
    ///    while Intiface Central binds IPv4 loopback only;
    /// 3) serializes WebSocket sends so PingAsync and 10 Hz output ticks cannot race on ClientWebSocket.
    /// </summary>
    internal sealed class ButtplugDirectWebsocketConnector : ButtplugRemoteJSONConnector, IButtplugClientConnector
    {
        internal const int MaxFrameBytes = 1024 * 1024;

        private readonly Uri _uri;
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private ClientWebSocket? _ws;
        private CancellationTokenSource? _readCts;
        private Task? _readTask;
        private int _disconnectedRaised;
        private bool _disposed;

        public event EventHandler? Disconnected;

        public bool Connected => _ws?.State == WebSocketState.Open;

        public Uri? ConnectedUri { get; private set; }

        public ButtplugDirectWebsocketConnector(Uri uri)
        {
            _uri = uri ?? throw new ArgumentNullException(nameof(uri));
        }

        internal static bool ShouldBypassProxy(Uri uri)
        {
            var host = uri.Host;
            return LovenseProviderV2.IsLoopback(host) || LovenseProviderV2.IsPrivateLanAddress(host);
        }

        /// <summary>
        /// Candidate URIs to dial. When the user configured "localhost", add explicit IPv4 and IPv6
        /// loopback fallbacks so an IPv4-only Intiface Central still answers on IPv6-first Linux hosts.
        /// </summary>
        internal static IReadOnlyList<Uri> BuildConnectCandidates(Uri uri)
        {
            var list = new List<Uri>(3) { uri };
            if (!uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return list;

            void AddHost(string host)
            {
                var builder = new UriBuilder(uri) { Host = host };
                var candidate = builder.Uri;
                if (!list.Any(u => Uri.Equals(u, candidate))) list.Add(candidate);
            }

            AddHost("127.0.0.1");
            AddHost("::1");
            return list;
        }

        internal static async Task<(ClientWebSocket Socket, Uri ConnectedUri)> OpenWebSocketAsync(Uri uri, CancellationToken ct)
        {
            var candidates = BuildConnectCandidates(uri);
            Exception? lastError = null;

            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!SandboxNet.Allows(candidate))
                    throw new WebSocketException("refused: sandbox");
                var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
                if (ShouldBypassProxy(candidate)) ws.Options.Proxy = null;

                try
                {
                    await ws.ConnectAsync(candidate, ct).ConfigureAwait(false);
                    return (ws, candidate);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    try { ws.Dispose(); } catch { }
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    try { ws.Dispose(); } catch { }
                }
            }

            throw lastError ?? new WebSocketException("WebSocket connect failed.");
        }

        public async Task ConnectAsync(CancellationToken ct = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ButtplugDirectWebsocketConnector));

            var (ws, connectedUri) = await OpenWebSocketAsync(_uri, ct).ConfigureAwait(false);
            _ws = ws;
            ConnectedUri = connectedUri;
            _disconnectedRaised = 0;

            _readCts = new CancellationTokenSource();
            var readToken = _readCts.Token;
            _readTask = Task.Run(() => RunReadLoopAsync(ws, readToken), CancellationToken.None);
        }

        public async Task DisconnectAsync(CancellationToken ct = default)
        {
            var ws = Interlocked.Exchange(ref _ws, null);
            var cts = Interlocked.Exchange(ref _readCts, null);
            var readTask = Interlocked.Exchange(ref _readTask, null);

            try { cts?.Cancel(); } catch { }

            if (ws != null)
            {
                try
                {
                    if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                    {
                        using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        closeCts.CancelAfter(TimeSpan.FromSeconds(2));
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", closeCts.Token).ConfigureAwait(false);
                    }
                }
                catch { }
                try { ws.Dispose(); } catch { }
            }

            if (readTask != null)
            {
                try { await Task.WhenAny(readTask, Task.Delay(1000)).ConfigureAwait(false); } catch { }
            }
            try { cts?.Dispose(); } catch { }
        }

        public async Task<ButtplugMessage> SendAsync(ButtplugMessage msg, CancellationToken ct = default)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open)
                throw new ButtplugClientConnectorException("Intiface WebSocket is not connected.");

            var prepared = PrepareMessage(msg, ct);
            var bytes = Encoding.UTF8.GetBytes(prepared.Message);

            await _sendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ws.State != WebSocketState.Open)
                    throw new ButtplugClientConnectorException("Intiface WebSocket is not connected.");
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                try { _sendGate.Release(); } catch { }
            }

            return await prepared.Promise.ConfigureAwait(false);
        }

        private async Task RunReadLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            using var frame = new MemoryStream();
            var dropping = false;

            try
            {
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    if (dropping)
                    {
                        if (result.EndOfMessage) { dropping = false; frame.SetLength(0); }
                        continue;
                    }

                    if (frame.Length + result.Count > MaxFrameBytes)
                    {
                        frame.SetLength(0);
                        dropping = !result.EndOfMessage;
                        continue;
                    }

                    string text;
                    if (frame.Length == 0 && result.EndOfMessage)
                    {
                        text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    }
                    else
                    {
                        frame.Write(buffer, 0, result.Count);
                        if (!result.EndOfMessage) continue;
                        text = frame.TryGetBuffer(out var seg)
                            ? Encoding.UTF8.GetString(seg.Array!, seg.Offset, seg.Count)
                            : Encoding.UTF8.GetString(frame.ToArray());
                        frame.SetLength(0);
                    }
                    if (!string.IsNullOrWhiteSpace(text)) ReceiveMessages(text);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugDirectWebsocketConnector: read loop ended");
            }
            finally
            {
                if (!ct.IsCancellationRequested && !_disposed && Interlocked.Exchange(ref _disconnectedRaised, 1) == 0)
                {
                    if (ws.State == WebSocketState.Open) { try { ws.Abort(); } catch { } }
                    try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;

            var ws = Interlocked.Exchange(ref _ws, null);
            var cts = Interlocked.Exchange(ref _readCts, null);
            _readTask = null;

            try { cts?.Cancel(); } catch { }
            try { ws?.Abort(); } catch { }
            try { ws?.Dispose(); } catch { }
            try { cts?.Dispose(); } catch { }
            try { _sendGate.Dispose(); } catch { }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Lightweight Buttplug Spec v3 WebSocket session fallback.
    /// Intiface Central v2.x (common in Linux AppImage / AUR / Flatpak installs) speaks Spec v3
    /// (MessageVersion: 3, ScalarCmd / RotateCmd / LinearCmd) and rejects the v4 RequestServerInfo
    /// sent by Buttplug 5.0.1. Falling back here keeps both Intiface Central v2 and v3 working
    /// out of the box on Linux and Windows.
    /// </summary>
    internal sealed class ButtplugV3Session : IDisposable
    {
        private const uint DefaultMoveDurationMs = 100;

        internal enum V3CommandKind { Scalar, Rotate, Linear }

        internal readonly struct V3Target
        {
            public V3Target(uint featureIndex, V3CommandKind kind, string wireActuatorType, int steps)
            {
                FeatureIndex = featureIndex;
                Kind = kind;
                WireActuatorType = wireActuatorType;
                Steps = Math.Max(1, steps);
            }

            public uint FeatureIndex { get; }
            public V3CommandKind Kind { get; }
            public string WireActuatorType { get; }
            public int Steps { get; }
        }

        internal sealed class V3Device
        {
            public uint Index;
            public string Name = "";
            public string DisplayName = "";
            public uint MessageTimingGap;
            public List<HapticActuator> Actuators = new();
            public Dictionary<(ActuatorType Type, int Index), V3Target> Targets = new();
            public List<uint> BatterySensors = new();
            public List<uint> ButtonSensors = new();
            public int? BatteryPercent;
        }

        private readonly object _sync = new();
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private readonly ConcurrentDictionary<uint, TaskCompletionSource<JsonElement>> _pending = new();
        private readonly Dictionary<uint, V3Device> _devices = new();

        private ClientWebSocket? _ws;
        private CancellationTokenSource? _loopCts;
        private Task? _readTask;
        private Timer? _pingTimer;
        private int _nextId;
        private int _disconnectRaised;
        private volatile bool _connected;
        private volatile bool _disposed;

        public bool IsConnected => _connected && _ws?.State == WebSocketState.Open;

        public event EventHandler? DevicesChanged;
        public event EventHandler<(uint DeviceIndex, ToyEventKind Kind, double Value)>? ToyEvent;
        public event EventHandler? ServerDisconnected;
        public event EventHandler<string>? Error;

        public IReadOnlyList<V3Device> SnapshotDevices()
        {
            lock (_sync)
            {
                return _devices.Values.OrderBy(d => d.Index).ToList();
            }
        }

        public async Task ConnectAsync(Uri uri, CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ButtplugV3Session));

            var (ws, _) = await ButtplugDirectWebsocketConnector.OpenWebSocketAsync(uri, ct).ConfigureAwait(false);
            _ws = ws;
            _loopCts = new CancellationTokenSource();
            var loopToken = _loopCts.Token;
            _readTask = Task.Run(() => RunReadLoopAsync(ws, loopToken), CancellationToken.None);

            try
            {
                var info = await SendRequestAsync("RequestServerInfo", new Dictionary<string, object?>
                {
                    ["ClientName"] = "Conditioning Control Panel",
                    ["MessageVersion"] = 3
                }, ct).ConfigureAwait(false);

                var maxPingTime = ReadUInt(info, "MaxPingTime");
                _connected = true;

                if (maxPingTime > 0)
                {
                    var intervalMs = Math.Max(250, (int)(maxPingTime / 2));
                    _pingTimer = new Timer(_ => _ = SendKeepAlivePingAsync(), null, intervalMs, intervalMs);
                }

                var listReply = await SendRequestAsync("RequestDeviceList", new Dictionary<string, object?>(), ct).ConfigureAwait(false);
                ApplyDeviceList(listReply);

                try
                {
                    await SendRequestAsync("StartScanning", new Dictionary<string, object?>(), ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugV3Session: StartScanning failed (server may already be scanning)");
                }
            }
            catch
            {
                await DisconnectAsync().ConfigureAwait(false);
                throw;
            }
        }

        public async Task WriteOutputAsync(uint deviceIndex, V3Target target, int steps, uint timingGap, CancellationToken ct)
        {
            var level = target.Steps <= 0 ? 0.0 : Math.Clamp(steps / (double)target.Steps, 0.0, 1.0);
            switch (target.Kind)
            {
                case V3CommandKind.Scalar:
                    await SendRequestAsync("ScalarCmd", new Dictionary<string, object?>
                    {
                        ["DeviceIndex"] = deviceIndex,
                        ["Scalars"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["Index"] = target.FeatureIndex,
                                ["Scalar"] = level,
                                ["ActuatorType"] = target.WireActuatorType
                            }
                        }
                    }, ct).ConfigureAwait(false);
                    break;

                case V3CommandKind.Rotate:
                    await SendRequestAsync("RotateCmd", new Dictionary<string, object?>
                    {
                        ["DeviceIndex"] = deviceIndex,
                        ["Rotations"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["Index"] = target.FeatureIndex,
                                ["Speed"] = level,
                                ["Clockwise"] = true
                            }
                        }
                    }, ct).ConfigureAwait(false);
                    break;

                case V3CommandKind.Linear:
                    var duration = Math.Max(timingGap, DefaultMoveDurationMs);
                    await SendRequestAsync("LinearCmd", new Dictionary<string, object?>
                    {
                        ["DeviceIndex"] = deviceIndex,
                        ["Vectors"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["Index"] = target.FeatureIndex,
                                ["Duration"] = duration,
                                ["Position"] = level
                            }
                        }
                    }, ct).ConfigureAwait(false);
                    break;
            }
        }

        public async Task StopDeviceAsync(uint deviceIndex, CancellationToken ct)
        {
            if (!IsConnected) return;
            await SendRequestAsync("StopDeviceCmd", new Dictionary<string, object?>
            {
                ["DeviceIndex"] = deviceIndex
            }, ct).ConfigureAwait(false);
        }

        public async Task StopAllAsync(TimeSpan timeout)
        {
            if (!IsConnected) return;
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                await SendRequestAsync("StopAllDevices", new Dictionary<string, object?>(), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugV3Session: StopAllDevices failed, falling back to per-device stop");
                uint[] indices;
                lock (_sync) { indices = _devices.Keys.ToArray(); }
                foreach (var index in indices)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(timeout);
                        await SendRequestAsync("StopDeviceCmd", new Dictionary<string, object?>
                        {
                            ["DeviceIndex"] = index
                        }, cts.Token).ConfigureAwait(false);
                    }
                    catch { /* shutdown-safe */ }
                }
            }
        }

        public async Task<bool> PingAsync(TimeSpan timeout)
        {
            if (!IsConnected) return false;
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                await SendRequestAsync("RequestDeviceList", new Dictionary<string, object?>(), cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugV3Session: ping failed");
                return false;
            }
        }

        public async Task DisconnectAsync()
        {
            _connected = false;
            var ping = Interlocked.Exchange(ref _pingTimer, null);
            try { ping?.Dispose(); } catch { }

            var cts = Interlocked.Exchange(ref _loopCts, null);
            var ws = Interlocked.Exchange(ref _ws, null);
            var readTask = Interlocked.Exchange(ref _readTask, null);

            try { cts?.Cancel(); } catch { }
            CancelAllPending();

            if (ws != null)
            {
                try
                {
                    if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", closeCts.Token).ConfigureAwait(false);
                    }
                }
                catch { }
                try { ws.Dispose(); } catch { }
            }

            if (readTask != null)
            {
                try { await Task.WhenAny(readTask, Task.Delay(1000)).ConfigureAwait(false); } catch { }
            }
            try { cts?.Dispose(); } catch { }

            lock (_sync) { _devices.Clear(); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connected = false;

            var ping = Interlocked.Exchange(ref _pingTimer, null);
            try { ping?.Dispose(); } catch { }

            var cts = Interlocked.Exchange(ref _loopCts, null);
            var ws = Interlocked.Exchange(ref _ws, null);
            _readTask = null;

            try { cts?.Cancel(); } catch { }
            CancelAllPending();
            try { ws?.Abort(); } catch { }
            try { ws?.Dispose(); } catch { }
            try { cts?.Dispose(); } catch { }
            try { _sendGate.Dispose(); } catch { }
            lock (_sync) { _devices.Clear(); }
        }

        private async Task SendKeepAlivePingAsync()
        {
            if (!IsConnected || _disposed) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendRequestAsync("Ping", new Dictionary<string, object?>(), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugV3Session: keepalive ping failed");
            }
        }

        private async Task<JsonElement> SendRequestAsync(string messageName, Dictionary<string, object?> body, CancellationToken ct)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open)
                throw new ButtplugClientConnectorException("Intiface v3 WebSocket is not connected.");

            var id = (uint)Interlocked.Increment(ref _nextId);
            body["Id"] = id;

            var payload = JsonSerializer.Serialize(new[] { new Dictionary<string, object?> { [messageName] = body } });
            var bytes = Encoding.UTF8.GetBytes(payload);
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            using var reg = ct.Register(() =>
            {
                if (_pending.TryRemove(id, out var pending)) pending.TrySetCanceled(ct);
            });

            try
            {
                await _sendGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ws.State != WebSocketState.Open)
                        throw new ButtplugClientConnectorException("Intiface v3 WebSocket is not connected.");
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                }
                finally
                {
                    try { _sendGate.Release(); } catch { }
                }

                return await tcs.Task.ConfigureAwait(false);
            }
            catch
            {
                _pending.TryRemove(id, out _);
                throw;
            }
        }

        private async Task RunReadLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            using var frame = new MemoryStream();
            var dropping = false;

            try
            {
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) break;

                    if (dropping)
                    {
                        if (result.EndOfMessage) { dropping = false; frame.SetLength(0); }
                        continue;
                    }

                    if (frame.Length + result.Count > ButtplugDirectWebsocketConnector.MaxFrameBytes)
                    {
                        frame.SetLength(0);
                        dropping = !result.EndOfMessage;
                        continue;
                    }

                    string text;
                    if (frame.Length == 0 && result.EndOfMessage)
                    {
                        text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    }
                    else
                    {
                        frame.Write(buffer, 0, result.Count);
                        if (!result.EndOfMessage) continue;
                        text = frame.TryGetBuffer(out var seg)
                            ? Encoding.UTF8.GetString(seg.Array!, seg.Offset, seg.Count)
                            : Encoding.UTF8.GetString(frame.ToArray());
                        frame.SetLength(0);
                    }
                    if (!string.IsNullOrWhiteSpace(text)) HandleIncoming(text);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugV3Session: read loop ended");
            }
            finally
            {
                var wasConnected = _connected;
                _connected = false;
                CancelAllPending();
                if (wasConnected && !ct.IsCancellationRequested && !_disposed && Interlocked.Exchange(ref _disconnectRaised, 1) == 0)
                {
                    try { ServerDisconnected?.Invoke(this, EventArgs.Empty); } catch { }
                }
            }
        }

        private void HandleIncoming(string text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

                foreach (var wrapper in doc.RootElement.EnumerateArray())
                {
                    if (wrapper.ValueKind != JsonValueKind.Object) continue;
                    foreach (var prop in wrapper.EnumerateObject())
                    {
                        var kind = prop.Name;
                        var payload = prop.Value;
                        var id = ReadUInt(payload, "Id");

                        if (kind == "Error")
                        {
                            var msg = ReadString(payload, "ErrorMessage") ?? "Unknown Buttplug v3 error";
                            if (id > 0 && _pending.TryRemove(id, out var pending))
                            {
                                pending.TrySetException(new ButtplugException(msg, id));
                            }
                            else
                            {
                                try { Error?.Invoke(this, msg); } catch { }
                            }
                            continue;
                        }

                        if (id > 0 && _pending.TryRemove(id, out var waiter))
                        {
                            waiter.TrySetResult(payload.Clone());
                            continue;
                        }

                        switch (kind)
                        {
                            case "DeviceAdded":
                                var added = ParseDevice(payload);
                                if (added != null)
                                {
                                    lock (_sync) { _devices[added.Index] = added; }
                                    try { DevicesChanged?.Invoke(this, EventArgs.Empty); } catch { }
                                    _ = InitializeDeviceInputsAsync(added);
                                }
                                break;

                            case "DeviceRemoved":
                                var removedIndex = ReadUInt(payload, "DeviceIndex");
                                bool removed;
                                lock (_sync) { removed = _devices.Remove(removedIndex); }
                                if (removed)
                                {
                                    try { DevicesChanged?.Invoke(this, EventArgs.Empty); } catch { }
                                }
                                break;

                            case "SensorReading":
                                HandleSensorReading(payload);
                                break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "ButtplugV3Session: failed to parse message");
            }
        }

        private void ApplyDeviceList(JsonElement deviceList)
        {
            var added = new List<V3Device>();
            lock (_sync)
            {
                _devices.Clear();
                if (deviceList.TryGetProperty("Devices", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var d = ParseDevice(item);
                        if (d == null) continue;
                        _devices[d.Index] = d;
                        added.Add(d);
                    }
                }
            }

            foreach (var d in added) _ = InitializeDeviceInputsAsync(d);
        }

        private async Task InitializeDeviceInputsAsync(V3Device device)
        {
            foreach (var sensorIdx in device.BatterySensors)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    var reading = await SendRequestAsync("SensorReadCmd", new Dictionary<string, object?>
                    {
                        ["DeviceIndex"] = device.Index,
                        ["SensorIndex"] = sensorIdx,
                        ["SensorType"] = "Battery"
                    }, cts.Token).ConfigureAwait(false);
                    HandleSensorReading(reading);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugV3Session: battery read failed on {Name}", device.Name);
                }
            }

            foreach (var sensorIdx in device.ButtonSensors)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await SendRequestAsync("SensorSubscribeCmd", new Dictionary<string, object?>
                    {
                        ["DeviceIndex"] = device.Index,
                        ["SensorIndex"] = sensorIdx,
                        ["SensorType"] = "Button"
                    }, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "ButtplugV3Session: button subscribe failed on {Name}", device.Name);
                }
            }
        }

        private void HandleSensorReading(JsonElement payload)
        {
            var deviceIndex = ReadUInt(payload, "DeviceIndex");
            var sensorType = ReadString(payload, "SensorType") ?? "";
            if (!payload.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array) return;
            var first = data.EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Number || !first.TryGetInt32(out var raw)) return;

            if (sensorType.Equals("Battery", StringComparison.OrdinalIgnoreCase))
            {
                var percent = Math.Clamp(raw, 0, 100);
                lock (_sync)
                {
                    if (_devices.TryGetValue(deviceIndex, out var d)) d.BatteryPercent = percent;
                }
                try { DevicesChanged?.Invoke(this, EventArgs.Empty); } catch { }
                try { ToyEvent?.Invoke(this, (deviceIndex, ToyEventKind.BatteryChanged, percent)); } catch { }
            }
            else if (sensorType.Equals("Button", StringComparison.OrdinalIgnoreCase))
            {
                var kind = raw > 0 ? ToyEventKind.ButtonDown : ToyEventKind.ButtonUp;
                try { ToyEvent?.Invoke(this, (deviceIndex, kind, raw)); } catch { }
            }
        }

        internal static V3Device? ParseDevice(JsonElement el)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            var device = new V3Device
            {
                Index = ReadUInt(el, "DeviceIndex"),
                Name = ReadString(el, "DeviceName") ?? "Unknown device",
                DisplayName = ReadString(el, "DeviceDisplayName") ?? "",
                MessageTimingGap = ReadUInt(el, "DeviceMessageTimingGap")
            };

            var ordinals = new Dictionary<ActuatorType, int>();
            void AddActuator(ActuatorType type, uint featureIndex, V3CommandKind kind, string wireActuator, int steps)
            {
                ordinals.TryGetValue(type, out var ordinal);
                ordinals[type] = ordinal + 1;
                var clampedSteps = steps > 0 ? steps : (type == ActuatorType.Position ? 100 : 20);
                device.Actuators.Add(new HapticActuator { Type = type, Index = ordinal, Steps = clampedSteps });
                device.Targets[(type, ordinal)] = new V3Target(featureIndex, kind, wireActuator, clampedSteps);
            }

            if (el.TryGetProperty("DeviceMessages", out var msgs) && msgs.ValueKind == JsonValueKind.Object)
            {
                if (msgs.TryGetProperty("ScalarCmd", out var scalars) && scalars.ValueKind == JsonValueKind.Array)
                {
                    uint idx = 0;
                    foreach (var s in scalars.EnumerateArray())
                    {
                        var featureIndex = s.TryGetProperty("Index", out var fi) && fi.TryGetUInt32(out var explicitIdx)
                            ? explicitIdx
                            : idx;
                        idx++;
                        var wireType = ReadString(s, "ActuatorType") ?? "Vibrate";
                        var mapped = MapScalarActuator(wireType);
                        if (mapped == null) continue;
                        var steps = (int)ReadUInt(s, "StepCount");
                        AddActuator(mapped.Value, featureIndex, V3CommandKind.Scalar, wireType, steps);
                    }
                }

                if (msgs.TryGetProperty("RotateCmd", out var rotates) && rotates.ValueKind == JsonValueKind.Array)
                {
                    uint idx = 0;
                    foreach (var r in rotates.EnumerateArray())
                    {
                        var featureIndex = r.TryGetProperty("Index", out var fi) && fi.TryGetUInt32(out var explicitIdx)
                            ? explicitIdx
                            : idx;
                        idx++;
                        var steps = (int)ReadUInt(r, "StepCount");
                        AddActuator(ActuatorType.Rotate, featureIndex, V3CommandKind.Rotate, "Rotate", steps);
                    }
                }

                if (msgs.TryGetProperty("LinearCmd", out var linears) && linears.ValueKind == JsonValueKind.Array)
                {
                    uint idx = 0;
                    foreach (var l in linears.EnumerateArray())
                    {
                        var featureIndex = l.TryGetProperty("Index", out var fi) && fi.TryGetUInt32(out var explicitIdx)
                            ? explicitIdx
                            : idx;
                        idx++;
                        var steps = (int)ReadUInt(l, "StepCount");
                        AddActuator(ActuatorType.Position, featureIndex, V3CommandKind.Linear, "Position", steps);
                    }
                }

                if (msgs.TryGetProperty("SensorReadCmd", out var reads) && reads.ValueKind == JsonValueKind.Array)
                {
                    uint idx = 0;
                    foreach (var sr in reads.EnumerateArray())
                    {
                        var sensorIndex = sr.TryGetProperty("Index", out var fi) && fi.TryGetUInt32(out var explicitIdx)
                            ? explicitIdx
                            : idx;
                        idx++;
                        var sensorType = ReadString(sr, "SensorType") ?? "";
                        if (sensorType.Equals("Battery", StringComparison.OrdinalIgnoreCase))
                            device.BatterySensors.Add(sensorIndex);
                    }
                }

                if (msgs.TryGetProperty("SensorSubscribeCmd", out var subs) && subs.ValueKind == JsonValueKind.Array)
                {
                    uint idx = 0;
                    foreach (var ss in subs.EnumerateArray())
                    {
                        var sensorIndex = ss.TryGetProperty("Index", out var fi) && fi.TryGetUInt32(out var explicitIdx)
                            ? explicitIdx
                            : idx;
                        idx++;
                        var sensorType = ReadString(ss, "SensorType") ?? "";
                        if (sensorType.Equals("Button", StringComparison.OrdinalIgnoreCase))
                            device.ButtonSensors.Add(sensorIndex);
                    }
                }
            }

            return device;
        }

        private static ActuatorType? MapScalarActuator(string wireType)
        {
            if (wireType.Equals("Vibrate", StringComparison.OrdinalIgnoreCase)) return ActuatorType.Vibrate;
            if (wireType.Equals("Oscillate", StringComparison.OrdinalIgnoreCase)) return ActuatorType.Oscillate;
            if (wireType.Equals("Constrict", StringComparison.OrdinalIgnoreCase) ||
                wireType.Equals("Inflate", StringComparison.OrdinalIgnoreCase)) return ActuatorType.Constrict;
            if (wireType.Equals("Rotate", StringComparison.OrdinalIgnoreCase)) return ActuatorType.Rotate;
            return null;
        }

        private void CancelAllPending()
        {
            foreach (var key in _pending.Keys.ToArray())
            {
                if (_pending.TryRemove(key, out var tcs)) tcs.TrySetCanceled();
            }
        }

        private static string? ReadString(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
        }

        private static uint ReadUInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return 0;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetUInt32(out var val)) return val;
            return 0;
        }
    }
}
