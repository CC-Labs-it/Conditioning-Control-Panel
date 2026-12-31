// Pokes on her in the tube (owner 2026-12-15, on the test page: "remove chest n hips , the rest is cool"). With her poke
// clips a click picks its reaction by where it lands on her (Core TubePoke): head = pat, face = face, tummy = laugh, the
// tummy again within the run = tickle, legs and feet = startle; chest and hips do nothing, she keeps doing what she was
// doing. The 5th poke in a run says no, the 6th turns away and she ignores pokes for 5 s, then forgives.
//
// A reaction starts at once: the 2 s clip hold and the 3 s click cooldown are for the random click emote, not for a poke,
// and a running clip gives way with a short cross-fade. Laugh and tickle play her recorded laughs (the giggle clip's pool)
// under the giggle's own volume, mute and quiet rules. Every other click effect stays (HandleAvatarClick). A set without
// every poke clip (an older cached look, a pack built before them, every other companion) keeps the random click emote.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private readonly TubePoke.Ladder _pokeLadder = new();
    private readonly List<IDisposable> _pokeLaughTimers = new();

    /// <summary>Whether her set carries every poke clip (a seam: tests say yes).</summary>
    internal Func<bool> PokeClipsAvailable { get; set; } = static () => false;

    /// <summary>Her recorded laughs for laugh and tickle (a seam): the giggle clip's pool in her set.</summary>
    internal Func<IReadOnlyList<string>?> PokeLaughPool { get; set; } = static () => null;

    internal TubePoke.Ladder PokeLadder => _pokeLadder;

    private void InitPokes()
    {
        PokeClipsAvailable = HerPokeClips;
        PokeLaughPool = () => _emoteMap is { } map && _rainFolder == Avatar3dShipped.EmotesFolder
            && map.ClipSounds.TryGetValue("giggle", out var s) && s.Pool.Count > 0 ? s.Pool : null;
    }

    /// <summary>Her clip at <paramref name="clip"/> for the look she wears: a baked look's own pack must carry it (it never
    /// borrows the start look's, which wears other clothes).</summary>
    private bool HerSetHas(string clip)
    {
        if (_rainMap == null || _rainFolder != Avatar3dShipped.EmotesFolder) return false;
        if (Avatar3dShipped.Look is { } look) return look.Pack.Has(Avatar3dPack.EmotesPrefix + clip + ".webp");
        try { return ShippedAsset.ResolveUri($"{_rainFolder}/{clip}.webp") != null; }
        catch (Exception ex) { Serilog.Log.Debug("Avatar tube: clip lookup failed ({Error})", ex.Message); return false; }
    }

    /// <summary>Where her body stands in the clips she plays (a seam).</summary>
    internal Func<TubePoke.Stand> PokeStand { get; set; } = HerStand;

    private static (string Hash, TubePoke.Stand Stand)? _herStand;

    private static TubePoke.Stand HerStand()
    {
        if (Avatar3dShipped.Look is not { } look) return TubePoke.Stand.Plain;
        if (_herStand is { } known && known.Hash == look.Hash) return known.Stand;
        var stand = TubePoke.Stand.Plain;
        try
        {
            if (look.Pack.Has(Avatar3dLookBakeJob.StandFile))
            {
                using var reader = new System.IO.StreamReader(look.Pack.ReadToMemory(Avatar3dLookBakeJob.StandFile));
                stand = TubePoke.Stand.Read(Newtonsoft.Json.Linq.JObject.Parse(reader.ReadToEnd())) ?? stand;
            }
        }
        catch (Exception ex) { Serilog.Log.Debug("Avatar tube: where she stands did not load ({Error})", ex.Message); }
        _herStand = (look.Hash, stand);
        return stand;
    }

    private bool HerPokeClips() => TubePoke.Clips.All(HerSetHas);

    /// <summary>Where <paramref name="at"/> (window DIP) lands in her clip's own pixels, or null off her layer.</summary>
    internal Point? PokeClipPoint(Point at)
    {
        var img = PokeLayer();
        if (img == null) return null;
        var local = this.TranslatePoint(at, img);
        if (local is not { } p) return null;
        double w = img.Bounds.Width, h = img.Bounds.Height;
        double s = Math.Min(w / TubePoke.ClipWidth, h / TubePoke.ClipHeight);
        if (!(s > 0)) return null;
        double ox = (w - TubePoke.ClipWidth * s) / 2, oy = (h - TubePoke.ClipHeight * s) / 2;
        return new Point((p.X - ox) / s, (p.Y - oy) / s);
    }

    /// <summary>The clip layer whose box maps a click. A layer made visible by the last clip swap has no layout until the
    /// next pass, so a click in that first frame finds it without bounds; both clip layers share one slot and one picture
    /// size, so the other layer's box is the same place on screen.</summary>
    private Image? PokeLayer()
    {
        Image? Laid(string name) => this.FindControl<Image>(name) is { Bounds: { Width: > 0, Height: > 0 } } img ? img : null;
        return Laid(RainActiveImageName) ?? Laid(_rainLayer == 0 ? "ImgAvatarAnimatedB" : "ImgAvatarAnimated");
    }

    /// <summary>A click on her at <paramref name="at"/>. True when her pokes took it (a reaction, or nothing on chest and
    /// hips); false when her set has no poke clips and the random click emote plays as before.</summary>
    internal bool PokeAt(Point at)
    {
        if (!IsVisible || _rainMap == null || _avatarSetsClosed || !PokeClipsAvailable()) return false;
        string? clip = null;
        if (PokeClipPoint(at) is { } p)
        {
            var (x, y) = PokeStand().Map(p.X, p.Y);   // tall boots or a hat move her on the picture
            clip = _pokeLadder.Poke(TubePoke.Zone(x, y), RainClock());
        }
        if (clip == null) return true;
        _rainClickTick = RainClock();
        StopTalkSequence();   // as a click emote does: her own reaction interrupts an in-flight spoken line
        _lineHeldSilent = false;
        _rainHold?.Dispose(); _rainHold = null; ++_rainHoldVersion; _rainPending = null;   // no hold for a poke
        bool interrupt = _rainClip != null && RainActivePlayer is { IsComplete: false };
        _ = PlayRainClip(clip, interrupt ? GentleVisuals.FadeMs(TubePoke.CrossFadeMs) : 0);
        return true;
    }

    /// <summary>Called as <paramref name="clip"/> goes up: her laughs for laugh and tickle.</summary>
    private void ArmPokeLaughs(string clip, int version)
    {
        var times = TubePoke.LaughTimes(clip);
        if (times.Count == 0 || PokeLaughPool() is not { } pool) return;
        int stopGeneration = _speechStopGeneration;
        foreach (var t in times)
        {
            IDisposable? timer = null;
            timer = ClipSoundScheduler(() =>
            {
                if (timer != null) _pokeLaughTimers.Remove(timer);
                if (version != _rainVersion || stopGeneration != _speechStopGeneration || _avatarSetsClosed || !string.Equals(_rainClip, clip, StringComparison.Ordinal)) return;
                PlayClipSound(pool);
            }, TimeSpan.FromMilliseconds(t));
            _pokeLaughTimers.Add(timer);
        }
    }

    private void CancelPokeLaughs()
    {
        foreach (var t in _pokeLaughTimers) t.Dispose();
        _pokeLaughTimers.Clear();
    }

    internal bool PokeLaughPending => _pokeLaughTimers.Count > 0;

    /// <summary>Panic: a poke clip stops at once (she is back on her rest pose), its laughs with it, and the run is forgotten.</summary>
    private void PanicStopPoke()
    {
        _pokeLadder.Reset();
        CancelPokeLaughs();
        if (_rainClip != null && TubePoke.Clips.Contains(_rainClip) && IsVisible && _rainMap != null) _ = PlayRainClip(PickRainIdle(), 0);
    }
}
