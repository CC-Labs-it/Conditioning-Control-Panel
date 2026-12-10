using System;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The audio seam: the four things ported views ask of the audio service. The service itself
    /// is NAudio and LibVLC on Windows and stays in the head; a Linux backend is a later layer.
    ///
    /// <para>Unseeded means "no audio on this head": <see cref="PlayOneShot"/> fires the finished
    /// callback at once and returns, which is exactly what the service does when disposed, so a
    /// view that sequences on the sound still proceeds; ducking is a no-op and the generation
    /// never advances.</para>
    ///
    /// <para><c>ApplyPreferredDevice</c> is deliberately not here: it takes an NAudio or LibVLC
    /// player object, which is the head's business. A view that needs it keeps its note.</para>
    /// </summary>
    public static class CoreAudio
    {
        /// <summary>WPF AudioService's cadence for catching sessions born during a duck window.</summary>
        public const int DuckRescanIntervalMs = 2_500;

        /// <summary>Do not recapture an already-silent session as its original volume on a rescan.</summary>
        public static bool IsSilentForDuckRescan(float volume) => volume <= 0.001f;

        public static volatile Action<string, float, string, Action<TimeSpan>?, Action?>? PlayOneShotProvider;
        public static volatile Action<int>? DuckProvider;
        public static volatile Action<long>? UnduckProvider;
        public static volatile Action? ForceUnduckProvider;
        public static volatile Func<long>? DuckGenerationProvider;

        public static void PlayOneShot(string path, float volume, string tag = "audio",
                                       Action<TimeSpan>? onStarted = null, Action? onFinished = null)
        {
            var p = PlayOneShotProvider;
            if (p is null) { try { onFinished?.Invoke(); } catch { } return; }
            try { p(path, volume, tag, onStarted, onFinished); }
            catch { try { onFinished?.Invoke(); } catch { } }
        }

        /// <summary>Optional: a player that also hands back the clip's stop (WPF's one-shot handle.Stop).</summary>
        public static volatile Func<string, float, string, Action<TimeSpan>?, Action?, Action?>? PlayStoppableProvider;

        /// <summary><see cref="PlayOneShot"/> that returns a stop for the clip (never null). Without a
        /// stoppable provider the clip plays through and the stop is a no-op.</summary>
        public static Action PlayStoppable(string path, float volume, string tag = "audio",
                                           Action<TimeSpan>? onStarted = null, Action? onFinished = null)
        {
            var p = PlayStoppableProvider;
            if (p is null) { PlayOneShot(path, volume, tag, onStarted, onFinished); return Noop; }
            try { return p(path, volume, tag, onStarted, onFinished) ?? Noop; }
            catch { try { onFinished?.Invoke(); } catch { } return Noop; }
        }

        /// <summary>Optional: <see cref="PlayStoppable"/> for a sound held in memory (a file decrypted from an encrypted
        /// pack, never written to disk). Arguments: the bytes, a name for the recent-sounds log, volume, tag, onStarted,
        /// onFinished.</summary>
        public static volatile Func<byte[], string, float, string, Action<TimeSpan>?, Action?, Action?>? PlayStoppableBytesProvider;

        /// <summary><see cref="PlayStoppable"/> for <paramref name="data"/> in memory. Without a provider nothing plays:
        /// onFinished fires at once and the stop is a no-op.</summary>
        public static Action PlayStoppableBytes(byte[] data, string name, float volume, string tag = "audio",
                                                Action<TimeSpan>? onStarted = null, Action? onFinished = null)
        {
            var p = PlayStoppableBytesProvider;
            if (p is null || data is null || data.Length == 0) { try { onFinished?.Invoke(); } catch { } return Noop; }
            try { return p(data, name, volume, tag, onStarted, onFinished) ?? Noop; }
            catch { try { onFinished?.Invoke(); } catch { } return Noop; }
        }

        // WPF AudioService.cs:889: zero stays silent; positive levels use the 1.5 curve and 5% floor.
        public static float SoundGain(int volumePercent, int masterVolume)
        {
            var level = Math.Clamp(volumePercent, 0, 100) / 100f * (Math.Clamp(masterVolume, 0, 100) / 100f);
            return level <= 0f ? 0f : Math.Max(0.05f, (float)Math.Pow(level, 1.5));
        }

        public static volatile Action? StopSoundProvider;
        public static void StopSound() { try { StopSoundProvider?.Invoke(); } catch { } }

        private static void Noop() { }

        [ThreadStatic]
        private static (string? File, string? Member) _currentDuckCaller;

        /// <summary>WPF AudioService.cs:976: the active Duck call's formatted caller ("File.Member" or "unknown").</summary>
        internal static string CurrentDuckCaller =>
            Services.Audio.RecentSounds.DuckCaller(_currentDuckCaller.File, _currentDuckCaller.Member);

        public static void Duck(int strength = 80,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
            [System.Runtime.CompilerServices.CallerMemberName] string callerMember = "")
        {
            var prev = _currentDuckCaller;
            _currentDuckCaller = (callerFile, callerMember);
            try { DuckProvider?.Invoke(strength); }
            catch { }
            finally { _currentDuckCaller = prev; }
        }
        public static void ForceUnduck() { try { ForceUnduckProvider?.Invoke(); } catch { } }
        public static void Unduck(long generation = -1) { try { UnduckProvider?.Invoke(generation); } catch { } }
        public static long DuckGeneration { get { try { return DuckGenerationProvider?.Invoke() ?? 0; } catch { return 0; } } }

        /// <summary>Optional: the head's "endpoint down, stay quiet" probe (WPF AudioService.IsOutputSuppressed).
        /// Unseeded reads false.</summary>
        public static volatile Func<bool>? IsOutputSuppressedProvider;
        public static bool IsOutputSuppressed { get { try { return IsOutputSuppressedProvider?.Invoke() ?? false; } catch { return false; } } }
    }
}
