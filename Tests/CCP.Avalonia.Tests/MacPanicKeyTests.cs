using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

// Exercise only the managed boundary. No test registers a global shortcut or posts input.
public sealed class MacPanicKeyTests
{
    private static readonly DateTime Epoch = DateTime.UnixEpoch;
    private const uint Id = 7;

    private sealed class Fake : MacPanicKey.IRegistration
    {
        public readonly List<string> Calls = new();
        public int InstallCode, RegisterCode;
        public bool ThrowRegister, ThrowUnregister;

        public int Install(uint id, out nint handler)
        {
            Calls.Add($"install {id}");
            handler = InstallCode == 0 ? 11 : 0;
            return InstallCode;
        }
        public int Register(uint id, out nint shortcut)
        {
            Calls.Add($"register {id}");
            if (ThrowRegister) throw new EntryPointNotFoundException();
            shortcut = RegisterCode == 0 ? 22 : 0;
            return RegisterCode;
        }
        public int Unregister(nint shortcut)
        {
            Calls.Add($"unregister {shortcut}");
            if (ThrowUnregister) throw new InvalidOperationException();
            return 0;
        }
        public int Remove(nint handler)
        {
            Calls.Add($"remove {handler}");
            return 0;
        }
    }

    private static MacPanicKey Create(Fake api, List<string> calls) =>
        new(api, Id, () => calls.Add("panic"), () => calls.Add("down"), () => calls.Add("up"));

    private static bool Route(MacPanicKey key, uint kind, int ms = 0) =>
        key.Route(MacPanicKey.Keyboard, kind, MacPanicKey.Signature, Id, Epoch.AddMilliseconds(ms));

    [Fact]
    public void OnlyTheInstalledShortcutCanFire()
    {
        var calls = new List<string>();
        var api = new Fake();
        using var key = Create(api, calls);
        Assert.False(Route(key, MacPanicKey.Pressed));
        Assert.True(key.Connect());
        Assert.False(key.Connect());
        Assert.False(key.Route(0, MacPanicKey.Pressed, MacPanicKey.Signature, Id, Epoch));
        Assert.False(key.Route(MacPanicKey.Keyboard, MacPanicKey.Pressed, 0, Id, Epoch));
        Assert.False(key.Route(MacPanicKey.Keyboard, MacPanicKey.Pressed, MacPanicKey.Signature, Id + 1, Epoch));
        Assert.False(Route(key, 0));
        Assert.True(Route(key, MacPanicKey.Released));
        Assert.Empty(calls);
        key.Dispose();
        Assert.False(Route(key, MacPanicKey.Pressed));
        Assert.False(key.Connect());
        Assert.Equal(new[] { "install 7", "register 7", "unregister 22", "remove 11" }, api.Calls);
        Assert.Empty(calls);
    }

    [Fact]
    public void ARepeatAdvancesOnlyTheHoldAndTwoPressesStillReachTheShell()
    {
        var calls = new List<string>();
        using var key = Create(new Fake(), calls);
        Assert.True(key.Connect());
        Assert.True(Route(key, MacPanicKey.Pressed));
        Assert.True(Route(key, MacPanicKey.Pressed, 50));
        Assert.True(Route(key, MacPanicKey.Released, 70));
        Assert.True(Route(key, MacPanicKey.Released, 85));
        Assert.True(Route(key, MacPanicKey.Pressed, 100));
        Assert.True(Route(key, MacPanicKey.Released, 110));
        Assert.Equal(new[] { "panic", "down", "down", "up", "panic", "down", "up" }, calls);
    }

    [Fact]
    public void MissingReleaseCannotPermanentlySuppressAnotherPress()
    {
        var calls = new List<string>();
        using var key = Create(new Fake(), calls);
        Assert.True(key.Connect());
        Assert.True(Route(key, MacPanicKey.Pressed));
        int gap = (int)LeashHoldToCut.RepeatGap.TotalMilliseconds;
        Assert.True(Route(key, MacPanicKey.Pressed, gap));
        Assert.True(Route(key, MacPanicKey.Pressed, gap * 2 + 1));
        Assert.Equal(new[] { "panic", "down", "down", "up", "panic", "down" }, calls);
    }

    [Fact]
    public void AFailedHandlerDoesNotRegister()
    {
        var api = new Fake { InstallCode = -50 };
        using var key = Create(api, new List<string>());
        Assert.False(key.Connect());
        Assert.False(Route(key, MacPanicKey.Pressed));
        Assert.Equal(new[] { "install 7" }, api.Calls);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ARejectedChordReleasesTheHandler(bool throws)
    {
        var api = new Fake { RegisterCode = -1, ThrowRegister = throws };
        using var key = Create(api, new List<string>());
        Assert.False(key.Connect());
        Assert.False(Route(key, MacPanicKey.Pressed));
        key.Dispose();
        Assert.Equal(new[] { "install 7", "register 7", "remove 11" }, api.Calls);
    }

    [Fact]
    public void ShutdownDetachesEvenIfUnregisterThrows()
    {
        var api = new Fake { ThrowUnregister = true };
        using var key = Create(api, new List<string>());
        Assert.True(key.Connect());
        key.Dispose();
        key.Dispose();
        Assert.False(Route(key, MacPanicKey.Pressed));
        Assert.Equal(new[] { "install 7", "register 7", "unregister 22", "remove 11" }, api.Calls);
    }

    [Fact]
    public void MacFrameworkExportsTheRequiredEvents()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var framework = NativeLibrary.Load(MacPanicKey.Framework);
        try
        {
            foreach (var name in new[] { "GetApplicationEventTarget", "InstallEventHandler", "RegisterEventHotKey",
                         "UnregisterEventHotKey", "RemoveEventHandler", "GetEventClass", "GetEventKind",
                         "GetEventTime", "GetEventParameter" })
                Assert.True(NativeLibrary.TryGetExport(framework, name, out _), name);
        }
        finally { NativeLibrary.Free(framework); }
    }
}
