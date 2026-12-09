// PORTED from ConditioningControlPanel/Services/Descent/DescentBarkWatcher.cs (attached by BarkService.Start :214).
// The decisions are Core's DescentBarkPolicy; the four Notify* payloads are BarkService.cs:454-477. The memory
// file is WPF's own name beside the other small per-user stores, so a restart cannot replay a milestone.

using System;
using System.IO;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Descent;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Turns <see cref="DescentService.BlockChanged"/> into at most one companion bark, using
    /// <see cref="DescentBarkPolicy"/> for every decision and a tiny persisted memory. Nothing here may throw:
    /// a bark is decoration on a meter.
    /// </summary>
    internal static class DescentBarkWatcher
    {
        private static readonly object Gate = new();
        private static DescentService? _attached;
        private static DescentBarkMemory? _memory;

        /// <summary>Where the day keys live (WPF App.UserDataPath/descent_barks.json). Tests point it elsewhere.</summary>
        internal static Func<string> FilePath = () => Path.Combine(CorePaths.UserData, "descent_barks.json");

        /// <summary>Where the chosen moment is spoken; BarkHead points it at its engine.</summary>
        internal static Action<string, Action<BarkContext>>? Speak;

        /// <summary>Idempotent; a missing service does nothing and may be attached again later.</summary>
        internal static void Attach(DescentService? descent)
        {
            if (descent == null) return;
            lock (Gate)
            {
                if (_attached != null) return;
                descent.BlockChanged += OnBlockChanged;
                _attached = descent;
            }
            Log.Debug("[Descent] bark watcher attached");
        }

        internal static void Detach()
        {
            lock (Gate)
            {
                if (_attached != null) _attached.BlockChanged -= OnBlockChanged;
                _attached = null;
            }
        }

        private static void OnBlockChanged(object? sender, EventArgs e)
        {
            try { Evaluate((sender as DescentService)?.Current); }
            catch (Exception ex) { Log.Debug("[Descent] bark watcher failed: {E}", ex.Message); }
        }

        /// <summary>WPF Evaluate: read the block, ask the policy, persist the memory, speak at most one line.</summary>
        internal static void Evaluate(DescentBlock? block)
        {
            if (block is null) return;
            DescentBarkDecision d;
            lock (Gate)
            {
                var memory = LoadLocked();
                d = DescentBarkPolicy.Decide(block, memory, DescentBarkPolicy.TodayUtc(DateTime.UtcNow));
                SaveLocked(memory);
            }
            var speak = Speak;
            if (speak == null || d.Moment == DescentBarkMoment.None) return;
            switch (d.Moment)
            {
                case DescentBarkMoment.NearBank:
                    speak("DescentNearBank", c => c
                        .Set("fill_pct", d.FillPct).Set("remaining_pct", d.RemainingPct)
                        .Set("today_xp", (double)d.TodayXp).Set("cap", (double)d.Cap)
                        .Set("stage", (double)d.Stage).Set("banked_days", (double)d.BankedDays));
                    break;
                case DescentBarkMoment.DayBanked:
                    speak("DescentDayBanked", c => c
                        .Set("banked_days", (double)d.BankedDays).Set("stage", (double)d.Stage)
                        .Set("days_to_next", (double)(d.DaysToNext ?? 0)).Set("fill_pct", d.FillPct));
                    break;
                case DescentBarkMoment.StageCrossed:
                    speak("DescentStageCrossed", c => c
                        .Set("stage", (double)d.Stage).Set("banked_days", (double)d.BankedDays)
                        .Set("days_to_next", (double)(d.DaysToNext ?? 0)));
                    break;
                case DescentBarkMoment.LapseReturn:
                    speak("DescentLapseReturn", c => c
                        .Set("days_away", (double)d.DaysAway).Set("multiplier", d.Multiplier)
                        .Set("surge_multiplier", d.SurgeMultiplier).Set("banked_days", (double)d.BankedDays));
                    break;
            }
        }

        private static DescentBarkMemory LoadLocked()
        {
            if (_memory != null) return _memory;
            try
            {
                var path = FilePath();
                if (File.Exists(path)) _memory = JsonConvert.DeserializeObject<DescentBarkMemory>(File.ReadAllText(path));
            }
            catch (Exception ex) { Log.Debug("[Descent] bark memory unreadable, starting fresh: {E}", ex.Message); }
            // An unreadable memory seeds again rather than replaying: Seeded stays false.
            return _memory ??= new DescentBarkMemory();
        }

        private static void SaveLocked(DescentBarkMemory memory)
        {
            try
            {
                var path = FilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonConvert.SerializeObject(memory, Formatting.Indented));
            }
            catch (Exception ex) { Log.Debug("[Descent] bark memory could not be written: {E}", ex.Message); }
        }

        /// <summary>Test seam: drop the cached memory so the next Evaluate re-reads disk.</summary>
        internal static void ResetCacheForTests() { lock (Gate) _memory = null; }
    }
}
