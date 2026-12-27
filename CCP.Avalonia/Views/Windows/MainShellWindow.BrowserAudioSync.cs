// WPF MainWindow.Browser.cs:145-159, 1176-1192, 1242-1439.
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Audio;
using ConditioningControlPanel.Services.Browser;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Logging;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private WebHost? _audioSyncHost;
    private HapticService? _audioSyncHaptics;
    private AudioSyncSettings? _audioSyncSettings;
    private SettingsService? _audioSyncSettingsService;
    private BrowserAudioSyncService? _audioSyncService;
    private readonly object _audioSyncGate = new();
    private int _audioSyncGeneration;
    private bool _audioSyncArmed;
    // Per-navigation secret the injected script attaches to every message (see BrowserAudioSyncScript.KeyPlaceholder).
    internal string AudioSyncKey { get; private set; } = NewAudioSyncKey();
    private static string NewAudioSyncKey() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    // The tests drive the same transport without a physical device or decoder.
    internal Func<bool>? AudioSyncConnectedOverride;
    internal Func<string, TimeSpan?, Task>? AudioSyncDetectOverride;
    internal Action<double, bool>? AudioSyncStateOverride;
    internal Action<double>? AudioSyncSeekOverride;
    internal Action? AudioSyncEndedOverride;
    private bool AudioSyncConnected => AudioSyncConnectedOverride?.Invoke() ?? _audioSyncHaptics?.IsConnected == true;

    private void InitializeBrowserAudioSync()
    {
        _audioSyncHost = BrowserView;
        if (_audioSyncHost == null) return;
        _audioSyncHaptics = CoreHaptics.Service;
        _audioSyncSettingsService = CoreSettings.Service;
        _audioSyncService = Platform.AudioSyncHost.Service;
        _audioSyncHost.NavigationBeginning += AudioSyncNavigationBeginning;
        _audioSyncHost.NavigationFinished += AudioSyncNavigationFinished;
        _audioSyncHost.WebMessage += AudioSyncMessage;
        _audioSyncHost.BrowserProcessFailed += StopBrowserAudioSync;
        if (_audioSyncHaptics != null) _audioSyncHaptics.ConnectionChanged += AudioSyncConnectionChanged;
        HookAudioSyncSettings();
        // Reset and cloud restore replace Current; WPF reads the setting fresh (MainWindow/MainWindow.Browser.cs:148, :1428).
        if (_audioSyncSettingsService != null) _audioSyncSettingsService.CurrentReplaced += AudioSyncSettingsReplaced;
        if (_audioSyncService != null)
        {
            _audioSyncService.ProcessingProgress += AudioSyncProgress;
            _audioSyncService.ChunkLoadingRequired += AudioSyncChunkLoading;
            _audioSyncService.ChunkLoadingCompleted += AudioSyncChunkLoaded;
        }
    }

    private static bool IsAudioSyncPage(Uri? url) => url is { IsAbsoluteUri: true } &&
        (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) &&
        (url.Host.Equals("hypnotube.com", StringComparison.OrdinalIgnoreCase) ||
         url.Host.EndsWith(".hypnotube.com", StringComparison.OrdinalIgnoreCase));

    private bool AudioSyncEligible => CoreSettings.Current.Haptics.AudioSync.Enabled && AudioSyncConnected;
    private void AudioSyncNavigationBeginning() => StopBrowserAudioSync();
    private void AudioSyncNavigationFinished(Uri url, bool success)
    {
        AudioSyncKey = NewAudioSyncKey();
        if (success && IsAudioSyncPage(url) && AudioSyncEligible) _ = ArmBrowserAudioSyncAsync(false);
    }
    internal void AudioSyncConnectionChanged(object? sender, bool connected) => Dispatcher.UIThread.Post(() =>
    {
        if (connected && AudioSyncEligible) _ = ArmBrowserAudioSyncAsync(true);
        else if (!connected) StopBrowserAudioSync();
    });
    private void HookAudioSyncSettings()
    {
        if (_audioSyncSettings != null) _audioSyncSettings.PropertyChanged -= AudioSyncSettingsChanged;
        _audioSyncSettings = CoreSettings.Current.Haptics.AudioSync;
        _audioSyncSettings.PropertyChanged += AudioSyncSettingsChanged;
    }
    private void AudioSyncSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AudioSyncSettings.Enabled)) Dispatcher.UIThread.Post(SyncAudioSyncEnabled);
    }
    private void AudioSyncSettingsReplaced() => Dispatcher.UIThread.Post(() =>
    {
        if (_audioSyncHost == null) return;
        HookAudioSyncSettings();
        SyncAudioSyncEnabled();
    });
    // Switching the setting off stops the sync now (a stop this head keeps). Switching it on arms nothing on the open
    // page: WPF reads the setting only on a navigation (MainWindow.Browser.cs:148) and on a device connecting (:1464).
    private void SyncAudioSyncEnabled()
    {
        if (!AudioSyncEligible) StopBrowserAudioSync();
    }

    internal async Task ArmBrowserAudioSyncAsync(bool rearm)
    {
        var host = _audioSyncHost;
        if (host == null || host.ActiveNavigation != null || !IsAudioSyncPage(host.CurrentUrl) || !AudioSyncEligible) return;
        int generation;
        lock (_audioSyncGate) { generation = ++_audioSyncGeneration; _audioSyncArmed = true; }
        // Avalonia's native adapter supplies invokeCSharpAction, which Core's script uses.
        // Guard at execution time as a navigation may have overtaken this call.
        await host.InvokeScriptAsync("if (location.hostname === 'hypnotube.com' || location.hostname.endsWith('.hypnotube.com')) {" + BrowserAudioSyncScript.Source.Replace(BrowserAudioSyncScript.KeyPlaceholder, AudioSyncKey) + "}");
        if (generation != _audioSyncGeneration || !_audioSyncArmed)
        {
            if (!_audioSyncArmed) await host.InvokeScriptAsync("window.__hapticCancel?.();");
            return;
        }
        if (rearm) await host.InvokeScriptAsync("window.__hapticRearm?.();");
    }

    internal void StopBrowserAudioSync()
    {
        lock (_audioSyncGate)
        {
            ++_audioSyncGeneration;
            if (!_audioSyncArmed) return;
            _audioSyncArmed = false;
            _audioSyncService?.StopSync();
        }
        if (_audioSyncHost != null) _ = _audioSyncHost.InvokeScriptAsync("window.__hapticCancel?.();");
    }

    internal void AudioSyncMessage(string body)
    {
        var host = _audioSyncHost;
        if (!_audioSyncArmed || host == null || host.ActiveNavigation != null || !IsAudioSyncPage(host.CurrentUrl)) return;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
            var kind = type.GetString()!;
            if (!kind.StartsWith("audioSync", StringComparison.Ordinal)) return;
            // WebKit gives every frame the carrier; only the script we injected into the main frame holds the key.
            if (!root.TryGetProperty("k", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() != AudioSyncKey) return;
            // WPF MainWindow.Browser.cs:1202-1211 (43285ea8ff): only https pages of the sync sites may send.
            // shortcut: the WebView carrier gives no frame identity, so the top page stands in for WPF's e.Source.
            if (!AudioSyncUrlRules.IsAllowedSender(host.CurrentUrl?.AbsoluteUri))
            {
                Serilog.Log.Warning("AudioSync: Ignored message from {Host}", UrlLog.Host(host.CurrentUrl?.AbsoluteUri));
                if (kind == "audioSyncVideoDetected")
                    _ = host.InvokeScriptAsync("if (!window.__hapticCancelled) window.__hapticSignalReady?.();");
                return;
            }
            switch (kind)
            {
                case "audioSyncVideoDetected":
                    if (!AudioSyncEligible) { StopBrowserAudioSync(); return; }
                    if (!root.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(url.GetString()))
                    { _ = host.InvokeScriptAsync("if (!window.__hapticCancelled) window.__hapticSignalReady?.();"); return; }
                    TimeSpan? duration = null;
                    if (root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds > 0 && seconds <= 86400)
                        duration = TimeSpan.FromSeconds(seconds);
                    int? mediaId = root.TryGetProperty("mediaId", out var id) && id.ValueKind == JsonValueKind.Number &&
                        id.TryGetInt32(out var n) && n > 0 ? n : null;
                    _ = ProcessAudioSyncVideoAsync(url.GetString()!, duration, mediaId);
                    break;
                case "audioSyncState":
                    if (TryAudioSyncTime(root, out var time))
                    {
                        var paused = root.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
                        if (AudioSyncStateOverride != null) AudioSyncStateOverride(time, paused);
                        else _audioSyncService?.OnPlaybackStateUpdate(time, paused);
                    }
                    break;
                case "audioSyncSeek":
                    if (TryAudioSyncTime(root, out var seek))
                    {
                        if (AudioSyncSeekOverride != null) AudioSyncSeekOverride(seek);
                        else QueueAudioSyncSeek(seek);
                    }
                    break;
                case "audioSyncPlayFailed":
                    // The haptics are ready and the browser refused to play: without this line a report only says "no video".
                    Serilog.Log.Warning("AudioSync: the page's video did not start ({Reason})",
                        root.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String
                            ? new string((why.GetString() ?? "").Where(char.IsLetter).Take(40).ToArray()) : "unknown");
                    break;
                case "audioSyncEnded":
                    lock (_audioSyncGate)
                    {
                        ++_audioSyncGeneration;
                        if (AudioSyncEndedOverride != null) AudioSyncEndedOverride();
                        else _audioSyncService?.StopSync();
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }
    }

    private static bool TryAudioSyncTime(JsonElement root, out double time)
    {
        time = 0;
        return root.TryGetProperty("currentTime", out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out time) && double.IsFinite(time) && time >= 0 && time <= 86400;
    }

    private async Task ProcessAudioSyncVideoAsync(string url, TimeSpan? duration, int? mediaId)
    {
        int generation;
        lock (_audioSyncGate) generation = ++_audioSyncGeneration;
        try
        {
            if (AudioSyncDetectOverride != null) await AudioSyncDetectOverride(url, duration);
            else if (_audioSyncService is { } service)
                await Task.Run(async () =>
                {
                    Task? pending = null;
                    lock (_audioSyncGate)
                        if (_audioSyncArmed && generation == _audioSyncGeneration)
                            pending = service.OnVideoDetectedAsync(url, duration);
                    if (pending != null) await pending.ConfigureAwait(false);
                });
        }
        catch (Exception ex) { Serilog.Log.Debug("Browser audio sync failed: {Error}", ex.Message); }
        if (generation == _audioSyncGeneration && _audioSyncArmed && _audioSyncHost is { } host)
            await host.InvokeScriptAsync($"if (!window.__hapticCancelled) window.__hapticSignalReady?.({mediaId});");
    }

    private void QueueAudioSyncSeek(double time)
    {
        var service = _audioSyncService;
        var generation = _audioSyncGeneration;
        if (service == null) return;
        _ = Task.Run(() =>
        {
            lock (_audioSyncGate)
                if (_audioSyncArmed && generation == _audioSyncGeneration) service.OnVideoSeek(time);
        });
    }

    private void PostAudioSyncScript(string script)
    {
        int generation;
        lock (_audioSyncGate) generation = _audioSyncGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (_audioSyncArmed && generation == _audioSyncGeneration && _audioSyncHost is { } host)
                _ = host.InvokeScriptAsync(script);
        });
    }
    internal void AudioSyncProgress(object? sender, ChunkProgressEventArgs e) =>
        PostAudioSyncScript($"window.__hapticUpdateProgress?.({e.PercentComplete}, {JsonSerializer.Serialize(e.Status)});");
    // WPF BrowserService.cs:1120-1160: a seek into unloaded data pauses the page until the chunk is ready.
    internal void AudioSyncChunkLoading(object? sender, int index) =>
        PostAudioSyncScript("(function(){document.querySelector('video')?.pause();window.__hapticShowOverlay?.('Loading haptic data...');})();");
    internal void AudioSyncChunkLoaded(object? sender, EventArgs e) =>
        PostAudioSyncScript("(function(){window.__hapticHideOverlay?.();document.querySelector('video')?.play();})();");

    private void DisposeBrowserAudioSync()
    {
        StopBrowserAudioSync();
        if (_audioSyncHost != null)
        {
            _audioSyncHost.NavigationBeginning -= AudioSyncNavigationBeginning;
            _audioSyncHost.NavigationFinished -= AudioSyncNavigationFinished;
            _audioSyncHost.WebMessage -= AudioSyncMessage;
            _audioSyncHost.BrowserProcessFailed -= StopBrowserAudioSync;
        }
        if (_audioSyncHaptics != null) _audioSyncHaptics.ConnectionChanged -= AudioSyncConnectionChanged;
        if (_audioSyncSettings != null) _audioSyncSettings.PropertyChanged -= AudioSyncSettingsChanged;
        if (_audioSyncSettingsService != null) _audioSyncSettingsService.CurrentReplaced -= AudioSyncSettingsReplaced;
        if (_audioSyncService != null)
        {
            _audioSyncService.ProcessingProgress -= AudioSyncProgress;
            _audioSyncService.ChunkLoadingRequired -= AudioSyncChunkLoading;
            _audioSyncService.ChunkLoadingCompleted -= AudioSyncChunkLoaded;
        }
        _audioSyncHost = null;
        _audioSyncHaptics = null;
        _audioSyncSettings = null;
        _audioSyncSettingsService = null;
        _audioSyncService = null;
    }
}
