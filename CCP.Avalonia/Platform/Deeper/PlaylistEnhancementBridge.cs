using System;
using System.IO;
using Avalonia.Threading;
using ConditioningControlPanel.Services.AudioPlayer;
using ConditioningControlPanel.Services.Deeper;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform.Deeper;

/// <summary>
/// PORTED from ConditioningControlPanel/Services/Deeper/PlaylistEnhancementBridge.cs (7.1.8, on in 7.4.5).
/// What the playlist bridge needs from an enhancement host. The app's implementation is
/// <see cref="HostPlaylistEnhancementBinding"/>; tests use a fake.
/// </summary>
internal interface IPlaylistEnhancementBinding
{
    bool IsBound { get; }

    /// <summary>Loads the resolved enhancement and starts the engine on the source. False = nothing is bound.</summary>
    bool TryBind(ResolvedEnhancement resolved, PlaylistTimeSource source);

    /// <summary>Stops the engine and unloads. Safe when nothing is bound.</summary>
    void Unbind();
}

/// <summary>
/// PORTED from WPF PlaylistEnhancementBridge, line for line. Runs a Deeper enhancement beside the playlist audio
/// player: when the loaded track has an enhancement (embedded, sidecar or library, the same ladder the Deeper player
/// walks) it is bound to a <see cref="PlaylistTimeSource"/> for that track, and it is torn down when the track changes
/// or the player stops. Panic stops the playlist (contract rule), which reaches here as a stop.
///
/// Single-owner rule: this bridge owns its own host and never touches the Deeper player window's. It YIELDS: while
/// the Deeper player's engine runs (<c>EnhancementPlayerWindow.IsAnyEnhancementRunning</c>), the playlist binds
/// nothing, and a playlist enhancement that is already running stops on the next tick. Two enhancements never drive
/// the effects at once.
/// </summary>
internal sealed class PlaylistEnhancementBridge : IDisposable
{
    private readonly IAudioPlaylistService _playlist;
    private readonly IPlaylistEnhancementBinding _binding;
    private readonly Func<string, ResolvedEnhancement> _resolve;
    private readonly Func<bool> _deeperPlayerBusy;
    private readonly Func<bool>? _enabled;

    private PlaylistTimeSource? _source;
    private string? _boundPath;
    private string? _missPath;   // track already looked up with no enhancement
    private bool _disposed;

    public PlaylistEnhancementBridge(
        IAudioPlaylistService playlist,
        IPlaylistEnhancementBinding binding,
        Func<string, ResolvedEnhancement> resolve,
        Func<bool> deeperPlayerBusy,
        Func<bool>? enabled = null)
    {
        _enabled = enabled;
        _playlist = playlist ?? throw new ArgumentNullException(nameof(playlist));
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _deeperPlayerBusy = deeperPlayerBusy ?? throw new ArgumentNullException(nameof(deeperPlayerBusy));

        _playlist.TrackChanged += OnTrackChanged;
        _playlist.StateChanged += OnStateChanged;
        _playlist.PositionChanged += OnPosition;
        Sync();
    }

    /// <summary>Whole path of the track whose enhancement is running, or null.</summary>
    public string? BoundPath => _boundPath;

    private void OnTrackChanged(string? path)
    {
        // A new track always gets a fresh lookup, and the old one's engine never outlives it.
        _missPath = null;
        Unbind();
        Sync();
    }

    private void OnStateChanged() => Sync();

    /// <summary>The player's switch (AppSettings.AudioPlaylistEnhancements) moved. Off unbinds at once, mid-track too;
    /// on binds the playing track without waiting for a tick.</summary>
    public void Refresh() => Sync();

    private void OnPosition(double seconds)
    {
        // The Deeper player has no "bound" event, so the yield is checked on the playlist's own tick.
        if (_boundPath != null)
        {
            // The switch is read here too, so a setting changed behind the card's back still lets go within one tick.
            if (!IsEnabled() || IsDeeperPlayerBusy()) Unbind();
        }
        else
        {
            // Also the late bind. A miss is remembered, so this costs nothing on a track with no enhancement.
            Sync();
        }
    }

    /// <summary>Brings the binding in line with the playlist's state. Idempotent.</summary>
    private void Sync()
    {
        if (_disposed) return;
        try
        {
            // Switched off: nothing binds, nothing is looked up, and a running one stops.
            if (!IsEnabled()) { Unbind(); return; }

            bool playing = _playlist.IsPlaying;
            bool loaded = playing || _playlist.IsPaused;
            var path = loaded ? _playlist.CurrentPath : null;
            if (string.IsNullOrEmpty(path)) path = null;

            // Stopped (also panic and stop-all), nothing loaded, or another track.
            if (_boundPath != null && !SamePath(_boundPath, path)) Unbind();
            if (path == null) { _missPath = null; return; }

            if (IsDeeperPlayerBusy()) { Unbind(); return; }

            // A paused track keeps its engine (no ticks arrive); a new bind waits for play.
            if (_boundPath != null || !playing) return;
            if (SamePath(_missPath, path)) return;

            ResolvedEnhancement resolved;
            try { resolved = _resolve(path); }
            catch (Exception ex)
            {
                Log.Debug("PlaylistEnhancementBridge: resolve failed for {File}: {Error}", Path.GetFileName(path), ex.Message);
                _missPath = path;
                return;
            }
            if (!resolved.Found) { _missPath = path; return; }

            var src = new PlaylistTimeSource(_playlist, path);
            if (!_binding.TryBind(resolved, src))
            {
                src.Dispose();
                _missPath = path;
                return;
            }
            _source = src;
            _boundPath = path;
            Log.Information("PlaylistEnhancementBridge: bound enhancement ({Source}) for {File}", resolved.Source, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "PlaylistEnhancementBridge.Sync failed");
            Unbind();
        }
    }

    /// <summary>Stops the playlist's enhancement at once. Safe to call any time.</summary>
    public void Unbind()
    {
        if (_boundPath == null && _source == null && !_binding.IsBound) return;
        try { _binding.Unbind(); } catch { }
        try { _source?.Dispose(); } catch { }
        _source = null;
        _boundPath = null;
    }

    /// <summary>No switch handed in = always on. A switch that throws reads as off.</summary>
    private bool IsEnabled()
    {
        if (_enabled == null) return true;
        try { return _enabled(); } catch { return false; }
    }

    private bool IsDeeperPlayerBusy()
    {
        try { return _deeperPlayerBusy(); } catch { return false; }
    }

    private static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _playlist.TrackChanged -= OnTrackChanged; } catch { }
        try { _playlist.StateChanged -= OnStateChanged; } catch { }
        try { _playlist.PositionChanged -= OnPosition; } catch { }
        Unbind();
    }

    // -- App wiring --------------------------------------------------------

    private static PlaylistEnhancementBridge? _installed;
    private static DispatcherTimer? _installTimer;

    /// <summary>The app's bridge once the playlist service exists, else null.</summary>
    public static PlaylistEnhancementBridge? Installed => _installed;

    /// <summary>One call at startup (WPF App.xaml.cs:3630). The playlist service may be created later in the same
    /// startup pass, so this waits for <c>App.AudioPlaylist</c> (a few short retries) and no-ops for good when the
    /// build has no playlist player.</summary>
    public static void Install()
    {
        if (_installed != null || _installTimer != null) return;
        if (TryInstallNow()) return;
        int triesLeft = 30;
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (TryInstallNow() || --triesLeft <= 0)
            {
                timer.Stop();
                _installTimer = null;
            }
        };
        _installTimer = timer;
        timer.Start();
    }

    private static bool TryInstallNow()
    {
        if (_installed != null) return true;
        var playlist = App.AudioPlaylist;
        if (playlist == null) return false;
        try
        {
            _installed = new PlaylistEnhancementBridge(
                playlist,
                new HostPlaylistEnhancementBinding(),
                EnhancementResolver.ResolveForLocalMedia,
                () => Views.Deeper.EnhancementPlayerWindow.IsAnyEnhancementRunning,
                () => CoreSettings.Current?.AudioPlaylistEnhancements != false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "PlaylistEnhancementBridge.Install failed");
        }
        return true;
    }

    /// <summary>App exit: lets go of the playlist and stops a running enhancement before the player goes.</summary>
    internal static void Uninstall()
    {
        _installTimer?.Stop();
        _installTimer = null;
        var bridge = _installed;
        _installed = null;
        try { bridge?.Dispose(); } catch { }
    }
}

/// <summary>
/// The real binding (WPF HostPlaylistEnhancementBinding): its own <see cref="EnhancementHostService"/> (never the
/// Deeper player window's), loaded and bound the way the video bridge does it, with the app's effects dispatcher
/// (<c>EnhancementHostService.DispatcherFactory</c>, seeded at startup) and the webcam's events for the bound run
/// (WPF's host reads <c>App.Webcam</c> through WebcamProvider; this head hands each binder its own adapter).
/// </summary>
internal sealed class HostPlaylistEnhancementBinding : IPlaylistEnhancementBinding, IDisposable
{
    private readonly EnhancementHostService _host = new();

    public bool IsBound => _host.IsRunning || _host.LoadedEnhancement != null;

    public bool TryBind(ResolvedEnhancement resolved, PlaylistTimeSource source)
    {
        // Never bind a dry-run logger to playback: the effects dispatcher is seeded at startup.
        if (EnhancementHostService.DispatcherFactory == null) return false;
        bool loaded = resolved.FilePath != null
            ? _host.LoadFromFile(resolved.FilePath)
            : resolved.Enhancement != null
              && _host.LoadFromMemory(resolved.Enhancement, "playlist:" + Path.GetFileName(source.TrackPath));
        if (!loaded) return false;

        BrowserEnhancementWebcam? webcam = null;
        try { webcam = new BrowserEnhancementWebcam(); }
        catch (Exception ex) { Log.Debug("Playlist enhancement: webcam events unavailable: {E}", ex.Message); }
        if (_host.Bind(source, attach: source.Attach, detach: source.Detach, webcam: webcam)) return true;
        try { webcam?.Dispose(); } catch { }
        try { _host.Unload(); } catch { }
        return false;
    }

    public void Unbind()
    {
        try { _host.UnbindEngine(); } catch { }
        try { _host.Unload(); } catch { }
    }

    public void Dispose() => _host.Dispose();
}

/// <summary>
/// PORTED from WPF Services/Deeper/PlaylistTimeSource.cs. Adapts the playlist audio player to
/// <see cref="IPlaybackTimeSource"/> for the enhancement engine, built on the interface's events only. The source is
/// pinned to ONE track (whole path): once the playlist has moved to another track it goes quiet (no tick forwarded,
/// time reads 0, a seek is ignored). Audio only: GetVideoRect is always empty.
/// </summary>
internal sealed class PlaylistTimeSource : IPlaybackTimeSource, IDisposable
{
    private readonly IAudioPlaylistService _playlist;
    private bool _attached;

    /// <summary>Whole path of the track this source reports for.</summary>
    public string TrackPath { get; }

    public event Action<double>? PlaybackTimeChanged;

    public PlaylistTimeSource(IAudioPlaylistService playlist, string trackPath)
    {
        _playlist = playlist ?? throw new ArgumentNullException(nameof(playlist));
        TrackPath = trackPath ?? throw new ArgumentNullException(nameof(trackPath));
    }

    public bool IsAttached => _attached;

    public void Attach()
    {
        if (_attached) return;
        _playlist.PositionChanged += OnPosition;
        _attached = true;
    }

    public void Detach()
    {
        if (!_attached) return;
        _playlist.PositionChanged -= OnPosition;
        _attached = false;
    }

    /// <summary>True while the playlist still has this source's track loaded.</summary>
    private bool OnMyTrack => string.Equals(_playlist.CurrentPath, TrackPath, StringComparison.OrdinalIgnoreCase);

    private void OnPosition(double seconds)
    {
        if (!OnMyTrack) return;
        try { PlaybackTimeChanged?.Invoke(seconds); }
        catch (Exception ex) { Log.Debug("PlaylistTimeSource handler error: {Error}", ex.Message); }
    }

    public double GetCurrentTimeSeconds() => OnMyTrack ? _playlist.PositionSeconds : 0;
    public double GetDurationSeconds() => OnMyTrack ? _playlist.DurationSeconds : 0;
    public bool IsPlaying => OnMyTrack && _playlist.IsPlaying;

    // Transport is dead once the player is stopped or this source is detached: an engine tearing down (a speak prompt
    // releasing its hold) must never start the track again.
    private bool CanDrive => _attached && OnMyTrack && (_playlist.IsPlaying || _playlist.IsPaused);

    public void Seek(double seconds) { if (CanDrive) _playlist.Seek(seconds); }
    public void Pause() { if (CanDrive) _playlist.Pause(); }
    public void Play() { if (CanDrive) _playlist.Play(); }

    public PlaybackRect GetVideoRect() => PlaybackRect.Empty;

    public void Dispose() => Detach();
}
