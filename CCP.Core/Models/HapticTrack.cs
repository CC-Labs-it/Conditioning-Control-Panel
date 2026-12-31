using System;
using System.Collections.Concurrent;

namespace ConditioningControlPanel.Models
{
    /// <summary>
    /// Represents a haptic intensity track generated from audio analysis.
    /// Stores intensity values indexed by time for synchronized playback.
    /// Supports progressive chunk loading and sparse chunk storage.
    /// </summary>
    public class HapticTrack
    {
        /// <summary>
        /// Number of intensity samples per second (typically ~86 for 512 hop size at 44.1kHz)
        /// </summary>
        public int SamplesPerSecond { get; }

        /// <summary>
        /// The rate the samples were really made at. 44100 / 512 is 86.13, and reading such a chunk at the
        /// whole number 86 fell behind the video by almost half a second towards the end of every five-minute
        /// chunk (ccp-bugs #1971).
        /// </summary>
        public double ExactSamplesPerSecond { get; }

        /// <summary>
        /// Total duration of loaded data
        /// </summary>
        public TimeSpan Duration { get; private set; }

        /// <summary>
        /// Intensity data organized by chunk index
        /// Each chunk contains intensity values for its time range
        /// Chunks can be null if not yet loaded (sparse loading)
        /// </summary>
        // Playback reads this while a worker adds a chunk or reshapes one.
        private readonly ConcurrentDictionary<int, float[]> _chunks = new();

        /// <summary>Beats per chunk, in seconds from the start of that chunk, ascending.</summary>
        private readonly ConcurrentDictionary<int, float[]> _beats = new();

        /// <summary>
        /// Duration of each chunk in seconds
        /// </summary>
        public int ChunkDurationSeconds { get; }

        /// <summary>
        /// Duration of each chunk
        /// </summary>
        public TimeSpan ChunkDuration => TimeSpan.FromSeconds(ChunkDurationSeconds);

        /// <summary>
        /// Number of chunks currently loaded
        /// </summary>
        public int ChunkCount => _chunks.Count;

        /// <summary>
        /// Highest chunk index that has been loaded
        /// </summary>
        public int HighestChunkIndex { get; private set; } = -1;

        /// <summary>
        /// Creates a new haptic track with specified parameters
        /// </summary>
        /// <param name="samplesPerSecond">Intensity values per second</param>
        /// <param name="chunkDurationSeconds">Duration of each chunk in seconds</param>
        /// <param name="exactSamplesPerSecond">The true rate when it is not a whole number; 0 = the whole number</param>
        public HapticTrack(int samplesPerSecond, int chunkDurationSeconds = 300, double exactSamplesPerSecond = 0)
        {
            SamplesPerSecond = samplesPerSecond;
            ExactSamplesPerSecond = exactSamplesPerSecond > 0 ? exactSamplesPerSecond : samplesPerSecond;
            ChunkDurationSeconds = chunkDurationSeconds;
            Duration = TimeSpan.Zero;
        }

        /// <summary>
        /// Adds a new chunk of intensity data (appends to end)
        /// </summary>
        public void AddChunk(float[] intensities)
        {
            var nextIndex = HighestChunkIndex + 1;
            SetChunk(nextIndex, intensities);
        }

        /// <summary>
        /// Sets a chunk at a specific index (supports out-of-order loading)
        /// </summary>
        public void SetChunk(int chunkIndex, float[] intensities)
        {
            _chunks[chunkIndex] = intensities;

            if (chunkIndex > HighestChunkIndex)
            {
                HighestChunkIndex = chunkIndex;
            }

            // Recalculate duration based on highest chunk
            var chunkEndTime = TimeSpan.FromSeconds((chunkIndex + 1) * ChunkDurationSeconds);
            if (chunkEndTime > Duration)
            {
                Duration = chunkEndTime;
            }
        }

        /// <summary>
        /// Checks if a specific chunk is loaded
        /// </summary>
        public bool IsChunkLoaded(int chunkIndex)
        {
            return _chunks.ContainsKey(chunkIndex);
        }

        /// <summary>
        /// Gets the intensity value at a specific time with linear interpolation
        /// </summary>
        /// <param name="time">Time position in the track</param>
        /// <returns>Intensity value between 0.0 and 1.0, or 0 if time is out of range or chunk not loaded</returns>
        public float GetIntensityAt(TimeSpan time)
        {
            if (time < TimeSpan.Zero || _chunks.Count == 0)
                return 0f;

            // Determine which chunk contains this time
            var chunkIndex = (int)(time.TotalSeconds / ChunkDurationSeconds);

            // Check if this chunk is loaded
            if (!_chunks.TryGetValue(chunkIndex, out var chunk) || chunk == null || chunk.Length == 0)
            {
                return 0f; // Chunk not loaded yet
            }

            // Calculate position within the chunk
            var chunkStartTime = TimeSpan.FromSeconds(chunkIndex * ChunkDurationSeconds);
            var timeInChunk = time - chunkStartTime;

            // Convert to sample index with interpolation
            var exactSampleIndex = timeInChunk.TotalSeconds * ExactSamplesPerSecond;
            var sampleIndex = (int)exactSampleIndex;
            var fraction = (float)(exactSampleIndex - sampleIndex);

            if (sampleIndex >= chunk.Length - 1)
            {
                return chunk[^1];
            }

            if (sampleIndex < 0)
            {
                return chunk[0];
            }

            // Linear interpolation between samples for smooth output
            var current = chunk[sampleIndex];
            var next = chunk[Math.Min(sampleIndex + 1, chunk.Length - 1)];
            return current + (next - current) * fraction;
        }

        /// <summary>The beats of a chunk, in seconds from its start, ascending.</summary>
        public void SetBeats(int chunkIndex, float[] secondsInChunk) => _beats[chunkIndex] = secondsInChunk;

        /// <summary>The beats after <paramref name="from"/> and up to <paramref name="span"/> later, as
        /// milliseconds after <paramref name="from"/>, ascending. Empty where nothing is loaded.</summary>
        public System.Collections.Generic.List<double> BeatsAfter(TimeSpan from, TimeSpan span)
        {
            var found = new System.Collections.Generic.List<double>();
            if (from < TimeSpan.Zero || span <= TimeSpan.Zero || _beats.IsEmpty) return found;
            var start = from.TotalSeconds;
            var end = start + span.TotalSeconds;
            for (var c = GetChunkIndexForTime(from); c <= (int)(end / ChunkDurationSeconds); c++)
            {
                if (!_beats.TryGetValue(c, out var beats)) continue;
                var chunkStart = (double)c * ChunkDurationSeconds;
                var i = Array.BinarySearch(beats, (float)(start - chunkStart));
                for (i = i < 0 ? ~i : i; i < beats.Length; i++)
                {
                    var at = chunkStart + beats[i];
                    if (at > end) break;
                    if (at > start) found.Add((at - start) * 1000);
                }
            }
            return found;
        }

        /// <summary>
        /// Checks if we have analyzed data for the specified time
        /// </summary>
        /// <param name="time">Time to check</param>
        /// <returns>True if chunk for this time is loaded</returns>
        public bool HasDataForTime(TimeSpan time)
        {
            if (time < TimeSpan.Zero)
                return false;

            var chunkIndex = (int)(time.TotalSeconds / ChunkDurationSeconds);
            return _chunks.ContainsKey(chunkIndex);
        }

        /// <summary>
        /// Gets the amount of contiguous analyzed time ahead of the specified position
        /// </summary>
        public TimeSpan GetBufferAhead(TimeSpan currentTime)
        {
            if (_chunks.Count == 0)
                return TimeSpan.Zero;

            var currentChunkIndex = (int)(currentTime.TotalSeconds / ChunkDurationSeconds);

            // Find how many contiguous chunks we have from current position
            int contiguousChunks = 0;
            for (int i = currentChunkIndex; i <= HighestChunkIndex; i++)
            {
                if (_chunks.ContainsKey(i))
                    contiguousChunks++;
                else
                    break; // Gap found
            }

            if (contiguousChunks == 0)
                return TimeSpan.Zero;

            var bufferEndTime = TimeSpan.FromSeconds((currentChunkIndex + contiguousChunks) * ChunkDurationSeconds);
            var bufferAhead = bufferEndTime - currentTime;
            return bufferAhead > TimeSpan.Zero ? bufferAhead : TimeSpan.Zero;
        }

        /// <summary>
        /// Clears all chunk data (for cleanup or reset)
        /// </summary>
        public void Clear()
        {
            _chunks.Clear();
            _beats.Clear();
            Duration = TimeSpan.Zero;
            HighestChunkIndex = -1;
        }

        /// <summary>
        /// Gets the chunk index for a given time
        /// </summary>
        public int GetChunkIndexForTime(TimeSpan time)
        {
            return (int)(time.TotalSeconds / ChunkDurationSeconds);
        }
    }
}
