using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacKeychainTests
{
    private sealed class FakeItems : IMacKeychainItems
    {
        internal readonly Dictionary<(string Service, string Slot), string> Items = new();
        internal int Calls;
        internal int? ReadError, UpdateError, DeleteError;
        internal bool Unavailable, RaceAdd;

        private void Called()
        {
            Calls++;
            if (Unavailable) throw new DllNotFoundException();
        }

        public (int Status, string? Value) Read(string service, string slot)
        {
            Called();
            if (ReadError is int error) return (error, null);
            return Items.TryGetValue((service, slot), out var value) ? (0, value) : (-25300, null);
        }

        public int Update(string service, string slot, string value)
        {
            Called();
            if (UpdateError is int error) return error;
            if (!Items.ContainsKey((service, slot))) return -25300;
            Items[(service, slot)] = value;
            return 0;
        }

        public int Add(string service, string slot, string value)
        {
            Called();
            if (RaceAdd) Items[(service, slot)] = "concurrent";
            return Items.TryAdd((service, slot), value) ? 0 : -25299;
        }

        public int Delete(string service, string slot)
        {
            Called();
            if (DeleteError is int error) return error;
            return Items.Remove((service, slot)) ? 0 : -25300;
        }
    }

    private const string Slot = CoreSecrets.AuthToken;

    [Fact]
    public void SandboxNeverCallsAProvider()
    {
        Assert.NotNull(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"));
        Assert.False(MacKeychain.Allowed);
        var items = new FakeItems();
        var store = new MacKeychain(items, false, () => MacKeychain.Allowed);
        var (ok, value) = store.Read(Slot);
        Assert.True(ok);
        Assert.Null(value);
        Assert.False(store.Write(Slot, "example"));
        Assert.False(store.Write(Slot, null));
        Assert.Equal(0, items.Calls);
    }

    [Fact]
    public void ANewInstanceFindsOnlyItsProfileAndSlotAndDeleteIsIdempotent()
    {
        var items = new FakeItems();
        var store = new MacKeychain(items, false, () => true);
        var preview = new MacKeychain(items, true, () => true);
        var (ok, value) = store.Read(Slot);
        Assert.True(ok);
        Assert.Null(value);
        Assert.True(store.Write(Slot, "first"));
        Assert.True(store.Write(Slot, "second"));
        Assert.True(store.Write("discord_auth", "other slot"));
        Assert.True(preview.Write(Slot, "preview"));
        var next = new MacKeychain(items, false, () => true);
        Assert.Equal("second", next.Read(Slot).Value);
        Assert.True(next.Write(Slot, null));
        Assert.True(next.Write(Slot, null));
        Assert.Null(store.Read(Slot).Value);
        Assert.Equal("other slot", store.Read("discord_auth").Value);
        Assert.Equal("preview", preview.Read(Slot).Value);
    }

    [Theory]
    [InlineData(-25308)] // interaction not allowed
    [InlineData(-25293)] // authentication failed
    [InlineData(-128)]   // canceled
    public void FailedReadsAreRetryableAndProtectThePreviousEntry(int error)
    {
        var items = new FakeItems();
        var store = new MacKeychain(items, false, () => true);
        Assert.True(store.Write(Slot, "newer"));
        items.ReadError = error;
        Assert.False(store.Read(Slot).Ok);
        var before = items.Calls;
        Assert.False(store.Write(Slot, "legacy"));
        Assert.Equal(before, items.Calls);
        items.ReadError = null;
        Assert.Equal("newer", store.Read(Slot).Value);
        Assert.True(store.Write(Slot, "updated"));
        Assert.Equal("updated", store.Read(Slot).Value);
    }

    [Fact]
    public void AccessFailuresNeverFallThroughToAddAndDeletionFailureIsVisible()
    {
        var items = new FakeItems { UpdateError = -25293 };
        var store = new MacKeychain(items, false, () => true);
        Assert.False(store.Write(Slot, "example"));
        Assert.Empty(items.Items);
        items.UpdateError = null;
        items.RaceAdd = true;
        Assert.True(store.Write(Slot, "stored"));
        items.DeleteError = -25308;
        Assert.False(store.Write(Slot, null));
        Assert.Equal("stored", store.Read(Slot).Value);
    }

    [Fact]
    public void MissingFrameworkIsAFailureWithoutAFileFallback()
    {
        var items = new FakeItems { Unavailable = true };
        var store = new MacKeychain(items, false, () => true);
        Assert.False(store.Read(Slot).Ok);
        Assert.False(store.Write("discord_auth", "example"));
        Assert.False(store.Write(Slot, null));
        Assert.Empty(items.Items);
    }
}
