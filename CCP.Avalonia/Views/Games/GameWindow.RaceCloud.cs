using System;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    private RaceCloudWindow? _raceCloud;
    private CloudTrackClock? _raceCloudClock;
    private bool _raceCloudRefused, _raceCloudSwapping;
    private readonly CloudTrackRetry _raceCloudRetry = new();

    private RaceCloudWindow RaceGetCloud()
    {
        if (_raceCloud != null) return _raceCloud;
        var cloud = new RaceCloudWindow(new Uri("https://bambicloud.com/"), u => RaceCloudSite.IsSiteUri(u.AbsoluteUri));
        cloud.Message += OnRaceCloudMessage;
        cloud.Hidden += () => { if (_raceClock is not CloudTrackClock) RacePostProgress("cancelled", 0, "", true); };
        return _raceCloud = cloud;
    }

    private void RaceOpenCloud(string? url, bool background)
    {
        if (!RacingAccess.CanOpenCloud(url)) { RefuseRaceCloud(); return; }
        RaceQueue(() =>
        {
            try
            {
                var cloud = RaceGetCloud();
                string? landing = RaceCloudSite.IsSiteUri(url) ? url : null;
                if (background) { cloud.ShowInBackground(landing); Web.FocusPage(); }
                else cloud.ShowOrFocus(landing);
            }
            catch (Exception ex)
            {
                Log.Warning("RaceHost.cloud-open: {E}", ex.Message);   // WPF CaucusHostService.cs:1142
                RacePostTrack(new { type = "track-error", message = Loc.Get("race_cloud_down") });
            }
        });
    }

    private void RefuseRaceCloud()
    {
        _raceCloudRefused = true;
        _raceCloudSwapping = false;
        RaceStopTrack();
        SetRaceCloudPaused(true);
        if (_raceRun.IsActive) RacePostTrack(new { type = "track-ended" });
        RacePostTrack(new { type = "track-error", message = Loc.Get("race_track_locked") });
    }

    private void OnRaceCloudMessage(JObject o)
    {
        if (_raceDisposed || _closing || _raceExiting) return;
        try
        {
            switch ((string?)o["type"])
            {
                case "cloud-track":
                    var src = (string?)o["src"] ?? "";
                    if (string.IsNullOrWhiteSpace(src)) break;
                    if (!RacingAccess.CanOpenCloud(src)) { _raceCloudRetry.Remember(o); RefuseRaceCloud(); break; }
                    bool live = _raceRun.IsActive && _raceClock is CloudTrackClock;
                    RaceCancelAnalysis(false);
                    _racePlayer?.Stop();
                    _raceCloudRefused = false;
                    _raceCloudRetry.Clear();
                    var title = ((string?)o["title"] ?? "").Trim();
                    _raceTrackName = string.IsNullOrWhiteSpace(title) ? "bambicloud" : title;
                    _raceLastProgressUtc = DateTime.MinValue;
                    _raceCloudClock ??= new CloudTrackClock(SetRaceCloudPaused);
                    _raceCloudClock.Update(0, true, (double?)o["durationSec"] ?? 0);
                    _raceClock = _raceCloudClock;
                    if (live) { _raceCloudSwapping = true; RacePostTrack(new { type = "track-ended" }); }
                    StartRaceTrackClock();
                    PostRaceClock();
                    break;
                case "cloud-clock":
                    if (!_raceCloudRefused && _raceCloudClock != null && ReferenceEquals(_raceClock, _raceCloudClock))
                        _raceCloudClock.Update((double?)o["t"] ?? 0, (bool?)o["playing"] ?? false, (double?)o["durationSec"] ?? 0);
                    break;
                case "cloud-play":
                    if (_raceCloudRetry.TakeIfAllowed(RacingAccess.CanOpenCloud) is { } retry) OnRaceCloudMessage(retry);
                    if (_raceCloudRefused || !RacingAccess.CanLaunch) { SetRaceCloudPaused(true); break; }
                    if (_raceCloudClock == null || !ReferenceEquals(_raceClock, _raceCloudClock)) break;
                    _raceCloudClock.Update(_raceCloudClock.PositionSec, true, _raceCloudClock.DurationSec);
                    if (!_raceRun.IsActive) { RacePostTrack(new { type = "cloud-run" }); RaceQueue(() => Web.FocusPage()); }
                    StartRaceTrackClock();
                    PostRaceClock();
                    break;
                case "cloud-pause":
                    if (_raceCloudClock == null || !ReferenceEquals(_raceClock, _raceCloudClock)) break;
                    _raceCloudClock.Update(_raceCloudClock.PositionSec, false, _raceCloudClock.DurationSec);
                    PostRaceClock();
                    break;
                case "cloud-ended":
                    if (_raceCloudClock == null || !ReferenceEquals(_raceClock, _raceCloudClock)) break;
                    _raceCloudClock.Stop();
                    StopRaceTrackClock();
                    RacePostTrack(new { type = "track-ended" });
                    break;
                case "cloud-failed":
                    RacePostTrack(new { type = "track-error", message = Loc.Get("race_cloud_down") });
                    break;
            }
        }
        catch (Exception ex) { Log.Warning("RaceHost.cloud message: {E}", ex.Message); }
    }

    private void SetRaceCloudPaused(bool on) => _raceCloud?.PostToPage(new { type = "cloud-set-paused", on });

    private void DisposeRaceCloud()
    {
        _raceCloudRefused = _raceCloudSwapping = false;
        _raceCloudRetry.Clear();
        try { _raceCloud?.Dispose(); } catch (Exception ex) { Log.Debug("RaceHost.cloud dispose: {E}", ex.Message); }
        _raceCloud = null;
        _raceCloudClock = null;
    }
}
