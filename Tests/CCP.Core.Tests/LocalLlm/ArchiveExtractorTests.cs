using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public sealed class ArchiveExtractorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-extract-").FullName;
    private string Out => Path.Combine(_dir, "out");

    public void Dispose() => Directory.Delete(_dir, true);

    private string Tar(params TarEntry[] entries)
    {
        var path = Path.Combine(_dir, "a.tar.gz");
        using var gzip = new GZipStream(File.Create(path), CompressionMode.Compress);
        using var tar = new TarWriter(gzip);
        foreach (var entry in entries) tar.WriteEntry(entry);
        return path;
    }

    private static TarEntry FileEntry(string name, UnixFileMode mode = UnixFileMode.UserRead)
        => new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(name)), Mode = mode };

    private static TarEntry Link(string name, string target) => new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target };

    private string Zip(params (string Name, string Text, int Mode)[] entries)
    {
        var path = Path.Combine(_dir, "a.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text, mode) in entries)
        {
            var entry = zip.CreateEntry(name);
            entry.ExternalAttributes = mode << 16;
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
        return path;
    }

    [Fact]
    public async Task Tar_keeps_library_links_and_execute_bits()
    {
        var archive = Tar(new PaxTarEntry(TarEntryType.Directory, "./"), Link("b/libx.so", "libx.so.0"), Link("b/libx.so.0", "libx.so.0.1"),
            Link("b/up", "../lib/y"), FileEntry("b/libx.so.0.1"), FileEntry("lib/y"),
            FileEntry("b/server", UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.SetUser));
        await ArchiveExtractor.ExtractAsync(archive, Out);
        Assert.Equal("b/libx.so.0.1", File.ReadAllText(Path.Combine(Out, "b/libx.so")));
        Assert.Equal("lib/y", File.ReadAllText(Path.Combine(Out, "b/up")));
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(Path.Combine(Out, "b/server"));
            Assert.True(mode.HasFlag(UnixFileMode.UserExecute));
            Assert.False(mode.HasFlag(UnixFileMode.SetUser));
            Assert.False(File.GetUnixFileMode(Path.Combine(Out, "lib/y")).HasFlag(UnixFileMode.UserExecute));
        }
    }

    [Fact]
    public async Task Zip_keeps_files_links_and_execute_bits()
    {
        await ArchiveExtractor.ExtractAsync(Zip(("d/", "", 0), ("d/run", "x", 0x81ed), ("d/link", "run", 0xa1ff)), Out);
        Assert.Equal("x", File.ReadAllText(Path.Combine(Out, "d/link")));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(Path.Combine(Out, "d/run")).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void Symlink_copy_fallback_resolves_chained_links_and_rejects_backslashes()
    {
        var root = Directory.CreateDirectory(Out).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
        File.WriteAllText(Path.Combine(sub, "libx.so.0.1"), "payload");
        Assert.True(ArchiveExtractor.IsSafeLink(root, sub, "libx.so.0"));
        Assert.True(ArchiveExtractor.IsSafeLink(root, sub, "../b/libx.so.0.1"));
        Assert.False(ArchiveExtractor.IsSafeLink(root, sub, "..\\libx.so.0"));
        Assert.False(ArchiveExtractor.IsSafeLink(root, sub, "sub\\libx.so.0"));

        var links = new System.Collections.Generic.Dictionary<string, string>
        {
            ["b/libx.so"] = "libx.so.0",
            ["b/libx.so.0"] = "libx.so.0.1",
        };
        var dest = Path.Combine(sub, "libx.so");
        ArchiveExtractor.CopyLinkTarget(root, dest, "libx.so.0", links);
        Assert.Equal("payload", File.ReadAllText(dest));
    }

    [Theory]
    [InlineData("l", "../out-of-here")]
    [InlineData("d/l", "../../x")]
    [InlineData("l", "/etc/passwd")]
    [InlineData("l", "d/../../x")]
    [InlineData("l", "d/../y")] // inside by its text, but "d" may itself be a link
    [InlineData("l", "..\\x")]
    [InlineData("d/l", "a\\b")]
    [InlineData("../l", "x")]
    public async Task Links_that_can_leave_are_refused(string name, string target)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(Tar(Link(name, target)), Out));
        Assert.Empty(Directory.GetFileSystemEntries(Out));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/tmp/ccp-escape")]
    [InlineData("d/../../x")]
    [InlineData("..\\x")]
    public async Task Files_that_leave_are_refused(string name)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(Tar(FileEntry(name)), Out));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(Zip((name, "x", 0)), Out));
        Assert.Empty(Directory.GetFileSystemEntries(Out));
    }

    [Fact]
    public async Task Nothing_is_written_through_a_link()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Out);
        var outside = Directory.CreateDirectory(Path.Combine(_dir, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(Out, "l"), outside);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(Tar(FileEntry("l/x")), Out));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public async Task Hard_links_are_refused()
        => await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveExtractor.ExtractAsync(
            Tar(new PaxTarEntry(TarEntryType.HardLink, "h") { LinkName = "/etc/passwd" }), Out));
}
