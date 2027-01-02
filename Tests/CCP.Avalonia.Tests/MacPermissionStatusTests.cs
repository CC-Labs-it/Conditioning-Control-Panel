using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacPermissionStatusTests
{
    [Fact]
    public void UnsupportedHostsSandboxesAndAutomationNeverProbeOrLaunch()
    {
        int calls = 0;
        long Probe(MacAccess _) { calls++; return 3; }
        bool Launch(string _) { calls++; return true; }
        void Blocked(Func<bool> enabled)
        {
            foreach (var access in Enum.GetValues<MacAccess>())
            {
                var expected = access == MacAccess.Bluetooth ? MacGrant.Companion : MacGrant.Unknown;
                Assert.Equal(expected, MacPermissionStatus.Read(access, enabled, Probe));
                Assert.False(MacPermissionStatus.OpenSettings(access, enabled, Launch));
            }
        }

        Blocked(() => MacPermissionStatus.Allowed(false, false, _ => null));
        Blocked(() => MacPermissionStatus.Allowed(true, true, _ => null));
        foreach (var key in new[] { "CCP_USERDATA_DIR", "CI", "GITHUB_ACTIONS" })
            Blocked(() => MacPermissionStatus.Allowed(true, false, name => name == key ? "" : null));
        Blocked(() => throw new PlatformNotSupportedException());
        Assert.Equal(0, calls);
        Assert.True(MacPermissionStatus.Allowed(true, false, _ => null));
    }

    [Fact]
    public void NegativePreflightIsInconclusive()
    {
        foreach (var access in new[] { MacAccess.InputMonitoring, MacAccess.ScreenCapture })
        {
            MacGrant Read(long raw) => MacPermissionStatus.Read(access, () => true, _ => raw);
            Assert.Equal(MacGrant.Granted, Read(1));
            Assert.Equal(MacGrant.Unknown, Read(0));
            Assert.Equal(MacGrant.Unknown, Read(3));
            Assert.Equal(MacGrant.Unknown, Read(-1));
        }
    }

    [Fact]
    public void MediaAuthorizationPreservesAllFourStatesAndRejectsFutureValues()
    {
        foreach (var access in new[] { MacAccess.Camera, MacAccess.Microphone })
        {
            var queries = new List<MacAccess>();
            MacGrant Read(long raw) => MacPermissionStatus.Read(access, () => true, target =>
            {
                queries.Add(target);
                return raw;
            });
            Assert.Equal(MacGrant.NotDetermined, Read(0));
            Assert.Equal(MacGrant.Restricted, Read(1));
            Assert.Equal(MacGrant.Denied, Read(2));
            Assert.Equal(MacGrant.Granted, Read(3));
            Assert.Equal(MacGrant.Unknown, Read(4));
            Assert.Equal(MacGrant.Unknown, Read(-1));
            Assert.All(queries, item => Assert.Equal(access, item));
        }
    }

    [Fact]
    public void CompanionAndLocalNetworkMakeNoNativeQueries()
    {
        var queried = new List<MacAccess>();
        MacGrant Read(MacAccess access) =>
            MacPermissionStatus.Read(access, () => true, target => { queried.Add(target); return 1; });

        Assert.Equal(MacGrant.Companion, Read(MacAccess.Bluetooth));
        Assert.Equal(MacGrant.Unknown, Read(MacAccess.LocalNetwork));
        Assert.Equal(MacGrant.Unknown, Read((MacAccess)999));
        Assert.Empty(queried);
    }

    [Fact]
    public void OnlyTheFiveFixedSettingsTargetsAreAccepted()
    {
        var targets = new List<string>();
        bool Open(MacAccess access) => MacPermissionStatus.OpenSettings(access, () => true, target =>
        {
            targets.Add(target);
            return true;
        });

        Assert.True(Open(MacAccess.InputMonitoring));
        Assert.True(Open(MacAccess.ScreenCapture));
        Assert.True(Open(MacAccess.Microphone));
        Assert.True(Open(MacAccess.Camera));
        Assert.True(Open(MacAccess.LocalNetwork));
        Assert.False(Open(MacAccess.Bluetooth));
        Assert.False(Open((MacAccess)999));
        const string prefix = "x-apple.systempreferences:com.apple.preference.security?Privacy_";
        Assert.Equal(new[]
        {
            prefix + "ListenEvent", prefix + "ScreenCapture", prefix + "Microphone",
            prefix + "Camera", prefix + "LocalNetwork"
        }, targets);
    }

    [Fact]
    public void MissingApiAndFailedLaunchAreNeverReportedAsSuccess()
    {
        Assert.Equal(MacGrant.Unknown,
            MacPermissionStatus.Read(MacAccess.ScreenCapture, () => true, _ => throw new EntryPointNotFoundException()));
        Assert.Equal(MacGrant.Unknown,
            MacPermissionStatus.Read(MacAccess.Microphone, () => true, _ => throw new DllNotFoundException()));
        Assert.False(MacPermissionStatus.OpenSettings(MacAccess.Camera, () => true, _ => false));
        Assert.False(MacPermissionStatus.OpenSettings(MacAccess.Camera, () => true, _ => throw new InvalidOperationException()));
    }
}
