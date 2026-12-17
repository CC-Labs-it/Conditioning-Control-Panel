using System;
using System.Collections.Generic;
using System.IO;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Row B144, the recovery rule: a crash record (the Lockdown's, the remote controller's, a session's or a ramp's)
    /// is removed only by a settings save that reached disk AFTER the member's own values were put back in memory.
    ///
    /// <para>The caller puts the member's values back in memory, reads <see cref="SettingsService.IssuedSaveSequence"/>,
    /// arms <see cref="RemoveAfterSave"/> with it, and only then tries its own save. A save that was issued before that
    /// number (a stale snapshot still in flight, hole H1 of the second read) never removes the record, whatever order it
    /// lands in. The record stays armed until its delete succeeds (H4), and is never deleted once a writer put a newer
    /// record in its place since it was armed (H3, H5): every writer goes through <see cref="Write"/>, which bumps the
    /// record's generation under the one lock that also covers the check and the delete. A caller that could not READ a
    /// record (an I/O or access error) does not arm it at all (H9).</para>
    ///
    /// <para>Never calls a settings save, and never takes another lock while holding its own.</para>
    /// </summary>
    internal static class KeptRecord
    {
        private static readonly object Lock = new();
        private static readonly StringComparer PathComparer =
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private static readonly Dictionary<string, long> Generations = new(PathComparer);
        private static readonly Dictionary<string, Pending> Waiting = new(PathComparer);

        /// <summary>The delete. Tests swap it for one that fails (H4); restore what you found.</summary>
        internal static Action<string> DeleteFile = File.Delete;

        private sealed class Pending
        {
            public required SettingsService Service { get; init; }
            public required long After { get; init; }
            public required long Generation { get; init; }
            public Func<bool>? Replace { get; init; }
            public Action<long>? Handler { get; set; }
        }

        private static string Key(string path) => Path.GetFullPath(path);

        private static long GenerationOf(string key) => Generations.TryGetValue(key, out var g) ? g : 0;

        /// <summary>Runs a writer of the record at <paramref name="path"/> under the lock. A write that answers true
        /// moves the record's generation, so an older arm never deletes the new record.</summary>
        internal static bool Write(string path, Func<bool> write)
        {
            var key = Key(path);
            lock (Lock)
            {
                var written = write();
                if (written) Generations[key] = GenerationOf(key) + 1;
                return written;
            }
        }

        /// <summary>The record's generation (how many writes succeeded through <see cref="Write"/>). For tests.</summary>
        internal static long Generation(string path)
        {
            lock (Lock) return GenerationOf(Key(path));
        }

        /// <summary>True while a removal is armed for <paramref name="path"/>. For tests.</summary>
        internal static bool IsArmed(string path)
        {
            lock (Lock) return Waiting.ContainsKey(Key(path));
        }

        /// <summary>
        /// Arms the removal of <paramref name="path"/>: the first save of <paramref name="service"/> ISSUED after
        /// <paramref name="after"/> that reaches disk deletes it, unless the record was written again since now. Call
        /// it after the member's values are back in memory and BEFORE the save that should remove it. Replaces an
        /// earlier arm of the same record. Row B146: with <paramref name="replace"/> the record is rewritten by it (true
        /// when the new record reached disk) in place of the delete, under the same rules.
        /// </summary>
        internal static void RemoveAfterSave(string path, SettingsService service, long after, Func<bool>? replace = null)
        {
            var key = Key(path);
            Pending pending;
            lock (Lock)
            {
                DisarmLocked(key);
                pending = new Pending { Service = service, After = after, Generation = GenerationOf(key), Replace = replace };
                var armed = pending;
                pending.Handler = sequence => OnSaved(key, armed, sequence);
                Waiting[key] = pending;
                service.SaveReachedDisk += pending.Handler;
            }
            // A save issued after `after` may have landed between reading the number and arming.
            var written = service.LastWrittenSaveSequence;
            if (written > after) OnSaved(key, pending, written);
        }

        private static void OnSaved(string key, Pending pending, long sequence)
        {
            if (sequence <= pending.After) return;   // a stale snapshot (H1): it may carry the borrowed values
            lock (Lock)
            {
                if (!Waiting.TryGetValue(key, out var current) || !ReferenceEquals(current, pending)) return;
                if (GenerationOf(key) != pending.Generation)
                {
                    // A newer record was written since this arm: it is not this arm's to remove (H3, H5).
                    DisarmLocked(key);
                    return;
                }
                try
                {
                    if (pending.Replace != null)
                    {
                        if (!pending.Replace()) throw new IOException("the record was not rewritten");
                        Generations[key] = GenerationOf(key) + 1;
                    }
                    else if (File.Exists(key)) DeleteFile(key);
                    DisarmLocked(key);
                }
                catch (Exception ex)
                {
                    // Stays armed (H4): the next save that reaches disk tries again.
                    Log.Warning("Crash record {Record} not removed yet: {Error}", Path.GetFileName(key), ex.Message);
                }
            }
        }

        private static void DisarmLocked(string key)
        {
            if (!Waiting.Remove(key, out var old)) return;
            if (old.Handler != null) old.Service.SaveReachedDisk -= old.Handler;
        }
    }
}
