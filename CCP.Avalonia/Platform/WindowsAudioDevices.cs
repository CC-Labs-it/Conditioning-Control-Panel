using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using Serilog;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF AudioService.EnumerateOutputDevices: active WASAPI render endpoints only.</summary>
internal static class WindowsAudioDevices
{
    [SupportedOSPlatform("windows")]
    internal static List<LibVlcAudio.OutputDevice> Enumerate(List<LibVlcAudio.OutputDevice> list)
        => Append(list, ReadActive);

    internal static List<LibVlcAudio.OutputDevice> Append(List<LibVlcAudio.OutputDevice> list,
        Func<IEnumerable<LibVlcAudio.OutputDevice>> read)
    {
        try { foreach (var device in read()) list.Add(device); }
        catch (Exception ex) { Log.Information(ex, "Audio: playback endpoints unavailable"); }
        return list;
    }

    internal static string DisplayName(string? name) => name ?? Loc.Get("audio_device_unnamed");

    [SupportedOSPlatform("windows")]
    private static IEnumerable<LibVlcAudio.OutputDevice> ReadActive()
    {
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                LibVlcAudio.OutputDevice? entry = null;
                try { entry = new(device.ID ?? "", DisplayName(device.FriendlyName)); }
                catch (Exception ex) { Log.Debug(ex, "Audio: unreadable playback endpoint"); }
                if (entry != null) yield return entry;
            }
        }
    }

    /// <summary>WPF AudioService.Playback.cs:466-546 EndpointWatcher: render endpoint churn calls
    /// <paramref name="changed"/>. Registered off the UI thread (MTA), as WPF does; null when it cannot register.</summary>
    [SupportedOSPlatform("windows")]
    internal static IDisposable? WatchEndpoints(Action<string> changed)
    {
        try { return Task.Run(() => new EndpointWatch(changed)).GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Debug("Audio: endpoint watcher not registered ({Error})", ex.Message); return null; }
    }

    [SupportedOSPlatform("windows")]
    private sealed class EndpointWatch : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient, IDisposable
    {
        private readonly MMDeviceEnumerator _enumerator = new();
        private readonly Action<string> _changed;
        public EndpointWatch(Action<string> changed) { _changed = changed; _enumerator.RegisterEndpointNotificationCallback(this); }
        // COM callback threads: cheap, never throw.
        private void Raise(string reason) { try { _changed(reason); } catch (Exception ex) { Log.Debug(ex, "Audio: endpoint callback"); } }
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Raise("device state");
        public void OnDeviceAdded(string pwstrDeviceId) => Raise("device added");
        public void OnDeviceRemoved(string deviceId) => Raise("device removed");
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { if (flow == DataFlow.Render) Raise("default render device"); }
        public void OnPropertyValueChanged(string pwstrDeviceId, NAudio.CoreAudioApi.PropertyKey key) { }
        public void Dispose()
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch (Exception ex) { Log.Debug(ex, "Audio: endpoint watcher unregister"); }
            _enumerator.Dispose();
        }
    }
}
