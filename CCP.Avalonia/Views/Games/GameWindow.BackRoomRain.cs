using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.BackRoom;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.BackRoom.Overlays;
using ConditioningControlPanel.Services.Flash;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    private BackRoomFx? _backRoomFx;
    private bool _roomMinimized;
    internal void RoomMinimizedChanged(bool minimized)
    {
        if (_roomMinimized == minimized) return;
        _roomMinimized = minimized;
        if (minimized) { _backRoomFx?.CancelAll(); if (IsBreakout) { StopBreakoutHaptic(); StopBreakoutVoice(); } }
        Post(new { type = "suspend", on = minimized, reason = "minimise" });
    }
    internal Func<BackRoomRainBridge> RainBridgeFactory = () => new BackRoomRainBridge();
    internal Func<BackRoomFlashBridge>? FlashBridgeFactory;
    internal readonly Dictionary<string, BackRoomMediaDeal> RoomFxDeals = new(StringComparer.Ordinal);
    internal Action<string, int, int, bool, int, int> RoomSubliminal = (text, opacity, hold, suppress, fadeIn, fadeOut) =>
        SubliminalWhisperShow.Custom(text, opacity, hold, suppress, fadeIn, fadeOut);
    internal Action StopRoomSubliminal = SubliminalWhisperShow.StopOneShots;
    internal Func<IFxScheduler> RoomFxSchedulerFactory = () => new RainScheduler();
    // WPF BackRoomFxServices.cs:39-43: a room picture pays as a flash image, base times the lucky flash roll.
    internal Action<int> RoomPictureXp = baseXp => CoreProgression.AddXP(baseXp * FlashFxRules.RollLucky(
        ConditioningControlPanel.Models.SkillTreeRules.HasSkill(CoreSettings.Current, FlashFxRules.LuckySkillId), 0, remixMirror: false, Random.Shared), "Flash");

    private BackRoomFlashBridge? _roomFlash;
    private BackRoomFlashBridge RoomFlash => _roomFlash ??= FlashBridgeFactory?.Invoke() ??
        new BackRoomFlashBridge(this, () => Chaos.ChaosRunHost.IsDescending, CorePaths.EffectiveAssets,
            RoomWebRoot, _server?.Port ?? 0, path => _server?.ResolveFile(path));

    /// <summary>The desktop half of the room's effects (WPF BackRoomFxServices :125-134, :262-349); tests swap it.</summary>
    internal Func<RoomDesktopFx>? DesktopFxFactory;
    private RoomDesktopFx? _roomDesktop;
    internal RoomDesktopFx RoomDesktop => _roomDesktop ??= DesktopFxFactory?.Invoke() ??
        new RoomDesktopFx(this, gif => RoomFlash.PicturePath(gif), ReadRoomViewport, RoomFxSchedulerFactory());

    private static string RoomWebRoot => Path.Combine(AppContext.BaseDirectory, "Resources", "web");

    // Every primitive is supported on this head now (WPF passes no filter either, BackRoomFxServices.cs:33).
    private BackRoomFx RoomFx => _backRoomFx ??= new BackRoomFx(new RainSink(RainBridgeFactory(), RoomFlash, RoomDesktop, RoomSubliminal, StopRoomSubliminal),
        RoomFxSchedulerFactory(), ReadRoomFxEnvironment, xp: RoomPictureXp);

    /// <summary>WPF BackRoomFxServices.ReadEnvironment (:66-72): the effective motion level, the room's intensity and
    /// the woven spiral source.</summary>
    internal static FxEnvironment ReadRoomFxEnvironment()
    {
        var spiralPath = CoreSettings.Current.SpiralPath;
        return new FxEnvironment(global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level,
            CoreSettings.Current.BackRoomFxIntensity, preset => WovenFor(preset, spiralPath));
    }

    // WPF :74-93: the woven spiral's file probes, kept per SpiralPath for five seconds (every fire and every tunnel
    // update, up to ten a second, reads the environment on the UI thread).
    private const int WovenCacheMs = 5000;
    private static readonly object WovenLock = new();
    private static readonly Dictionary<string, string?> WovenHits = new(StringComparer.Ordinal);
    private static string? _wovenFor;
    private static long _wovenAt = long.MinValue / 2;
    internal static Func<string, bool> WovenExists = File.Exists;
    private static Func<string, bool>? _wovenProbe;

    internal static string? WovenFor(string preset, string? spiralPath)
    {
        lock (WovenLock)
        {
            var now = Environment.TickCount64;
            if (_wovenFor != spiralPath || !ReferenceEquals(_wovenProbe, WovenExists) || now - _wovenAt > WovenCacheMs)
            { WovenHits.Clear(); _wovenFor = spiralPath; _wovenProbe = WovenExists; _wovenAt = now; }
            preset = BackRoomSpiralSource.Preset(preset);
            if (!WovenHits.TryGetValue(preset, out var hit))
                WovenHits[preset] = hit = BackRoomSpiralSource.Resolve(preset, spiralPath,
                    ConditioningControlPanel.Services.Chaos.DtrhLoomStore.SpiralsFolder, RoomWebRoot, WovenExists);
            return hit;
        }
    }

    /// <summary>WPF BackRoomFxServices.Viewport: the room page on screen (null = no room, a gif-from grows from the
    /// primary screen's centre).</summary>
    internal RoomViewport? ReadRoomViewport()
    {
        if (!IsVisible) return null;
        var scale = RenderScaling > 0 ? RenderScaling : 1;
        var origin = global::Avalonia.VisualExtensions.PointToScreen(Web, new global::Avalonia.Point(0, 0));
        return new RoomViewport(WindowState == global::Avalonia.Controls.WindowState.Minimized,
            new PxRect(origin.X, origin.Y, Web.Bounds.Width * scale, Web.Bounds.Height * scale), 1, scale);
    }

    // WPF BackRoomHostService.cs:426 passes its FX service as BackRoomBridge.Deps.Fx; the room host (#3553) wires this.
    internal IBackRoomFx RoomEffects => RoomFx;

    // The hub builds its bridge before the asset server exists (GameWindow.cs: OpenBackRoom runs ahead of _server),
    // and the flash bridge reads the server port when it is made, so the hub hands the bridge this late-binding door.
    private IBackRoomFx HubRoomEffects => _hubRoomEffects ??= new LateRoomFx(() => RoomFx);
    private IBackRoomFx? _hubRoomEffects;

    private sealed class LateRoomFx(Func<IBackRoomFx> fx) : IBackRoomFx
    {
        public BackRoomFxAck Fire(string fxId, string station, IReadOnlyList<string> symbolKeys, BackRoomMediaDeal deal) =>
            fx().Fire(fxId, station, symbolKeys, deal);
        public BackRoomFxAck Fire(string fxId, string station, IReadOnlyList<string> symbolKeys, BackRoomMediaDeal deal,
            BackRoomFxArgs? args, string? token) => fx().Fire(fxId, station, symbolKeys, deal, args, token);
        public void Release(string token, string station) => fx().Release(token, station);
        public void Tunnel(string station, double level) => fx().Tunnel(station, level);
        public void ReleaseStation(string station) => fx().ReleaseStation(station);
        public void CancelAll() => fx().CancelAll();
    }

    private void FireRoomFx(JObject message)
    {
        var token = (string?)message["token"];
        var id = (string?)message["fxId"] ?? "";
        var station = (string?)message["station"] ?? "";
        var symbols = (message["symbols"] as JArray)?.Where(s => s.Type == JTokenType.String).Select(s => (string)s!).ToArray() ?? Array.Empty<string>();
        var deal = RoomFxDeals.TryGetValue(station, out var saved) ? saved :
            new BackRoomMediaDeal(0, Array.Empty<BackRoomGif>(), Array.Empty<BackRoomWord>());
        var ack = RoomFx.Fire(id, station, symbols, deal, BackRoomFxArgs.Parse(message["args"]), token is { Length: <= 64 } ? token : null);
        Post(new { type = "fx-ack", token, fired = ack.Fired,
            skipped = ack.Skipped.Select(s => new { prim = s.Prim, why = s.Why.ToString().ToLowerInvariant() }) });
    }

    private sealed class RainScheduler : IFxScheduler
    {
        public long NowMs => Environment.TickCount64;
        public IDisposable After(int delayMs, Action action) => DispatcherTimer.RunOnce(action, TimeSpan.FromMilliseconds(delayMs));
    }

    // WPF BackRoomFxServices: the rain, glitch, words and hero on their bridges, the rest on the desktop overlays.
    private sealed class RainSink(BackRoomRainBridge rain, BackRoomFlashBridge flash, RoomDesktopFx desktop,
        Action<string, int, int, bool, int, int> showWord, Action stopWords) : IBackRoomFxSink
    {
        public void GifRain(int count, int durationMs, double opacity) => rain.GifRain(count, durationMs, opacity);
        private long _subAt = long.MinValue / 2;
        public void StopAll()
        {
            desktop.StopAll();
            rain.StopAll(); flash.StopAll();
            if (Environment.TickCount64 - _subAt < 12000) stopWords();
            _subAt = long.MinValue / 2;
        }
        public void FlashBurst(int amount, double opacity, int gapMs) => desktop.FlashBurst(amount, opacity, gapMs);
        public void GlitchWash(int durationMs, double opacity) => flash.GlitchWash(durationMs, opacity);
        // WPF BackRoomFxServices.cs:157-161,345.
        public void Subliminal(string text, double opacity)
        {
            _subAt = Environment.TickCount64;
            showWord(text, (int)Math.Round(Math.Clamp(opacity, 0, 1) * 100), BackRoomFxPlan.WordHoldMs, true,
                BackRoomFxPlan.WordFadeInMs, BackRoomFxPlan.WordFadeOutMs);
        }
        public void BrainDrain(int durationMs, double level, bool melt) => desktop.BrainDrain(durationMs, level, melt);
        public void GifFull(BackRoomGif gif, int durationMs, double opacity, Action shown) => flash.GifFull(gif, durationMs, opacity, shown);
        public void Wash(FxRgb color, double peak, BackRoomGif? picture, Action shown) => desktop.Wash(color, peak, picture, shown);
        public bool GifFrom(BackRoomGif gif, FxCssRect? from, int durationMs, double scale, double dim, Action shown) =>
            desktop.GifFrom(gif, from, durationMs, scale, dim, shown);
        public void SpiralLoom(string gifPath, int durationMs, double alpha, bool hold, bool slow) => desktop.SpiralLoom(gifPath, durationMs, alpha, hold, slow);
        public void ReleaseSpiralLoom() => desktop.ReleaseSpiralLoom();
        public void ReleaseBrainDrain() => desktop.ReleaseBrainDrain();
        public void Tunnel(double level) => desktop.Tunnel(level);
        public void CancelTunnel() => desktop.CancelTunnel();
    }
}
