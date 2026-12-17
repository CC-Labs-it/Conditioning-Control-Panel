using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services.BackRoom;

// WPF BackRoomHostService.cs:46,58,156,171,723.
public static class BackRoomWire
{
    public static object GatesWire(AppSettings? s) => new {
        flash = true, subliminal = true, spiral = true, brainDrain = true,
        tunnel = s?.BackRoomTunnel ?? false, melt = s?.BackRoomMelt ?? false
    };
    public static string IntensityChoiceWire(AppSettings? s) =>
        (s?.BackRoomFxIntensity ?? BackRoomFxIntensity.Normal).ToString().ToLowerInvariant();
    public static string IntensityWire(AppSettings? s, MotionLevel motion) =>
        motion == MotionLevel.Full ? IntensityChoiceWire(s) : "calm";
    public static string EffectiveMediaSource(AppSettings? s)
    {
        var chosen = s?.BackRoomMediaSource ?? "auto";
        var resolved = chosen == "auto" ? (s?.MediaSource ?? "local") : chosen;
        return resolved is "online" or "mixed" && !(s?.HasRemoteMediaConsent ?? false) ? "local" : resolved;
    }
    public static object MediaWire(AppSettings? s) => new {
        source = s?.BackRoomMediaSource ?? "auto", effective = EffectiveMediaSource(s),
        subs = (s?.BackRoomMediaSubs ?? new List<string>()).ToArray(),
        off = (s?.BackRoomMediaSubsOff ?? new List<string>()).ToArray(),
        cap = AppSettings.BackRoomMediaSubCap, consented = s?.HasRemoteMediaConsent ?? false,
        ratio = s?.RemoteMediaRatio ?? 30
    };

    // WPF BackRoomHostService.cs:179-190 AudioWire: the room's (or the standalone Breakout page's) three levels as 0..1.
    public static object AudioWire(AppSettings? s, bool breakout = false) => new {
        sub = ((breakout ? s?.BreakoutSubVolume : s?.BackRoomSubVolume) ?? 100) / 100.0,
        sfx = ((breakout ? s?.BreakoutSfxVolume : s?.BackRoomSfxVolume) ?? 100) / 100.0,
        music = ((breakout ? s?.BreakoutMusicVolume : s?.BackRoomMusicVolume) ?? 15) / 100.0
    };

    // WPF BackRoomHostService.cs:95-110 SettingsFrameProperties: the settings whose change pushes a full settings frame.
    public static readonly HashSet<string> SettingsFrameProperties = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.MotionLevel), nameof(AppSettings.GentleVisuals), nameof(AppSettings.BackRoomFxIntensity),
        nameof(AppSettings.BackRoomTunnel), nameof(AppSettings.BackRoomMelt), nameof(AppSettings.BackRoomInvertLook),
        nameof(AppSettings.BackRoomMediaSource), nameof(AppSettings.BackRoomMediaSubs), nameof(AppSettings.BackRoomMediaSubsOff),
        nameof(AppSettings.BackRoomSubVolume), nameof(AppSettings.BackRoomSfxVolume), nameof(AppSettings.BackRoomMusicVolume),
        nameof(AppSettings.BreakoutSubVolume), nameof(AppSettings.BreakoutSfxVolume), nameof(AppSettings.BreakoutMusicVolume),
        nameof(AppSettings.MediaSource), nameof(AppSettings.RemoteMediaRatio),
    };

    // WPF BackRoomHostService.cs:806-815: a niche, source or consent change makes the warm remote pool stale, so it is
    // released and warmed again (consent withdrawn included: the pool then holds pictures the player said no to).
    public static readonly HashSet<string> RepoolProperties = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.BackRoomMediaSubs), nameof(AppSettings.BackRoomMediaSubsOff), nameof(AppSettings.BackRoomMediaSource),
        nameof(AppSettings.MediaSource), nameof(AppSettings.RemoteMediaConsented), nameof(AppSettings.FypOnlineConsented),
    };

    // WPF BackRoomHostService.cs:64-91,123-150 ApplyRoomOption: a validated room-option written to the settings.
    // A standalone Breakout page keeps its own three levels; every other option is the room's shared setting.
    public static void ApplyRoomOption(AppSettings s, BackRoomBridge.RoomOption option, bool breakout = false)
    {
        if (breakout)
        {
            switch (option.Key)
            {
                case BackRoomBridge.OptionSubVolume when option.Level is { } bsub: s.BreakoutSubVolume = bsub; return;
                case BackRoomBridge.OptionSfxVolume when option.Level is { } bsfx: s.BreakoutSfxVolume = bsfx; return;
                case BackRoomBridge.OptionMusicVolume when option.Level is { } bmus: s.BreakoutMusicVolume = bmus; return;
            }
        }
        switch (option.Key)
        {
            case BackRoomBridge.OptionTunnel: s.BackRoomTunnel = option.On; break;
            case BackRoomBridge.OptionMelt: s.BackRoomMelt = option.On; break;
            case BackRoomBridge.OptionInvertLook: s.BackRoomInvertLook = option.On; break;
            case BackRoomBridge.OptionWelcomeSeen: s.BackRoomWelcomeSeen = option.On; break;
            case BackRoomBridge.OptionIntensity when option.Intensity is { } i: s.BackRoomFxIntensity = i; break;
            case BackRoomBridge.OptionMediaSource when option.Text is { } src: s.BackRoomMediaSource = src; break;
            case BackRoomBridge.OptionSubVolume when option.Level is { } sub: s.BackRoomSubVolume = sub; break;
            case BackRoomBridge.OptionSfxVolume when option.Level is { } sfx: s.BackRoomSfxVolume = sfx; break;
            case BackRoomBridge.OptionMusicVolume when option.Level is { } mus: s.BackRoomMusicVolume = mus; break;
            case BackRoomBridge.OptionSubAdd when option.Text is { } add: AddNiche(s, add); break;
            case BackRoomBridge.OptionSubRemove when option.Text is { } drop: RemoveNiche(s, drop); break;
            case BackRoomBridge.OptionSubToggle when option.Text is { } flip: ToggleNiche(s, flip); break;
        }
    }

    // Niche names match case-insensitively; a disabled niche keeps its place, a removed one loses its disabled flag.
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void AddNiche(AppSettings s, string name)
    {
        var subs = new List<string>(s.BackRoomMediaSubs);
        if (subs.Exists(x => Same(x, name)) || subs.Count >= AppSettings.BackRoomMediaSubCap) return;
        subs.Add(name);
        s.BackRoomMediaSubs = subs;
    }

    private static void RemoveNiche(AppSettings s, string name)
    {
        var subs = new List<string>(s.BackRoomMediaSubs);
        if (subs.RemoveAll(x => Same(x, name)) == 0) return;
        s.BackRoomMediaSubs = subs;
        var off = new List<string>(s.BackRoomMediaSubsOff);
        if (off.RemoveAll(x => Same(x, name)) > 0) s.BackRoomMediaSubsOff = off;
    }

    private static void ToggleNiche(AppSettings s, string name)
    {
        if (!s.BackRoomMediaSubs.Exists(x => Same(x, name))) return;
        var off = new List<string>(s.BackRoomMediaSubsOff);
        if (off.RemoveAll(x => Same(x, name)) == 0) off.Add(name);
        s.BackRoomMediaSubsOff = off;
    }
}
