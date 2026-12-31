using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Services.Audio
{
    /// <summary>
    /// State of a single audio chunk
    /// </summary>
    public enum ChunkState
    {
        NotStarted,
        Downloading,
        Extracting,
        Analyzing,
        Ready,
        Failed
    }

    /// <summary>
    /// Represents a single chunk of audio to be processed
    /// </summary>
    public class AudioChunk
    {
        public int Index { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }
        public ChunkState State { get; set; } = ChunkState.NotStarted;
        public float[]? IntensityData { get; set; }
        /// <summary>Phase F band-split: bass envelope for this chunk (null unless band split is on).</summary>
        public float[]? LowBandData { get; set; }
        /// <summary>Phase F band-split: high-frequency envelope for this chunk.</summary>
        public float[]? HighBandData { get; set; }
        /// <summary>What the sound itself says, before any slider (see <see cref="AudioAnalyzer.Features"/>).</summary>
        internal AudioAnalyzer.Features? Features { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Manages chunked downloading and processing of video audio for haptic generation.
    /// Downloads video once, then processes audio in 5-minute chunks progressively.
    /// </summary>
    public class ChunkManager : IDisposable
    {
        private readonly VideoDownloader _downloader;
        private readonly AudioAnalyzer _analyzer;
        private readonly AudioSyncSettings _settings;
        private readonly HapticTrack _track;
        private readonly HapticTrack _lowTrack;
        private readonly HapticTrack _highTrack;
        private readonly Func<string, TimeSpan, TimeSpan, CancellationToken, float[]> _extractAudioRange;

        private readonly List<AudioChunk> _chunks = new();
        private readonly object _lock = new();
        private readonly SemaphoreSlim _processingSemaphore = new(1, 1);

        private string? _videoUrl;
        private string? _cachedVideoPath;  // Keep video file for all chunks
        private TimeSpan _videoDuration;
        private bool _durationKnown;
        private CancellationTokenSource? _cts;
        private Task? _backgroundTask;
        private int _backgroundChunk = -1;   // the chunk _backgroundTask works on (the one _cts cancels)
        private bool _disposed;
        private int _currentlyProcessingChunk = -1;

        // ccp-bugs #2052: the sliders shaped a chunk only while it was being analysed, so moving one during
        // a video changed nothing until the next five-minute chunk. Every loaded chunk is reshaped now.
        internal const int ReshapeDelayMs = 80;
        private static readonly HashSet<string> ShapingSettings = new(StringComparer.Ordinal)
        {
            nameof(AudioSyncSettings.Sensitivity), nameof(AudioSyncSettings.BassWeight), nameof(AudioSyncSettings.RmsWeight),
            nameof(AudioSyncSettings.OnsetWeight), nameof(AudioSyncSettings.Smoothing), nameof(AudioSyncSettings.MinIntensity),
            nameof(AudioSyncSettings.MaxIntensity), nameof(AudioSyncSettings.BandSplit),
        };
        private readonly Timer _reshapeTimer;
        private readonly object _reshapeGate = new();   // one reshape at a time, so the newest settings land last
        private int _reshapeQueued;
        private int _shapeVersion;

        /// <summary>
        /// Event fired when a chunk finishes processing
        /// </summary>
        public event EventHandler<AudioChunk>? ChunkReady;

        /// <summary>
        /// Event fired when processing encounters an error
        /// </summary>
        public event EventHandler<string>? Error;

        /// <summary>
        /// Event fired to report download/processing progress
        /// </summary>
        public event EventHandler<ChunkProgressEventArgs>? Progress;

        /// <summary>
        /// Event fired when a chunk needs to be loaded (for seek handling)
        /// </summary>
        public event EventHandler<int>? ChunkLoadingStarted;

        /// <summary>
        /// The haptic track containing all processed intensity data
        /// </summary>
        public HapticTrack Track => _track;

        /// <summary>Phase F band-split: bass (&lt;~258Hz) envelope track. Empty until
        /// <see cref="AudioSyncSettings.BandSplit"/> is on; switching it on fills the loaded chunks.</summary>
        public HapticTrack LowBandTrack => _lowTrack;

        /// <summary>Phase F band-split: high (~2-6.5kHz) envelope track.</summary>
        public HapticTrack HighBandTrack => _highTrack;

        /// <summary>
        /// Whether the first chunk is ready for playback
        /// </summary>
        public bool IsFirstChunkReady
        {
            get
            {
                lock (_lock)
                {
                    return _chunks.Count > 0 && _chunks[0].State == ChunkState.Ready;
                }
            }
        }

        /// <summary>
        /// Check if a specific chunk is ready
        /// </summary>
        public bool IsChunkReady(int chunkIndex)
        {
            lock (_lock)
            {
                return chunkIndex < _chunks.Count && _chunks[chunkIndex].State == ChunkState.Ready;
            }
        }

        /// <summary>
        /// Get chunk index for a given time
        /// </summary>
        public int GetChunkIndexForTime(TimeSpan time)
        {
            return (int)(time.TotalSeconds / _settings.ChunkDurationSeconds);
        }

        /// <param name="extractAudioRange">Reads mono samples for [start, end) of a local video file; an
        /// empty array on failure. The decoder is the head's: WPF uses NAudio's MediaFoundationReader.</param>
        public ChunkManager(AudioSyncSettings settings,
            Func<string, TimeSpan, TimeSpan, CancellationToken, float[]> extractAudioRange)
        {
            _settings = settings;
            _extractAudioRange = extractAudioRange;
            _downloader = new VideoDownloader();
            _analyzer = new AudioAnalyzer();
            _track = new HapticTrack(_analyzer.OutputSampleRate, settings.ChunkDurationSeconds, AudioAnalyzer.ExactOutputRate);
            _lowTrack = new HapticTrack(_analyzer.OutputSampleRate, settings.ChunkDurationSeconds, AudioAnalyzer.ExactOutputRate);
            _highTrack = new HapticTrack(_analyzer.OutputSampleRate, settings.ChunkDurationSeconds, AudioAnalyzer.ExactOutputRate);

            _downloader.ProgressChanged += OnDownloadProgress;
            _reshapeTimer = new Timer(_ => Reshape());
            _settings.PropertyChanged += OnSettingChanged;
        }

        private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName) && !ShapingSettings.Contains(e.PropertyName)) return;
            Interlocked.Increment(ref _shapeVersion);
            QueueReshape();
        }

        /// <summary>A dragged slider reports every step: at most one reshape per <see cref="ReshapeDelayMs"/>.</summary>
        private void QueueReshape()
        {
            if (Interlocked.Exchange(ref _reshapeQueued, 1) != 0) return;
            try { _reshapeTimer.Change(ReshapeDelayMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private void Reshape()
        {
            Interlocked.Exchange(ref _reshapeQueued, 0);   // first: a change from here on queues the next one
            try
            {
                lock (_reshapeGate)
                {
                    List<AudioChunk> loaded;
                    lock (_lock) loaded = _chunks.Where(c => c.State == ChunkState.Ready && c.Features != null).ToList();
                    foreach (var chunk in loaded)
                    {
                        var bands = _settings.BandSplit;
                        var intensities = AudioAnalyzer.Shape(chunk.Features!, _settings, bands, out var low, out var high);
                        lock (_lock)
                        {
                            // Another video, or none, since the list was taken.
                            if (_disposed || chunk.Index >= _chunks.Count || !ReferenceEquals(_chunks[chunk.Index], chunk)) return;
                            StoreLocked(chunk, intensities, bands, low, high);
                        }
                    }
                    if (loaded.Count > 0) Log.Debug("ChunkManager: Reshaped {Count} chunk(s) to the new settings", loaded.Count);
                }
            }
            catch (Exception ex) { Log.Warning(ex, "ChunkManager: Reshape failed"); }
        }

        private void StoreLocked(AudioChunk chunk, float[] intensities, bool bands, float[] low, float[] high)
        {
            chunk.IntensityData = intensities;
            _track.SetChunk(chunk.Index, intensities);
            if (chunk.Features != null) _track.SetBeats(chunk.Index, AudioAnalyzer.Beats(chunk.Features));
            if (!bands || low.Length == 0 || high.Length == 0) return;
            chunk.LowBandData = low;
            chunk.HighBandData = high;
            _lowTrack.SetChunk(chunk.Index, low);
            _highTrack.SetChunk(chunk.Index, high);
        }

        /// <summary>
        /// Initialize chunk processing for a video
        /// </summary>
        public void Initialize(string videoUrl, TimeSpan? estimatedDuration = null)
        {
            lock (_lock)
            {
                Stop();

                // Clean up previous cached video file before losing the reference
                if (!string.IsNullOrEmpty(_cachedVideoPath))
                {
                    try
                    {
                        if (File.Exists(_cachedVideoPath))
                            File.Delete(_cachedVideoPath);
                    }
                    catch { }
                }

                _videoUrl = videoUrl;
                // A real length from the page when it has one; otherwise a 30 min first plan that
                // grows on demand (ccp-bugs #1475: the plan used to stop dead at 30:00).
                _durationKnown = estimatedDuration is { } d && d > TimeSpan.Zero;
                _videoDuration = _durationKnown ? estimatedDuration!.Value : TimeSpan.FromMinutes(30);
                _chunks.Clear();
                _track.Clear();
                _lowTrack.Clear();
                _highTrack.Clear();
                _cachedVideoPath = null;

                // Create chunk definitions
                var chunkDuration = TimeSpan.FromSeconds(_settings.ChunkDurationSeconds);
                var currentTime = TimeSpan.Zero;
                int index = 0;

                while (currentTime < _videoDuration)
                {
                    var endTime = currentTime + chunkDuration;
                    if (endTime > _videoDuration)
                        endTime = _videoDuration;

                    _chunks.Add(new AudioChunk
                    {
                        Index = index++,
                        StartTime = currentTime,
                        EndTime = endTime,
                        State = ChunkState.NotStarted
                    });

                    currentTime = endTime;
                }

                Log.Information("ChunkManager: Initialized with {ChunkCount} chunks for video duration {Duration}",
                    _chunks.Count, _videoDuration);
            }
        }

        /// <summary>
        /// Start processing the first chunk (downloads video and processes first 5 min)
        /// </summary>
        public async Task StartFirstChunkAsync(CancellationToken ct = default)
        {
            if (_chunks.Count == 0 || string.IsNullOrEmpty(_videoUrl))
            {
                Error?.Invoke(this, "No video initialized");
                return;
            }

            await ProcessChunkAsync(0, ct);
        }

        /// <summary>
        /// Ensure a specific chunk is ready (for seek handling)
        /// Returns when the chunk is processed
        /// </summary>
        public async Task EnsureChunkReadyAsync(int chunkIndex, CancellationToken ct = default)
        {
            if (chunkIndex < 0)
                return;

            // Check if already ready
            lock (_lock)
            {
                // A seek past the planned end grows the plan (#1475).
                ExtendPlan(_chunks, chunkIndex, _settings.ChunkDurationSeconds);
                if (chunkIndex >= _chunks.Count)
                    return;
                if (_chunks[chunkIndex].State == ChunkState.Ready)
                    return;
            }

            // Signal that we're loading this chunk
            ChunkLoadingStarted?.Invoke(this, chunkIndex);

            // Process the chunk (will wait if another chunk is being processed)
            await ProcessChunkAsync(chunkIndex, ct);
        }

        /// <summary>
        /// Check buffer and trigger next chunk processing if needed
        /// </summary>
        public void CheckBufferAndProcess(TimeSpan currentPlaybackTime)
        {
            lock (_lock)
            {
                // Find the chunk for current time
                var currentChunkIndex = GetChunkIndexForTime(currentPlaybackTime);

                // Playback past the planned end grows the plan (#1475). With an unknown length
                // the next chunk is planned too so it buffers ahead; a known length only grows
                // when playback really runs past it.
                ExtendPlan(_chunks, _durationKnown ? currentChunkIndex : currentChunkIndex + 1,
                    _settings.ChunkDurationSeconds);

                // Check if we need to process upcoming chunks
                for (int i = currentChunkIndex; i < _chunks.Count && i <= currentChunkIndex + 1; i++)
                {
                    if (i < _chunks.Count && _chunks[i].State == ChunkState.NotStarted)
                    {
                        // A chunk still in the works at or before this one, inside the window, is left to
                        // finish: the next one starts after it. Cancelling it here made a mid-video resume
                        // ping-pong, the chunk under the playhead and the next one restarting each other on
                        // every tick (preview bug 33). A chunk the playhead has left (a seek) is cancelled below.
                        if (_backgroundTask is { IsCompleted: false }
                            && _backgroundChunk >= currentChunkIndex && _backgroundChunk <= i)
                            break;

                        Log.Information("ChunkManager: Starting chunk {Index} (current time: {Time:F1}s)",
                            i, currentPlaybackTime.TotalSeconds);

                        // Start background processing
                        var chunkToProcess = i;
                        _cts?.Cancel();
                        _cts = new CancellationTokenSource();
                        _backgroundChunk = chunkToProcess;
                        var token = _cts.Token;   // read now: the field may hold a newer source (or none) when the task runs
                        _backgroundTask = Task.Run(() => ProcessChunkAsync(chunkToProcess, token));
                        break; // Only start one at a time
                    }
                }
            }
        }

        /// <summary>
        /// Grow a chunk plan so it holds <paramref name="targetIndex"/>. New chunks sit on the
        /// same fixed grid <see cref="GetChunkIndexForTime"/> reads ([i*len, (i+1)*len)); a short
        /// last chunk that has not started is widened to its full grid slot first. Returns how
        /// many chunks were appended. Pure: the caller holds the lock.
        /// </summary>
        internal static int ExtendPlan(List<AudioChunk> chunks, int targetIndex, int chunkSeconds)
        {
            if (chunkSeconds <= 0 || targetIndex < chunks.Count)
                return 0;
            var len = TimeSpan.FromSeconds(chunkSeconds);

            if (chunks.Count > 0)
            {
                var last = chunks[^1];
                var gridEnd = TimeSpan.FromTicks(len.Ticks * (last.Index + 1));
                if (last.State == ChunkState.NotStarted && last.EndTime < gridEnd)
                    last.EndTime = gridEnd;
            }

            int added = 0;
            while (chunks.Count <= targetIndex)
            {
                int i = chunks.Count;
                chunks.Add(new AudioChunk
                {
                    Index = i,
                    StartTime = TimeSpan.FromTicks(len.Ticks * i),
                    EndTime = TimeSpan.FromTicks(len.Ticks * (i + 1)),
                    State = ChunkState.NotStarted
                });
                added++;
            }
            return added;
        }

        /// <summary>
        /// Process a specific chunk
        /// </summary>
        private async Task ProcessChunkAsync(int chunkIndex, CancellationToken ct)
        {
            // Use semaphore to ensure only one chunk processes at a time
            await _processingSemaphore.WaitAsync(ct);

            try
            {
                AudioChunk chunk;
                lock (_lock)
                {
                    if (chunkIndex >= _chunks.Count)
                        return;
                    chunk = _chunks[chunkIndex];
                    if (chunk.State == ChunkState.Ready)
                        return; // Already done
                    if (chunk.State != ChunkState.NotStarted && chunk.State != ChunkState.Failed)
                        return; // Already processing

                    chunk.State = ChunkState.Downloading;
                    _currentlyProcessingChunk = chunkIndex;
                }

                Log.Information("ChunkManager: Processing chunk {Index} ({Start:F0}s - {End:F0}s)",
                    chunkIndex, chunk.StartTime.TotalSeconds, chunk.EndTime.TotalSeconds);

                // Download video if not already cached
                if (string.IsNullOrEmpty(_cachedVideoPath) || !File.Exists(_cachedVideoPath))
                {
                    Progress?.Invoke(this, new ChunkProgressEventArgs(chunkIndex, "Downloading video...", 0));
                    _cachedVideoPath = await _downloader.DownloadAsync(_videoUrl!, ct);
                    Log.Information("ChunkManager: Video downloaded to {Path}", _cachedVideoPath);
                }

                lock (_lock)
                {
                    chunk.State = ChunkState.Extracting;
                }

                Progress?.Invoke(this, new ChunkProgressEventArgs(chunkIndex, $"Extracting audio (chunk {chunkIndex + 1})...", 33));

                // Extract audio for THIS CHUNK ONLY
                var videoPath = _cachedVideoPath;
                var samples = await Task.Run(() => _extractAudioRange(videoPath, chunk.StartTime, chunk.EndTime, ct), ct);

                if (samples.Length == 0)
                {
                    Log.Warning("ChunkManager: No audio samples extracted for chunk {Index}", chunkIndex);
                    lock (_lock)
                    {
                        chunk.State = ChunkState.Failed;
                        chunk.ErrorMessage = "No audio samples";
                    }
                    return;
                }

                lock (_lock)
                {
                    chunk.State = ChunkState.Analyzing;
                }

                Progress?.Invoke(this, new ChunkProgressEventArgs(chunkIndex, $"Analyzing audio (chunk {chunkIndex + 1})...", 66));

                // Reset analyzer for each chunk to get proper normalization
                _analyzer.Reset();

                // Analyze audio. Band tracks come out of the SAME FFT pass (Phase F).
                var features = _analyzer.ExtractFeatures(samples);
                var shapedAt = Volatile.Read(ref _shapeVersion);
                bool wantBands = _settings.BandSplit;
                var intensities = AudioAnalyzer.Shape(features, _settings, wantBands, out var lowBand, out var highBand);

                // Store results
                lock (_lock)
                {
                    chunk.Features = features;
                    chunk.State = ChunkState.Ready;

                    // Add chunk to track at the correct position
                    StoreLocked(chunk, intensities, wantBands, lowBand, highBand);
                    _currentlyProcessingChunk = -1;
                }
                // A slider moved while this chunk was being shaped, before a reshape could see it.
                if (Volatile.Read(ref _shapeVersion) != shapedAt) QueueReshape();

                Progress?.Invoke(this, new ChunkProgressEventArgs(chunkIndex, "Ready", 100));
                ChunkReady?.Invoke(this, chunk);

                Log.Information("ChunkManager: Chunk {Index} ready with {Samples} intensity samples ({Duration:F1}s of audio)",
                    chunkIndex, intensities.Length, (double)intensities.Length / _analyzer.OutputSampleRate);
            }
            catch (OperationCanceledException)
            {
                lock (_lock)
                {
                    if (chunkIndex < _chunks.Count)
                        _chunks[chunkIndex].State = ChunkState.NotStarted;
                    _currentlyProcessingChunk = -1;
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (chunkIndex < _chunks.Count)
                    {
                        _chunks[chunkIndex].State = ChunkState.Failed;
                        _chunks[chunkIndex].ErrorMessage = ex.Message;
                    }
                    _currentlyProcessingChunk = -1;
                }
                Error?.Invoke(this, $"Chunk {chunkIndex} failed: {ex.Message}");
                Log.Error(ex, "ChunkManager: Failed to process chunk {Index}", chunkIndex);
            }
            finally
            {
                _processingSemaphore.Release();
            }
        }

        /// <summary>
        /// Stop all processing
        /// </summary>
        public void Stop()
        {
            _cts?.Cancel();
            try
            {
                _backgroundTask?.Wait(1000);
            }
            catch { }
            _cts?.Dispose();
            _cts = null;
            _backgroundTask = null;
            _backgroundChunk = -1;
            _currentlyProcessingChunk = -1;
        }

        /// <summary>
        /// Clean up and dispose
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            lock (_lock) _disposed = true;
            _settings.PropertyChanged -= OnSettingChanged;
            _reshapeTimer.Dispose();
            Stop();

            // Clean up cached video file
            if (!string.IsNullOrEmpty(_cachedVideoPath))
            {
                try
                {
                    if (File.Exists(_cachedVideoPath))
                        File.Delete(_cachedVideoPath);
                }
                catch { }
            }

            _downloader.Dispose();
            _processingSemaphore.Dispose();
        }

        private void OnDownloadProgress(object? sender, DownloadProgressEventArgs e)
        {
            var percent = e.PercentComplete ?? 0;
            Progress?.Invoke(this, new ChunkProgressEventArgs(-1, $"Downloading... {percent:F0}%", (int)(percent * 0.33)));
        }
    }

    /// <summary>
    /// Progress event arguments for chunk processing
    /// </summary>
    public class ChunkProgressEventArgs : EventArgs
    {
        public int ChunkIndex { get; }
        public string Status { get; }
        public int PercentComplete { get; }

        public ChunkProgressEventArgs(int chunkIndex, string status, int percentComplete)
        {
            ChunkIndex = chunkIndex;
            Status = status;
            PercentComplete = percentComplete;
        }
    }
}
