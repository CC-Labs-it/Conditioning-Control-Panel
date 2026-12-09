using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Content;
using NAudio.Wave;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// THE SPOKEN WORD (CONTRACT 10.21) on this head, WPF <c>Services/BackRoom/BackRoomVoice.cs</c> (7.4.5). The host owns
/// the line and only a RECORDED clip ever says it (owner, 2026-09-25): a phrase with no clip stays silent and the page
/// only draws it. The order is the WPF one:
/// <list type="number">
/// <item><b>clip</b>: the player's own audio for the phrase. An enabled keyword trigger whose keyword is the phrase and
/// that carries a PlayAudio action (or the legacy <c>AudioFilePath</c>) wins; else the linked-audio search
/// (<see cref="SubliminalWhisper.FindLinkedAudio"/>: the active mod's <c>resources/sounds/flashes_audio</c>, then
/// <c>Resources/sub_audio</c> only for a mod that may borrow those clips (<c>SpokenClipRule</c>: never CCP Default or
/// Locked), then the neutral Circe recording).</item>
/// <item><b>preset</b>: a bundled Back Room word clip, <c>Resources/Audio/backroom/words/words.json</c>.</item>
/// <item><b>none</b>: nothing has a recording, so the word stays SILENT.</item>
/// </list>
///
/// <para>The clip plays through the app's one-shot player (<see cref="CoreAudio.PlayStoppable"/>, WPF
/// <c>App.Audio.PlayOneShot</c>) at the room's own subliminal level, <c>(BackRoomSubVolume / 100)^1.5</c>, or
/// Breakout's <c>BreakoutSubVolume</c> for the Breakout page; no master volume and no ducking, exactly as WPF. A new
/// word cuts the one before it (one line for the app, as WPF's one host has).</para>
///
/// <para>The reversal easter egg is real: the decoded samples are written back to front into a cached wav. WPF decodes
/// with NAudio's AudioFileReader (Windows codecs); this head decodes mp3 with NLayer and wav with NAudio's reader, which
/// both run on Linux, and a format neither reads plays forwards, as a failed WPF decode does.</para>
///
/// <para>Does file I/O and decoding: the bridge calls it off the UI thread.</para>
/// </summary>
internal sealed class BackRoomVoice : IBackRoomVoice
{
    internal const string WordsFolder = SubliminalWhisper.WordsFolder;
    internal const string ManifestName = SubliminalWhisper.ManifestName;

    /// <summary>Longer than any word the deal can hold; a pasted paragraph is never looked up.</summary>
    internal const int MaxTextLength = 200;
    /// <summary>A reversal decodes the whole clip into memory; 60 s of stereo 48 kHz floats is the cap.</summary>
    internal const int MaxReverseSamples = 60 * 48000 * 2;
    /// <summary>The one-shot player's tag, as WPF's.</summary>
    internal const string Tag = "br-word";

    private readonly Func<string, string?> _clip;
    private readonly Func<string, string?> _preset;
    private readonly Func<string, string?> _reverse;
    private readonly Func<string, int> _durationMs;
    private readonly Func<string, bool> _play;
    private readonly Action _stop;
    private readonly Action<string>? _log;

    /// <summary>The app's live sources. <paramref name="breakout"/> picks Breakout's own subliminal level
    /// (WPF <c>BackRoomHostService.SubVolume(s, IsBreakoutActive)</c>).</summary>
    public BackRoomVoice(bool breakout = false)
        : this(FindPlayerClip, SubliminalWhisper.FindPresetClip, ReverseToCache, ProbeDurationMs,
               path => PlayThroughApp(path, breakout), StopApp, msg => Log.Debug("BackRoomVoice: {Msg}", msg))
    {
    }

    /// <summary>Seams for the suite: every source and sink the chain reads is passed in.</summary>
    internal BackRoomVoice(Func<string, string?> clip, Func<string, string?> preset,
        Func<string, string?> reverse, Func<string, int> durationMs, Func<string, bool> play, Action stop,
        Action<string>? log = null)
    {
        _clip = clip;
        _preset = preset;
        _reverse = reverse;
        _durationMs = durationMs;
        _play = play;
        _stop = stop;
        _log = log;
    }

    // ============================ the chain (WPF BackRoomVoice.cs:84-149) ============================

    internal static string Normalize(string? text) => SubliminalWhisper.Normalize(text);

    /// <summary>The preset clip's file stem ("Let Go!" -&gt; <c>let-go</c>).</summary>
    internal static string Slug(string? text) => Normalize(text).Replace(' ', '-');

    /// <summary>Which recording owns this phrase, and the file behind it: the player's clip, then the bundled preset,
    /// else "none" (silent).</summary>
    internal static (string Source, string? Path) Resolve(string text,
        Func<string, string?> clip, Func<string, string?> preset)
    {
        var key = Normalize(text);
        if (key.Length == 0) return ("none", null);
        if (Try(clip, text) is { } c) return ("clip", c);
        if (Try(preset, key) is { } p) return ("preset", p);
        return ("none", null);

        static string? Try(Func<string, string?> f, string arg)
        {
            try { var s = f(arg); return string.IsNullOrWhiteSpace(s) ? null : s; }
            catch { return null; }
        }
    }

    public BackRoomVoiceAck Speak(string text, bool reversed, int seed)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength) return new("none", 0);
            var (source, path) = Resolve(text, _clip, _preset);
            if (path == null) return new("none", 0);

            if (reversed)
            {
                string? flipped = null;
                try { flipped = _reverse(path); } catch (Exception ex) { _log?.Invoke("reverse failed (" + ex.GetType().Name + ")"); }
                // A reversal that could not be rendered still plays forwards: the page has already mirrored
                // and reversed the spelling, so the beat is not silent either way.
                if (flipped != null) path = flipped;
            }

            int ms = 0;
            try { ms = _durationMs(path); } catch { ms = 0; }

            // A muted room still owns the word: the source is reported with no duration.
            bool played;
            try { played = _play(path); }
            catch (Exception ex) { _log?.Invoke("play failed (" + ex.GetType().Name + ")"); played = false; }

            _log?.Invoke("word spoke " + source + (reversed ? " reversed" : "") + " " + ms + " ms");
            return new(source, played ? ms : 0);
        }
        catch (Exception ex)
        {
            _log?.Invoke("speak threw (" + ex.GetType().Name + ")");
            return new("none", 0);
        }
    }

    public void Stop()
    {
        try { _stop(); } catch (Exception ex) { _log?.Invoke("stop threw (" + ex.GetType().Name + ")"); }
    }

    // ============================ 1. the player's own clip (WPF :151-197) ============================

    /// <summary>The settings the trigger lookup reads (a seam for the suite).</summary>
    internal static Func<AppSettings?> Settings = () => CoreSettings.Current;

    /// <summary>The linked-audio search: active mod, the shared clips when the mod may borrow them, the neutral
    /// voice (WPF <c>KeywordTriggerService.FindLinkedAudio</c>, the order in <c>SpokenClipRule</c>).</summary>
    internal static Func<string, string?> LinkedAudio = text => SubliminalWhisper.FindLinkedAudio(text,
        SubliminalWhisper.ModAudioDir(App.Mods?.ActiveMod?.InstalledPath), SubliminalWhisperShow.SubAudioDir, App.Mods?.ActiveModId);

    /// <summary>An ENABLED keyword trigger for the phrase wins (its first enabled PlayAudio action, else the legacy flat
    /// field); otherwise the app's linked-audio search.</summary>
    internal static string? FindPlayerClip(string text)
    {
        var key = Normalize(text);
        try
        {
            foreach (var t in Settings()?.KeywordTriggers ?? new List<KeywordTrigger>())
            {
                if (t == null || !t.Enabled || Normalize(t.Keyword) != key) continue;
                var fromAction = t.Actions?
                    .OfType<PlayAudioAction>()
                    .Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.FilePath))
                    .Select(a => ResolveRelative(a.FilePath!))
                    .FirstOrDefault(File.Exists);
                if (fromAction != null) return fromAction;
                if (!string.IsNullOrWhiteSpace(t.AudioFilePath))
                {
                    var flat = ResolveRelative(t.AudioFilePath!);
                    if (File.Exists(flat)) return flat;
                }
            }
        }
        catch (Exception ex) { Log.Debug("BackRoomVoice: trigger clip lookup failed ({Type})", ex.GetType().Name); }

        try
        {
            var linked = LinkedAudio(text);
            if (!string.IsNullOrWhiteSpace(linked) && File.Exists(linked)) return linked;
        }
        catch (Exception ex) { Log.Debug("BackRoomVoice: linked audio lookup failed ({Type})", ex.GetType().Name); }
        return null;
    }

    /// <summary>WPF <c>KeywordTriggerService.ResolveAudioPath</c>: rooted paths pass through, a relative one is looked
    /// for under Resources then Resources/sub_audio.</summary>
    internal static string ResolveRelative(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        var res = ContentLocator.Resolve(Path.Combine("Resources", path));
        if (File.Exists(res)) return res;
        var sub = ContentLocator.Resolve(Path.Combine("Resources", "sub_audio", path));
        return File.Exists(sub) ? sub : path;
    }

    // ============================ 3. the render cache (WPF :209-224) ============================

    internal static string CacheRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-backroom-voice");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CachePath(string kind, string of)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(of))).ToLowerInvariant()[..24];
        return Path.Combine(CacheRoot(), kind + "-" + hash + ".wav");
    }

    // ============================ the easter egg: real backwards audio (WPF :226-264) ============================

    /// <summary>The clip decoded, its sample FRAMES written back to front (so stereo stays stereo), and cached as a wav.
    /// Null when the clip cannot be decoded or is longer than the cap.</summary>
    internal static string? ReverseToCache(string source)
    {
        string target;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(source).Ticks.ToString(CultureInfo.InvariantCulture);
            target = CachePath("rev", source + "|" + stamp);
            if (File.Exists(target)) return target;
        }
        catch { return null; }

        if (Decode(source) is not { } clip) return null;
        var (flat, channels, rate) = clip;
        int frames = flat.Length / channels;
        if (frames < 2) return null;
        for (int i = 0, j = frames - 1; i < j; i++, j--)
            for (int c = 0; c < channels; c++)
                (flat[i * channels + c], flat[j * channels + c]) = (flat[j * channels + c], flat[i * channels + c]);

        var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
        var temp = target + ".part";
        using (var writer = new WaveFileWriter(temp, format)) writer.WriteSamples(flat, 0, frames * channels);
        File.Move(temp, target, overwrite: true);
        return target;
    }

    /// <summary>Interleaved float samples of an mp3 (NLayer) or a wav (NAudio), capped at
    /// <see cref="MaxReverseSamples"/>; null for anything else or past the cap.</summary>
    internal static (float[] Samples, int Channels, int Rate)? Decode(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var samples = new List<float>(1 << 16);
        var buffer = new float[8192];
        int n, channels, rate;
        if (ext == ".mp3")
        {
            using var mp3 = new NLayer.MpegFile(path);
            channels = Math.Max(1, mp3.Channels);
            rate = mp3.SampleRate;
            while ((n = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < n; i++) samples.Add(buffer[i]);
                if (samples.Count > MaxReverseSamples) return null;
            }
        }
        else if (ext == ".wav")
        {
            using var wav = new WaveFileReader(path);
            channels = Math.Max(1, wav.WaveFormat.Channels);
            rate = wav.WaveFormat.SampleRate;
            var provider = wav.ToSampleProvider();
            while ((n = provider.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < n; i++) samples.Add(buffer[i]);
                if (samples.Count > MaxReverseSamples) return null;
            }
        }
        else return null;
        return (samples.ToArray(), channels, rate);
    }

    // ============================ the app's own audio path (WPF :266-309) ============================

    /// <summary>How long the clip runs, 0 when it cannot be read, capped at 60 s (WPF AudioFileReader.TotalTime). An mp3
    /// and a wav are read from their headers here; another format asks LibVLC, which reads what the player will.</summary>
    internal static int ProbeDurationMs(string path)
    {
        try
        {
            double ms;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".mp3") { using var mp3 = new NLayer.MpegFile(path); ms = mp3.Duration.TotalMilliseconds; }
            else if (ext == ".wav") { using var wav = new WaveFileReader(path); ms = wav.TotalTime.TotalMilliseconds; }
            else
            {
                var probe = Task.Run(() => BubbleAvatarEgg.ClipDuration(path));
                ms = probe.Wait(TimeSpan.FromSeconds(2)) && probe.Result is { } secs ? secs * 1000 : 0;
            }
            return (int)Math.Clamp(ms, 0, 60_000);
        }
        catch { return 0; }
    }

    private static readonly object HandleGate = new();
    private static Action? _handle;

    /// <summary>The level the word plays at: the room's (or Breakout's) own subliminal level on the 1.5 curve, never
    /// the master volume (WPF PlayThroughApp, :292-302: the room carries its own three levels).</summary>
    internal static float Level(AppSettings? s, bool breakout)
    {
        var sub = ((breakout ? s?.BreakoutSubVolume : s?.BackRoomSubVolume) ?? 100) / 100.0f;
        return (float)Math.Pow(Math.Clamp(sub, 0f, 1f), 1.5);
    }

    /// <summary>Through the app's one-shot player at <see cref="Level"/>. A new word cuts the one before it. False when
    /// nothing will play: a deliberate mute (level 0), or the player refused the clip (it reports that by finishing at
    /// once, on the calling thread, which is when WPF's PlayOneShot hands back no handle).</summary>
    internal static bool PlayThroughApp(string path, bool breakout)
    {
        StopApp();
        var volume = Level(Settings(), breakout);
        if (volume <= 0f) return false;   // a deliberate mute: the host still owns the word, it is just silent
        var state = new PlayState();
        var stop = CoreAudio.PlayStoppable(path, volume, Tag, null, () => { if (!Volatile.Read(ref state.Returned)) state.Refused = true; });
        Volatile.Write(ref state.Returned, true);
        if (state.Refused) return false;
        lock (HandleGate) _handle = stop;
        return true;
    }

    private sealed class PlayState { public bool Returned; public volatile bool Refused; }

    internal static void StopApp()
    {
        Action? h;
        lock (HandleGate) { h = _handle; _handle = null; }
        try { h?.Invoke(); } catch (Exception ex) { Log.Debug(ex, "BackRoomVoice: stop failed"); }
    }
}
