using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public sealed class FileSetDownloaderTests : IDisposable
{
    private const string Url = "https://example.test/model.bin";
    private static readonly byte[] Old = Bytes(300_000, 7), New = Bytes(300_000, 11);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-fileset-" + Guid.NewGuid().ToString("N"));
    private readonly FakeServer _server = new();

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static byte[] Bytes(int count, int step) => Enumerable.Range(0, count).Select(i => (byte)(i * step + i / 256)).ToArray();
    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private string At(string name) => Path.Combine(_dir, name);

    // A new downloader every time, as after an app restart.
    private Task Run(DownloadFile[] files, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default, long? free = null)
        => new FileSetDownloader(new HttpClient(_server))
        {
            Free = _ => free,
            RetryDelay = TimeSpan.FromMilliseconds(1),
            StallTimeout = TimeSpan.FromMilliseconds(300),
        }.DownloadAsync(files, _dir, progress, ct);

    private async Task<DownloadFailure> Fails(DownloadFile file, long? free = null)
        => (await Assert.ThrowsAsync<DownloadException>(() => Run([file], free: free))).Reason;

    private async Task CancelAfter100K(DownloadFile file)
    {
        using var cts = new CancellationTokenSource();
        _server.Tail = async _ => { cts.Cancel(); await Task.Delay(-1); };
        _server.CutAfter = 100_000;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run([file], ct: cts.Token));
        _server.CutAfter = null;
        Assert.False(File.Exists(At(file.Path)));
        Assert.Equal(100_000, new FileInfo(At(file.Path) + ".partial").Length);
    }

    [Fact]
    public async Task Cancelled_download_continues_in_a_new_downloader()
    {
        _server.Files[Url] = Old;
        var file = new DownloadFile(Url, "sub/model.bin", Old.Length, Sha(Old));
        await CancelAfter100K(file);
        await Run([file]);
        Assert.Equal(new long?[] { null, 100_000 }, _server.Ranges);
        Assert.Equal(Old, File.ReadAllBytes(At("sub/model.bin")));
        Assert.Single(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_or_silent_connections_retry_as_long_as_bytes_arrive(bool silent)
    {
        _server.Files[Url] = Old;
        _server.CutAfter = 20_000; // 15 connections, more than the 10 attempts allowed without progress
        _server.Tail = silent ? _ => Task.Delay(-1) : _ => throw new IOException("reset");
        await Run([new DownloadFile(Url, "m", Old.Length, Sha(Old))]);
        Assert.Equal(15, _server.Ranges.Count);
        Assert.Equal(Old, File.ReadAllBytes(At("m")));
    }

    [Fact]
    public async Task No_progress_gives_up_after_ten_attempts()
    {
        _server.Status = HttpStatusCode.BadGateway;
        Assert.Equal(DownloadFailure.Network, await Fails(new DownloadFile(Url, "m", 10, Sha(Old))));
        Assert.Equal(10, _server.Ranges.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, DownloadFailure.AccessDenied)]
    [InlineData(HttpStatusCode.Forbidden, DownloadFailure.AccessDenied)]
    [InlineData(HttpStatusCode.NotFound, DownloadFailure.NotFound)]
    public async Task Refusals_fail_at_once(HttpStatusCode status, DownloadFailure reason)
    {
        _server.Status = status;
        Assert.Equal(reason, await Fails(new DownloadFile(Url, "m", 10, Sha(Old))));
        Assert.Single(_server.Ranges);
    }

    [Fact]
    public async Task Changed_remote_file_restarts_once()
    {
        _server.Files[Url] = Old;
        var file = new DownloadFile(Url, "m", New.Length, Sha(New));
        await CancelAfter100K(file);
        _server.Files[Url] = New;
        await Run([file]);
        Assert.Equal(new long?[] { null, 100_000, null }, _server.Ranges);
        Assert.Equal(New, File.ReadAllBytes(At("m")));
    }

    [Fact]
    public async Task Missing_sha256_is_refused_before_any_request()
    {
        Assert.Equal(DownloadFailure.Mismatch, await Fails(new DownloadFile(Url, "m", 10, null)));
        Assert.Equal(DownloadFailure.Mismatch, await Fails(new DownloadFile(Url, "m", 10, "  ")));
        Assert.Empty(_server.Ranges);
    }

    [Fact]
    public async Task Range_fallback_to_200_resets_progress_tracking()
    {
        _server.Files[Url] = Old;
        var file = new DownloadFile(Url, "m", Old.Length, Sha(Old));
        Directory.CreateDirectory(_dir);
        // Existing 250 KB partial; server ignores Range once with HTTP 200 and drops every 20 KB.
        var partial = At("m") + ".partial";
        File.WriteAllBytes(partial, Old[..250_000]);
        File.WriteAllLines(ResumableDownload.NotePath(partial), [Sha(Old).ToLowerInvariant(), ""]);
        _server.IgnoreRangeOnce = true;
        _server.CutAfter = 20_000;
        _server.Tail = _ => throw new IOException("reset");
        await Run([file]);
        Assert.Equal(Old, File.ReadAllBytes(At("m")));
    }

    [Theory]
    [InlineData(28, true)]
    [InlineData(unchecked((int)0x80070070), true)]
    [InlineData(unchecked((int)0x80070027), true)]
    [InlineData(unchecked((int)0x80070005), false)]
    public void Disk_full_hresults_include_unix_and_both_windows_codes(int hresult, bool expected)
        => Assert.Equal(expected, ResumableDownload.IsDiskFull(new IOException("disk", hresult)));

    [Fact]
    public async Task Partial_of_another_pin_is_not_continued()
    {
        _server.Files[Url] = Old;
        await CancelAfter100K(new DownloadFile(Url, "m", Old.Length, Sha(Old)));
        _server.Files[Url] = New;
        await Run([new DownloadFile(Url, "m", New.Length, Sha(New))]);
        Assert.Equal(new long?[] { null, null }, _server.Ranges);
    }

    [Theory]
    [InlineData(250_000, false)] // no note: belongs to another version
    [InlineData(400_000, true)]  // longer than the file
    public async Task Progress_after_a_thrown_away_partial_counts(int stale, bool note)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(At("m.partial"), new byte[stale]);
        if (note) File.WriteAllLines(ResumableDownload.NotePath(At("m.partial")), [Sha(Old).ToLowerInvariant(), ""]);
        _server.Files[Url] = Old;
        _server.CutAfter = 20_000;
        _server.Tail = _ => throw new IOException("reset");
        await Run([new DownloadFile(Url, "m", Old.Length, Sha(Old))]);
        Assert.Equal(15, _server.Ranges.Count);
        Assert.Equal(Old, File.ReadAllBytes(At("m")));
    }

    [Fact]
    public async Task A_range_the_server_cannot_satisfy_restarts_the_file()
    {
        _server.Files[Url] = Old;
        var file = new DownloadFile(Url, "m", Old.Length, Sha(Old));
        await CancelAfter100K(file);
        _server.StatusOnce = HttpStatusCode.RequestedRangeNotSatisfiable;
        await Run([file]);
        Assert.Equal(new long?[] { null, 100_000, null }, _server.Ranges);
        Assert.Equal(Old, File.ReadAllBytes(At("m")));
    }

    [Fact]
    public async Task Wrong_content_never_gets_the_final_name()
    {
        _server.Files[Url] = Old;
        Assert.Equal(DownloadFailure.Mismatch, await Fails(new DownloadFile(Url, "hash", Old.Length, Sha(New))));
        Assert.Equal(2, _server.Ranges.Count);
        Assert.Equal(DownloadFailure.Mismatch, await Fails(new DownloadFile(Url, "size", Old.Length - 1, Sha(Old))));
        Assert.False(File.Exists(At("hash")) || File.Exists(At("size")));
    }

    [Fact]
    public async Task Disk_check_counts_only_what_is_missing()
    {
        _server.Files[Url] = Old;
        var file = new DownloadFile(Url, "m", Old.Length, Sha(Old));
        Assert.Equal(DownloadFailure.DiskFull, await Fails(file, free: Old.Length - 1));
        Assert.Empty(_server.Ranges);
        await CancelAfter100K(file);
        Assert.Equal(DownloadFailure.DiskFull, await Fails(file, free: Old.Length - 100_001));
        await Run([file], free: Old.Length - 100_000);
        await Run([file], free: 0);
        Assert.Equal(2, _server.Ranges.Count);
    }

    [Fact]
    public void Free_space_is_read_on_the_mount_of_the_folder()
    {
        Assert.True(FileSetDownloader.FreeBytes(At("not/there/yet")) > 0);
        if (OperatingSystem.IsLinux()) Assert.Equal(0, FileSetDownloader.FreeBytes("/proc/self")); // procfs has no space, "/" does
    }

    [Fact]
    public async Task Free_space_on_a_missing_drive_is_unknown() // on Linux the root always exists, so the test says it does not
        => Assert.Null(await Task.Run(() => FileSetDownloader.FreeBytes(_dir, _ => false)).WaitAsync(TimeSpan.FromSeconds(10)));

    [Theory]
    [InlineData("../m")]
    [InlineData("a/../../m")]
    [InlineData("/tmp/m")]
    [InlineData("..\\m")]
    [InlineData("C:m")]
    [InlineData("")]
    public async Task Paths_outside_the_folder_are_refused(string path)
    {
        Assert.Equal(DownloadFailure.UnsafePath, await Fails(new DownloadFile(Url, path, 1, Sha(Old))));
        Assert.Empty(_server.Ranges);
    }

    [Fact]
    public async Task Progress_covers_the_set_and_moves_inside_one_percent()
    {
        var big = new DownloadFile(Url, "big", 40_000_000_000, Sha(Old));
        _server.Files[Url] = Old;
        _server.ClaimedLength = big.Size;
        _server.CutAfter = 100_000;
        _server.Tail = async write =>
        {
            for (var i = 0; i < 6; i++) { await Task.Delay(130); await write(); }
            _server.Status = HttpStatusCode.NotFound; // ends the test at the next attempt
        };
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(At("done"), new byte[50]);
        var seen = new Seen();
        await Assert.ThrowsAsync<DownloadException>(() => Run([new DownloadFile(Url, "done", 50, Sha(Old)), big], seen));
        Assert.Equal(new DownloadProgress(50, big.Size + 50), seen.Values[0]);
        Assert.True(seen.Values.Count >= 3, $"{seen.Values.Count} reports");
        Assert.All(seen.Values.Skip(1), p => Assert.InRange(p.Received, 100_050, 101_000));
    }

    private sealed class Seen : IProgress<DownloadProgress>
    {
        public readonly List<DownloadProgress> Values = [];
        public void Report(DownloadProgress value) => Values.Add(value);
    }

    /// <summary>Serves files with Range and ETag. With CutAfter, each response sends that many bytes and then runs Tail.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Files = [];
        public readonly List<long?> Ranges = [];
        public HttpStatusCode? Status, StatusOnce;
        public int? CutAfter;
        public long? ClaimedLength;
        public bool IgnoreRangeOnce;
        public Func<Func<Task>, Task> Tail = _ => Task.CompletedTask;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            var from = request.Headers.Range?.Ranges.Single().From;
            Ranges.Add(from);
            if (StatusOnce is { } once) { StatusOnce = null; return Task.FromResult(new HttpResponseMessage(once)); }
            if (Status is { } status) return Task.FromResult(new HttpResponseMessage(status));

            var ignore = from != null && IgnoreRangeOnce;
            if (ignore) { IgnoreRangeOnce = false; from = null; }
            var file = Files[url];
            var response = new HttpResponseMessage(from == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new CutContent(file[(int)(from ?? 0)..], CutAfter, Tail),
            };
            response.Headers.ETag = new EntityTagHeaderValue($"\"{Sha(file)}\"");
            if (from is long f) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(f, file.Length - 1, file.Length);
            else response.Content.Headers.ContentLength = ClaimedLength ?? file.Length;
            return Task.FromResult(response);
        }
    }

    private sealed class CutContent(byte[] data, int? cut, Func<Func<Task>, Task> tail) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            if (cut is not int length || length >= data.Length) return Task.FromResult<Stream>(new MemoryStream(data));
            var pipe = new System.IO.Pipelines.Pipe(new(pauseWriterThreshold: 0));
            _ = Task.Run(async () =>
            {
                try
                {
                    await pipe.Writer.WriteAsync(data.AsMemory(0, length));
                    await Task.Delay(100); // the reader empties the pipe first: ending with an error drops unread bytes
                    await tail(async () => await pipe.Writer.WriteAsync(data.AsMemory(length, 100)));
                    await pipe.Writer.CompleteAsync();
                }
                catch (Exception ex) { await pipe.Writer.CompleteAsync(ex); }
            });
            return Task.FromResult(pipe.Reader.AsStream());
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
