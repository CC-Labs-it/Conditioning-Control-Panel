using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// End-to-end transport and lifecycle tests for the Linux haptics stack:
///  - ButtplugDirectWebsocketConnector proxy bypass and localhost IPv4 fallback;
///  - ButtplugProviderV2 against both Spec v4 (Intiface Central v3) and Spec v3 fallback (Intiface Central v2);
///  - LovenseProviderV2 + LovenseToyEventsClient over real loopback TLS (Linux OpenSSL self-signed / partial-chain handling) and panic stop.
/// </summary>
public sealed class LinuxHapticsTransportTests
{
    [Fact]
    public void ButtplugConnectorBypassesProxyForLocalAndLanAndAddsLocalhostFallbacks()
    {
        Assert.True(ButtplugDirectWebsocketConnector.ShouldBypassProxy(new Uri("ws://localhost:12345")));
        Assert.True(ButtplugDirectWebsocketConnector.ShouldBypassProxy(new Uri("ws://127.0.0.1:12345")));
        Assert.True(ButtplugDirectWebsocketConnector.ShouldBypassProxy(new Uri("ws://192.168.1.50:12345")));
        Assert.True(ButtplugDirectWebsocketConnector.ShouldBypassProxy(new Uri("ws://10.0.0.12:12345")));
        Assert.False(ButtplugDirectWebsocketConnector.ShouldBypassProxy(new Uri("ws://example.com:12345")));

        var candidates = ButtplugDirectWebsocketConnector.BuildConnectCandidates(new Uri("ws://localhost:12345/ws"));
        Assert.Equal("localhost", candidates[0].Host);
        Assert.Contains(candidates, u => u.Host == "127.0.0.1" && u.Port == 12345 && u.AbsolutePath == "/ws");
        Assert.Contains(candidates, u => u.Host == "[::1]" && u.Port == 12345 && u.AbsolutePath == "/ws");

        var explicitIp = ButtplugDirectWebsocketConnector.BuildConnectCandidates(new Uri("ws://127.0.0.1:12345"));
        Assert.Single(explicitIp);
    }

    [Fact]
    public async Task ButtplugProviderFallsBackToSpecV3ForIntifaceV2ServersAndHandlesOutputsInputsAndStop()
    {
        var seenMessages = new ConcurrentQueue<string>();
        await using var server = new LoopbackWebSocketServer(async (ws, ct) =>
        {
            var firstText = await ReadTextAsync(ws, ct);
            if (firstText == null) return;
            seenMessages.Enqueue(firstText);

            using var firstDoc = JsonDocument.Parse(firstText);
            var firstObj = firstDoc.RootElement[0];
            var req = firstObj.GetProperty("RequestServerInfo");
            var reqId = req.GetProperty("Id").GetUInt32();

            // Simulate Intiface Central v2.6.x (Spec v3): reject v4 RequestServerInfo lacking MessageVersion.
            if (!req.TryGetProperty("MessageVersion", out _))
            {
                await SendTextAsync(ws,
                    $"[{{\"Error\":{{\"Id\":{reqId},\"ErrorMessage\":\"Server does not support protocol v4\",\"ErrorCode\":2}}}}]",
                    ct);
                return;
            }

            // Spec v3 handshake succeeded.
            await SendTextAsync(ws,
                $"[{{\"ServerInfo\":{{\"Id\":{reqId},\"ServerName\":\"Intiface v2 Test\",\"MessageVersion\":3,\"MaxPingTime\":0}}}}]",
                ct);

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msgText = await ReadTextAsync(ws, ct);
                if (msgText == null) break;
                seenMessages.Enqueue(msgText);

                using var doc = JsonDocument.Parse(msgText);
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    foreach (var prop in entry.EnumerateObject())
                    {
                        var id = prop.Value.GetProperty("Id").GetUInt32();
                        switch (prop.Name)
                        {
                            case "RequestDeviceList":
                                await SendTextAsync(ws,
                                    $"[{{\"DeviceList\":{{\"Id\":{id},\"Devices\":[{{\"DeviceName\":\"Lovense Nora\",\"DeviceDisplayName\":\"Desk Nora\",\"DeviceIndex\":0,\"DeviceMessageTimingGap\":100,\"DeviceMessages\":{{\"ScalarCmd\":[{{\"StepCount\":20,\"ActuatorType\":\"Vibrate\",\"FeatureDescriptor\":\"Vibe\"}}],\"RotateCmd\":[{{\"StepCount\":20,\"FeatureDescriptor\":\"Rotate\"}}],\"LinearCmd\":[{{\"StepCount\":100,\"FeatureDescriptor\":\"Stroke\"}}],\"SensorReadCmd\":[{{\"SensorType\":\"Battery\",\"SensorRange\":[[0,100]]}}],\"SensorSubscribeCmd\":[{{\"SensorType\":\"Button\",\"SensorRange\":[[0,1]]}}],\"StopDeviceCmd\":{{}}}}}}]}}}}]",
                                    ct);
                                break;
                            case "StartScanning":
                            case "ScalarCmd":
                            case "RotateCmd":
                            case "LinearCmd":
                            case "StopAllDevices":
                            case "StopDeviceCmd":
                                await SendTextAsync(ws, $"[{{\"Ok\":{{\"Id\":{id}}}}}]", ct);
                                break;
                            case "SensorReadCmd":
                                await SendTextAsync(ws,
                                    $"[{{\"SensorReading\":{{\"Id\":{id},\"DeviceIndex\":0,\"SensorIndex\":0,\"SensorType\":\"Battery\",\"Data\":[77]}}}}]",
                                    ct);
                                break;
                            case "SensorSubscribeCmd":
                                await SendTextAsync(ws, $"[{{\"Ok\":{{\"Id\":{id}}}}}]", ct);
                                // Emit a live toy button press right after subscribe.
                                await SendTextAsync(ws,
                                    "[{\"SensorReading\":{\"Id\":0,\"DeviceIndex\":0,\"SensorIndex\":0,\"SensorType\":\"Button\",\"Data\":[1]}}]",
                                    ct);
                                break;
                        }
                    }
                }
            }
        });

        using var provider = new ButtplugProviderV2();
        provider.SetUrl($"ws://localhost:{server.Port}");

        var buttonPressed = new TaskCompletionSource<HapticToyEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.ToyEvent += (_, ev) =>
        {
            if (ev.Kind == ToyEventKind.ButtonDown) buttonPressed.TrySetResult(ev);
        };

        Assert.True(await provider.ConnectAsync(CancellationToken.None));
        Assert.True(provider.IsConnected);

        var device = Assert.Single(provider.Devices);
        Assert.Equal("Lovense Nora", device.Name);
        Assert.Equal("Desk Nora", device.Nickname);
        Assert.Contains(device.Actuators, a => a.Type == ActuatorType.Vibrate && a.Steps == 20);
        Assert.Contains(device.Actuators, a => a.Type == ActuatorType.Rotate && a.Steps == 20);
        Assert.Contains(device.Actuators, a => a.Type == ActuatorType.Position && a.Steps == 100);

        // Battery read and button subscribe run asynchronously on connect.
        var batteryDeadline = DateTime.UtcNow.AddSeconds(5);
        while (provider.Devices[0].BatteryPercent != 77 && DateTime.UtcNow < batteryDeadline)
            await Task.Delay(25);
        Assert.Equal(77, provider.Devices[0].BatteryPercent);

        var btn = await buttonPressed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("buttplug:Desk Nora", btn.DeviceKey);

        // Drive all three actuator types; unchanged second write is suppressed.
        await provider.SetOutputsAsync(device.Id, new[]
        {
            new ActuatorOutput(ActuatorType.Vibrate, 0, 0.5),
            new ActuatorOutput(ActuatorType.Rotate, 0, 0.25),
            new ActuatorOutput(ActuatorType.Position, 0, 0.8),
        }, CancellationToken.None);

        var countAfterFirst = seenMessages.Count;
        await provider.SetOutputsAsync(device.Id, new[]
        {
            new ActuatorOutput(ActuatorType.Vibrate, 0, 0.5),
        }, CancellationToken.None);
        Assert.Equal(countAfterFirst, seenMessages.Count);

        Assert.Contains(seenMessages, m => m.Contains("\"ScalarCmd\"") && m.Contains("\"Vibrate\""));
        Assert.Contains(seenMessages, m => m.Contains("\"RotateCmd\""));
        Assert.Contains(seenMessages, m => m.Contains("\"LinearCmd\""));

        Assert.True(await provider.PingAsync());

        await provider.StopAllAsync();
        Assert.Contains(seenMessages, m => m.Contains("\"StopAllDevices\""));

        await provider.DisconnectAsync();
        Assert.False(provider.IsConnected);
        Assert.Empty(provider.Devices);
    }

    [Fact]
    public async Task ButtplugProviderV4ReadsBatteryOnAlreadyConnectedDevicesAndHandlesOutputsAndStop()
    {
        var seenMessages = new ConcurrentQueue<string>();
        await using var server = new LoopbackWebSocketServer(async (ws, ct) =>
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msgText = await ReadTextAsync(ws, ct);
                if (msgText == null) break;
                seenMessages.Enqueue(msgText);

                using var doc = JsonDocument.Parse(msgText);
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    foreach (var prop in entry.EnumerateObject())
                    {
                        var id = prop.Value.GetProperty("Id").GetUInt32();
                        switch (prop.Name)
                        {
                            case "RequestServerInfo":
                                await SendTextAsync(ws,
                                    $"[{{\"ServerInfo\":{{\"Id\":{id},\"ServerName\":\"Intiface v3 Test\",\"ProtocolVersionMajor\":4,\"ProtocolVersionMinor\":0,\"MaxPingTime\":0}}}}]",
                                    ct);
                                break;
                            case "RequestDeviceList":
                                await SendTextAsync(ws,
                                    $"[{{\"DeviceList\":{{\"Id\":{id},\"Devices\":{{\"0\":{{\"DeviceName\":\"Lush 3\",\"DeviceDisplayName\":\"\",\"DeviceIndex\":0,\"DeviceMessageTimingGap\":100,\"DeviceFeatures\":{{\"0\":{{\"FeatureIndex\":0,\"FeatureDescription\":\"Vibe\",\"Output\":{{\"Vibrate\":{{\"Value\":[0,20]}}}}}},\"1\":{{\"FeatureIndex\":1,\"FeatureDescription\":\"Battery\",\"Input\":{{\"Battery\":{{\"Value\":[[0,100]],\"Command\":[\"Read\"]}}}}}}}}}}}}}}}}]",
                                    ct);
                                break;
                            case "InputCmd":
                                await SendTextAsync(ws,
                                    $"[{{\"InputReading\":{{\"Id\":{id},\"DeviceIndex\":0,\"FeatureIndex\":1,\"Reading\":{{\"Battery\":{{\"Value\":84}}}}}}}}]",
                                    ct);
                                break;
                            case "StartScanning":
                            case "OutputCmd":
                            case "StopCmd":
                                await SendTextAsync(ws, $"[{{\"Ok\":{{\"Id\":{id}}}}}]", ct);
                                break;
                        }
                    }
                }
            }
        });

        using var provider = new ButtplugProviderV2();
        provider.SetUrl($"ws://localhost:{server.Port}");

        Assert.True(await provider.ConnectAsync(CancellationToken.None));
        Assert.True(provider.IsConnected);

        var device = Assert.Single(provider.Devices);
        Assert.Equal("Lush 3", device.Name);
        Assert.Contains(device.Actuators, a => a.Type == ActuatorType.Vibrate && a.Steps == 20);

        // Regression test: already-connected devices at handshake time must still have battery read.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (provider.Devices[0].BatteryPercent != 84 && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.Equal(84, provider.Devices[0].BatteryPercent);

        await provider.SetOutputsAsync(device.Id, new[] { new ActuatorOutput(ActuatorType.Vibrate, 0, 0.5) }, CancellationToken.None);
        Assert.Contains(seenMessages, m => m.Contains("\"OutputCmd\""));

        Assert.True(await provider.PingAsync());

        await provider.StopAllAsync();
        Assert.Contains(seenMessages, m => m.Contains("\"StopCmd\""));

        await provider.DisconnectAsync();
        Assert.False(provider.IsConnected);
    }

    [Fact]
    public async Task ButtplugProviderV4HandlesUnexpectedServerDisconnectWithRealButtplugClient()
    {
        var readyToDrop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new LoopbackWebSocketServer(async (ws, ct) =>
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msgText = await ReadTextAsync(ws, ct);
                if (msgText == null) break;

                using var doc = JsonDocument.Parse(msgText);
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    foreach (var prop in entry.EnumerateObject())
                    {
                        var id = prop.Value.GetProperty("Id").GetUInt32();
                        switch (prop.Name)
                        {
                            case "RequestServerInfo":
                                await SendTextAsync(ws,
                                    $"[{{\"ServerInfo\":{{\"Id\":{id},\"ServerName\":\"Intiface v3 Test\",\"ProtocolVersionMajor\":4,\"ProtocolVersionMinor\":0,\"MaxPingTime\":0}}}}]",
                                    ct);
                                break;
                            case "RequestDeviceList":
                                await SendTextAsync(ws,
                                    $"[{{\"DeviceList\":{{\"Id\":{id},\"Devices\":{{\"0\":{{\"DeviceName\":\"Lush 3\",\"DeviceDisplayName\":\"\",\"DeviceIndex\":0,\"DeviceMessageTimingGap\":100,\"DeviceFeatures\":{{\"0\":{{\"FeatureIndex\":0,\"FeatureDescription\":\"Vibe\",\"Output\":{{\"Vibrate\":{{\"Value\":[0,20]}}}}}}}}}}}}}}}}]",
                                    ct);
                                break;
                            case "StartScanning":
                                await SendTextAsync(ws, $"[{{\"Ok\":{{\"Id\":{id}}}}}]", ct);
                                // Wait until test has verified connected state and hooked disconnect events, then drop.
                                await readyToDrop.Task.WaitAsync(ct);
                                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "server shutdown", ct);
                                return;
                        }
                    }
                }
            }
        });

        using var provider = new ButtplugProviderV2();
        provider.SetUrl($"ws://127.0.0.1:{server.Port}");

        Assert.True(await provider.ConnectAsync(CancellationToken.None));
        Assert.True(provider.IsConnected);
        Assert.Single(provider.Devices);

        var devicesCleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errorRaised = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.DevicesChanged += (_, _) =>
        {
            if (provider.Devices.Count == 0) devicesCleared.TrySetResult();
        };
        provider.Error += (_, msg) => errorRaised.TrySetResult(msg);

        readyToDrop.TrySetResult();

        await devicesCleared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var errorMsg = await errorRaised.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("disconnected", errorMsg, StringComparison.OrdinalIgnoreCase);
        Assert.False(provider.IsConnected);
        Assert.Empty(provider.Devices);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.5")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.42")]
    [InlineData("fc00::1")]
    [InlineData("[fd12::1]")]
    [InlineData("fe80::1")]
    [InlineData("[fe80::1%eth0]")]
    public void LovenseLanCertificateValidatorForgivesPartialOrUntrustedChainOnLoopbackAndPrivateLanIpsOnly(string ipLiteral)
    {
        using var validCert = CreateSelfSignedCert("CN=*.lovense.club", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var validChain = new X509Chain();
        validChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        validChain.Build(validCert);

        var nameAndChain = SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors;
        Assert.True(LovenseProviderV2.ValidateLanCertificate(ipLiteral, validCert, validChain, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(LovenseProviderV2.ValidateLanCertificate(ipLiteral, validCert, validChain, nameAndChain));
    }

    [Theory]
    [InlineData("192-168-1-42.lovense.club")]
    [InlineData("sub.lovense.club")]
    [InlineData("localhost")]
    [InlineData("127.evil.com")]
    [InlineData("example.com")]
    [InlineData("172.15.255.1")]
    [InlineData("172.32.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("2001:db8::1")]
    public void LovenseLanCertificateValidatorStrictlyRejectsUntrustedOrPartialChainsOnLovenseClubHostnamesAndPublicIps(string host)
    {
        using var validCert = CreateSelfSignedCert("CN=*.lovense.club", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var validChain = new X509Chain();
        validChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        validChain.Build(validCert);

        var nameAndChain = SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors;
        Assert.False(LovenseProviderV2.ValidateLanCertificate(host, validCert, validChain, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(LovenseProviderV2.ValidateLanCertificate(host, validCert, validChain, nameAndChain));
        Assert.True(LovenseProviderV2.ValidateLanCertificate(host, validCert, validChain, SslPolicyErrors.None));
    }

    [Fact]
    public void LovenseLanCertificateValidatorRejectsExpiredMissingAndPublicNameMismatch()
    {
        using var validCert = CreateSelfSignedCert("CN=*.lovense.club", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var expiredCert = CreateSelfSignedCert("CN=*.lovense.club", DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));

        using var validChain = new X509Chain();
        validChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        validChain.Build(validCert);

        using var expiredChain = new X509Chain();
        expiredChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        expiredChain.Build(expiredCert);

        var nameAndChain = SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors;

        // Expired certificates are still rejected even on LAN/loopback.
        Assert.False(LovenseProviderV2.ValidateLanCertificate("127.0.0.1", expiredCert, expiredChain, nameAndChain));
        Assert.False(LovenseProviderV2.ValidateLanCertificate("192.168.1.42", expiredCert, expiredChain, SslPolicyErrors.RemoteCertificateChainErrors));

        // Public hosts never forgive name mismatch or any other TLS error.
        Assert.False(LovenseProviderV2.ValidateLanCertificate("example.com", validCert, validChain, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(LovenseProviderV2.ValidateLanCertificate("8.8.8.8", validCert, validChain, SslPolicyErrors.RemoteCertificateNameMismatch));

        // Missing certificate is always rejected.
        Assert.False(LovenseProviderV2.ValidateLanCertificate("127.0.0.1", null, validChain, SslPolicyErrors.RemoteCertificateNotAvailable));
    }

    [Fact]
    public async Task LovenseProviderAndToyEventsWorkOverLoopbackSelfSignedTlsAndPanicStop()
    {
        using var cert = CreateSelfSignedCert("CN=192-168-1-42.lovense.club", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var commands = new ConcurrentQueue<string>();

        await using var httpsServer = new LoopbackTlsLovenseServer(cert, async (path, body, ws, ct) =>
        {
            if (ws != null)
            {
                // Drain handshake frame(s), then push a toy button-pressed event over wss://127.0.0.1:<port>/v1.
                _ = await ReadTextAsync(ws, ct);
                await SendTextAsync(ws, "{\"eventType\":\"button-pressed\",\"toyId\":\"t1\",\"value\":1}", ct);
                // Keep socket open briefly until client disconnects.
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    var next = await ReadTextAsync(ws, ct);
                    if (next == null) break;
                }
                return null;
            }

            commands.Enqueue(body);
            if (body.Contains("\"GetToys\""))
            {
                return "{\"code\":200,\"type\":\"ok\",\"data\":{\"toys\":{\"t1\":{\"id\":\"t1\",\"name\":\"Lush\",\"nickName\":\"Pink Lush\",\"status\":\"1\",\"battery\":92,\"shortFunctionNames\":[\"v\"]}}}}";
            }
            return "{\"code\":200,\"type\":\"ok\"}";
        });

        using var provider = new LovenseProviderV2
        {
            ConfiguredUrlOverride = $"https://127.0.0.1:{httpsServer.Port}"
        };

        var buttonEvent = new TaskCompletionSource<HapticToyEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.ToyEvent += (_, ev) =>
        {
            if (ev.Kind == ToyEventKind.ButtonPressed) buttonEvent.TrySetResult(ev);
        };

        Assert.True(await provider.ConnectAsync(CancellationToken.None));
        Assert.True(provider.IsConnected);

        var toy = Assert.Single(provider.Devices);
        Assert.Equal("Lush", toy.Name);
        Assert.Equal("Pink Lush", toy.Nickname);
        Assert.Equal(92, toy.BatteryPercent);

        // Two-way WSS Toy Events must succeed over the same self-signed TLS cert.
        var pressed = await buttonEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("lovense:t1", pressed.DeviceKey);

        // Drive output and verify Function command + StopAll command hit the HTTPS server.
        await provider.SetOutputsAsync("t1", new[] { new ActuatorOutput(ActuatorType.Vibrate, 0, 0.5) }, CancellationToken.None);
        Assert.Contains(commands, c => c.Contains("\"Function\"") && c.Contains("Vibrate:10"));

        await provider.StopAllAsync();
        Assert.Contains(commands, c => c.Contains("\"Stop\""));

        await provider.DisconnectAsync();
        Assert.False(provider.IsConnected);
    }

    // ------------------------------------------------------------------ test servers & helpers

    private static X509Certificate2 CreateSelfSignedCert(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        using var ephemeral = req.CreateSelfSigned(notBefore, notAfter);
        // Round-trip through PKCS#12 so Windows SChannel and Linux OpenSSL both have an exportable server private key.
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    private static async Task<string?> ReadTextAsync(WebSocket ws, CancellationToken ct)
    {
        var buf = new byte[4096];
        using var ms = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            WebSocketReceiveResult res;
            try { res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct); }
            catch { return null; }
            if (res.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage) return Encoding.UTF8.GetString(ms.ToArray());
        }
        return null;
    }

    private static Task SendTextAsync(WebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    private sealed class LoopbackWebSocketServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public LoopbackWebSocketServer(Func<WebSocket, CancellationToken, Task> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _acceptTask = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                    catch { break; }

                    _ = Task.Run(async () =>
                    {
                        using (client)
                        using (var stream = client.GetStream())
                        {
                            try
                            {
                                var key = await ReadHttpUpgradeKeyAsync(stream, _cts.Token);
                                if (key == null) return;
                                await WriteWebSocketUpgradeResponseAsync(stream, key, _cts.Token);
                                using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(15));
                                await handler(ws, _cts.Token);
                            }
                            catch { }
                        }
                    });
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { await Task.WhenAny(_acceptTask, Task.Delay(1000)); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class LoopbackTlsLovenseServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptTask;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public LoopbackTlsLovenseServer(X509Certificate2 cert, Func<string, string, WebSocket?, CancellationToken, Task<string?>> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _acceptTask = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                    catch { break; }

                    _ = Task.Run(async () =>
                    {
                        using (client)
                        using (var ssl = new SslStream(client.GetStream(), false))
                        {
                            try
                            {
                                await ssl.AuthenticateAsServerAsync(cert, clientCertificateRequired: false, checkCertificateRevocation: false);
                                var (path, headers, body) = await ReadHttpRequestAsync(ssl, _cts.Token);
                                if (path == null) return;

                                if (headers.TryGetValue("sec-websocket-key", out var wsKey))
                                {
                                    await WriteWebSocketUpgradeResponseAsync(ssl, wsKey, _cts.Token);
                                    using var ws = WebSocket.CreateFromStream(ssl, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(15));
                                    await handler(path, "", ws, _cts.Token);
                                    return;
                                }

                                var respBody = await handler(path, body, null, _cts.Token) ?? "{}";
                                var bodyBytes = Encoding.UTF8.GetBytes(respBody);
                                var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                                var headerBytes = Encoding.ASCII.GetBytes(header);
                                await ssl.WriteAsync(headerBytes, _cts.Token);
                                await ssl.WriteAsync(bodyBytes, _cts.Token);
                                await ssl.FlushAsync(_cts.Token);
                            }
                            catch { }
                        }
                    });
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { await Task.WhenAny(_acceptTask, Task.Delay(1000)); } catch { }
            _cts.Dispose();
        }
    }

    private static async Task<string?> ReadHttpUpgradeKeyAsync(Stream stream, CancellationToken ct)
    {
        var (_, headers, _) = await ReadHttpRequestAsync(stream, ct);
        return headers.TryGetValue("sec-websocket-key", out var key) ? key : null;
    }

    private static async Task<(string? Path, Dictionary<string, string> Headers, string Body)> ReadHttpRequestAsync(Stream stream, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buf = new List<byte>(1024);
        var one = new byte[1];
        while (buf.Count < 16384)
        {
            var n = await stream.ReadAsync(one, ct);
            if (n == 0) return (null, headers, "");
            buf.Add(one[0]);
            var len = buf.Count;
            if (len >= 4 && buf[len - 4] == '\r' && buf[len - 3] == '\n' && buf[len - 2] == '\r' && buf[len - 1] == '\n')
                break;
        }

        var headerText = Encoding.ASCII.GetString(buf.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return (null, headers, "");

        var parts = lines[0].Split(' ');
        var path = parts.Length >= 2 ? parts[1] : "/";
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
        }

        var body = "";
        if (headers.TryGetValue("content-length", out var clStr) && int.TryParse(clStr, out var cl) && cl > 0)
        {
            var bodyBytes = new byte[cl];
            var read = 0;
            while (read < cl)
            {
                var n = await stream.ReadAsync(bodyBytes.AsMemory(read, cl - read), ct);
                if (n == 0) break;
                read += n;
            }
            body = Encoding.UTF8.GetString(bodyBytes, 0, read);
        }

        return (path, headers, body);
    }

    private static async Task WriteWebSocketUpgradeResponseAsync(Stream stream, string secWebSocketKey, CancellationToken ct)
    {
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(secWebSocketKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var resp = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), ct);
        await stream.FlushAsync(ct);
    }
}
