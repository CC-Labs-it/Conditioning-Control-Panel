using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public sealed class LlamaCppEngineTests : IDisposable
{
    private const string Url = "https://example.test/";
    private static readonly HardwareReport Pc = Report(HostOs.Linux, GpuVendor.Nvidia);
    private static readonly LocalModelBuild Build = new("nyx-gguf", LocalEngineKind.LlamaCpp, "org/nyx", new string('a', 40),
        [new(16384, 5000, true), new(65536, 7000, true)], [new("LICENSE", 1), new("q4/nyx.gguf", 2)]);

    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-llamacpp-").FullName;
    private readonly FakeServer _server = new();
    private string Folder => Path.Combine(_dir, "fake");

    public void Dispose() => Directory.Delete(_dir, true);

    private static HardwareReport Report(HostOs os, params GpuVendor[] gpus) =>
        new(os, gpus.Select(v => new GpuInfo(v, "card", 8192, 8192, false, false)).ToList(), null, null);

    private LlamaCppEngine Shipped() => new(new HttpClient(_server), _dir);

    // A new engine every time, as after an app restart.
    private LlamaCppEngine Fake(string server = "bin/llama-server", Action<string>? flush = null, Func<string, string?>? getEnv = null) => new(new HttpClient(_server), _dir)
    {
        Flush = flush ?? (_ => { }),
        GetEnv = getEnv ?? (_ => null),
        Variants = [new("fake", HostOs.Linux, GpuVendor.Nvidia, server, ["bin", "cudart"], 1000,
            [Package("engine.zip"), Package("cudart.zip")])],
    };

    private DownloadFile Package(string name) =>
        new(Url + name, name, _server.Files[name].Length, Convert.ToHexString(SHA256.HashData(_server.Files[name])));

    private void Serve(string name, string entry)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry(entry).Open()))
            writer.Write(entry);
        _server.Files[name] = data.ToArray();
    }

    private void ServeBoth()
    {
        Serve("engine.zip", "bin/llama-server");
        Serve("cudart.zip", "cudart/libcudart.so");
    }

    [Theory]
    [InlineData(HostOs.Linux, GpuVendor.Nvidia, "cuda-13.5-x64.tar.gz", 2)]
    [InlineData(HostOs.Windows, GpuVendor.Nvidia, "cuda-13.5-x64.zip", 2)]
    [InlineData(HostOs.Linux, GpuVendor.Amd, "vulkan-x64.tar.gz", 1)]
    [InlineData(HostOs.Windows, GpuVendor.Amd, "vulkan-x64.zip", 1)]
    public void Each_card_gets_its_pinned_packages(HostOs os, GpuVendor vendor, string suffix, int count)
    {
        var packages = Shipped().PackagesFor(Report(os, vendor, GpuVendor.Amd))!;
        Assert.Equal(count, packages.Count);
        Assert.All(packages, p =>
        {
            Assert.Equal("https://github.com/ggml-org/llama.cpp/releases/download/b13584/" + p.Path, p.Url);
            Assert.EndsWith(suffix, p.Path);
            Assert.Matches("^[0-9a-f]{64}$", p.Sha256);
            Assert.True(p.Size > 20_000_000);
        });
    }

    [Theory]
    [InlineData(0x1b80u, 580, true, null)]    // GTX 1080
    [InlineData(0x1b80u, null, true, null)]
    [InlineData(0x1e04u, 619, false, 620)]    // RTX 2080 Ti: its kernels are PTX, which only an R620 driver compiles
    [InlineData(0x2182u, 595, false, 620)]    // GTX 1660 Ti
    [InlineData(0x20b0u, 595, false, 620)]    // A100
    [InlineData(0x2330u, 595, false, 620)]    // H100
    [InlineData(0x1e04u, 620, false, null)]
    [InlineData(0x2206u, 579, false, 580)]    // RTX 3080
    [InlineData(0x2206u, 580, false, null)]
    [InlineData(0x2684u, 580, false, null)]   // RTX 4090
    [InlineData(0x2d58u, 580, false, null)]   // RTX 5070
    [InlineData(0x1e04u, null, false, null)]  // unreadable is not too old
    [InlineData(null, null, false, null)]
    [InlineData(null, 470, false, 580)]
    public void Without_CUDA_an_nvidia_card_gets_vulkan_and_a_reason(uint? card, int? driver, bool cardTooOld, int? needs)
    {
        foreach (var os in new[] { HostOs.Linux, HostOs.Windows })
        {
            var pc = new HardwareReport(os, [new GpuInfo(GpuVendor.Nvidia, "card", 8192, 8192, false, false) { DeviceId = card, DriverMajor = driver }], null, null);
            Assert.Equal(cardTooOld ? new CudaProblem(CudaProblemKind.CardTooOld)
                : needs == null ? null : new CudaProblem(CudaProblemKind.DriverTooOld, needs), Shipped().CudaProblem(pc));
            Assert.Contains(cardTooOld || needs != null ? "vulkan" : "cuda", Shipped().PackagesFor(pc)![0].Path);
        }
        Assert.Null(Shipped().CudaProblem(Report(HostOs.Linux, GpuVendor.Amd)));
    }

    [Fact]
    public void Other_cards_get_nothing()
    {
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Windows, GpuVendor.Intel)));
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Unknown, GpuVendor.Nvidia)));
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Linux)));
        Assert.False(Shipped().IsInstalled(Report(HostOs.Linux)));
    }

    [Fact]
    public async Task Install_unpacks_every_package_and_leaves_nothing_else()
    {
        ServeBoth();
        Assert.False(Fake().IsInstalled(Pc));
        await Fake().InstallAsync(Pc);
        Assert.True(Fake().IsInstalled(Pc));
        Assert.True(File.Exists(Path.Combine(Folder, "cudart/libcudart.so")));
        Assert.Equal([Folder], Directory.GetFileSystemEntries(_dir));

        await Fake().InstallAsync(Pc);
        Assert.Equal(2, _server.Requests);
    }

    [Fact]
    public async Task A_failed_download_is_not_an_install_and_the_next_try_continues()
    {
        ServeBoth();
        var engine = Fake();
        _server.Files.Remove("cudart.zip", out var cudart);
        await Assert.ThrowsAsync<DownloadException>(() => engine.InstallAsync(Pc));
        Assert.False(engine.IsInstalled(Pc));
        Assert.Equal(cudart!.Length, engine.LeftToDownload(Pc));

        _server.Files["cudart.zip"] = cudart!;
        await engine.InstallAsync(Pc);
        Assert.Equal(0, engine.LeftToDownload(Pc));
        Assert.True(engine.IsInstalled(Pc));
        Assert.Equal(3, _server.Requests);   // engine.zip came once
    }

    [Fact]
    public async Task A_broken_archive_is_not_an_install_and_is_fetched_again()
    {
        ServeBoth();
        _server.Files["cudart.zip"] = new byte[_server.Files["cudart.zip"].Length];   // same size: only its content is wrong
        await Assert.ThrowsAsync<InvalidDataException>(() => Fake().InstallAsync(Pc));
        Assert.False(Fake().IsInstalled(Pc));
        Assert.False(Directory.Exists(Folder));

        ServeBoth();
        await Fake().InstallAsync(Pc);
        Assert.True(Fake().IsInstalled(Pc));
    }

    [Fact]
    public async Task Leftovers_of_an_interrupted_install_are_replaced()
    {
        ServeBoth();
        Directory.CreateDirectory(Path.Combine(Folder, "bin"));   // the server file is gone, as after a virus scanner
        Directory.CreateDirectory(Folder + ".unpacking");
        File.WriteAllText(Path.Combine(Folder + ".unpacking", "stale"), "");
        Assert.False(Fake().IsInstalled(Pc));
        await Fake().InstallAsync(Pc);
        Assert.True(Fake().IsInstalled(Pc));
        Assert.False(File.Exists(Path.Combine(Folder, "stale")));
    }

    [Fact]
    public async Task Packages_without_the_server_are_refused()
    {
        ServeBoth();
        var engine = Fake(server: "bin/other");
        await Assert.ThrowsAsync<InvalidDataException>(() => engine.InstallAsync(Pc));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task A_cancel_while_unpacking_leaves_only_the_finished_downloads()
    {
        ServeBoth();
        using var stop = new CancellationTokenSource();
        var unpacking = new Listener(p => { if (p.Unpacking) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fake().InstallAsync(Pc, unpacking, stop.Token));
        Assert.Equal([Folder + ".download"], Directory.GetFileSystemEntries(_dir));

        await Fake().InstallAsync(Pc);
        Assert.Equal(2, _server.Requests);
    }

    [Fact]
    public async Task A_failure_while_unpacking_leaves_only_the_finished_downloads()
    {
        ServeBoth();
        await Assert.ThrowsAsync<IOException>(() => Fake(flush: _ => throw new IOException("disk full")).InstallAsync(Pc));
        Assert.Equal([Folder + ".download"], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Unpacking_is_reported_after_the_download()
    {
        ServeBoth();
        List<DownloadProgress> seen = [];
        await Fake().InstallAsync(Pc, new Listener(seen.Add));
        long total = _server.Files.Values.Sum(f => f.Length);
        Assert.Equal(new DownloadProgress(total, total, Unpacking: true), seen[^1]);
        Assert.Single(seen, p => p.Unpacking);
    }

    [Fact]
    public async Task Every_file_is_on_the_disk_before_the_folder_counts_as_installed()
    {
        ServeBoth();
        ConcurrentBag<string> flushed = [];
        await Fake(flush: path => { Assert.False(Directory.Exists(Folder)); flushed.Add(Path.GetFileName(path)); }).InstallAsync(Pc);
        Assert.Equal(["libcudart.so", "llama-server"], flushed.Order());
    }

    [Fact]
    public async Task Older_releases_go_and_other_engines_stay()
    {
        ServeBoth();
        foreach (var name in new[] { "fake-b1-linux-cuda", "fake-b1-linux-cuda.download", "fakes", "other-1" })
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
            File.WriteAllText(Path.Combine(_dir, name, "file"), "");
        }
        await Fake().InstallAsync(Pc);
        Assert.Equal(["fake", "fakes", "other-1"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Its_folders_are_its_own_in_a_shared_root()
    {
        Assert.Empty(new LlamaCppEngine(new HttpClient(_server), Path.Combine(_dir, "none")).Folders);
        foreach (var name in new[] { "llama.cpp-b1-linux-cuda", "llama.cpp-b1-linux-cuda.download", "llama.cpp-b1-linux-cuda.unpacking", "exllamav3-1", "electron-1" })
            Directory.CreateDirectory(Path.Combine(_dir, name));
        Assert.Equal(["llama.cpp-b1-linux-cuda", "llama.cpp-b1-linux-cuda.download", "llama.cpp-b1-linux-cuda.unpacking"],
            new LlamaCppEngine(new HttpClient(_server), _dir).Folders.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["exllamav3-1"], new ExLlamaV3Engine(new HttpClient(_server), _dir).Folders.Select(Path.GetFileName));
    }

    [Fact]
    public async Task The_running_release_stays_until_a_later_session()
    {
        ServeBoth();
        var old = Path.Combine(_dir, "fake-old");
        Directory.CreateDirectory(old);
        LlamaCppEngine Both() => new(new HttpClient(_server), _dir)
        {
            Variants = [new("fake-old", HostOs.Linux, GpuVendor.Amd, "bin/llama-server", [], 1, []), Fake().Variants[0]],
        };
        var engine = Both();
        engine.Describe(Report(HostOs.Linux, GpuVendor.Amd), Build, "/models/nyx", 16384, 4242, 1024);
        await engine.InstallAsync(Pc);
        Assert.True(engine.IsInstalled(Pc));
        Assert.True(Directory.Exists(old));

        await Both().InstallAsync(Pc);   // installed already, and the old one no longer runs
        Assert.False(Directory.Exists(old));
    }

    [Fact]
    public void Launch_uses_the_measured_arguments_and_keeps_the_key_out_of_them()
    {
        ServeBoth();
        var (launch, endpoint) = Fake().Describe(Pc, Build, "/models/nyx", 16384, 4242, 1024);
        Assert.Equal(["-m", Path.Combine("/models/nyx", "q4/nyx.gguf"), "-c", "16384", "-fa", "on", "-np", "1",
            "--host", "127.0.0.1", "--port", "4242", "--jinja", "--no-webui", "--sleep-idle-seconds", "600", "--fit-target", "1024"], launch.Arguments);
        Assert.DoesNotContain("-ngl", launch.Arguments);
        Assert.Equal(Path.Combine(Folder, "bin/llama-server"), launch.Executable);
        Assert.Equal("http://127.0.0.1:4242/health", launch.HealthUrl.AbsoluteUri);
        Assert.Equal($"{Path.Combine(Folder, "bin")}:{Path.Combine(Folder, "cudart")}", launch.Environment["LD_LIBRARY_PATH"]);

        Assert.Equal("http://127.0.0.1:4242/v1", endpoint.BaseUri.AbsoluteUri);
        Assert.Equal(16384, endpoint.ContextTokens);
        Assert.Matches("^[0-9A-F]{64}$", endpoint.ApiKey);
        Assert.Equal(endpoint.ApiKey, launch.Environment["LLAMA_API_KEY"]);
        Assert.NotEqual(endpoint.ApiKey, Fake().Describe(Pc, Build, "/models/nyx", 16384, 4242, 1024).Endpoint.ApiKey);
    }

    [Fact]
    public void Launch_pins_cuda_gpu_index_prepends_library_path_and_passes_zero_reserve()
    {
        ServeBoth();
        var pc = new HardwareReport(HostOs.Linux, [new GpuInfo(GpuVendor.Nvidia, "RTX 5090", 32607, 31000, true, false, Index: 1)], null, null);
        var (launch, _) = Fake(getEnv: k => k == "LD_LIBRARY_PATH" ? "/run/opengl-driver/lib" : null)
            .Describe(pc, Build, "/models/nyx", 16384, 4242, 0);
        var fitIdx = launch.Arguments.ToList().IndexOf("--fit-target");
        Assert.True(fitIdx >= 0 && launch.Arguments[fitIdx + 1] == "0");
        Assert.Equal("PCI_BUS_ID", launch.Environment["CUDA_DEVICE_ORDER"]);
        Assert.Equal("1", launch.Environment["CUDA_VISIBLE_DEVICES"]);
        Assert.Equal($"{Path.Combine(Folder, "bin")}:{Path.Combine(Folder, "cudart")}:/run/opengl-driver/lib", launch.Environment["LD_LIBRARY_PATH"]);
    }

    [Fact]
    public void Windows_needs_no_library_path()
        => Assert.Equal(["LLAMA_API_KEY"], Shipped().Describe(Report(HostOs.Windows, GpuVendor.Nvidia), Build, _dir, 16384, 4242, 1024)
            .Launch.Environment.Keys);

    [Fact]
    public void FlushFile_flushes_read_only_files_without_requiring_exclusive_write_lock()
    {
        var path = Path.Combine(_dir, "flushed.bin");
        File.WriteAllText(path, "ok");
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        PinnedEngine.FlushFile(path);
    }

    private sealed class Listener(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Files = [];
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(Files.TryGetValue(request.RequestUri!.AbsolutePath[1..], out var data)
                ? new HttpResponseMessage { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
