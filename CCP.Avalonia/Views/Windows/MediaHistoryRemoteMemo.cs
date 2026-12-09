using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services.Fyp.Online;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF RemoteMediaCache's in-memory half (Services/Fyp/Online/RemoteMediaCache.cs:50-51, 301-305, 520-545) as the
    /// Media Log uses it for an online still that is NOT Scrolller's: bytes a "Load preview" fetched stay in memory
    /// for the process (64 entries, 64 MB, least recently used out first, gone 24 h after the download), so a later
    /// row click, in this window or a reopened one, draws the still again without a fetch.
    ///
    /// A Scrolller url never comes here: it is held only by the device cache (Core <see cref="ScrolllerDiskCache"/>,
    /// charged against the daily share, emptied by the off switch), which is the licence rule.
    /// </summary>
    internal static class MediaHistoryRemoteMemo
    {
        private const int MaxEntries = 64;
        private const long MaxBytes = 64L * 1024 * 1024;

        private sealed class Entry
        {
            public required byte[] Bytes;
            public long Stamp;
            public DateTime DownloadedUtc;
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<string, Entry> Cache = new(StringComparer.Ordinal);
        private static long _bytes, _tick;

        /// <summary>Test seam: the clock the 24 h rule reads.</summary>
        internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;

        /// <summary>WPF IsCached: held and not past its day. Never a fetch, never a Scrolller url.</summary>
        internal static bool Contains(string? url) => TryGet(url) != null;

        /// <summary>The held bytes (WPF GetOrStart's cache hit, which marks the entry as used), or null.</summary>
        internal static byte[]? TryGet(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || ScrolllerPolicy.IsScrolllerUrl(url)) return null;
            lock (Gate)
            {
                if (!Cache.TryGetValue(url, out var e)) return null;
                if (ScrolllerCacheBook.IsExpiredAt(e.DownloadedUtc, UtcNow()))
                {
                    _bytes -= e.Bytes.LongLength;
                    Cache.Remove(url);
                    return null;
                }
                e.Stamp = ++_tick;
                return e.Bytes;
            }
        }

        /// <summary>WPF Store: insert, evicting least recently used until both caps hold. A Scrolller url is refused.</summary>
        internal static void Store(string url, byte[] bytes)
        {
            if (string.IsNullOrWhiteSpace(url) || bytes.Length == 0 || ScrolllerPolicy.IsScrolllerUrl(url)) return;
            lock (Gate)
            {
                if (Cache.Remove(url, out var existing)) _bytes -= existing.Bytes.LongLength;
                while (Cache.Count > 0 && (Cache.Count + 1 > MaxEntries || _bytes + bytes.LongLength > MaxBytes))
                {
                    string? oldest = null;
                    long oldestStamp = long.MaxValue;
                    foreach (var kvp in Cache)
                        if (kvp.Value.Stamp < oldestStamp) { oldestStamp = kvp.Value.Stamp; oldest = kvp.Key; }
                    if (oldest == null) break;
                    _bytes -= Cache[oldest].Bytes.LongLength;
                    Cache.Remove(oldest);
                }
                Cache[url] = new Entry { Bytes = bytes, Stamp = ++_tick, DownloadedUtc = UtcNow() };
                _bytes += bytes.LongLength;
            }
        }

        /// <summary>Test seam.</summary>
        internal static void Clear()
        {
            lock (Gate) { Cache.Clear(); _bytes = 0; }
        }
    }
}
