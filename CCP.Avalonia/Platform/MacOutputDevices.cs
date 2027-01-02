using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using LibVLCSharp.Shared;
using Device = ConditioningControlPanel.Avalonia.Platform.LibVlcAudio.OutputDevice;

namespace ConditioningControlPanel.Avalonia.Platform;

// AUHAL's identifiers belong to the player's output module. Never select by
// display name or pass an identifier saved by a different backend to LibVLC.
internal sealed class MacOutputDevices
{
    private const string Prefix = "mac-auhal:";
    internal static readonly MacOutputDevices Shared = new();
    private Action<IReadOnlyList<Device>>? _awaitingList;

    internal static bool IsMacId(string? id) => id?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    internal static bool UsesAuHal(IEnumerable<string> options)
    {
        bool found = false;
        foreach (var option in options)
        {
            if (option == "--no-audio") return false;
            if (!option.StartsWith("--aout", StringComparison.Ordinal)) continue;
            if (found || option != "--aout=auhal") return false;
            found = true;
        }
        return found;
    }

    internal static string NativeId(string id) => id[Prefix.Length..];

    private static bool CanQuery() => !Dispatcher.UIThread.CheckAccess() && Eligible;

    internal static bool Eligible =>
        OperatingSystem.IsMacOSVersionAtLeast(15) && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        !SandboxNet.Active && Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("CI") is null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null &&
        UsesAuHal(LibVlcAudio.SharedOptions);

    // Query the existing engine's output module from the Settings refresh worker.
    // The device picker must never allocate or start a player.
    internal static List<Device> Enumerate(List<Device> list, LibVLC? engine)
    {
        if (engine == null || !CanQuery()) return list;
        return Append(list, () => engine.AudioOutputDevices("auhal")
            .Select(d => new Device(d.DeviceIdentifier ?? "", d.Description ?? "")));
    }

    private static Device[] Read(MediaPlayer player) => player.AudioOutputDeviceEnum
        .Select(d => new Device(d.DeviceIdentifier ?? "", d.Description ?? "")).ToArray();

    internal static List<Device> Append(List<Device> list, Func<IEnumerable<Device>> read)
    {
        try { list.AddRange(Choices(read())); }
        catch { } // Keep system default. Native errors can contain private device names.
        return list;
    }

    // Reject ambiguous rows, including duplicate labels the picker could not distinguish.
    private static Device[] Choices(IEnumerable<Device> devices)
    {
        static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
        var rows = devices.Where(d => Valid(d.Id) && Valid(d.Name) && d.Id != "0").ToArray();
        return rows.Where(d => rows.Count(r => r.Id == d.Id) == 1 &&
                rows.Count(r => string.Equals(r.Name.Trim(), d.Name.Trim(), StringComparison.OrdinalIgnoreCase)) == 1)
            .Select(d => new Device(Prefix + d.Id, d.Name)).ToArray();
    }

    // A numeric identifier can be reused after a disconnect. Check both fields.
    internal static Device? Selection(IReadOnlyList<Device> devices, string? id, string? name) =>
        devices.FirstOrDefault(d => IsMacId(d.Id) && d.Id == id && d.Name == name)
        ?? devices.FirstOrDefault(d => d.Id.Length == 0);

    // Some modules report no devices until playback. In that case the next
    // ordinary Playing worker may supply the list for the pending refresh.
    internal void OnNextList(Action<IReadOnlyList<Device>>? publish) =>
        Interlocked.Exchange(ref _awaitingList, publish);

    // A silent voice still has a clock and can be unmuted later. Set zero
    // before Play and again on Playing without waiting on output discovery.
    internal static void ApplyVoiceLevel(bool beforePlay, Func<int> read, Action route, Action<int> write)
    {
        if (read() <= 0)
        {
            write(0);
            return;
        }

        route();
        // A mute may have arrived while AUHAL was listing devices.
        var latest = read();
        if (!beforePlay || latest <= 0) write(Math.Max(0, latest));
    }

    internal void Apply(MediaPlayer player, bool beforePlay)
    {
        try
        {
            if (!CanQuery()) return;
            var settings = CoreSettings.Current;
            var id = settings.AudioOutputDeviceId;
            var name = settings.AudioOutputDeviceName;
            Route(id, name, beforePlay, () => player.OutputDevice, () => Read(player), native =>
            {
                var active = CoreSettings.Current;
                if (active.AudioOutputDeviceId == id && active.AudioOutputDeviceName == name)
                    player.SetOutputDevice(native);
            });
        }
        catch { } // An unavailable route must leave volume, mute and the current output alone.
    }

    internal void Route(string? id, string? name, bool beforePlay, Func<string?> current,
        Func<IEnumerable<Device>> read, Action<string> select)
    {
        var request = beforePlay ? null : Volatile.Read(ref _awaitingList);
        var wanted = IsMacId(id) && !string.IsNullOrEmpty(name) && id != Prefix + current();
        if (!wanted && request == null) return;

        var devices = Choices(read());
        if (devices.Length == 0) return;
        if (request != null && ReferenceEquals(Interlocked.CompareExchange(ref _awaitingList, null, request), request))
            request(devices);
        if (wanted && Selection(devices, id, name) is { } selected)
            select(NativeId(selected.Id));
    }
}
