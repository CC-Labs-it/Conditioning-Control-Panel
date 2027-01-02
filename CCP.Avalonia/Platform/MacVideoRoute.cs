using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using LibVLCSharp.Shared;
using Device = ConditioningControlPanel.Avalonia.Platform.LibVlcAudio.OutputDevice;

namespace ConditioningControlPanel.Avalonia.Platform;

// Video players are owned and retired on the UI thread. Only the shared engine's
// device list crosses the worker boundary. No decoder or window is held by discovery.
internal sealed class MacVideoRoute
{
    private readonly Device _wanted;
    private readonly Task<Device?> _choice;
    private bool _attempted;

    internal static MacVideoRoute? Prepare()
    {
        if (!OperatingSystem.IsMacOS() || !MacOutputDevices.Eligible) return null;
        var wanted = Current();
        if (!MacOutputDevices.IsMacId(wanted.Id) || string.IsNullOrEmpty(wanted.Name)) return null;
        return new MacVideoRoute(wanted, () => LibVlcAudio.EnumerateOutputDevices());
    }

    private static Device Current()
    {
        var settings = CoreSettings.Current;
        return new Device(settings.AudioOutputDeviceId ?? "", settings.AudioOutputDeviceName ?? "");
    }

    internal MacVideoRoute(Device wanted, Func<IReadOnlyList<Device>> list)
    {
        _wanted = wanted;
        _choice = Task.Run(() =>
        {
            try { return MacOutputDevices.Selection(list(), wanted.Id, wanted.Name); }
            catch { return null; }
        });
    }

    internal void OnPlaying(MediaPlayer player, Func<bool> current, Action ready) =>
        _ = FinishAsync(current, Current, native => player.SetOutputDevice(native), ready);

    internal async Task FinishAsync(Func<bool> current, Func<Device> settings, Action<string> select, Action ready)
    {
        Device? choice;
        try { choice = await _choice.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch { choice = null; }
        // The lifetime check and selection share one turn with teardown. Leave
        // volume to the existing owner, including a mute that arrived during lookup.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!current()) return;
            if (!_attempted)
            {
                _attempted = true;
                try
                {
                    if (choice == _wanted && settings() == _wanted)
                        select(MacOutputDevices.NativeId(_wanted.Id));
                }
                catch { } // Leave the existing device in place, without logging its name.
            }
            if (current()) ready();
        });
    }
}
