using System;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview build 1215: nothing was ducked on Windows. The endpoint watcher keeps NAudio's device
/// enumerator alive, the enumerator is one COM object per process, and the ducker's own class for the same
/// CLSID could then no longer be created, so every sweep threw before it read a session.</summary>
public class WasapiSessionsBesideNAudioTests
{
    [Fact]
    public void SessionsAreStillReadWhileNAudioHoldsTheDeviceEnumerator()
    {
        if (!OperatingSystem.IsWindows()) return;
        NAudio.CoreAudioApi.MMDeviceEnumerator held;
        try { held = new NAudio.CoreAudioApi.MMDeviceEnumerator(); }
        catch { return; } // a machine without the Windows audio stack has nothing to enumerate
        using (held)
        {
            using var scope = WasapiSessions.Collect();
            Assert.NotNull(scope.Sessions);
            // NAudio's enumerator still works after the scope let go of its own objects.
            using var again = WasapiSessions.Collect();
            Assert.NotNull(held.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active));
        }
    }
}
