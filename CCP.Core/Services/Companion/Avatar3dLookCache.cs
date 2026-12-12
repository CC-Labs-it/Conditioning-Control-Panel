using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Her tube clips for the looks baked on this PC (owner pick 2026-12-10, "local bake on close"): one folder per look
    /// under the user's data folder, named by <see cref="Avatar3dLookHash"/>, each an <see cref="Avatar3dPack"/> in the
    /// shipped pack's scheme (every file encrypted under an obfuscated name, an encrypted index). The store terms of her
    /// bought files say an end user must not be able to pull them out, and a clip rendered from them is hers too: the app
    /// writes nothing of hers in the clear, the clips go from memory straight into the encrypted files.
    /// <para>A bake writes clip by clip and re-writes its index after each one with a <c>partial</c> mark, so a bake cut by
    /// a quit, panic, the show or another look resumes after the clips already in. The last <see cref="Keep"/> looks worn
    /// or baked are kept (about 150 MB), half-baked ones included; older ones go when <see cref="Evict"/> runs. Her start look has no
    /// folder: its clips ship with the app.</para>
    /// </summary>
    public sealed class Avatar3dLookCache
    {
        /// <summary>The folder under the user's data folder.</summary>
        public const string FolderName = "avatar3d-looks";

        /// <summary>Looks kept besides the one baking, finished or half baked.</summary>
        public const int Keep = 3;

        /// <summary>An empty file whose time says when the look was last worn (it holds nothing).</summary>
        internal const string StampName = "used";

        public Avatar3dLookCache(string root) => Root = Path.GetFullPath(root);

        /// <summary>The cache folder.</summary>
        public string Root { get; }

        /// <summary>The folder of the look named <paramref name="hash"/>.</summary>
        public string FolderOf(string hash)
            => Avatar3dLookHash.IsWellFormed(hash) ? Path.Combine(Root, hash) : throw new ArgumentException("not a look name", nameof(hash));

        /// <summary>The look's finished pack when it holds every one of <paramref name="paths"/>, else null (none, still
        /// baking, damaged, or baked before a clip was added to the set).</summary>
        public Avatar3dPack? OpenComplete(string? hash, IEnumerable<string> paths)
        {
            if (!Avatar3dLookHash.IsWellFormed(hash)) return null;
            var pack = Avatar3dPack.Open(FolderOf(hash!));
            return pack is { IsPartial: false } && pack.HasAll("", paths) ? pack : null;
        }

        /// <summary>Starts or resumes the bake of the look named <paramref name="hash"/>.</summary>
        public Writer Begin(string hash) => new(FolderOf(hash));

        /// <summary>Marks the look as worn or baked now (eviction keeps the most recently used).</summary>
        public void Touch(string? hash)
        {
            if (!Avatar3dLookHash.IsWellFormed(hash)) return;
            var folder = FolderOf(hash!);
            if (!Directory.Exists(folder)) return;
            try
            {
                var stamp = Path.Combine(folder, StampName);
                if (!File.Exists(stamp)) File.WriteAllBytes(stamp, Array.Empty<byte>());
                File.SetLastWriteTimeUtc(stamp, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>When the look was last worn (its stamp, else its folder's time); null when it has no folder.</summary>
        public DateTime? LastWorn(string hash)
        {
            var folder = FolderOf(hash);
            if (!Directory.Exists(folder)) return null;
            var stamp = Path.Combine(folder, StampName);
            return File.Exists(stamp) ? File.GetLastWriteTimeUtc(stamp) : Directory.GetLastWriteTimeUtc(folder);
        }

        /// <summary>The looks with a folder here, finished or not.</summary>
        public IReadOnlyList<string> Looks()
            => Directory.Exists(Root)
                ? Directory.GetDirectories(Root).Select(Path.GetFileName).Where(Avatar3dLookHash.IsWellFormed).Select(n => n!).ToList()
                : Array.Empty<string>();

        /// <summary>
        /// Keeps the <see cref="Keep"/> most recently used looks, finished or half baked, and the looks in
        /// <paramref name="protect"/> (the one she wears, the one baking); every other look, every folder with no clip in
        /// it and anything else in the folder goes. Returns the names removed. A half-baked look stays so that going back
        /// to it resumes after its clips (preview bug 34: starting one look's bake used to throw away every other look's
        /// clips); it can only be smaller than a finished one, so the folder never holds more than before.
        /// </summary>
        public IReadOnlyList<string> Evict(params string?[] protect)
        {
            var removed = new List<string>();
            if (!Directory.Exists(Root)) return removed;
            var keep = new HashSet<string>(protect.Where(Avatar3dLookHash.IsWellFormed).Select(h => h!), StringComparer.Ordinal);
            var kept = new List<(string Hash, DateTime When)>();
            foreach (var dir in Directory.GetDirectories(Root))
            {
                var name = Path.GetFileName(dir);
                if (!Avatar3dLookHash.IsWellFormed(name)) { Remove(dir, null, removed); continue; }
                if (keep.Contains(name)) continue;
                if (Avatar3dPack.Open(dir) == null) { Remove(dir, name, removed); continue; }
                kept.Add((name, LastWorn(name) ?? DateTime.MinValue));
            }
            // a protected finished look counts toward the kept ones; a protected bake still running does not
            int room = Math.Max(0, Keep - keep.Count(h => Avatar3dPack.Open(Path.Combine(Root, h)) is { IsPartial: false }));
            foreach (var (hash, _) in kept.OrderByDescending(f => f.When).ThenBy(f => f.Hash, StringComparer.Ordinal).Skip(room))
                Remove(Path.Combine(Root, hash), hash, removed);
            foreach (var file in Directory.GetFiles(Root))
                try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return removed;
        }

        private static void Remove(string dir, string? hash, List<string> removed)
        {
            try { Directory.Delete(dir, recursive: true); if (hash != null) removed.Add(hash); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Serilog.Log.Debug("Avatar3dLookCache: {Dir} could not be removed ({Error})", dir, ex.Message);
            }
        }

        /// <summary>
        /// Writes one look's pack clip by clip. Each file is encrypted from memory into a temporary file and moved into
        /// place, then the index is written again (marked partial until <see cref="Complete"/>), so a cut bake leaves only
        /// whole, encrypted files and an index that names them.
        /// </summary>
        public sealed class Writer
        {
            private readonly string _folder;
            private readonly SortedDictionary<string, (string File, long Length)> _files = new(StringComparer.Ordinal);

            internal Writer(string folder)
            {
                _folder = folder;
                Directory.CreateDirectory(folder);
                // resume: what an earlier run finished is kept, as long as its file is still there
                if (Avatar3dPack.Open(folder) is { } earlier)
                    foreach (var path in earlier.Paths)
                    {
                        var stored = StoredName(path);
                        if (File.Exists(Path.Combine(folder, stored))) _files[path] = (stored, earlier.LengthOf(path));
                    }
                foreach (var stray in Directory.GetFiles(folder, "*.tmp"))
                    try { File.Delete(stray); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            /// <summary>The pack folder.</summary>
            public string Folder => _folder;

            /// <summary>True when <paramref name="path"/> is in already (written by this run or an earlier one).</summary>
            public bool Has(string path) => _files.ContainsKey(path);

            /// <summary>The paths in so far.</summary>
            public IReadOnlyCollection<string> Paths => _files.Keys;

            /// <summary>Encrypts <paramref name="plain"/> under <paramref name="path"/> and writes the index again.</summary>
            public void Add(string path, byte[] plain)
            {
                if (!Avatar3dPack.IsSafePath(path)) throw new ArgumentException("unsafe pack path " + path, nameof(path));
                var stored = StoredName(path);
                var dest = Path.Combine(_folder, stored);
                var temp = dest + ".tmp";
                using (var input = new MemoryStream(plain, writable: false))
                using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    Avatar3dPack.Encrypt(input, output);
                File.Move(temp, dest, overwrite: true);
                _files[path] = (stored, plain.LongLength);
                WriteIndex(partial: true);
            }

            /// <summary>The bake is done: the index loses its partial mark.</summary>
            public void Complete() => WriteIndex(partial: false);

            private void WriteIndex(bool partial)
            {
                var index = Path.Combine(_folder, Avatar3dPack.IndexName);
                var temp = index + ".tmp";
                Avatar3dPack.WriteIndex(temp, _files.Select(f => (f.Key, f.Value.File, f.Value.Length)), partial);
                File.Move(temp, index, overwrite: true);
            }

            private static string StoredName(string path)
            {
                using var hmac = new HMACSHA256(Avatar3dPack.Key);
                return Avatar3dPack.StoredName(hmac, path);
            }
        }
    }
}
