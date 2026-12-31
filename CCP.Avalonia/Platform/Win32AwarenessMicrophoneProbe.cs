using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using ConditioningControlPanel.Services.Awareness;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF AwarenessProbes.cs:328: cache the capture-session sweep for five seconds.
// Preview bug 37: the awareness poll asks on the UI thread, and a WASAPI sweep there can block for seconds while an
// audio endpoint changes state (SOD's four 3 to 5.6 s stalls each sat beside an endpoint change). The sweep now runs
// off the caller's thread, one at a time, and the caller gets the last finished answer at once.
internal sealed class Win32AwarenessMicrophoneProbe : IMicrophoneProbe
{
    private readonly object _gate = new();
    private readonly Func<bool> _sweep;
    private readonly Action<Action> _run;
    private DateTime _checkedAt = DateTime.MinValue;
    private bool _inUse, _sweeping;

    internal Win32AwarenessMicrophoneProbe() : this(() => OperatingSystem.IsWindows() && Sweep()) { }
    internal Win32AwarenessMicrophoneProbe(Func<bool> sweep) : this(sweep, work => System.Threading.Tasks.Task.Run(work)) { }
    /// <param name="run">Where a sweep runs: the thread pool in the app, inline in tests.</param>
    internal Win32AwarenessMicrophoneProbe(Func<bool> sweep, Action<Action> run) { _sweep = sweep; _run = run; }

    public bool IsInUse(DateTime at)
    {
        lock (_gate)
        {
            // A sweep still running (a wedged endpoint) is never joined by a second one.
            if (_sweeping || (at - _checkedAt).TotalSeconds < 5) return _inUse;
            _checkedAt = at;
            _sweeping = true;
        }
        _run(() =>
        {
            var inUse = false;
            try { inUse = _sweep(); }
            catch (Exception ex) { Serilog.Log.Debug("Awareness microphone probe failed: {Error}", ex.Message); }
            finally { lock (_gate) { _inUse = inUse; _sweeping = false; } }
        });
        lock (_gate) return _inUse;
    }

    [SupportedOSPlatform("windows")]
    private static bool Sweep()
    {
        var owned = new List<object?>();
        try
        {
            var enumerator = new MMDeviceEnumerator();
            owned.Add(enumerator);
            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            owned.Add(endpoints);
            for (int d = 0; d < endpoints.Count; d++)
            {
                try
                {
                    var device = endpoints[d];
                    owned.Add(device);
                    var manager = device.AudioSessionManager;
                    owned.Add(manager);
                    var sessions = manager?.Sessions;
                    if (sessions == null) continue;
                    owned.Add(sessions);
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var session = sessions[i];
                        owned.Add(session);
                        if (session.State == AudioSessionState.AudioSessionStateActive) return true;
                    }
                }
                catch { /* An endpoint may disappear during the sweep. */ }
            }
        }
        catch (Exception ex) { Serilog.Log.Debug("Awareness microphone probe failed: {Error}", ex.Message); }
        finally
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                if (owned[i] is IDisposable disposable)
                    try { disposable.Dispose(); } catch { }
        }
        return false;
    }
}
