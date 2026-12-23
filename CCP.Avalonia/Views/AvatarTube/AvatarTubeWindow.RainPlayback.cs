using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Companion.Rain;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube;

public partial class AvatarTubeWindow
{
    private readonly RainClipPlayer?[] _rainPlayers = new RainClipPlayer?[2];
    private AppSettings? _rainSettings;
    private RainPackReader? _rainPack;
    private JObject? _rainMap;
    private string? _rainFolder, _rainClip, _rainPending;
    private int _rainLayer, _rainVersion, _rainFailures, _rainHoldVersion; private bool _rainLoading;
    private long _rainClipStarted;
    private long _rainClickTick = -3000; // not WPF's long.MinValue (CirceEmotes.cs:138): now minus it wraps negative and blocks every click
    private IDisposable? _rainFade, _rainHold;
    internal Func<long> RainClock = static () => Environment.TickCount64;
    internal Func<Action, TimeSpan, IDisposable> RainHoldScheduler = (action, delay) => DispatcherTimer.RunOnce(action, delay);
    internal TimeSpan RainRetryDelay = TimeSpan.FromMilliseconds(1200);
    internal int RainFailureCount => _rainFailures;
    internal int RainVersion => _rainVersion;
    internal string RainPackRoot { get; set; } = Path.Combine(CorePaths.UserData, "rain-packs");
    /// <summary>The release switch (Core RainV2Gate, on since the 1210 preview); tests close it to drive the V1 path.</summary>
    internal Func<bool> RainGateOn { get; set; } = static () => RainV2Gate.On;
    /// <summary>The active mod's V2 folder from the registry, only while that set ships (her encrypted pack, or Rain's
    /// loose clips): a build without her source has no V2 slot, so the pill stays hidden and a saved "v2" plays the
    /// classic avatar. Tests point it at Rain's folder to drive her packs.</summary>
    internal Func<string?, string?> V2FolderFor { get; set; } = static mod => PlayableV2Folder(HerV2Folder(mod));

    // The three mods with a registered generation share the original choice. Other mods keep
    // their own Classic / 3D choice in the same setting as their Customise checkbox.
    private static bool HasModChoice(string? mod)
        => !string.IsNullOrWhiteSpace(mod) && Avatar3dOnMod.Offered(EmoteGenerationFolder(mod, AvatarGenerationRule.V2));

    internal static string ChosenGeneration(string? mod)
        => HasModChoice(mod)
            ? (Avatar3dOnMod.Ticked(CoreSettings.Current?.Mod3dCompanion, mod) ? AvatarGenerationRule.V2 : AvatarGenerationRule.V1)
            : AvatarGenerationRule.Normalize(CoreSettings.Current?.AvatarGeneration);

    private bool UsesMod3d() => RainGateOn() && HasModChoice(CoreMods.ActiveModId)
        && AvatarGenerationRule.IsV2(ChosenGeneration(CoreMods.ActiveModId)) && V2FolderFor(CoreMods.ActiveModId) != null;

    /// <summary>The 3D avatar plays for the active mod. Her clothes come from the Dressing room, so the classic looks
    /// (avatar sets, portrait skins) change nothing on screen until the player goes back to Classic.</summary>
    internal bool Plays3dAvatar
        => AvatarGenerationRule.IsV2(AvatarGenerationRule.Effective(ChosenGeneration(CoreMods.ActiveModId), RainGateOn()))
            && V2FolderFor(CoreMods.ActiveModId) != null;

    /// <summary>The mod's own registry row or the shared set selected for that specific mod.</summary>
    internal static string? HerV2Folder(string? mod)
        => Avatar3dOnMod.V2Folder(EmoteGenerationFolder(mod, AvatarGenerationRule.V2), mod, CoreSettings.Current?.Mod3dCompanion, Helpers.Avatar3dShipped.EmotesFolder);

    /// <summary><paramref name="folder"/> when its emotes.json ships (Helpers.ShippedAsset: loose, or her pack), else null.</summary>
    internal static string? PlayableV2Folder(string? folder)
        => folder != null && (Path.IsPathRooted(folder) || Helpers.ShippedAsset.Exists($"{folder}/emotes.json")) ? folder : null;
    internal string? RainFolder => _rainFolder;
    internal string? RainClip => _rainClip;
    internal RainClipPlayer? RainActivePlayer => _rainPlayers[_rainLayer];
    internal string RainActiveImageName => _rainLayer == 0 ? "ImgAvatarAnimated" : "ImgAvatarAnimatedB";

    private void WatchRainSettings() { _rainSettings = CoreSettings.Current; _rainSettings.PropertyChanged += RainSettingsChanged; PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateRainVisibility(IsVisible); }; }
    private void RainSettingsChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(AppSettings.AvatarGeneration) or nameof(AppSettings.RainPackHash) or nameof(AppSettings.Mod3dCompanion))
            RunOnAvatar(() => RefreshGeneration(e.PropertyName == nameof(AppSettings.Mod3dCompanion)));
    }
    private void RefreshGeneration(bool modChoice) {
        if (_avatarSetsClosed) return;
        // Entering or leaving a portrait mod's 3D mode must also tear down or restore the portrait layers.
        if (_portrait != null && (modChoice || IsPortraitMode)) ApplyAvatarSet();
        else _ = RefreshRainPlayback();
    }
    private static (string modId, string generation, string folder)[]? _registeredEmoteGenerations;
    internal static string? EmoteGenerationFolder(string? modId, string generation) {
        if (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(generation)) return null;
        if (_registeredEmoteGenerations == null) {
            try { using var r = new StreamReader(AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/avatar_emotes_registry.json"))); _registeredEmoteGenerations = AvatarGenerationRule.ParseRegistry(r.ReadToEnd()).generations.ToArray(); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Avatar emote generation lookup failed"); _registeredEmoteGenerations = Array.Empty<(string, string, string)>(); }
        }
        return _registeredEmoteGenerations.FirstOrDefault(row => string.Equals(row.modId, modId, StringComparison.OrdinalIgnoreCase) && string.Equals(row.generation, generation, StringComparison.OrdinalIgnoreCase)).folder;
    }
    /// <summary>WPF AvatarTubeWindow.RainLook.cs:13-17: re-resolve the Rain folder on the UI thread.</summary>
    internal void RefreshRainLook() {
        try { Dispatcher.UIThread.Post(() => { if (!_avatarSetsClosed) _ = RefreshRainPlayback(); }, DispatcherPriority.Normal); }
        catch (Exception ex) { Serilog.Log.Debug("Avatar tube: Rain look refresh failed ({Error})", ex.Message); }
    }
    // WPF ResolveReaction (CirceEmotes.cs:888-904): stem prefix longest first, then mood, through the Core map.
    private string? ResolveRainReaction(string emotionLineId, string? mood = null) => _emoteMap == null ? null
        : EmoteLinePlan.ResolveReaction(_emoteMap, emotionLineId, mood);
    internal async Task RefreshRainPlayback() {
        SyncTube3d();   // the pill or the slot may have brought or taken away her 3D tube
        if (!IsPortraitMode) ApplyAvatarTransform(_currentAvatarSet);
        StopRainPlayback();
        StopLegacyGif();
        if (_avatarSetsClosed) return;
        try {
            var v2 = V2FolderFor(CoreMods.ActiveModId);
            var gateOn = RainGateOn();
            var generation = AvatarGenerationRule.Effective(ChosenGeneration(CoreMods.ActiveModId), gateOn);
            PrepareSavedLook(gateOn, v2, generation);
            // WPF CirceEmotes.cs:169: RainV2Gate off, a saved "v2" plays V1 and stays saved.
            // A baked look is Rain's: it plays only while the V2 slot holds her clips.
            _rainFolder = RainPackPlayback.ResolveTubeFolder(generation, v2, RainV2Gate.IsRainFolder(v2) ? CoreSettings.Current.RainPackHash : null,
                hash => (_rainPack = RainPackReader.TryRead(RainPackRoot, hash))?.Folder, ResolveV1EmoteFolder);
            UpdateGenerationPill();
            if (_rainFolder == null) { if (!IsPortraitMode) await LoadLegacyGifAsync(_currentAvatarSet); return; }
            string emotesJson;
            using (var stream = OpenRainFile("emotes.json"))
            using (var map = new StreamReader(stream)) emotesJson = map.ReadToEnd();
            _rainMap = JObject.Parse(emotesJson);
            // WPF LoadCirceMap (CirceEmotes.cs:1248-1376): talk pool, timings, reactions, pools pruned to shipped clips.
            string? timingJson = null;
            using (var timing = TryOpenRainFile("clip_timing.json"))
                if (timing != null) { using var reader = new StreamReader(timing); timingJson = reader.ReadToEnd(); }
            _emoteMap = EmoteMap.Parse(emotesJson, timingJson, RainClipExists);
            if (IsVisible) await PlayRainClip(PickRainIdle());
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Rain emote playback could not start"); StopRainPlayback(); UpdateGenerationPill(); }
    }
    // WPF ResolveV1EmoteFolder + ModLocalEmoteFolder (CirceEmotes.cs:178-206): the mod's own set{N}
    // folder first, then the embedded registry row for (mod, set). A row whose clips this head does
    // not embed answers null, so the tube keeps its static poses instead of failing every refresh.
    private string? ResolveV1EmoteFolder() {
        try {
            var installed = CoreMods.ActiveModPackage?.InstalledPath;
            if (!string.IsNullOrEmpty(installed)) {
                var local = Path.Combine(installed, "resources", "emotes", $"set{_currentAvatarSet}");
                if (File.Exists(Path.Combine(local, "emotes.json"))) return local;
            }
            using var registry = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/avatar_emotes_registry.json"));
            using var reader = new StreamReader(registry);
            var folder = AvatarGenerationRule.ParseRegistry(reader.ReadToEnd()).sets.FirstOrDefault(row =>
                string.Equals(row.modId, CoreMods.ActiveModId, StringComparison.OrdinalIgnoreCase) && row.set == _currentAvatarSet).folder;
            return folder != null && Helpers.ShippedAsset.Exists($"{folder}/emotes.json") ? folder : null;
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "V1 emote folder lookup failed"); return null; }
    }
    // WPF ResolveEmoteClipUri (CirceEmotes.cs:1238): <clip>.webp when the folder ships one, else <clip>.gif.
    private Uri RainClipUri(string clip) {
        if (Path.IsPathRooted(_rainFolder!)) {
            var webp = Path.Combine(_rainFolder!, clip + ".webp");
            return new Uri(File.Exists(webp) ? webp : Path.Combine(_rainFolder!, clip + ".gif"));
        }
        return Helpers.ShippedAsset.ResolveUri($"{_rainFolder}/{clip}.webp")
            ?? Helpers.ShippedAsset.ResolveUri($"{_rainFolder}/{clip}.gif")
            ?? new Uri($"avares://CCP.Avalonia/Resources/{_rainFolder}/{clip}.gif");
    }
    private Stream OpenRainFile(string name) => Path.IsPathRooted(_rainFolder!)
        ? File.OpenRead(Path.Combine(_rainFolder!, name))
        : Helpers.ShippedAsset.Open($"{_rainFolder}/{name}");
    private Stream? TryOpenRainFile(string name) {
        try {
            if (!Path.IsPathRooted(_rainFolder!)) return Helpers.ShippedAsset.TryOpen($"{_rainFolder}/{name}");
            var path = Path.Combine(_rainFolder!, name);
            return File.Exists(path) ? File.OpenRead(path) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
    // WPF CirceClipExists (CirceEmotes.cs:1242-1246): the clip ships in this folder (a baked pack names its own).
    private bool RainClipExists(string clip) {
        if (!IsPlayableClipName(clip)) return false;
        if (_rainPack != null) return _rainPack.Clips.ContainsKey(clip);
        if (Path.IsPathRooted(_rainFolder!)) return File.Exists(Path.Combine(_rainFolder!, clip + ".webp")) || File.Exists(Path.Combine(_rainFolder!, clip + ".gif"));
        return Helpers.ShippedAsset.Exists($"{_rainFolder}/{clip}.webp") || Helpers.ShippedAsset.Exists($"{_rainFolder}/{clip}.gif");
    }
    // A baked pack keeps its strict lowercase names; a shipped or mod folder names clips as WPF does
    // (avatar0 "talkA".."talkF", Circe "kiss_fast"), so only a path-safe name is required there.
    private bool IsPlayableClipName(string clip) => _rainPack != null ? RainPackReader.IsValidClip(clip)
        : clip.Length is >= 1 and <= 64 && clip.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    private double RainLayout(string key, double fallback = 0) => (double?)_rainMap?["layout"]?[key] ?? fallback;
    private string PickRainIdle() {
        if (_emoteMap != null) return EmoteLinePlan.PickWeightedIdle(_emoteMap, _rainClip, _random);
        var all = (_rainMap?["idleRotation"] as JArray)?.Where(v => (string?)v["clip"] != _rainClip).ToArray() ?? Array.Empty<JToken>();
        if (all.Length == 0) all = (_rainMap?["idleRotation"] as JArray)?.ToArray() ?? Array.Empty<JToken>();
        int weight = all.Sum(v => Math.Max(1, (int?)v["weight"] ?? 1));
        if (weight == 0) return "idle";
        int pick = _random.Next(weight);
        foreach (var item in all) if ((pick -= Math.Max(1, (int?)item["weight"] ?? 1)) < 0) return (string?)item["clip"] ?? "idle";
        return "idle";
    }
    /// <param name="fadeMs">The cross-fade into this clip; null = the set's own (a poke that interrupts asks for a short one).</param>
    internal async Task PlayRainClip(string clip, int? fadeMs = null) {
        if (_rainMap == null || _rainFolder == null || _avatarSetsClosed || !IsVisible || !IsPlayableClipName(clip)) return;
        if (HoldClipForTurn(clip)) return;   // she is being turned: the clip waits for the release (AvatarTubeWindow.Turn.cs)
        int version = ++_rainVersion, next = 1 - _rainLayer; _rainLoading = true;
        var image = this.FindControl<Image>(next == 0 ? "ImgAvatarAnimated" : "ImgAvatarAnimatedB")!;
        var outgoing = this.FindControl<Image>(_rainLayer == 0 ? "ImgAvatarAnimated" : "ImgAvatarAnimatedB")!;
        _rainPlayers[next]?.Dispose();
        var player = _rainPlayers[next] = new RainClipPlayer(image);
        // WPF OnCirceLayerCompleted (CirceEmotes.cs:953-960): mid-line the talk timer owns the transitions.
        player.Completed += sender => { if (ReferenceEquals(sender, RainActivePlayer) && !_rainLoading && IsVisible && _rainPending == null && !_talkSeqActive) _ = PlayRainClip(PickRainIdle()); };
        if (_rainPack != null && _rainPack.Clips.TryGetValue(clip, out var entry))
            await player.LoadStrip(Path.Combine(_rainFolder, entry.File), entry.Frames, entry.Fps);
        else
            await player.Load(RainClipUri(clip));
        if (version != _rainVersion) return; _rainLoading = false;
        if (!player.IsReady) {   // WPF watchdog (CirceEmotes.cs:555) re-issues a failed load, then advances; the shown frame stays up.
            _rainFade?.Dispose();
            ++_rainFailures; _rainFade = DispatcherTimer.RunOnce(() => { if (version == _rainVersion && _rainPending == null) _ = PlayRainClip(PickRainIdle()); }, RainRetryDelay);
            return;
        }
        _rainFailures = 0; _rainClip = clip; _rainClipStarted = RainClock(); _rainLayer = next; image.Tag = clip; ApplyTubeLayoutOffsets(); _poseTimer.Stop(); _imgAvatar.IsVisible = false; PauseFloatingForRain();
        ArmClipSound(clip, version);   // her giggle's laugh, timed to the clip (AvatarTubeWindow.ClipSound.cs)
        ArmPokeLaughs(clip, version);   // laugh and tickle laugh aloud (AvatarTubeWindow.Poke.cs)
        // Gentle Visuals only lengthens: for those players a set's 0 becomes their gentle fade length.
        int fade = fadeMs ?? ConditioningControlPanel.Services.Safety.GentleVisuals.FadeMs(Math.Max(0, (int?)_rainMap["fadeMs"] ?? 1000));
        _rainFade?.Dispose(); _rainFade = null;
        if (fade <= 0)
        {
            // A straight cut, for a set whose clips start and end on one shared pose (owner 2026-12-08).
            // The new layer already shows its first frame (the player put it up while the layer sat at
            // opacity 0), so both layers swap in this one dispatcher turn: no empty frame, no static
            // pose, no transition to wait for, and the old clip stops now instead of on a timer.
            image.Transitions = outgoing.Transitions = null;
            image.IsVisible = true; image.Opacity = 1; outgoing.Opacity = 0;
            _rainPlayers[1 - next]?.Stop();
            return;
        }
        image.Transitions = outgoing.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(fade) } };
        image.IsVisible = true; image.Opacity = 1; outgoing.Opacity = 0;
        _rainFade = DispatcherTimer.RunOnce(() => { if (version == _rainVersion) _rainPlayers[1 - next]?.Stop(); }, TimeSpan.FromMilliseconds(fade));
    }
    // WPF CirceClickEmote (CirceEmotes.cs:866): a click plays one click emote per 3 s, then idle resumes.
    // The pool is the map's (WPF :1304-1312, 1342): emotes.json "clickEmotes", else the five defaults, pruned to shipped clips.
    internal bool RainClickEmote() {
        long now = RainClock();
        var map = _emoteMap;
        if (!IsVisible || map == null || now - _rainClickTick < EmoteLinePlan.ClickCooldownMs) return false;
        var pool = map.ClickEmotes.Where(c => map.Known.Contains(c) && c != _rainClip).ToList();
        if (pool.Count == 0) pool = map.ClickEmotes.Where(map.Known.Contains).ToList();
        if (pool.Count == 0) return false;
        _rainClickTick = now;
        StopTalkSequence();   // WPF :880: a click interrupts any in-flight spoken line
        _lineHeldSilent = false;   // her own click: the clip's sound may play
        RequestRainClip(pool[_random.Next(pool.Count)]);
        return true;
    }
    // WPF CirceCrossfadeTo holds the current clip for 2 s and coalesces requests.
    internal void RequestRainClip(string clip) {
        if (!IsVisible || _rainMap == null || clip == _rainClip) return;
        _rainHold?.Dispose(); int holdVersion = ++_rainHoldVersion;
        long delay = _rainClip == null ? 0 : Math.Max(0, 2000 - (RainClock() - _rainClipStarted));
        if (delay == 0) { _rainHold = null; _rainPending = null; _ = PlayRainClip(clip); return; }
        _rainPending = clip;
        _rainHold = RainHoldScheduler(() => { if (holdVersion != _rainHoldVersion) return; _rainHold = null; _rainPending = null; if (clip != _rainClip) _ = PlayRainClip(clip); }, TimeSpan.FromMilliseconds(delay));
    }
    private void UpdateRainVisibility(bool visible) {
        if (!visible) {
            CancelTurn();   // a hidden tube ends a turn at once
            StopTalkSequence();   // WPF CircePause (CirceEmotes.cs:1430): an off-screen tube drops the spoken line
            ++_rainVersion; ++_rainHoldVersion; _rainLoading = false; _rainFade?.Dispose(); _rainHold?.Dispose(); _rainFade = _rainHold = null; _rainPending = null;
            foreach (var player in _rainPlayers) player?.Pause();
            for (int i = 0; i < _rainPlayers.Length; i++) if (i != _rainLayer || _rainClip == null) { _rainPlayers[i]?.Dispose(); _rainPlayers[i] = null; }
        } else {
            var player = RainActivePlayer; player?.Resume();
            if (_rainMap != null && (player == null || !player.IsReady || player.IsComplete)) _ = PlayRainClip(PickRainIdle());
        }
    }
    private void StopRainPlayback() {
        CancelTurn(); DropTurnFrames();   // another set or look: the turn and its frames go
        StopTalkSequence(); _emoteMap = null; _emoteAudioLeadInMs = 0;   // WPF LeaveCirceEmoteMode (CirceEmotes.cs:470)
        CancelClipSound();
        ++_rainVersion; ++_rainHoldVersion; _rainLoading = false; _rainFade?.Dispose(); _rainHold?.Dispose(); _rainFade = _rainHold = null; _rainPending = null; _rainFailures = 0;
        foreach (var player in _rainPlayers) player?.Dispose();
        Array.Clear(_rainPlayers);
        foreach (var name in new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB" }) this.FindControl<Image>(name)!.IsVisible = false;
        _imgAvatar.IsVisible = true; _rainPack = null; _rainMap = null; _rainFolder = _rainClip = null;
        if (!_avatarSetsClosed) ResumeFloatingAfterRain(); else _floatPausedForRain = false;
        ApplyTubeLayoutOffsets();
        if (!_avatarSetsClosed && !IsPortraitMode && !_useAnimatedAvatar && _avatarPoses.Count(p => p != null) > 1) _poseTimer.Start();
    }
}
