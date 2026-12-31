using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// Decoder boundary for deterministic seek, pause, cap and teardown tests without native allocation.
internal interface IMandatoryPlayback : IDisposable
{
    long Time { get; set; }
    long Length { get; }
    bool IsPlaying { get; }
    bool IsSeekable { get; }
    bool HasVideo { get; }
    void SetPause(bool paused);
    void Stop();
    /// <summary>Floating audio focus: silence this player alone (WPF VideoService.FloatingInstances.cs:303-351).</summary>
    void SetAudioOff(bool off) { }
}

internal sealed class NativeMandatoryPlayback : IMandatoryPlayback
{
    private readonly MediaPlayer player;
    private readonly AudioTrackFocus _audio;
    private volatile bool _disposed, _playing, _seekable, _hasVideo;
    private long _time, _length;
    private readonly object _seekGate = new();
    private int _seekGeneration;

    public NativeMandatoryPlayback(MediaPlayer player)
    {
        this.player = player;
        // The 250 ms UI watch and floating windows sample these values. No decoder round
        // trip on that thread, and no LibVLC calls inside LibVLC's own event callbacks.
        player.TimeChanged += (_, e) => Interlocked.Exchange(ref _time, e.Time);
        player.LengthChanged += (_, e) => Interlocked.Exchange(ref _length, e.Length);
        player.Playing += (_, _) => _playing = true;
        player.Paused += (_, _) => _playing = false;
        player.EndReached += (_, _) => _playing = false;
        player.Stopped += (_, _) => _playing = false;
        player.EncounteredError += (_, _) => _playing = false;
        player.SeekableChanged += (_, e) => _seekable = e.Seekable != 0;
        player.ESAdded += (_, e) => { if (e.Type == TrackType.Video) _hasVideo = true; };
        player.Vout += (_, e) => { if (e.Count > 0) _hasVideo = true; };
        _audio = new(() => player.AudioTrack, player.SetAudioTrack, () => player.AudioTrackDescription.Select(d => d.Id));
        // LibVLC picks the track after Play: a silenced player deselects it as it is chosen, not at the next watch tick.
        player.ESSelected += (_, e) =>
        {
            if (e.Type == TrackType.Audio) Dispatcher.UIThread.Post(() =>
            {
                try { if (!_disposed) _audio.Selected(); }
                catch (Exception ex) { Log.Debug("VideoService: audio track hold failed - {Error}", ex.Message); }
            });
        };
    }

    public long Time
    {
        get => Interlocked.Read(ref _time);
        set
        {
            var generation = Interlocked.Increment(ref _seekGeneration);
            _ = Task.Run(() =>
            {
                lock (_seekGate)
                {
                    if (_disposed || generation != Volatile.Read(ref _seekGeneration)) return;
                    try { player.Time = value; }
                    catch (Exception ex) { Log.Debug(ex, "VideoService: native seek failed"); }
                }
            });
        }
    }
    public long Length => Interlocked.Read(ref _length);
    public bool IsPlaying => _playing;
    public bool IsSeekable => _seekable;
    public bool HasVideo => _hasVideo;
    public void SetPause(bool paused) => player.SetPause(paused);
    public void SetAudioOff(bool off) => _audio.Set(off);
    internal void PrepareForTeardown() => _disposed = true;
    public void Stop() => player.Stop();
    public void Dispose()
    {
        _disposed = true;
        // Stop is allowed to break a wedged seek. Native disposal runs only on the
        // retirement worker and must not free a player still in use by that seek.
        lock (_seekGate) player.Dispose();
    }
}

/// <summary>ccp-bugs #1964: a full-screen clip is silent until its volume has been written after Play. The hold is the
/// player's own mute (per player on DirectSound and on Pulse), never its audio track: LibVLC sends sound to the output
/// about a second ahead, so a track dropped and taken back after a busy start throws that second away. The player heard
/// a second of sound, a second of nothing, then the rest.</summary>
internal sealed class StartupSilence(Action<bool> mute)
{
    private volatile bool _playing;
    private bool _freed;

    /// <summary>Before Play.</summary>
    public void Hold() => mute(true);

    /// <summary>LibVLC's Playing event; the caller writes the volume again right after.</summary>
    public void Playing() => _playing = true;

    /// <summary>On the volume worker after every write, a failed one included: the first one after Playing frees the sound.</summary>
    public void VolumeWritten()
    {
        if (!_playing || _freed) return;
        _freed = true;
        mute(false);
    }
}

/// <summary>WPF ApplyPrimaryAudioTrack (VideoService.FloatingInstances.cs:378-401): silence ONE player through its own
/// audio track (LibVLC volume can be process-wide). The wish outlives a track that does not exist yet.</summary>
internal sealed class AudioTrackFocus(Func<int> current, Func<int, bool> select, Func<IEnumerable<int>> ids)
{
    private int _track = -1;
    private bool _everOff, _off, _disablePending;

    public void Set(bool off)
    {
        if (!off && !_everOff) return;
        _everOff = true;
        _off = off;
        var now = current();
        if (off)
        {
            if (now != -1)
            {
                _track = now;
                _disablePending |= select(-1);
            }
            else _disablePending = false;
            return;
        }
        if (now != -1) return;
        var available = ids().Where(i => i != -1).ToArray();
        var id = available.Contains(_track) ? _track : available.FirstOrDefault(-1);
        if (id != -1 && select(id)) _disablePending = false;
    }

    /// <summary>LibVLC selected an audio track (startup, or later): a silenced player drops it again.</summary>
    public void Selected()
    {
        if (_off) Set(true);
        // A startup deselection can land after the volume hold was released.
        // Reconcile only our own pending request, leaving later track choices alone.
        else if (_disablePending) Set(false);
    }
}
