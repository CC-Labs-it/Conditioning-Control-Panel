using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.BackRoom;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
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

    private BackRoomFx RoomFx => _backRoomFx ??= new BackRoomFx(new RainSink(RainBridgeFactory(), FlashBridgeFactory?.Invoke() ??
        new BackRoomFlashBridge(this, () => Chaos.ChaosRunHost.IsDescending, CorePaths.EffectiveAssets,
            Path.Combine(AppContext.BaseDirectory, "Resources", "web"), _server?.Port ?? 0,
            path => _server?.ResolveFile(path)), RoomSubliminal, StopRoomSubliminal),
        RoomFxSchedulerFactory(), () => new FxEnvironment(global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level,
            CoreSettings.Current.BackRoomFxIntensity), xp: RoomPictureXp, supports: p => p is FxPrim.GifRain or FxPrim.GlitchBubbles or FxPrim.GifFull or FxPrim.SubSingle or FxPrim.SubSeq or FxPrim.SubBurst9);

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

    // Unsupported primitives are filtered before dispatch and acknowledged as unknown.
    private sealed class RainSink(BackRoomRainBridge rain, BackRoomFlashBridge flash,
        Action<string, int, int, bool, int, int> showWord, Action stopWords) : IBackRoomFxSink
    {
        public void GifRain(int count, int durationMs, double opacity) => rain.GifRain(count, durationMs, opacity);
        private long _subAt = long.MinValue / 2;
        public void StopAll()
        {
            rain.StopAll(); flash.StopAll();
            if (Environment.TickCount64 - _subAt < 12000) stopWords();
            _subAt = long.MinValue / 2;
        }
        public void FlashBurst(int amount, double opacity, int gapMs) { }
        public void GlitchWash(int durationMs, double opacity) => flash.GlitchWash(durationMs, opacity);
        // WPF BackRoomFxServices.cs:157-161,345.
        public void Subliminal(string text, double opacity)
        {
            _subAt = Environment.TickCount64;
            showWord(text, (int)Math.Round(Math.Clamp(opacity, 0, 1) * 100), BackRoomFxPlan.WordHoldMs, true,
                BackRoomFxPlan.WordFadeInMs, BackRoomFxPlan.WordFadeOutMs);
        }
        public void BrainDrain(int durationMs, double level, bool melt) { }
        public void GifFull(BackRoomGif gif, int durationMs, double opacity, Action shown) => flash.GifFull(gif, durationMs, opacity, shown);
        public void Wash(FxRgb color, double peak, BackRoomGif? picture, Action shown) { }
        public bool GifFrom(BackRoomGif gif, FxCssRect? from, int durationMs, double scale, double dim, Action shown) => false;
        public void SpiralLoom(string gifPath, int durationMs, double alpha, bool hold, bool slow) { }
        public void ReleaseSpiralLoom() { }
        public void ReleaseBrainDrain() { }
        public void Tunnel(double level) { }
        public void CancelTunnel() { }
    }
}
