// Her giggle aloud in the tube (owner pick 2026-12-10, final): the 3D companion's giggle clip is the recorded light laugh,
// hand to her mouth, and one of her nine recorded laughs plays with it, 1.1 s in, where the clip's mouth starts (her
// clip_timing.json: soundStartMs and soundPool, Core ClipSound). The laughs ship inside her encrypted pack and play from
// memory through the app's one-shot player (CoreAudio.PlayStoppableBytes), never a loose file.
//
// Heard only on mods whose giggle sounds are on (ModAudioPolicy.SuppressesGiggleSfx: never on CCP Default or a Bambi mod),
// never over a spoken line's own audio or canned giggle, never for a line held silent while the show runs, never while
// the tube is hidden or muted. Panic, closing the tube, Mute Voice Lines and the next line cut it like her voice (it
// takes the spoken handle); the next clip, a hidden tube or a panic before the sound starts drop it.

using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private IDisposable? _clipSoundTimer;
    private string? _lastClipSound;
    private long _cannedGiggleTick = long.MinValue / 4;
    private bool _lineHeldSilent;

    /// <summary>Timer seam for the clip's sound start (tests fire it by hand).</summary>
    internal Func<Action, TimeSpan, IDisposable> ClipSoundScheduler = static (action, delay) => DispatcherTimer.RunOnce(action, delay);

    /// <summary>Her sound by file name, decrypted into memory (a seam: tests hand in bytes).</summary>
    internal Func<string, byte[]?> ClipSoundSource = static name => Helpers.Avatar3dShipped.ReadSound(name);

    /// <summary>Plays the bytes (name, gain, tag) and returns the stop (a seam: tests capture the call).</summary>
    internal Func<byte[], string, float, string, Action> ClipSoundPlayer = static (data, name, gain, tag) => CoreAudio.PlayStoppableBytes(data, name, gain, tag);

    /// <summary>The mod the giggle rule asks about (a seam: tests pick the mod).</summary>
    internal Func<string?> ClipSoundMod = static () => CoreMods.ActiveModId;

    /// <summary>Whether the mod's own registry row carries her set (a seam). A mod that has her only by the Customise
    /// tick has no clips of hers, so she keeps quiet there (Core Avatar3dOnMod.LaughsSilenced).</summary>
    internal Func<string?, bool> ClipSoundCarriesHer = static mod => !string.IsNullOrEmpty(EmoteGenerationFolder(mod, AvatarGenerationRule.V2));

    /// <summary>The last sound the clip played (tests), and whether one is waiting for its start.</summary>
    internal string? LastClipSound => _lastClipSound;
    internal bool ClipSoundPending => _clipSoundTimer != null;

    /// <summary>Called as <paramref name="clip"/> goes up: arms its sound when her set names one.</summary>
    private void ArmClipSound(string clip, int version)
    {
        CancelClipSound();
        if (_emoteMap is not { } map || !string.Equals(_rainFolder, Helpers.Avatar3dShipped.EmotesFolder, StringComparison.Ordinal)
            || !map.ClipSounds.TryGetValue(clip, out var sound) || sound.Pool.Count == 0) return;
        int stopGeneration = _speechStopGeneration;
        _clipSoundTimer = ClipSoundScheduler(() =>
        {
            _clipSoundTimer = null;
            if (version != _rainVersion || stopGeneration != _speechStopGeneration || _avatarSetsClosed || !string.Equals(_rainClip, clip, StringComparison.Ordinal)) return;
            PlayClipSound(sound.Pool);
        }, TimeSpan.FromMilliseconds(Math.Max(0, sound.StartMs)));
    }

    private void CancelClipSound()
    {
        _clipSoundTimer?.Dispose();
        _clipSoundTimer = null;
        CancelPokeLaughs();
    }

    private void PlayClipSound(IReadOnlyList<string> pool)
    {
        try
        {
            float gain = CompanionVoiceGain.Current(CompanionVoiceGain.BarkTrim);   // her laughs sit at her lines' loudness
            bool shown = IsAvatarVisibleOnScreen && !Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted;
            if (!ClipSound.MayPlay(Avatar3dOnMod.LaughsSilenced(ClipSoundMod(), ClipSoundCarriesHer(ClipSoundMod())), gain, CoreAudio.IsOutputSuppressed, shown, IsMuted,
                    !SpokenAudioDone.IsCompleted || _speechLeadInPending, _lineHeldSilent, RainClock() - _cannedGiggleTick)) return;
            var name = ClipSound.Pick(pool, _lastClipSound, _random);
            if (name == null || ClipSoundSource(name) is not { } data) return;
            _lastClipSound = name;
            _stopSpoken();   // one clip at a time on the spoken handle (whatever it held has finished: see MayPlay)
            _stopSpoken = ClipSoundPlayer(data, name, gain, "giggle (her laugh)");
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "AvatarTube: her laugh could not play"); }
    }

    /// <summary>A canned giggle the line played itself: her clip's laugh keeps quiet for a moment after it.</summary>
    private void NoteCannedGiggle() => _cannedGiggleTick = RainClock();
}
