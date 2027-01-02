using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;
using Device = ConditioningControlPanel.Avalonia.Platform.LibVlcAudio.OutputDevice;

namespace CCP.Avalonia.Tests;

public sealed class MacOutputDevicesTests
{
    private static readonly Device Default = new("", "Default");
    private static readonly Device Headset = new("17", "Headset");
    private static readonly Device Speakers = new("42", "Speakers");

    private static List<Device> Choices(params Device[] devices) =>
        MacOutputDevices.Append([Default], () => devices);

    [Theory]
    [InlineData("--aout=auhal", true)]
    [InlineData("--aout=dummy", false)]
    [InlineData("--aout=amem", false)]
    [InlineData("--aout=pulse", false)]
    [InlineData("--aout=auhal,any", false)]
    [InlineData("--quiet", false)]
    public void OnlyTheMacOutputCanBeQueried(string option, bool enabled) =>
        Assert.Equal(enabled, MacOutputDevices.UsesAuHal([option, "--no-video-title-show"]));

    [Fact]
    public void SilenceAndOutputOverridesAlwaysWin()
    {
        Assert.False(MacOutputDevices.UsesAuHal(["--no-audio", "--aout=auhal"]));
        Assert.False(MacOutputDevices.UsesAuHal(["--aout=auhal", "--aout=dummy"]));
        Assert.False(MacOutputDevices.UsesAuHal(["--aout", "dummy", "--aout=auhal"]));
    }

    [Fact]
    public void TheDefaultStaysFirstAndOnlyTheMacPickerGetsScopedIds()
    {
        var list = Choices(Headset, Speakers);
        Assert.Same(Default, list[0]);
        Assert.Equal(new[] { "", "mac-auhal:17", "mac-auhal:42" }, list.Select(d => d.Id));
        Assert.Equal(new[] { "Default", "Headset", "Speakers" }, list.Select(d => d.Name));
        Assert.Same(list[1], MacOutputDevices.Selection(list, list[1].Id, Headset.Name));
        Assert.Same(Default, MacOutputDevices.Selection(list, Headset.Id, Headset.Name));
        Assert.Same(Default, MacOutputDevices.Selection(list, list[1].Id, Speakers.Name));
        Assert.Same(Default, MacOutputDevices.Selection(list, "", Headset.Name));
    }

    [Fact]
    public void UnusableAndAmbiguousRowsNeverBecomeRoutes()
    {
        var list = Choices(Default, new("0", "System"), new(" ", "Bad"), new("3", " "),
            new("4", "Broken\nlabel"), new("5\0", "Bad"), Headset, new("17", "Other"),
            Speakers, new("7", " speakers "), new("20", "Line"));
        Assert.Equal(new[] { "", "mac-auhal:20" }, list.Select(d => d.Id));
    }

    [Fact]
    public void EnumerationFailurePublishesNoPartialList()
    {
        static IEnumerable<Device> Unavailable()
        {
            yield return Headset;
            throw new InvalidOperationException("fixture");
        }
        Assert.Same(Default, Assert.Single(MacOutputDevices.Append([Default], Unavailable)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APlayerGetsOnlyItsOwnLiveNativeIdentifier(bool beforePlay)
    {
        var picked = Choices(Headset)[1];
        var changes = new List<string>();
        var outputs = new MacOutputDevices();
        outputs.Route(picked.Id, picked.Name, beforePlay, () => Speakers.Id,
            () => [Speakers, Headset], changes.Add);
        Assert.Equal(Headset.Id, Assert.Single(changes));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("17", null)]
    [InlineData("mac-auhal:17", "17")]
    [InlineData("alsa_output.usb", null)]
    public void DefaultAlreadySelectedAndForeignRoutesDoNotEnumerate(string id, string? current)
    {
        new MacOutputDevices().Route(id, Headset.Name, false, () => current,
            () => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
    }

    [Fact]
    public void DisconnectReuseOrAmbiguityLeaveThePlayerAlone()
    {
        var picked = Choices(Headset)[1];
        var changes = new List<string>();
        var outputs = new MacOutputDevices();
        foreach (var devices in new Device[][]
        {
            [], [Speakers], [new("17", "Other")], [new("18", Headset.Name)],
            [Headset, Headset], [Headset, new("18", Headset.Name)]
        })
            outputs.Route(picked.Id, picked.Name, false, () => null, () => devices, changes.Add);
        Assert.Empty(changes);
    }

    [Fact]
    public void AnEmptyIdleListCanBeFilledOnceByNormalPlaybackWithoutChangingTheRoute()
    {
        var outputs = new MacOutputDevices();
        int reads = 0;
        var reports = new List<IReadOnlyList<Device>>();
        outputs.OnNextList(reports.Add);
        void Observe(bool beforePlay, Device[] available) =>
            outputs.Route("", "", beforePlay, () => throw new InvalidOperationException(),
                () => { reads++; return available; }, _ => throw new InvalidOperationException());
        Observe(true, [Headset]);
        Assert.Equal(0, reads);
        Observe(false, []);
        Assert.Empty(reports);
        Observe(false, [Speakers]);
        Observe(false, [Headset]);
        Assert.Equal("mac-auhal:42", Assert.Single(Assert.Single(reports)).Id);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SilentVoiceLeavesThePendingRefreshForUnmute(bool hasSelection)
    {
        var outputs = new MacOutputDevices();
        var picked = Choices(Headset)[1];
        var events = new List<string>();
        var level = 0;
        outputs.OnNextList(_ => events.Add("published"));
        void Apply(bool beforePlay) => MacOutputDevices.ApplyVoiceLevel(beforePlay, () => level, () =>
        {
            events.Add("route");
            outputs.Route(hasSelection ? picked.Id : "", hasSelection ? picked.Name : "", beforePlay,
                () => null, () => { events.Add("enumerate"); return [Headset]; }, id => events.Add(id));
        }, value => events.Add($"gain={value}"));

        Apply(true);
        Apply(false);
        Assert.Equal(new[] { "gain=0", "gain=0" }, events);

        events.Clear();
        level = 60;
        Apply(false);
        Assert.Equal(hasSelection
            ? new[] { "route", "enumerate", "published", Headset.Id, "gain=60" }
            : new[] { "route", "enumerate", "published", "gain=60" }, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MuteDuringDiscoveryCannotRestoreAnOldVoiceLevel(bool beforePlay)
    {
        var level = 80;
        var writes = new List<int>();
        MacOutputDevices.ApplyVoiceLevel(beforePlay, () => level, () => level = 0, writes.Add);
        Assert.Equal(0, Assert.Single(writes));
    }

    [Fact]
    public void ANewRefreshSupersedesAnOlderInFlightRequest()
    {
        var outputs = new MacOutputDevices();
        var reports = new List<IReadOnlyList<Device>>();
        outputs.OnNextList(_ => throw new InvalidOperationException());
        outputs.Route("", "", false, () => null, () =>
        {
            outputs.OnNextList(reports.Add);
            return [Speakers];
        }, _ => throw new InvalidOperationException());
        Assert.Empty(reports);
        outputs.Route("", "", false, () => null, () => [Headset], _ => throw new InvalidOperationException());
        Assert.Equal("mac-auhal:17", Assert.Single(Assert.Single(reports)).Id);
    }
}
