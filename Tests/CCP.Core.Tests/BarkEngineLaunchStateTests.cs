using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Bark;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The four condition fields WPF's BarkState fed and Core's engine read as "no source" (days_away,
/// instant_relaunch, setup_idle_sec, refocus_this_session), WPF BarkService.cs:1427-1435 and :1483, and the
/// session-scoped reset (BarkState.ResetSessionScoped :189). Checked against the shipped built-in rules.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class BarkEngineLaunchStateTests : IDisposable
{
    private readonly ConditioningControlPanel.Models.AppSettings _s = CoreSettings.Current;
    private readonly (bool, int, int, DateTime?, int, int) _old;
    private readonly List<string> _fired;
    private readonly Dictionary<string, List<string>> _rotation;
    private readonly Clock _clock = new();

    public BarkEngineLaunchStateTests()
    {
        _old = (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs, _s.LastSeenUtc, _s.TotalSessions, _s.PlayerLevel);
        _fired = new List<string>(_s.BarkLifetimeFired);
        _rotation = new Dictionary<string, List<string>>(_s.BarkVariantRotation);
        (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs) = (true, 50, 0);
        _s.BarkLifetimeFired = new();
    }

    public void Dispose()
    {
        (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs, _s.LastSeenUtc, _s.TotalSessions, _s.PlayerLevel) = _old;
        _s.BarkLifetimeFired = _fired;
        _s.BarkVariantRotation.Clear();
        foreach (var kv in _rotation) _s.BarkVariantRotation[kv.Key] = kv.Value;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private BarkEngine Shipped(string mod, List<(string Rule, string Line)> said)
    {
        // is_nye reads the PC's own date and wins on 31 December and 1 January, so that greeting stays out of these tests.
        var e = new BarkEngine(() => new BarkRuleSet(BarkRuleManifest.Load(Path.Combine(Root(), "Assets", "sounds", "companion_audio", "bark_rules.json"),
            Path.Combine(Root(), "Assets", "sounds", "companion_audio", "mods", mod, "bark_rules.json")).AllRules.Where(r => r.Id != "egg_nye")), new Random(3))
        { Clock = _clock, Speak = _ => { } };
        e.BarkSpoken += (rule, line) => said.Add((rule.Id, line));
        e.Start();
        return e;
    }

    [Theory]
    [InlineData("builtin-bambisleep")]
    [InlineData("builtin-ccp-default")]
    public void DaysAwayAtLaunchPicksTheAbsenceSessionStart(string mod)
    {
        var said = new List<(string, string)>();
        _s.TotalSessions = 20;
        _s.PlayerLevel = 40;
        _s.LastSeenUtc = _clock.Now.UtcDateTime.AddDays(-4);   // WPF CaptureLaunchRecency at Start
        var e = Shipped(mod, said);
        Assert.Equal(4, e.DaysAwayAtLaunch, 3);
        Assert.False(e.InstantRelaunch);
        Assert.True(e.Raise("SessionStarted"));
        Assert.Equal("session_start_absence", Assert.Single(said).Item1);
    }

    [Fact]
    public void ARelaunchInsideAMinuteIsInstantAndMatchesTheRelaunchEgg()
    {
        var said = new List<(string, string)>();
        _s.TotalSessions = 20;
        _s.LastSeenUtc = _clock.Now.UtcDateTime.AddSeconds(-30);
        var e = Shipped("builtin-bambisleep", said);
        Assert.True(e.InstantRelaunch);
        Assert.True(e.Raise("SessionStarted"));
        Assert.Equal("egg_relaunch", Assert.Single(said).Item1);

        _s.LastSeenUtc = _clock.Now.UtcDateTime.AddSeconds(-61);   // WPF's 60 s threshold, not BarkState's 90 default
        Assert.False(Shipped("builtin-bambisleep", new()).InstantRelaunch);
        _s.LastSeenUtc = null;
        var fresh = Shipped("builtin-bambisleep", new());
        Assert.Equal(0, fresh.DaysAwayAtLaunch);
        Assert.False(fresh.InstantRelaunch);
    }

    [Fact]
    public void SetupIdleSecondsCountsFromTheLastSettingChange()
    {
        var e = new BarkEngine(() => BarkRuleSet.Empty) { Clock = _clock };
        Assert.Equal(999999, e.SetupIdleSeconds);   // WPF's sentinel before any setup action
        e.MarkSettingChanged();
        _clock.Now = _clock.Now.AddSeconds(30);
        e.MarkSettingChanged();
        _clock.Now = _clock.Now.AddSeconds(46);
        Assert.Equal(2, e.SettingsChangedThisSession);
        Assert.Equal(46, e.SetupIdleSeconds, 3);
        Assert.True(e.ConditionsPass(new BarkRule { Id = "x", Trigger = "SessionSetupReady",
            Conditions = new Dictionary<string, object> { ["setup_idle_sec_gte"] = 45L } }, new BarkContext("SessionSetupReady")));
    }

    [Fact]
    public void RefocusNeedsTwentySecondsAwayAndResetsWithTheSession()
    {
        var e = new BarkEngine(() => BarkRuleSet.Empty) { Clock = _clock };
        Assert.Equal(-1, e.RegisterRefocus());           // never unfocused
        e.RegisterUnfocus();
        _clock.Now = _clock.Now.AddSeconds(5);
        Assert.Equal(-1, e.RegisterRefocus());           // a stray click on another monitor
        Assert.Equal(0, e.RefocusCount);
        e.RegisterUnfocus();
        _clock.Now = _clock.Now.AddSeconds(10);
        e.RegisterUnfocus();                              // the first unfocus holds
        _clock.Now = _clock.Now.AddSeconds(15);
        Assert.Equal(25, e.RegisterRefocus(), 3);
        Assert.Equal(1, e.RefocusCount);
        Assert.True(e.ConditionsPass(new BarkRule { Id = "x", Trigger = "Idle",
            Conditions = new Dictionary<string, object> { ["refocus_this_session_eq"] = 1L } }, new BarkContext("Idle")));

        e.FaceLost();
        _clock.Now = _clock.Now.AddSeconds(3);
        Assert.True(e.FaceLostSeconds > 0);
        e.RegisterUnfocus();
        e.ResetSessionScoped();
        Assert.Equal(0, e.RefocusCount);
        Assert.Equal(0, e.FaceLostSeconds);
        Assert.Equal(-1, e.RegisterRefocus());           // the pending unfocus went with the reset
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
