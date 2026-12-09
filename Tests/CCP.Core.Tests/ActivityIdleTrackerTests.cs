using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>WPF Services/Tracking/ActivityTracker.cs (180 s threshold, 10 s check, a failed read is active) and
/// the anti-cheat gate in ProgressionService.AddXP:69-78 (idle drops Flash, Subliminal and BouncingText, nothing else).</summary>
[Collection(SessionStatics.Name)]
public sealed class ActivityIdleTrackerTests
{
    [Fact]   // the IdleStateChanged bark (lane s4) listens on IdleSignal: the tracker is its source
    public void TheTrackerIsTheIdleSignalSource()
    {
        var previous = IdleSignal.Source;
        int? idle = 0;
        var tracker = new ActivityIdleTracker(() => idle);
        var heard = new List<bool>();
        EventHandler<bool> h = (_, v) => heard.Add(v);
        IdleSignal.IdleStateChanged += h;
        try
        {
            IdleSignal.Source = tracker;
            idle = 180; tracker.Tick();
            idle = 0; tracker.Tick();
            Assert.Equal(new[] { true, false }, heard);
            Assert.False(IdleSignal.Source!.IsIdle);
            IdleSignal.Source = null;
            idle = 180; tracker.Tick();   // detached: nothing reaches a listener
            Assert.Equal(2, heard.Count);
        }
        finally { IdleSignal.IdleStateChanged -= h; IdleSignal.Source = previous; }
    }

    [Fact]
    public void TheNumbersAreWpfs()
    {
        Assert.Equal(180, ActivityIdleTracker.IdleThresholdSeconds);
        Assert.Equal(10, ActivityIdleTracker.CheckIntervalSeconds);
    }

    [Fact]
    public void IdleFlipsAt180SecondsAndRaisesOncePerEdge()
    {
        int? idle = 179;
        var t = new ActivityIdleTracker(() => idle);
        var edges = new List<bool>();
        t.IdleStateChanged += (_, v) => edges.Add(v);
        t.Tick();
        Assert.False(t.IsIdle);
        idle = 180; t.Tick(); t.Tick();
        Assert.True(t.IsIdle);
        idle = 4000; t.Tick();
        idle = 0; t.Tick();
        Assert.False(t.IsIdle);
        Assert.Equal(new[] { true, false }, edges);
    }

    [Fact]
    public void AMissingOrFailedReadingCountsAsActive()
    {
        int? idle = 600;
        Func<int?> read = () => idle;
        var t = new ActivityIdleTracker(() => read());
        t.Tick();
        Assert.True(t.IsIdle);
        idle = null; t.Tick();
        Assert.False(t.IsIdle);
        idle = 600; t.Tick();
        read = () => throw new InvalidOperationException("probe gone");
        t.Tick();
        Assert.False(t.IsIdle);
    }

    [Fact]
    public void IdleDropsExactlyTheThreePassiveSources()
    {
        var passive = new[] { "Flash", "Subliminal", "BouncingText" };
        var others = Enum.GetNames<XPSource>().Except(passive).ToArray();
        Assert.Equal(13, others.Length);
        WithBank(s =>
        {
            int? idle = 180;
            var tracker = ActivityIdleTracker.Current = new ActivityIdleTracker(() => idle);
            tracker.Tick();
            foreach (var src in passive)
            {
                ProgressionBank.Add(5, src);
                Assert.Equal(0, s.PlayerXP);
            }
            foreach (var src in others)
            {
                var before = s.PlayerXP;
                ProgressionBank.Add(5, src);
                Assert.True(s.PlayerXP > before, src + " must bank while idle");
            }
            idle = 179; tracker.Tick();
            foreach (var src in passive)
            {
                var before = s.PlayerXP;
                ProgressionBank.Add(5, src);
                Assert.True(s.PlayerXP > before, src + " must bank while active");
            }
        });
    }

    [Fact]
    public void WithNoTrackerYetEverySourceBanks()
    {
        WithBank(s =>
        {
            ActivityIdleTracker.Current = null;   // WPF App.ActivityTracker is null before startup builds it
            ProgressionBank.Add(5, "Flash");
            Assert.True(s.PlayerXP > 0);
        });
    }

    private static void WithBank(Action<ConditioningControlPanel.Models.AppSettings> body)
    {
        var previous = CoreSettings.ServiceProvider;
        var previousTracker = ActivityIdleTracker.Current;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.OfflineMode = true;
        s.OfflineUsername = "idle-core-test";
        s.PlayerXP = 0;
        s.PlayerLevel = 10;
        try { body(s); }
        finally
        {
            ActivityIdleTracker.Current = previousTracker;
            service.SaveImmediate();
            CoreSettings.ServiceProvider = previous;
        }
    }
}
