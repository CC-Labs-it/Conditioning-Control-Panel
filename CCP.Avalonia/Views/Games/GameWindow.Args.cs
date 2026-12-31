using System;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// WPF App.xaml.cs:4088-4234: the game shortcuts on the command line, run once the panel exists, in WPF's order
    /// (<c>--dtrh</c> is <see cref="LaunchDtrhFromArgs"/>). Flags match exactly and ordinally, as WPF's
    /// <c>e.Args.Contains</c> does, so <c>--race-cloud</c> never also reads as <c>--race</c>. A refusal only logs:
    /// a dialog would fire before the user has done anything.
    /// </summary>
    internal sealed partial class GameWindow
    {
        /// <summary>The door the shortcuts open; tests record it.</summary>
        internal static Func<string, GameWindow?> ArgsLaunch = id => Launch(id);
        /// <summary>The race's dev door (<c>--race-track</c>, <c>--race-cloud</c>); tests record it.</summary>
        internal static Func<string?, bool, GameWindow?> ArgsLaunchRaceDev = LaunchRaceDev;
        /// <summary>WPF <c>TierGate.RequiresPremium(Loc.Get("tab_fyp"), "fyp")</c>: the non-interactive FYP check.</summary>
        internal static Func<TierVerdict> ArgsFypVerdict = () => TierGate.RequiresPremium(Loc.Get("tab_fyp"), FypId);

        internal static void LaunchShortcutsFromArgs(string[]? args)
        {
            if (args == null || args.Length == 0) return;
            bool Has(string flag) => args.Contains(flag, StringComparer.Ordinal);
            // WPF :4105 CaucusHostService.Launch(): Racing Thoughts Classic behind its purchase door (RaceGate logs a refusal).
            if (Has("--race")) Try("--race", () => ArgsLaunch("raceclassic"));
            // WPF :4157-4164: the race driving its own track handlers against one file.
            int track = Array.IndexOf(args, "--race-track");
            if (track >= 0)
            {
                if (track + 1 < args.Length) Try("--race-track", () => ArgsLaunchRaceDev(args[track + 1], false));
                else Log.Information("--race-track ignored: no file path after the arg");
            }
            // WPF :4172: the race, then the BambiCloud window.
            if (Has("--race-cloud")) Try("--race-cloud", () => ArgsLaunchRaceDev(null, true));
            // WPF :4177-4178: the duel window straight away.
            if (Has("--goon")) Try("--goon", () => ArgsLaunch(GoonId));
            // WPF :4200-4208: the feed behind the same tier-1 gate the Lab card applies; a refusal logs and skips.
            if (Has("--fyp"))
            {
                var gate = ArgsFypVerdict();
                if (gate.Allowed) Try("--fyp", () => ArgsLaunch(FypId));
                else Log.Information("--fyp ignored: {Reason}", gate.Reason);
            }
            // WPF :4219-4233: the Arcademy through its ordinary gates; the dev door (init.devDoor) only in a Debug build or
            // with a debugger attached (LaunchArcademyFromArgs carries it to the next window).
            if (Has("--arcademy")) Try("--arcademy", () => { LaunchArcademyFromArgs(args, ArgsLaunch); return null; });
        }

        private static void Try(string flag, Func<GameWindow?> open)
        {
            try { open(); }
            catch (Exception ex) { Log.Warning(ex, "{Flag} launch failed", flag); }
        }

        // ---- the race's dev door (WPF CaucusHostService.Launch devTrackPath / openCloud, :129-221, :1043-1078) ----

        private string? _raceDevTrackPath;
        private bool _raceDevTrackLog, _raceDevOpenCloud, _raceDevCloudDriven;
        internal bool RaceDevTrackLog => _raceDevTrackLog;

        /// <summary>WPF Launch(devTrackPath, openCloud): a live race is refocused (and opens the cloud window at once for
        /// <c>--race-cloud</c>); a new one logs every track post, drives its track or opens the cloud 3 s in.</summary>
        internal static GameWindow? LaunchRaceDev(string? trackPath, bool openCloud)
        {
            GameWindow? live;
            lock (Open) live = Open.FirstOrDefault(w => w.IsRace);
            var window = Launch("raceclassic");
            if (window == null) return null;
            if (ReferenceEquals(window, live))
            {
                if (openCloud) window.RaceOpenCloud(null, background: false);
                return window;
            }
            window._raceDevTrackPath = trackPath;
            window._raceDevTrackLog = !string.IsNullOrEmpty(trackPath) || openCloud;
            window._raceDevOpenCloud = openCloud;
            if (!string.IsNullOrEmpty(trackPath)) window.ArmRaceDevTrackDrive();
            if (openCloud) window.RaceDevAfter(3, () => window.RaceOpenCloud(null, background: false));
            return window;
        }

        /// <summary>WPF ArmDevTrackDrive: pick, play, pause at 7 s, resume at 10 s, stop at 14 s, every post logged.</summary>
        private void ArmRaceDevTrackDrive()
        {
            var path = _raceDevTrackPath;
            if (string.IsNullOrEmpty(path)) return;
            Log.Information("RaceHost dev: --race-track {Path}", path);
            RaceDevAfter(2, () => { RaceBeginTrack(path); RaceTrackPlay(); });
            RaceDevAfter(7, () => RaceTrackPause(true));
            RaceDevAfter(10, () => RaceTrackPause(false));
            RaceDevAfter(14, RaceStopTrack);
        }

        /// <summary>WPF ArmDevCloudDrive: once a cloud track runs, hold the Brake at 10 s and let it go at 16 s.</summary>
        private void ArmRaceDevCloudDrive()
        {
            if (!_raceDevOpenCloud || _raceDevCloudDriven) return;
            _raceDevCloudDriven = true;
            Log.Information("RaceHost dev: --race-cloud brake at 10s, released at 16s");
            RaceDevAfter(10, () => { Log.Information("RaceHost dev: brake on"); RaceTrackPause(true); });
            RaceDevAfter(16, () => { Log.Information("RaceHost dev: brake off"); RaceTrackPause(false); });
        }

        /// <summary>WPF PostTrack's dev log: under either dev arg every host-to-page track post is logged as JSON.</summary>
        private void LogRaceDevTrackPost(object msg)
        {
            if (!_raceDevTrackLog) return;
            try { Log.Information("RaceHost track post: {Msg}", Newtonsoft.Json.JsonConvert.SerializeObject(msg)); }
            catch (Exception ex) { Diag.Swallowed(ex); }
        }

        private void RaceDevAfter(double seconds, Action act)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_raceDisposed || _closing) return;
                try { act(); }
                catch (Exception ex) { Log.Warning("RaceHost dev step: {E}", ex.Message); }
            };
            timer.Start();
        }
    }
}
