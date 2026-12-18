using System;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Core.Tests;

[Collection(SessionStatics.Name)] // WinterSeason / WinterAudio / CoreSettings statics are process-global
public sealed class WinterSeasonTests : IDisposable
{
    private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
    private readonly Func<DateTime> _oldClock = WinterSeason.Clock;
    private readonly Func<bool>? _oldAmbient = WinterSeason.AllowAmbientLoopsProvider;
    private readonly Action _oldSave = WinterAudio.SaveAction;
    private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-winter-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsService _settings;

    public WinterSeasonTests()
    {
        System.IO.Directory.CreateDirectory(_dir);
        _settings = new SettingsService(System.IO.Path.Combine(_dir, "settings.json"));
        CoreSettings.ServiceProvider = () => _settings;
        var s = _settings.Current;
        (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.WinterSoundsMuted, s.GentleVisuals) = (true, true, false, false, false);
        WinterSeason.AllowAmbientLoopsProvider = null;
        WinterSeason.SetServer(true, null, null);
    }

    [Fact]
    public void AnOpenWindowSeesTheSeasonEndOnce()
    {
        var now = new DateTime(2027, 1, 6, 23, 59, 0);
        WinterSeason.Clock = () => now;
        WinterSeason.SetServer(true);
        // Observe our test clock before subscribing, even when the server setting was unchanged.
        WinterSeason.Recheck();
        var count = 0;
        void Observe() => count++;
        WinterSeason.Changed += Observe;
        try
        {
            WinterSeason.Recheck();
            Assert.Equal(0, count);
            now = now.AddMinutes(1);
            WinterSeason.Recheck();
            WinterSeason.Recheck();
            Assert.Equal(1, count);
        }
        finally { WinterSeason.Changed -= Observe; }
    }

    public void Dispose()
    {
        WinterSeason.Clock = _oldClock;
        WinterSeason.AllowAmbientLoopsProvider = _oldAmbient;
        WinterSeason.SetServer(true, null, null);
        WinterSeason.Recheck();
        WinterAudio.SaveAction = _oldSave;
        CoreSettings.ServiceProvider = _oldProvider;
        try { System.IO.Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData(2026, 12, 14, false)]
    [InlineData(2026, 12, 15, true)]
    [InlineData(2026, 12, 25, true)]
    [InlineData(2026, 12, 31, true)]
    [InlineData(2027, 1, 1, true)]
    [InlineData(2027, 1, 6, true)]
    [InlineData(2027, 1, 7, false)]
    [InlineData(2026, 6, 15, false)]
    public void InBuiltInWindow_CoversDec15ThroughJan6AcrossYearWrap(int y, int m, int d, bool expected) =>
        Assert.Equal(expected, WinterSeason.InBuiltInWindow(new DateTime(y, m, d, 12, 0, 0)));

    [Fact]
    public void SetServer_OverridesWindow_AndRaisesChangedOnlyOnActualChange()
    {
        int changes = 0;
        Action onChanged = () => changes++;
        WinterSeason.Changed += onChanged;
        try
        {
            var from = new DateTime(2026, 11, 20);
            var to = new DateTime(2026, 11, 25);
            WinterSeason.SetServer(true, from, to);
            Assert.Equal(1, changes);
            Assert.False(WinterSeason.InWindow(new DateTime(2026, 11, 19)));
            Assert.True(WinterSeason.InWindow(new DateTime(2026, 11, 20)));
            Assert.True(WinterSeason.InWindow(new DateTime(2026, 11, 25, 23, 59, 0)));
            Assert.False(WinterSeason.InWindow(new DateTime(2026, 11, 26)));
            Assert.False(WinterSeason.InWindow(new DateTime(2026, 12, 25)));

            WinterSeason.SetServer(true, from, to); // idempotent
            Assert.Equal(1, changes);

            WinterSeason.Clock = () => new DateTime(2026, 11, 22);
            Assert.True(WinterSeason.SeasonActive);
            WinterSeason.SetServer(false, from, to);
            Assert.Equal(2, changes);
            Assert.False(WinterSeason.SeasonActive);

            WinterSeason.SetServer(true, null, null); // null dates restore built-in window
            Assert.Equal(3, changes);
            Assert.True(WinterSeason.InWindow(new DateTime(2026, 12, 15)));
            Assert.False(WinterSeason.InWindow(new DateTime(2026, 11, 22)));
        }
        finally { WinterSeason.Changed -= onChanged; }
    }

    [Fact]
    public void IsOn_And_SnowfallOn_FollowSeasonSettingsAmbientAndGentleVisuals()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.WinterLook && defaults.WinterSnowfall);
        Assert.False(defaults.WinterHeavySnow || defaults.WinterSoundsMuted);
        WinterSeason.Clock = () => new DateTime(2027, 1, 7);
        Assert.False(WinterSeason.SeasonActive || WinterSeason.IsOn || WinterSeason.SnowfallOn);
        WinterSeason.Clock = () => new DateTime(2026, 12, 20);
        Assert.True(WinterSeason.SeasonActive && WinterSeason.IsOn && WinterSeason.SnowfallOn);
        _settings.Current.WinterLook = false;
        Assert.True(WinterSeason.SeasonActive); Assert.False(WinterSeason.IsOn || WinterSeason.SnowfallOn);
        _settings.Current.WinterLook = true;
        _settings.Current.WinterSnowfall = false;
        Assert.True(WinterSeason.IsOn); Assert.False(WinterSeason.SnowfallOn);
        _settings.Current.WinterSnowfall = true;
        WinterSeason.AllowAmbientLoopsProvider = () => false;
        Assert.True(WinterSeason.IsOn); Assert.False(WinterSeason.SnowfallOn);
        WinterSeason.AllowAmbientLoopsProvider = () => true;
        Assert.True(WinterSeason.SnowfallOn);
        _settings.Current.GentleVisuals = true;
        Assert.True(WinterSeason.IsOn); Assert.False(WinterSeason.SnowfallOn);
    }

    [Fact]
    public void RaisePanic_NotifiesListeners()
    {
        int panics = 0; Action onPanic = () => panics++;
        WinterSeason.Panic += onPanic;
        try { WinterSeason.RaisePanic(); Assert.Equal(1, panics); }
        finally { WinterSeason.Panic -= onPanic; }
    }

    [Fact]
    public void SeasonCues_RaisesAllEvents_AndClampsNumbersToZeroOne()
    {
        (double amount, double x)? knocked = null;
        double? gust = null, bauble = null;
        int tracks = 0, gifts = 0;
        Action<double, double> onKnock = (a, x) => knocked = (a, x);
        Action<double> onGust = s => gust = s, onBauble = x => bauble = x;
        Action onTrack = () => tracks++, onGift = () => gifts++;
        SeasonCues.SnowKnocked += onKnock; SeasonCues.Gust += onGust; SeasonCues.BaublePopped += onBauble;
        SeasonCues.TrackChanged += onTrack; SeasonCues.GiftOpened += onGift;
        try
        {
            SeasonCues.RaiseSnowKnocked(1.8, -0.4); Assert.Equal((1.0, 0.0), knocked);
            SeasonCues.RaiseSnowKnocked(double.NaN, 0.35); Assert.Equal((0.0, 0.35), knocked);
            SeasonCues.RaiseGust(2.5); Assert.Equal(1.0, gust);
            SeasonCues.RaiseGust(double.NaN); Assert.Equal(0.0, gust);
            SeasonCues.RaiseBaublePopped(-1.0); Assert.Equal(0.0, bauble);
            SeasonCues.RaiseBaublePopped(0.75); Assert.Equal(0.75, bauble);
            SeasonCues.RaiseTrackChanged(); SeasonCues.RaiseGiftOpened();
            Assert.Equal((1, 1), (tracks, gifts));
        }
        finally
        {
            SeasonCues.SnowKnocked -= onKnock; SeasonCues.Gust -= onGust; SeasonCues.BaublePopped -= onBauble;
            SeasonCues.TrackChanged -= onTrack; SeasonCues.GiftOpened -= onGift;
        }
    }

    [Fact]
    public void WinterAudio_TogglesMute_PersistsThroughSaveHook_AndIgnoresNoOp()
    {
        int saves = 0, events = 0;
        WinterAudio.SaveAction = () => saves++;
        Action onMuted = () => events++;
        WinterAudio.MutedChanged += onMuted;
        try
        {
            Assert.False(WinterAudio.Muted);
            WinterAudio.Muted = false; Assert.Equal((0, 0), (saves, events));
            WinterAudio.Muted = true;
            Assert.True(WinterAudio.Muted && _settings.Current.WinterSoundsMuted);
            Assert.Equal((1, 1), (saves, events));
            WinterAudio.Muted = true; Assert.Equal((1, 1), (saves, events));
            WinterAudio.Muted = false;
            Assert.False(WinterAudio.Muted || _settings.Current.WinterSoundsMuted);
            Assert.Equal((2, 2), (saves, events));
        }
        finally { WinterAudio.MutedChanged -= onMuted; }
    }

    // Row B215: the change is raised from the engine's start and stop hooks and the session's stopped event; a subscriber
    // that throws no longer skips the subscribers after it, nor escapes the raise.
    [Fact]
    public void A_throwing_change_subscriber_never_skips_a_later_one()
    {
        var later = 0;
        Action thrower = () => throw new InvalidOperationException("stand-in subscriber");
        Action counter = () => later++;
        WinterSeason.Changed += thrower;
        WinterSeason.Changed += counter;
        try
        {
            WinterSeason.RaiseChanged();
            Assert.Equal(1, later);
        }
        finally
        {
            WinterSeason.Changed -= thrower;
            WinterSeason.Changed -= counter;
        }
    }
}
