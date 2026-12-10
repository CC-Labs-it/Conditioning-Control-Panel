using System;
using System.IO;
using System.Linq;
using System.Text;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The bought 3D companion ships only inside her encrypted pack (owner 2026-12-10, store terms: no raw file a player can
/// copy out). Build writes it, Open reads its encrypted index, files decrypt in memory; a build without her has none.
/// </summary>
public sealed class Avatar3dPackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avatar3d-pack-tests-" + Guid.NewGuid().ToString("N"));

    public Avatar3dPackTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Dir(params string[] parts) { var d = Path.Combine(_root, Path.Combine(parts)); Directory.CreateDirectory(d); return d; }

    private static byte[] Bytes(string text, int repeat = 1) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(text, repeat)));

    private (string emotes, string tube, string room) WriteSources()
    {
        var emotes = Dir("src", "emotes");
        File.WriteAllBytes(Path.Combine(emotes, "idle.webp"), Bytes("RIFF....WEBPVP8 idle-frames ", 4000));
        File.WriteAllText(Path.Combine(emotes, "emotes.json"), "{\"fadeMs\":0}");
        File.WriteAllText(Path.Combine(emotes, "clip_timing.json"), "{}");
        File.WriteAllText(Path.Combine(emotes, "notes.txt"), "work notes");   // not a clip: never packed
        var tube = Dir("src", "tube");
        File.WriteAllBytes(Path.Combine(tube, "glass.png"), Bytes("\u0089PNG glass "));
        File.WriteAllText(Path.Combine(tube, "tube3d.json"), "{}");
        var room = Dir("src", "room");
        File.WriteAllBytes(Path.Combine(room, "avatar.glb"), Bytes("glTF model bytes ", 9000));
        File.WriteAllText(Path.Combine(room, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(Dir("src", "room", "hair"), "index.json"), "[]");
        File.WriteAllText(Path.Combine(Dir("src", "room", "work"), "render.png"), "a work file");   // not served: never packed
        return (emotes, tube, room);
    }

    [Fact]
    public void ABuiltPackOpensAndEveryFileComesBackExactly()
    {
        var (emotes, tube, room) = WriteSources();
        var outDir = Path.Combine(_root, "pack");
        var result = Avatar3dPack.Build(outDir, emotes, tube, room);
        Assert.Equal(8, result.Files);

        var pack = Avatar3dPack.Open(outDir)!;
        Assert.NotNull(pack);
        Assert.Equal(new[] { "emotes/clip_timing.json", "emotes/emotes.json", "emotes/idle.webp", "room/avatar.glb",
                             "room/hair/index.json", "room/manifest.json", "tube/glass.png", "tube/tube3d.json" },
                     pack.Paths.OrderBy(p => p, StringComparer.Ordinal));
        Assert.False(pack.Has("emotes/notes.txt")); Assert.False(pack.Has("room/work/render.png"));

        foreach (var (path, source) in new[] { ("emotes/idle.webp", Path.Combine(emotes, "idle.webp")), ("room/avatar.glb", Path.Combine(room, "avatar.glb")) })
        {
            var expected = File.ReadAllBytes(source);
            Assert.Equal(expected.Length, pack.LengthOf(path));
            Assert.Equal(expected, pack.ReadToMemory(path).ToArray());
            using var stream = pack.OpenRead(path);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.Equal(expected, copy.ToArray());
        }
        Assert.Throws<FileNotFoundException>(() => pack.OpenRead("emotes/missing.webp"));
    }

    [Fact]
    public void ThePackOnDiskShowsNoNameAndNoFileOfHers()
    {
        var (emotes, tube, room) = WriteSources();
        var outDir = Path.Combine(_root, "pack");
        Avatar3dPack.Build(outDir, emotes, tube, room);
        var files = Directory.GetFiles(outDir).Select(Path.GetFileName).ToList();
        Assert.All(files, f => Assert.Matches("^([0-9a-f]{20}|pack)\\.bin$", f!));
        foreach (var file in Directory.GetFiles(outDir))
        {
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            foreach (var plain in new[] { "WEBPVP8 idle", "glTF model", "PNG glass", "fadeMs", "manifest.json", "avatar.glb", "emotes/idle" })
                Assert.DoesNotContain(plain, text);
        }
    }

    [Fact]
    public void NoPackADamagedPackOrAStrangeFolderReadsAsAbsent()
    {
        Assert.Null(Avatar3dPack.Open(null));
        Assert.Null(Avatar3dPack.Open(Path.Combine(_root, "nowhere")));
        var empty = Dir("empty");
        Assert.Null(Avatar3dPack.Open(empty));

        var (emotes, _, _) = WriteSources();
        var outDir = Path.Combine(_root, "pack");
        Avatar3dPack.Build(outDir, emotes, null, null);
        var index = Path.Combine(outDir, Avatar3dPack.IndexName);
        var bytes = File.ReadAllBytes(index);
        bytes[^1] ^= 0x5A;   // a damaged index never opens (padding fails), and never throws
        File.WriteAllBytes(index, bytes);
        Assert.Null(Avatar3dPack.Open(outDir));

        // A rebuild replaces an earlier pack, but never writes into a folder of other files.
        Avatar3dPack.Build(outDir, emotes, null, null);
        Assert.NotNull(Avatar3dPack.Open(outDir));
        var other = Dir("other"); File.WriteAllText(Path.Combine(other, "keep.txt"), "x");
        Assert.Throws<IOException>(() => Avatar3dPack.Build(other, emotes, null, null));
        Assert.True(File.Exists(Path.Combine(other, "keep.txt")));
    }

    [Fact]
    public void PackPathsAreRelativeAndPlain()
    {
        Assert.True(Avatar3dPack.IsSafePath("room/hair/index.json"));
        Assert.False(Avatar3dPack.IsSafePath("room/../secret"));
        Assert.False(Avatar3dPack.IsSafePath("/emotes/idle.webp"));
        Assert.False(Avatar3dPack.IsSafePath("emotes\\idle.webp"));
        Assert.False(Avatar3dPack.IsSafePath(""));
        Assert.False(Avatar3dPack.IsSafePath(null));
    }
}
