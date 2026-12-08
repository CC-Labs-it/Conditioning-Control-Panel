using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// One emote set's map (<c>emotes.json</c> + <c>clip_timing.json</c>) and the pure choices the tube
    /// makes with it: which idle comes next, which clip a click or a reaction plays, and how a spoken
    /// line is covered by talk clips. The rules are the WPF tube's (<c>AvatarTubeWindow.CirceEmotes.cs</c>
    /// LoadCirceMap, PickWeightedIdle, PickExpressive, CirceClickEmote, ResolveReaction, IsNonverbal,
    /// PlanTalk, StartTalkSequence) lifted out of the window so both heads can share them; a head keeps
    /// only playback and timers. No clock, no UI: the caller passes the random source and the hold left.
    /// </summary>
    public sealed class EmoteMap
    {
        public const int TalkFallbackStartMs = 600;
        public const int TalkFallbackLenMs = 2500;
        public const int MinTalkWindowMs = 500;
        public const int NonverbalLeadInMs = 250;
        /// <summary>talk[0] prefers a clip whose mouth opens within this many ms.</summary>
        public const int TalkFastStartMs = 700;

        public int FadeMs { get; private set; } = 1000;
        public IReadOnlyList<(string Clip, int Weight)> Idle => _idle;
        public IReadOnlyList<string> TalkPool => _talkPool;
        public int MaxTalkClips { get; private set; } = 3;
        public IReadOnlyList<string> Expressive => _expressive;
        public double NonverbalMaxSec { get; private set; } = 1.4;
        public IReadOnlyList<string> ClickEmotes => _click;
        public int TalkStartDelayMs { get; private set; } = 1000;
        public int TalkLeadOutMs { get; private set; } = 500;
        public int MinClipMs { get; private set; } = 2500;
        public IReadOnlyCollection<string> KnownClips => _known;

        private readonly List<(string, int)> _idle = new();
        private List<string> _talkPool = new() { "talkA", "talkC" };
        private List<string> _expressive = new() { "giggle", "sultry", "wink", "tease", "blowkiss", "adoring", "flirt", "shy" };
        private readonly List<string> _click = new();
        private readonly List<KeyValuePair<string, string>> _stemPrefix = new();   // longest first
        private readonly Dictionary<string, string> _mood = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (int start, int end, int dur)> _timing = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);

        private EmoteMap() { }

        /// <summary>
        /// WPF LoadCirceMap. <paramref name="clipExists"/> prunes the expressive and click pools to clips
        /// the folder really ships (null = trust the map), so a pick never asks for a missing file.
        /// </summary>
        public static EmoteMap Parse(JObject emotes, JObject? timing, Func<string, bool>? clipExists = null)
        {
            var m = new EmoteMap();
            m.FadeMs = (int?)emotes["fadeMs"] ?? 1000;
            if (emotes["idleRotation"] is JArray idle)
                foreach (var it in idle)
                    m._idle.Add(((string?)it["clip"] ?? "idle", (int?)it["weight"] ?? 1));
            if (m._idle.Count == 0) m._idle.Add(("idle", 1));

            if (emotes["talking"] is JObject t)
            {
                m._talkPool = t["pool"] != null ? ClipList(t["pool"], m._talkPool)
                    : ClipList(t["short"], new()).Concat(ClipList(t["medium"], new())).Concat(ClipList(t["long"], new()))
                        .Distinct().DefaultIfEmpty("talkA").ToList();
                m.MaxTalkClips = Math.Max(1, (int?)t["maxTalkClips"] ?? m.MaxTalkClips);
            }
            if (emotes["stemPrefix"] is JObject sp)
                foreach (var p in sp.Properties())
                    m._stemPrefix.Add(new(p.Name.ToLowerInvariant(), (string?)p.Value ?? ""));
            m._stemPrefix.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
            if (emotes["mood"] is JObject mood)
                foreach (var p in mood.Properties())
                    m._mood[p.Name] = (string?)p.Value ?? "";
            if (emotes["clickEmotes"] is JArray ce)
                foreach (var it in ce)
                    if ((string?)it is { Length: > 0 } s) m._click.Add(s);
            if (m._click.Count == 0) m._click.AddRange(new[] { "shy", "sultry", "adoring", "tender", "blowkiss" });

            m.TalkStartDelayMs = Math.Max(0, (int?)emotes["talkStartDelayMs"] ?? m.TalkStartDelayMs);
            m.TalkLeadOutMs = Math.Max(0, (int?)emotes["talkLeadOutMs"] ?? m.TalkLeadOutMs);
            m.MinClipMs = Math.Max(0, (int?)emotes["minClipMs"] ?? m.MinClipMs);
            if (emotes["expressive"] is JObject ex)
            {
                m._expressive = ClipList(ex["pool"], m._expressive);
                m.NonverbalMaxSec = (double?)ex["nonverbalMaxSec"] ?? m.NonverbalMaxSec;
            }

            if (timing != null)
                foreach (var p in timing.Properties())
                    if (p.Value is JObject o && !p.Name.StartsWith("_", StringComparison.Ordinal))
                        m._timing[p.Name] = ((int?)o["speakStartMs"] ?? 0, (int?)o["speakEndMs"] ?? 0, (int?)o["durationMs"] ?? 0);

            if (clipExists != null)
            {
                m._expressive = m._expressive.Where(clipExists).Distinct().ToList();
                m._click.RemoveAll(c => !clipExists(c));
            }

            foreach (var (clip, _) in m._idle) m._known.Add(clip);
            foreach (var c in m._talkPool) m._known.Add(c);
            foreach (var kv in m._stemPrefix) if (kv.Value.Length > 0) m._known.Add(kv.Value);
            foreach (var v in m._mood.Values) if (v.Length > 0) m._known.Add(v);
            foreach (var c in m._click) m._known.Add(c);
            foreach (var c in m._expressive) m._known.Add(c);
            return m;
        }

        private static List<string> ClipList(JToken? t, List<string> fallback)
        {
            if (t == null) return fallback;
            if (t.Type == JTokenType.Array)
            {
                var l = t.Select(x => (string?)x).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();
                return l.Count > 0 ? l : fallback;
            }
            var single = (string?)t;
            return string.IsNullOrEmpty(single) ? fallback : new List<string> { single! };
        }

        /// <summary>WPF PickWeightedIdle: weighted, never the clip on screen when there is another.</summary>
        public string PickIdle(string? current, Random random)
        {
            var pool = _idle.Where(x => x.Item1 != current).ToList();
            if (pool.Count == 0) pool = _idle;
            int r = random.Next(pool.Sum(x => Math.Max(1, x.Item2)));
            foreach (var (clip, weight) in pool)
                if ((r -= Math.Max(1, weight)) < 0) return clip;
            return pool[0].Item1;
        }

        /// <summary>WPF PickExpressive: a random expressive clip, avoiding the one on screen; null when none.</summary>
        public string? PickExpressive(string? current, Random random) => PickFrom(_expressive, current, random);

        /// <summary>WPF CirceClickEmote's pool: a random click emote, avoiding the one on screen; null when none.</summary>
        public string? PickClick(string? current, Random random) => PickFrom(_click, current, random);

        private string? PickFrom(List<string> list, string? current, Random random)
        {
            var pool = list.Where(c => _known.Contains(c) && c != current).ToList();
            if (pool.Count == 0) pool = list.Where(c => _known.Contains(c)).ToList();
            return pool.Count == 0 ? null : pool[random.Next(pool.Count)];
        }

        /// <summary>WPF ResolveReaction: stemPrefix (longest match on the line id), then the mood's first token, else null.</summary>
        public string? ResolveReaction(string? emotionLineId, string? mood)
        {
            if (!string.IsNullOrEmpty(emotionLineId))
            {
                var stem = emotionLineId.ToLowerInvariant();
                foreach (var kv in _stemPrefix)
                    if (stem.StartsWith(kv.Key, StringComparison.Ordinal) && _known.Contains(kv.Value)) return kv.Value;
            }
            if (!string.IsNullOrWhiteSpace(mood))
            {
                var token = mood.Split(',')[0].Trim();
                if (_mood.TryGetValue(token, out var clip) && _known.Contains(clip)) return clip;
            }
            return null;
        }

        private static readonly Regex NonverbalRe = new(
            @"^(?:\*[^*]+\*|gigg(?:le|les)|mm+|mh+m?|hm+|ah+|oo+h?|ha+|moans?|sighs?|teehee+|gasps?|purrs?|ohh+|uh+)(?:[\s,.~!\-]+(?:\*[^*]+\*|gigg(?:le|les)|mm+|mh+m?|hm+|ah+|oo+h?|ha+|moans?|sighs?|teehee+|gasps?|purrs?|ohh+|uh+))*[\s,.~!\-]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>WPF IsNonverbal: a line of only non-verbal tokens, or a very short untexted sound.</summary>
        public bool IsNonverbal(string? text, bool hasAudio, double durationSec)
        {
            if (!string.IsNullOrWhiteSpace(text)) return NonverbalRe.IsMatch(text.Trim());
            return hasAudio && durationSec > 0 && durationSec <= NonverbalMaxSec;
        }

        /// <summary>WPF EstimateDurationSec: a text line's spoken length when there is no audio to measure.</summary>
        public static double EstimateDurationSec(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 2.5;
            int words = text.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            return Math.Clamp(0.45 * words + 0.8, 2.0, 7.0);
        }

        /// <summary>WPF TalkTiming: a talk clip's speaking window in ms, or the fallback for an untimed clip.</summary>
        public (int Start, int End, int Duration) TalkTiming(string clip)
        {
            if (_timing.TryGetValue(clip, out var t))
            {
                int dur = t.dur > 0 ? t.dur : TalkFallbackLenMs;
                int start = Math.Clamp(t.start, 0, Math.Max(0, dur - 1));
                int end = t.end > start ? Math.Min(t.end, dur) : dur;
                return (start, end, dur);
            }
            return (TalkFallbackStartMs, TalkFallbackStartMs + TalkFallbackLenMs, TalkFallbackStartMs + TalkFallbackLenMs);
        }

        private int TalkLenMs(string clip) { var t = TalkTiming(clip); return t.End - t.Start; }

        /// <summary>WPF PlanTalk: a quick-opening first clip, then random clips until their windows cover the line (capped).</summary>
        public List<string> PlanTalk(double durationSec, Random random)
        {
            var pool = _talkPool.Where(c => _known.Contains(c)).ToList();
            if (pool.Count == 0) return new List<string> { "talkA" };
            int vms = (int)Math.Round(Math.Max(0, durationSec) * 1000);
            var snappy = pool.Where(c => TalkTiming(c).Start <= TalkFastStartMs).ToList();
            string first = snappy.Count > 0 ? snappy[random.Next(snappy.Count)] : pool.OrderBy(c => TalkTiming(c).Start).First();
            var picks = new List<string> { first };
            int covered = TalkLenMs(first);
            var rest = pool.Where(c => c != first).ToList();
            for (int i = rest.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (rest[i], rest[j]) = (rest[j], rest[i]);
            }
            foreach (var c in rest)
            {
                if (covered >= vms || picks.Count >= Math.Max(1, MaxTalkClips)) break;
                picks.Add(c);
                covered += TalkLenMs(c);
            }
            return picks;
        }

        /// <summary>
        /// WPF StartTalkSequence as a plan: the first talk clip joins <see cref="EmoteLinePlan.StartDelayMs"/>
        /// into the voice (never before the clip on screen has had <see cref="MinClipMs"/>), each next clip
        /// comes in so its mouth opens as the last one's closes, and the reaction lands
        /// <see cref="TalkLeadOutMs"/> before the voice ends. A line too short for a real talk window plays
        /// the reaction alone. Step times count from the first talk clip.
        /// </summary>
        public EmoteLinePlan PlanLine(List<string> talk, string reaction, double durationSec, int remainingHoldMs)
        {
            if (talk.Count == 0) talk = new List<string> { "talkA" };
            int vms = (int)Math.Round(Math.Max(0, durationSec) * 1000);
            int startDelay = Math.Max(Math.Max(0, remainingHoldMs), TalkStartDelayMs);
            if (vms - startDelay - TalkLeadOutMs < MinTalkWindowMs)
                return new EmoteLinePlan(Math.Max(0, remainingHoldMs), new[] { new EmoteStep(0, reaction, true) });

            long deadline = vms - TalkLeadOutMs - startDelay;
            var steps = new List<EmoteStep> { new(0, talk[0], false) };
            long coveredEnd = TalkTiming(talk[0]).End, lastStart = 0;
            for (int i = 1; i < talk.Count; i++)
            {
                var ti = TalkTiming(talk[i]);
                long at = Math.Max(lastStart + MinClipMs, coveredEnd - ti.Start);
                if (at >= deadline) break;
                steps.Add(new(at, talk[i], false));
                lastStart = at;
                coveredEnd = at + ti.End;
            }
            if (coveredEnd + 250 < deadline)
            {
                long at = Math.Max(lastStart + MinClipMs, coveredEnd - TalkTiming(talk[^1]).Start);
                if (at < deadline) steps.Add(new(at, talk[^1], false));
            }
            steps.Add(new(deadline, reaction, true));
            return new EmoteLinePlan(startDelay, steps);
        }

        /// <summary>
        /// A whole spoken line (WPF CircePlayEmote / CirceSilentEmote): a held silent line or a non-verbal
        /// sound plays one reaction (an expressive clip for a sound), anything else talks then reacts.
        /// </summary>
        public EmoteLinePlan PlanSpokenLine(string? emotionLineId, string? mood, string? text, bool hasAudio,
            double durationSec, bool silent, string? current, int remainingHoldMs, Random random)
        {
            int hold = Math.Max(0, remainingHoldMs);
            if (silent)
                return EmoteLinePlan.ReactionOnly(hold,
                    ResolveReaction(emotionLineId, mood) ?? PickExpressive(current, random) ?? PickIdle(current, random));
            if (durationSec <= 0) durationSec = EstimateDurationSec(text);
            if (IsNonverbal(text, hasAudio, durationSec))
                return EmoteLinePlan.ReactionOnly(hold, PickExpressive(current, random) ?? PickIdle(current, random));
            var reaction = ResolveReaction(emotionLineId, mood) ?? PickExpressive(current, random) ?? PickIdle(current, random);
            return PlanLine(PlanTalk(durationSec, random), reaction, durationSec, hold);
        }
    }

    /// <summary>One clip change of a spoken line, <see cref="AtMs"/> after the line's first clip.</summary>
    public readonly record struct EmoteStep(long AtMs, string Clip, bool IsReaction);

    /// <summary>A spoken line's clips: wait <see cref="StartDelayMs"/>, then play each step at its time.
    /// The last step is always the reaction, which plays once and hands back to the idle rotation.</summary>
    public sealed record EmoteLinePlan(int StartDelayMs, IReadOnlyList<EmoteStep> Steps)
    {
        public static EmoteLinePlan ReactionOnly(int delayMs, string clip) => new(delayMs, new[] { new EmoteStep(0, clip, true) });
        public bool Talks => Steps.Count > 0 && !Steps[0].IsReaction;
    }
}
