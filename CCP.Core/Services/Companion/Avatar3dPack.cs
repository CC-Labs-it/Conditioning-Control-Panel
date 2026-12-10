using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion;

/// <summary>
/// The bought 3D companion's files as the app ships them (owner 2026-12-10, "into 1210 for everyone"): her tube clips,
/// her 3D tube layers and her dressing room set, each file encrypted, under obfuscated names, with an encrypted index.
/// The store terms of the bought pack say an end user must not be able to pull the raw files out, so no GLB, texture,
/// clip or tube layer of hers ever sits in the installer, the Linux tarball or the repo in the clear.
/// <para>The scheme is the content packs' (<see cref="PackEncryptionService"/>): AES-256-CBC with PKCS7, a fresh 16-byte
/// IV written in front of each file, the key from PBKDF2-SHA256 (100,000 rounds) over an app secret and a salt. It is
/// not machine-bound, because these files are encrypted at build time on the cut PC and must open on every machine;
/// the Linux tarball is built on CI, so the key cannot come from the build either.</para>
/// <para>Reading never holds a file twice: <see cref="OpenRead"/> decrypts as it is read (PACK DECRYPT TRAP), and
/// <see cref="ReadToMemory"/> fills one buffer sized from the index, for a clip or a picture. Nothing decrypted is ever
/// written to disk by the app.</para>
/// </summary>
public sealed class Avatar3dPack
{
    /// <summary>The folder under the app's <c>Resources/</c> that holds the pack.</summary>
    public const string FolderName = "avatar3d";

    /// <summary>The encrypted index.</summary>
    public const string IndexName = "pack.bin";

    /// <summary>Path prefixes inside the pack: the tube clips, the 3D tube layers, the dressing room set.</summary>
    public const string EmotesPrefix = "emotes/", TubePrefix = "tube/", RoomPrefix = "room/";

    private const int FormatVersion = 1;

    // Same construction as the content packs' key (PackEncryptionService), with its own secret and salt.
    private static readonly byte[] Salt =
    {
        0x43, 0x43, 0x50, 0x2D, 0x41, 0x76, 0x61, 0x74,
        0x61, 0x72, 0x33, 0x64, 0x2D, 0x53, 0x65, 0x74,
    };
    private const string AppSecret = "CCP_Avatar3d_v1_2026";
    private static readonly Lazy<byte[]> CachedKey = new(() =>
        Rfc2898DeriveBytes.Pbkdf2(AppSecret, Salt, 100000, HashAlgorithmName.SHA256, 32));

    private const int CopyBufferBytes = 1 << 20;

    private readonly string _folder;
    private readonly Dictionary<string, (string File, long Length)> _files;

    private Avatar3dPack(string folder, Dictionary<string, (string, long)> files, bool partial)
    {
        _folder = folder;
        _files = files;
        IsPartial = partial;
    }

    /// <summary>True for a pack still being written on this PC (a look bake that has not finished): its index lists
    /// what is in so far. Shipped packs are never partial.</summary>
    public bool IsPartial { get; }

    /// <summary>The folder the pack was opened from.</summary>
    public string Folder => _folder;

    /// <summary>Every path the pack holds (<c>emotes/idle.webp</c>, <c>room/hair/index.json</c>, ...).</summary>
    public IEnumerable<string> Paths => _files.Keys;

    /// <summary>True when the pack holds <paramref name="path"/> (exact, case-sensitive, as on Linux).</summary>
    public bool Has(string? path) => path != null && _files.ContainsKey(path);

    /// <summary>The plain length of <paramref name="path"/>, or -1 when the pack does not hold it.</summary>
    public long LengthOf(string? path) => path != null && _files.TryGetValue(path, out var e) ? e.Length : -1;

    /// <summary>True when every path under <paramref name="prefix"/> named in <paramref name="names"/> is in the pack.</summary>
    public bool HasAll(string prefix, IEnumerable<string> names) => names.All(n => _files.ContainsKey(prefix + n));

    /// <summary>
    /// Opens the pack in <paramref name="folder"/>, or null when there is none (a build without her source) or it does
    /// not open (a wrong key or a damaged index): she is then simply absent and the drawn tube stays.
    /// </summary>
    public static Avatar3dPack? Open(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        try
        {
            var index = Path.Combine(folder, IndexName);
            if (!File.Exists(index)) return null;
            string json;
            using (var plain = new MemoryStream())
            {
                DecryptTo(index, plain);
                json = Encoding.UTF8.GetString(plain.GetBuffer(), 0, (int)plain.Length);
            }
            var root = JObject.Parse(json);
            if ((int?)root["v"] != FormatVersion || root["files"] is not JArray list) return null;
            var files = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
            foreach (var item in list)
            {
                var path = (string?)item["p"];
                var file = (string?)item["f"];
                var length = (long?)item["n"] ?? -1;
                if (!IsSafePath(path) || !IsStoredName(file) || length < 0) return null;
                files[path!] = (file!, length);
            }
            return new Avatar3dPack(Path.GetFullPath(folder), files, (bool?)root["partial"] == true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                                       or JsonException or InvalidDataException or ArgumentException)
        {
            Serilog.Log.Warning("Avatar3dPack: the pack in {Folder} did not open ({Error})", folder, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// A stream that decrypts <paramref name="path"/> as it is read. Not seekable; its plain length is
    /// <see cref="LengthOf"/>. Throws <see cref="FileNotFoundException"/> when the pack does not hold the path.
    /// </summary>
    public Stream OpenRead(string path)
    {
        if (!_files.TryGetValue(path, out var entry)) throw new FileNotFoundException("Not in the 3D avatar pack", path);
        var input = new FileStream(Path.Combine(_folder, entry.File), FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.SequentialScan);
        try
        {
            var iv = new byte[16];
            input.ReadExactly(iv);
            using var aes = Aes.Create();
            aes.Key = CachedKey.Value; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.IV = iv;
            return new CryptoStream(input, aes.CreateDecryptor(), CryptoStreamMode.Read, leaveOpen: false);   // the transform keeps its own key
        }
        catch { input.Dispose(); throw; }
    }

    /// <summary>One decrypted file in one buffer sized from the index (a clip, a picture, a small index).</summary>
    public MemoryStream ReadToMemory(string path)
    {
        long length = LengthOf(path);
        if (length < 0) throw new FileNotFoundException("Not in the 3D avatar pack", path);
        var memory = new MemoryStream((int)Math.Min(length, int.MaxValue));
        using (var source = OpenRead(path)) source.CopyTo(memory, CopyBufferBytes);
        memory.Position = 0;
        return memory;
    }

    /// <summary>A pack path: forward slashes, no empty, hidden or parent segment, no rooted or drive path.</summary>
    public static bool IsSafePath(string? path)
        => !string.IsNullOrEmpty(path) && path.Length <= 260 && !path.Contains('\\') && !path.Contains('\0') && !path.Contains(':')
           && !path.StartsWith('/') && path.Split('/').All(s => s.Length > 0 && !s.StartsWith('.'));

    private static bool IsStoredName(string? name)
        => name != null && name.Length == 24 && name.EndsWith(".bin", StringComparison.Ordinal)
           && name[..20].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    // ---- the build side (tools/avatar3d-pack runs it on the cut PC; tests run it on tiny files) ----

    /// <summary>What a build wrote: the number of files and their plain and encrypted bytes.</summary>
    public readonly record struct BuildResult(int Files, long PlainBytes, long PackBytes);

    /// <summary>
    /// Encrypts her files into <paramref name="outDir"/>: from <paramref name="emotesDir"/> the clips (<c>*.webp</c>,
    /// <c>*.gif</c>) with <c>emotes.json</c> and <c>clip_timing.json</c>; from <paramref name="tubeDir"/> the layers
    /// (<c>*.webp</c>, <c>*.png</c>, <c>*.json</c>); from <paramref name="roomDir"/> exactly what the dressing room page
    /// may load (<see cref="DressingRoom.Serves"/>). Any of the three may be null. <paramref name="outDir"/> must be empty
    /// or an earlier pack: its old <c>.bin</c> files are replaced.
    /// </summary>
    public static BuildResult Build(string outDir, string? emotesDir, string? tubeDir, string? roomDir)
    {
        var sources = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(emotesDir))
            foreach (var f in TopFiles(emotesDir))
            {
                var name = Path.GetFileName(f);
                if (name is "emotes.json" or "clip_timing.json" || HasExt(name, ".webp", ".gif")) sources[EmotesPrefix + name] = f;
            }
        if (!string.IsNullOrEmpty(tubeDir))
            foreach (var f in TopFiles(tubeDir))
                if (HasExt(f, ".webp", ".png", ".json")) sources[TubePrefix + Path.GetFileName(f)] = f;
        if (!string.IsNullOrEmpty(roomDir))
        {
            var root = Path.GetFullPath(roomDir);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/');
                if (DressingRoom.Serves(rel)) sources[RoomPrefix + rel] = f;
            }
        }
        foreach (var path in sources.Keys)
            if (!IsSafePath(path)) throw new InvalidDataException($"unsafe pack path {path}");

        Directory.CreateDirectory(outDir);
        var existing = Directory.GetFiles(outDir);
        if (existing.Length > 0 && !File.Exists(Path.Combine(outDir, IndexName)))
            throw new IOException($"{outDir} holds other files: give an empty folder or an earlier pack");
        foreach (var old in existing) File.Delete(old);

        var key = CachedKey.Value;
        var index = new JArray();
        long plainBytes = 0, packBytes = 0;
        using var hmac = new HMACSHA256(key);
        foreach (var (path, file) in sources)
        {
            var stored = StoredName(hmac, path);
            var dest = Path.Combine(outDir, stored);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.SequentialScan))
            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes))
                EncryptTo(input, output, key);
            long length = new FileInfo(file).Length;
            plainBytes += length;
            packBytes += new FileInfo(dest).Length;
            index.Add(new JObject { ["p"] = path, ["f"] = stored, ["n"] = length });
        }
        var json = new JObject { ["v"] = FormatVersion, ["files"] = index }.ToString(Formatting.None);
        var indexPath = Path.Combine(outDir, IndexName);
        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
        using (var output = new FileStream(indexPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            EncryptTo(input, output, key);
        packBytes += new FileInfo(indexPath).Length;
        return new BuildResult(sources.Count, plainBytes, packBytes);
    }

    /// <summary>The obfuscated file name of <paramref name="path"/> in every pack (the build's and a look bake's).</summary>
    internal static string StoredName(HMACSHA256 hmac, string path)
        => Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes("file:" + path)), 0, 10).ToLowerInvariant() + ".bin";

    /// <summary>The pack key (the look bake's writer encrypts with it too).</summary>
    internal static byte[] Key => CachedKey.Value;

    /// <summary>Encrypts <paramref name="input"/> into <paramref name="output"/>: a fresh IV, then AES-256-CBC (PKCS7).</summary>
    internal static void Encrypt(Stream input, Stream output) => EncryptTo(input, output, CachedKey.Value);

    /// <summary>An encrypted index for <paramref name="entries"/> (path, stored name, plain length).</summary>
    internal static void WriteIndex(string indexPath, IEnumerable<(string Path, string File, long Length)> entries, bool partial)
    {
        var index = new JArray();
        foreach (var (path, file, length) in entries) index.Add(new JObject { ["p"] = path, ["f"] = file, ["n"] = length });
        var root = new JObject { ["v"] = FormatVersion, ["files"] = index };
        if (partial) root["partial"] = true;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(root.ToString(Formatting.None)));
        using var output = new FileStream(indexPath, FileMode.Create, FileAccess.Write, FileShare.None);
        EncryptTo(input, output, CachedKey.Value);
    }

    private static IEnumerable<string> TopFiles(string dir)
        => Directory.Exists(dir) ? Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal) : throw new DirectoryNotFoundException(dir);

    private static bool HasExt(string name, params string[] exts)
        => exts.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static void EncryptTo(Stream input, Stream output, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();
        output.Write(aes.IV, 0, aes.IV.Length);
        using var encryptor = aes.CreateEncryptor();
        using var crypto = new CryptoStream(output, encryptor, CryptoStreamMode.Write, leaveOpen: true);
        input.CopyTo(crypto, CopyBufferBytes);
        crypto.FlushFinalBlock();
    }

    private static void DecryptTo(string encryptedPath, Stream destination)
    {
        using var input = new FileStream(encryptedPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.SequentialScan);
        var iv = new byte[16];
        input.ReadExactly(iv);
        using var aes = Aes.Create();
        aes.Key = CachedKey.Value; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.IV = iv;
        using var decryptor = aes.CreateDecryptor();
        using var crypto = new CryptoStream(input, decryptor, CryptoStreamMode.Read);
        crypto.CopyTo(destination, CopyBufferBytes);
    }
}
