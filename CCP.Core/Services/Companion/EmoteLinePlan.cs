using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion;

/// <summary>
/// One parsed emote set (an emotes.json and its optional clip_timing.json), with WPF's defaults:
/// ConditioningControlPanel/AvatarTube/AvatarTubeWindow.CirceEmotes.cs:83-150 (fields) and
/// LoadCirceMap (:1248-1376). Pure data, no UI: the Avalonia tube plays what this plans.
/// </summary>
public sealed class EmoteMap
{
    public int FadeMs { get; private set; } = 1000;
    public List<(string Clip, int Weight)> Idle { get; } = new();
    public List<string> TalkPool { get; private set; } = new() { "talkA", "talkC" };
    public int MaxTalkClips { get; private set; } = 3;
    public int TalkStartDelayMs { get; private set; } = 1000;
    public int TalkLeadOutMs { get; private set; } = 500;
    public int MinClipMs { get; private set; } = 2500;
    public List<string> Expressive { get; private set; } = new() { "giggle", "sultry", "wink", "tease", "blowkiss", "adoring", "flirt", "shy" };
    public double NonverbalMaxSec { get; private set; } = 1.4;
    /// <summary>Lower-cased prefixes, longest first (WPF :1287-1291).</summary>
    public List<KeyValuePair<string, string>> StemPrefix { get; } = new();
    public Dictionary<string, string> Mood { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ClickEmotes { get; } = new();
    public Dictionary<string, (int StartMs, int EndMs, int DurMs)> Timing { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A clip that plays a recorded sound with it (clip_timing.json <c>soundStartMs</c> with <c>soundPool</c>, or
    /// a single <c>sound</c>): when the sound starts in the clip and the files to pick one from (<see cref="ClipSound"/>).</summary>
    public Dictionary<string, (int StartMs, IReadOnlyList<string> Pool)> ClipSounds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Known { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// WPF LoadCirceMap. <paramref name="clipExists"/> prunes the expressive and click pools to clips
    /// the folder really ships (WPF :1334-1342, #376/#377), so a set without them falls back to idle.
    /// </summary>
    public static EmoteMap Parse(string emotesJson, string? timingJson, Func<string, bool> clipExists)
    {
        var m = new EmoteMap();
        var j = JObject.Parse(emotesJson);
        m.FadeMs = (int?)j["fadeMs"] ?? 1000;

        if (j["idleRotation"] is JArray arr)
            foreach (var it in arr)
                m.Idle.Add(((string?)it["clip"] ?? "idle", (int?)it["weight"] ?? 1));
        if (m.Idle.Count == 0) m.Idle.Add(("idle", 1));

        if (j["talking"] is JObject t)
        {
            // Preferred: one random "pool". Back-compat (the Circe sets): short/medium/long merged.
            if (t["pool"] != null)
                m.TalkPool = ParseClipList(t["pool"], m.TalkPool);
            else
                m.TalkPool = ParseClipList(t["short"], new List<string>())
                    .Concat(ParseClipList(t["medium"], new List<string>()))
                    .Concat(ParseClipList(t["long"], new List<string>()))
                    .Distinct().DefaultIfEmpty("talkA").ToList();
            m.MaxTalkClips = Math.Max(1, (int?)t["maxTalkClips"] ?? m.MaxTalkClips);
        }

        if (j["stemPrefix"] is JObject sp)
            foreach (var p in sp.Properties())
                m.StemPrefix.Add(new(p.Name.ToLowerInvariant(), (string?)p.Value ?? ""));
        // Longest first. Two keys of one length can never both prefix the same stem, so ties do not matter.
        m.StemPrefix.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));

        if (j["mood"] is JObject mm)
            foreach (var p in mm.Properties())
                m.Mood[p.Name] = (string?)p.Value ?? "";

        if (j["clickEmotes"] is JArray ce)
            foreach (var it in ce)
            {
                var s = (string?)it;
                if (!string.IsNullOrEmpty(s)) m.ClickEmotes.Add(s);
            }
        if (m.ClickEmotes.Count == 0)
            m.ClickEmotes.AddRange(new[] { "shy", "sultry", "adoring", "tender", "blowkiss" });

        m.TalkStartDelayMs = Math.Max(0, (int?)j["talkStartDelayMs"] ?? m.TalkStartDelayMs);
        m.TalkLeadOutMs = Math.Max(0, (int?)j["talkLeadOutMs"] ?? m.TalkLeadOutMs);
        m.MinClipMs = Math.Max(0, (int?)j["minClipMs"] ?? m.MinClipMs);
        if (j["expressive"] is JObject ex)
        {
            m.Expressive = ParseClipList(ex["pool"], m.Expressive);
            m.NonverbalMaxSec = (double?)ex["nonverbalMaxSec"] ?? m.NonverbalMaxSec;
        }

        if (!string.IsNullOrWhiteSpace(timingJson))
        {
            try
            {
                foreach (var p in JObject.Parse(timingJson).Properties())
                    if (p.Value is JObject o && !p.Name.StartsWith("_", StringComparison.Ordinal))
                    {
                        m.Timing[p.Name] = ((int?)o["speakStartMs"] ?? 0, (int?)o["speakEndMs"] ?? 0, (int?)o["durationMs"] ?? 0);
                        if (ClipSound.Read(o) is { } sound) m.ClipSounds[p.Name] = sound;
                    }
            }
            catch (Newtonsoft.Json.JsonException) { m.Timing.Clear(); m.ClipSounds.Clear(); }   // WPF ReadEmoteJson: unreadable = absent
        }

        m.Expressive = m.Expressive.Where(clipExists).Distinct().ToList();
        m.ClickEmotes.RemoveAll(c => !clipExists(c));

        foreach (var (clip, _) in m.Idle) m.Known.Add(clip);
        foreach (var c in m.TalkPool) m.Known.Add(c);
        foreach (var kv in m.StemPrefix) if (!string.IsNullOrEmpty(kv.Value)) m.Known.Add(kv.Value);
        foreach (var v in m.Mood.Values) if (!string.IsNullOrEmpty(v)) m.Known.Add(v);
        foreach (var c in m.ClickEmotes) m.Known.Add(c);
        foreach (var c in m.Expressive) m.Known.Add(c);
        return m;
    }

    private static List<string> ParseClipList(JToken? t, List<string> fallback)
    {
        if (t == null) return fallback;
        if (t.Type == JTokenType.Array)
        {
            var l = t.Select(x => (string?)x).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();
            return l.Count > 0 ? l : fallback;
        }
        var single = (string?)t;
        return string.IsNullOrEmpty(single) ? fallback : new List<string> { single };
    }
}

/// <summary>One step of a spoken line: at <see cref="AtMs"/> after the first talk clip, play <see cref="Clip"/>.</summary>
public readonly record struct EmoteStep(long AtMs, string Clip, bool IsReaction);

/// <summary>What the tube does for one spoken line.</summary>
public sealed class EmoteLineDecision
{
    /// <summary>True: one clip (a reaction or expressive emote) and no talking.</summary>
    public bool ReactionOnly { get; init; }
    /// <summary>The reaction-only clip, or the first talk clip.</summary>
    public string FirstClip { get; init; } = "idle";
    /// <summary>Wait this long before the first clip (the current clip's min hold, the late join).</summary>
    public int StartDelayMs { get; init; }
    /// <summary>The audio waits this long (WPF _circeNextAudioLeadInMs): 0 for a talking line.</summary>
    public int AudioLeadInMs { get; init; }
    /// <summary>Talk clips after the first, then the reaction (talking lines only).</summary>
    public IReadOnlyList<EmoteStep> Schedule { get; init; } = Array.Empty<EmoteStep>();
    /// <summary>Reaction-only clip whose hold is skipped (the V1/V2 greeting).</summary>
    public bool SkipHold { get; init; }
}

/// <summary>
/// WPF CircePlayEmote / CirceSilentEmote / StartTalkSequence / StartReactionOnly / PlanTalk /
/// ResolveReaction / PickExpressive / PickWeightedIdle (CirceEmotes.cs:626-944, 1221-1234), as pure
/// functions over an <see cref="EmoteMap"/> so the numbers are tested without a window.
/// </summary>
public static class EmoteLinePlan
{
    public const int TalkFallbackStartMs = 600;   // WPF :117
    public const int TalkFallbackLenMs = 2500;    // WPF :118
    public const int MinTalkWindowMs = 500;       // WPF :119
    public const int NonverbalLeadInMs = 250;     // WPF :110
    public const int TalkFastStartMs = 700;       // WPF :909
    public const int ClickCooldownMs = 3000;      // WPF :137
    public const int MinHoldMs = 2000;            // WPF :78 (CirceCrossfadeTo, the click path)
    public const int MaxAudioLeadInMs = 3000;     // WPF :738

    // WPF :796-798: the whole line is non-verbal tokens only.
    private static readonly Regex NonverbalRe =
        new(@"^(?:\*[^*]+\*|gigg(?:le|les)|mm+|mh+m?|hm+|ah+|oo+h?|ha+|moans?|sighs?|teehee+|gasps?|purrs?|ohh+|uh+)(?:[\s,.~!\-]+(?:\*[^*]+\*|gigg(?:le|les)|mm+|mh+m?|hm+|ah+|oo+h?|ha+|moans?|sighs?|teehee+|gasps?|purrs?|ohh+|uh+))*[\s,.~!\-]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>WPF EstimateDurationSec (Avatar.cs:1275-1280): a slow, pause-heavy read.</summary>
    public static double EstimateDurationSec(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 2.5;
        int words = text.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Clamp(0.45 * words + 0.8, 2.0, 7.0);
    }

    /// <summary>WPF IsNonverbal (:786-792).</summary>
    public static bool IsNonverbal(string? text, string? audioPath, double durationSec, double nonverbalMaxSec)
    {
        if (!string.IsNullOrWhiteSpace(text)) return NonverbalRe.IsMatch(text.Trim());
        return !string.IsNullOrEmpty(audioPath) && durationSec > 0 && durationSec <= nonverbalMaxSec;
    }

    /// <summary>WPF TalkTiming (:849-860): the clip's speaking window, or the fallback.</summary>
    public static (int Start, int End, int Dur) TalkTiming(EmoteMap map, string clip)
    {
        if (map.Timing.TryGetValue(clip, out var t))
        {
            int dur = t.DurMs > 0 ? t.DurMs : TalkFallbackLenMs;
            int start = Math.Clamp(t.StartMs, 0, Math.Max(0, dur - 1));
            int end = t.EndMs > start ? Math.Min(t.EndMs, dur) : dur;
            return (start, end, dur);
        }
        return (TalkFallbackStartMs, TalkFallbackStartMs + TalkFallbackLenMs, TalkFallbackStartMs + TalkFallbackLenMs);
    }

    private static int TalkLenMs(EmoteMap map, string clip) { var t = TalkTiming(map, clip); return t.End - t.Start; }

    /// <summary>WPF PlanTalk (:917-944): a quick-opening first clip, then random clips until the line is covered.</summary>
    public static List<string> PlanTalk(EmoteMap map, double durationSec, Random random)
    {
        var pool = map.TalkPool.Where(map.Known.Contains).ToList();
        if (pool.Count == 0) return new List<string> { "talkA" };
        int vms = (int)Math.Round(Math.Max(0, durationSec) * 1000);

        var snappy = pool.Where(c => TalkTiming(map, c).Start <= TalkFastStartMs).ToList();
        string first = snappy.Count > 0 ? snappy[random.Next(snappy.Count)] : pool.OrderBy(c => TalkTiming(map, c).Start).First();

        var picks = new List<string> { first };
        int covered = TalkLenMs(map, first);
        var rest = pool.Where(c => c != first).ToList();
        for (int i = rest.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }
        foreach (var c in rest)
        {
            if (covered >= vms || picks.Count >= Math.Max(1, map.MaxTalkClips)) break;
            picks.Add(c);
            covered += TalkLenMs(map, c);
        }
        return picks;
    }

    /// <summary>WPF ResolveReaction (:888-904): stem prefix (longest first), then the mood's first token, else null.</summary>
    public static string? ResolveReaction(EmoteMap map, string? emotionLineId, string? mood)
    {
        if (!string.IsNullOrEmpty(emotionLineId))
        {
            var stem = emotionLineId.ToLowerInvariant();
            foreach (var kv in map.StemPrefix)
                if (stem.StartsWith(kv.Key, StringComparison.Ordinal) && map.Known.Contains(kv.Value))
                    return kv.Value;
        }
        if (!string.IsNullOrWhiteSpace(mood))
        {
            var token = mood.Split(',')[0].Trim();
            if (map.Mood.TryGetValue(token, out var clip) && map.Known.Contains(clip)) return clip;
        }
        return null;
    }

    /// <summary>WPF PickExpressive (:801-806): a random expressive clip, never the one on screen when another exists.</summary>
    public static string? PickExpressive(EmoteMap map, string? current, Random random)
    {
        var pool = map.Expressive.Where(c => map.Known.Contains(c) && c != current).ToList();
        if (pool.Count == 0) pool = map.Expressive.Where(map.Known.Contains).ToList();
        return pool.Count == 0 ? null : pool[random.Next(pool.Count)];
    }

    /// <summary>WPF PickWeightedIdle (:1221-1234).</summary>
    public static string PickWeightedIdle(EmoteMap map, string? current, Random random)
    {
        if (map.Idle.Count == 0) return "idle";
        var pool = map.Idle.Where(x => x.Clip != current).ToList();
        if (pool.Count == 0) pool = map.Idle;
        int total = pool.Sum(x => Math.Max(1, x.Weight));
        int r = random.Next(total);
        foreach (var (clip, weight) in pool)
        {
            r -= Math.Max(1, weight);
            if (r < 0) return clip;
        }
        return pool[0].Clip;
    }

    /// <summary>WPF CurrentClipRemainingHold (:753-758).</summary>
    public static int RemainingHoldMs(EmoteMap map, string? currentClip, long elapsedMs)
        => currentClip == null ? 0 : (int)Math.Clamp(map.MinClipMs - elapsedMs, 0, map.MinClipMs);

    /// <summary>
    /// WPF CircePlayEmote (:627-648) and CirceSilentEmote (:654-658): a non-verbal or held silent line
    /// plays one clip; a spoken line plays talk clips sized to the voice, then a reaction.
    /// </summary>
    public static EmoteLineDecision PlanLine(EmoteMap map, string? emotionLineId, string? audioPath, string? text, string? mood,
        bool silent, double audioDurationSec, string? currentClip, int remainingHoldMs, Random random)
    {
        if (silent)
            return ReactionOnly(ResolveReaction(map, emotionLineId, mood) ?? PickExpressive(map, currentClip, random) ?? PickWeightedIdle(map, currentClip, random),
                NonverbalLeadInMs, remainingHoldMs);

        double durationSec = !string.IsNullOrEmpty(audioPath) ? audioDurationSec : EstimateDurationSec(text);
        if (durationSec <= 0) durationSec = EstimateDurationSec(text);

        if (IsNonverbal(text, audioPath, durationSec, map.NonverbalMaxSec))
            return ReactionOnly(PickExpressive(map, currentClip, random) ?? PickWeightedIdle(map, currentClip, random), NonverbalLeadInMs, remainingHoldMs);

        var talk = PlanTalk(map, durationSec, random);
        var reaction = ResolveReaction(map, emotionLineId, mood) ?? PickExpressive(map, currentClip, random) ?? PickWeightedIdle(map, currentClip, random);
        return PlanTalkSequence(map, talk, reaction, durationSec, remainingHoldMs);
    }

    /// <summary>WPF StartReactionOnly (:734-750): one clip after the hold, the audio waits for it.</summary>
    public static EmoteLineDecision ReactionOnly(string clip, int leadInMs, int remainingHoldMs, bool skipHold = false)
    {
        int defer = skipHold ? 0 : remainingHoldMs;
        return new EmoteLineDecision
        {
            ReactionOnly = true, FirstClip = clip, StartDelayMs = defer, SkipHold = skipHold,
            AudioLeadInMs = Math.Clamp(defer + leadInMs, 0, MaxAudioLeadInMs),
        };
    }

    /// <summary>
    /// WPF StartTalkSequence (:669-728): the voice fires at once, the first talk clip joins after
    /// max(hold, talkStartDelayMs), each next clip opens its mouth where the last one's talking ends,
    /// and the reaction comes talkLeadOutMs before the line ends. A line too short for a talk window
    /// holds the reaction for the whole line instead.
    /// </summary>
    public static EmoteLineDecision PlanTalkSequence(EmoteMap map, List<string> talk, string reaction, double durationSec, int remainingHoldMs)
    {
        if (talk.Count == 0) talk = new List<string> { "talkA" };
        int vms = (int)Math.Round(Math.Max(0, durationSec) * 1000);
        int startDelay = Math.Max(remainingHoldMs, map.TalkStartDelayMs);

        if (vms - startDelay - map.TalkLeadOutMs < MinTalkWindowMs)
        {
            var only = ReactionOnly(reaction, 0, remainingHoldMs);
            return new EmoteLineDecision { ReactionOnly = true, FirstClip = only.FirstClip, StartDelayMs = only.StartDelayMs, AudioLeadInMs = 0 };
        }

        var schedule = new List<EmoteStep>();
        long deadline = vms - map.TalkLeadOutMs - startDelay;
        var t0 = TalkTiming(map, talk[0]);
        long coveredEnd = t0.End, lastStart = 0;
        for (int i = 1; i < talk.Count; i++)
        {
            var ti = TalkTiming(map, talk[i]);
            long at = Math.Max(lastStart + map.MinClipMs, coveredEnd - ti.Start);
            if (at >= deadline) break;
            schedule.Add(new EmoteStep(at, talk[i], false));
            lastStart = at;
            coveredEnd = at + ti.End;
        }
        if (coveredEnd + 250 < deadline)
        {
            long at = Math.Max(lastStart + map.MinClipMs, coveredEnd - TalkTiming(map, talk[^1]).Start);
            if (at < deadline) schedule.Add(new EmoteStep(at, talk[^1], false));
        }
        schedule.Add(new EmoteStep(deadline, reaction, true));
        return new EmoteLineDecision { ReactionOnly = false, FirstClip = talk[0], StartDelayMs = startDelay, AudioLeadInMs = 0, Schedule = schedule };
    }
}
