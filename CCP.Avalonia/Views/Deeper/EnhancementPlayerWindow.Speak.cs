using System;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;

namespace ConditioningControlPanel.Avalonia.Views.Deeper;

public partial class EnhancementPlayerWindow
{
    private static readonly SpeakPromptRuntime SpeakRuntime = SpeakPromptRuntime.CreateProduction(() => MainShellWindow.Current);
    internal Func<TriggerEffectAction, IPlaybackTimeSource, SpeakPromptSession>? SpeakSessionFactory;
    internal Func<IActionDispatcher>? PlayerDispatcherFactory;
    private EnhancementHostService? _deeperHost;
    private PlayerTimeSource? _deeperSource;
    private IDisposable? _deeperAchievements;

    private void TickDeeper(bool bindVideo = false)
    {
        if (_closing || _loadedEnhancement == null || (_deeperHost == null && !_isPlaying && !bindVideo)) return;
        if (_deeperHost == null)
        {
            var host = new EnhancementHostService();
            var source = new PlayerTimeSource(this);
            var dispatcher = new SpeakActionDispatcher(SpeakSessionFactory ?? SpeakRuntime.CreateSession,
                PlayerDispatcherFactory?.Invoke() ?? new BrowserEnhancementDispatcher());
            host.ActionLogged += OnDeeperActionLogged;
            host.Diagnostic += OnDeeperDiagnostic;
            // WPF GamificationBridge.cs:83,658-679: subscribe before Bind so natural completion and stop fallback both credit.
            var achievements = App.WatchEnhancementCompletions(host);
            SeedWebcamProvider();   // preview bug 56: before the bind, which can run before OnLoaded
            // WPF EnhancementHostService.cs:190 binds every action, haptics included; engine Stop silences the toy.
            if (!host.LoadFromMemory(_loadedEnhancement, LoadedFilePath ?? "player")
                || !host.Bind(source, dispatcher: dispatcher))
            {
                achievements.Dispose();
                host.ActionLogged -= OnDeeperActionLogged;
                host.Diagnostic -= OnDeeperDiagnostic;
                host.Dispose();
                return;
            }
            _deeperHost = host;
            _deeperSource = source;
            _deeperAchievements = achievements;
        }
        if (!bindVideo) _deeperSource?.Tick(_currentSec);
    }

    private void OnDeeperActionLogged(string line) =>
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!_closing) IngestActionLine(line); });

    private void OnDeeperDiagnostic(string line) =>
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!_closing) IngestDiagnosticLine(line); });

    private void StopDeeper(bool suppressCompletion = false)
    {
        // Invalidate before cancellation: a held prompt must not resume playback after panic or replacement.
        _deeperSource?.Invalidate();
        var host = _deeperHost;
        var achievements = _deeperAchievements;
        (_deeperHost, _deeperSource, _deeperAchievements) = (null, null, null);
        // Panic and error aborts must unsubscribe before Dispose so duration-less Stop fallback never credits.
        if (suppressCompletion)
        {
            achievements?.Dispose();
            achievements = null;
        }
        try
        {
            if (host != null)
            {
                // Dispose stops the engine before unsubscribing PlaybackCompleted, so normal stop/close keeps achievements attached until after.
                host.Dispose();
                host.ActionLogged -= OnDeeperActionLogged;
                host.Diagnostic -= OnDeeperDiagnostic;
            }
        }
        finally
        {
            achievements?.Dispose();
        }
    }

    private sealed class PlayerTimeSource : IPlaybackTimeSource
    {
        private readonly EnhancementPlayerWindow _player;
        private bool _valid = true;
        private double _lastTick = double.NaN;
        internal PlayerTimeSource(EnhancementPlayerWindow player) => _player = player;
        public event Action<double>? PlaybackTimeChanged;
        internal void Tick(double t) { if (_player._isPlaying || t != _lastTick) { _lastTick = t; PlaybackTimeChanged?.Invoke(t); } }
        internal void Invalidate() => _valid = false;
        public double GetCurrentTimeSeconds() => _player._currentSec;
        public double GetDurationSeconds() => _player._durationSec;
        public bool IsPlaying => _valid && _player._isPlaying;
        // WPF BrowserVideoTimeSource.cs:206: the video element mapped through the browser's screen rect.
        public PlaybackRect GetVideoRect() => _player._isVideoMode
            ? WebHostVideoTimeSource.ScreenRect(_player._videoBrowser, _player._videoRect[0], _player._videoRect[1], _player._videoRect[2], _player._videoRect[3])
            : PlaybackRect.Empty;
        public void Seek(double seconds)
        {
            if (!_valid) return;
            _player._currentSec = seconds;
            _player._audioHeldAtEnd = false;
            if (_player._localAudio != null) _player._localAudio.PositionSeconds = seconds;
            if (_player._isVideoMode && _player._videoNavigated)
                _ = _player._videoBrowser.InvokeScriptAsync(DeeperPreview.Invoke("l.currentTime=" + seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ";"));
        }
        public void Pause() => SetPlaying(false);
        public void Play() => SetPlaying(true);
        private void SetPlaying(bool playing)
        {
            if (!_valid || _player._isPlaying == playing) return;
            if (_player._localAudio is { } audio) { if (playing) { _player._audioHeldAtEnd = _player._audioEndedIdle = false; audio.Play(); } else audio.Pause(); }
            else if (_player._isVideoMode && _player._videoNavigated)
                _ = _player._videoBrowser.InvokeScriptAsync(DeeperPreview.Invoke(playing ? "l.play();" : "l.pause();"));
            else return;
            _player._isPlaying = playing;
            _player._txtPlayPauseGlyph.Kind = playing ? IconKind.Pause : IconKind.Play;
            _player._txtStatus.Text = ConditioningControlPanel.Localization.Loc.Get(playing ? "deeper_player_status_playing" : "deeper_player_status_stopped");
            _player.UpdateStatusPill();
        }
    }
}
