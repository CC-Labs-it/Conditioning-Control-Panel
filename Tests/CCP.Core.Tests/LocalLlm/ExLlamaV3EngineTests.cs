using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

/// <summary>What differs from llama.cpp; <see cref="LlamaCppEngineTests"/> covers the shared install.</summary>
public sealed class ExLlamaV3EngineTests : IDisposable
{
    private const string Tabby = "tabbyAPI-29d9c46a5b7d7fdc98ba4947ecbc961a7c14c212";
    private static readonly HardwareReport Linux = Report(HostOs.Linux, GpuVendor.Nvidia), Windows = Report(HostOs.Windows, GpuVendor.Nvidia);
    private static readonly LocalModelBuild Build = new("nyx-exl3", LocalEngineKind.ExLlamaV3, "org/nyx", new string('a', 40),
        [new(16384, 5000, true), new(65536, 7000, true)], [new("config.json", 1), new("model.safetensors", 2)]);

    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-exllamav3-").FullName;
    private readonly FakeServer _server = new();

    public void Dispose() => Directory.Delete(_dir, true);

    private static HardwareReport Report(HostOs os, GpuVendor gpu) => new(os, [new GpuInfo(gpu, "card", 8192, 8192, false, false)], null, null);

    private ExLlamaV3Engine Shipped() => new(new HttpClient(_server), _dir);

    private DownloadFile Serve(string name, params string[] entries)
    {
        using var data = new MemoryStream();
        if (name.EndsWith(".whl"))
        {
            using var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var entry in entries) { using var writer = new StreamWriter(zip.CreateEntry(entry).Open()); writer.Write(entry); }
        }
        else
        {
            using var gzip = new GZipStream(data, CompressionMode.Compress, leaveOpen: true);
            using var tar = new TarWriter(gzip);
            foreach (var entry in entries)
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entry) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(entry)) });
        }
        _server.Files["/" + name] = data.ToArray();
        return new("https://example.test/" + name, name, data.Length, Convert.ToHexString(SHA256.HashData(data.ToArray())));
    }

    private async Task<(LocalEngineStart Start, string Folder)> InstallAndDescribe(HardwareReport pc, int context = 16384, int reserveMib = 1024, LocalOffload? offload = null)
    {
        var engine = new ExLlamaV3Engine(new HttpClient(_server), _dir)
        {
            Variants = [new("fake", pc.Os, GpuVendor.Nvidia, "python/bin/python", [], 1000,
                [Serve("python.tar.gz", "python/bin/python"), Serve("tabby.tar.gz", Tabby + "/main.py"),
                    Serve("trie-1.whl", "trie.pyd", "trie-1.data/platlib/sub/trie.dll", "trie-1.data/scripts/trie")], "python/lib/site-packages")],
        };
        await engine.InstallAsync(pc);
        Assert.True(engine.IsInstalled(pc));
        return (engine.Describe(pc, Build, Path.Combine(_dir, "models", "nyx"), context, 4242, reserveMib, offload), Path.Combine(_dir, "fake"));
    }

    [Fact]
    public void Every_part_is_pinned_and_comes_from_its_own_publisher()
    {
        foreach (var pc in new[] { Linux, Windows })
        {
            var packages = Shipped().PackagesFor(pc)!;
            Assert.All(packages, p =>
            {
                Assert.Matches("^[0-9a-f]{64}$", p.Sha256);
                Assert.True(p.Size > 0);
                Assert.Matches("^https://(files\\.pythonhosted\\.org/packages|download\\.pytorch\\.org/whl|github\\.com/(astral-sh|theroyallab|turboderp-org))/", p.Url);
            });
            Assert.Equal(packages.Count, packages.Select(p => p.Path).Distinct().Count());
            Assert.InRange(packages.Sum(p => p.Size), 2_000_000_000, 3_500_000_000);
            Assert.InRange(Shipped().UnpackedBytes(pc), 3_000_000_000, 6_000_000_000);
            // The page shows them before the download.
            Assert.Contains("https://docs.nvidia.com/cuda/eula/index.html", packages.Select(p => p.Terms));
            Assert.All(packages.Where(p => p.Terms != null), p => Assert.StartsWith("https://docs.nvidia.com/", p.Terms));
            Assert.Contains(packages, p => p.Url.Contains(Tabby.Split('-')[1]));   // the folder the launch expects
        }
    }

    [Fact]
    public void Other_cards_get_nothing()
    {
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Linux, GpuVendor.Amd)));
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Windows, GpuVendor.Amd)));
        Assert.Equal(0, Shipped().UnpackedBytes(Report(HostOs.Linux, GpuVendor.Amd)));
    }

    [Theory]
    [InlineData(0x1b80u, 580, true, null)]    // GTX 1080: no driver helps
    [InlineData(0x1db1u, 595, true, null)]    // Volta
    [InlineData(0x1e04u, 579, false, 580)]    // RTX 2080 Ti
    [InlineData(0x1e04u, 580, false, null)]
    [InlineData(0x1e04u, null, false, null)]  // unreadable is not too old
    [InlineData(null, null, false, null)]
    [InlineData(0x2d58u, 575, false, 580)]
    public void An_old_card_or_driver_gets_nothing_and_a_reason(uint? card, int? driver, bool cardTooOld, int? needs)
    {
        foreach (var os in new[] { HostOs.Linux, HostOs.Windows })
        {
            var pc = new HardwareReport(os, [new GpuInfo(GpuVendor.Nvidia, "card", 8192, 8192, false, false) { DeviceId = card, DriverMajor = driver }], null, null);
            Assert.Equal(cardTooOld ? new CudaProblem(CudaProblemKind.CardTooOld)
                : needs == null ? null : new CudaProblem(CudaProblemKind.DriverTooOld, needs), Shipped().CudaProblem(pc));
            Assert.Equal(cardTooOld || needs != null, Shipped().PackagesFor(pc) == null);
        }
    }

    [Fact]
    public async Task Wheels_land_in_the_engines_own_python()
    {
        var (_, folder) = await InstallAndDescribe(Linux);
        var packages = Path.Combine(folder, "python/lib/site-packages");
        Assert.True(File.Exists(Path.Combine(packages, "trie.pyd")));
        Assert.True(File.Exists(Path.Combine(packages, "sub/trie.dll")));   // as pip places it: the module loads it from there
        Assert.True(File.Exists(Path.Combine(folder, Tabby, "main.py")));
    }

    [Fact]
    public async Task The_key_is_in_a_private_file_and_nowhere_else()
    {
        var ((launch, endpoint), folder) = await InstallAndDescribe(Linux);
        var file = Path.Combine(folder, Tabby, "api_tokens.yml");
        Assert.Matches("^api_key: \"" + endpoint.ApiKey + "\"\nadmin_key: \"[0-9A-F]{64}\"\n$", File.ReadAllText(file));
        Assert.Matches("^[0-9A-F]{64}$", endpoint.ApiKey);
        Assert.DoesNotContain(endpoint.ApiKey, string.Join(' ', launch.Arguments.Concat(launch.Environment.Values)));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.NotEqual(endpoint.ApiKey, (await InstallAndDescribe(Linux)).Start.Endpoint.ApiKey);   // and a restart replaces it
    }

    [Theory]
    [InlineData(16384, 24, "207", "8")]   // capped at 8 threads
    [InlineData(16384, 8, "207", "6")]    // 8-core CPU gets 6 threads instead of 4
    [InlineData(17000, 1, "208", "1")]    // rounded up: less VRAM, not more
    [InlineData(65536, 9, "225", "7")]
    public async Task Offload_adds_the_split_for_the_context_and_listens_only_when_the_experts_are_loaded(int context, int cores, string experts, string threads)
    {
        var offload = new LocalOffload(8, [new(16384, 1, false, 1, 1, 207), new(65536, 1, false, 1, 1, 225)]);
        var plain = (await InstallAndDescribe(Linux, context)).Start.Launch.Arguments;
        var split = (await InstallAndDescribe(Linux with { PhysicalCores = cores }, context, offload: offload)).Start.Launch.Arguments;
        Assert.Equal([.. plain, "--cpu-moe-split-experts", experts, "--cpu-moe-threads", threads, "--warmup", "true",
            "--embed-stream-from-disk", "true", "--sysmem-recurrent-cache", "512"], split);
    }

    [Fact]
    public async Task Launch_uses_the_measured_arguments()
    {
        var ((launch, endpoint), folder) = await InstallAndDescribe(Linux);
        Assert.Equal(Path.Combine(folder, "python/bin/python"), launch.Executable);
        Assert.Equal(["-E", "-s", "-u", "-X", "utf8", Path.Combine(folder, Tabby, "main.py"), "--host", "127.0.0.1", "--port", "4242",
            "--disable-auth", "false", "--log-auth-keys", "false", "--log-job-text", "false", "--model-dir", Path.Combine(_dir, "models"),
            "--model-name", "nyx", "--max-seq-len", "16384", "--cache-size", "16384", "--cache-mode", "8,8", "--max-batch-size", "1",
            "--override-preset", "safe_defaults", "--autosplit-reserve", "1024"], launch.Arguments);
        Assert.Equal(Path.Combine(folder, Tabby), launch.WorkingDirectory);
        Assert.Equal("http://127.0.0.1:4242/health", launch.HealthUrl.AbsoluteUri);
        Assert.Equal(("http://127.0.0.1:4242/v1", 16384), (endpoint.BaseUri.AbsoluteUri, endpoint.ContextTokens));
    }

    [Fact]
    public async Task Launch_pins_cuda_gpu_index_and_omits_zero_reserve()
    {
        var pc = new HardwareReport(HostOs.Linux, [new GpuInfo(GpuVendor.Nvidia, "RTX 4080", 16376, 15000, false, false, Index: 1)], null, null);
        var ((launch, _), _) = await InstallAndDescribe(pc, reserveMib: 0);
        Assert.DoesNotContain("--autosplit-reserve", launch.Arguments);
        Assert.Equal("PCI_BUS_ID", launch.Environment["CUDA_DEVICE_ORDER"]);
        Assert.Equal("1", launch.Environment["CUDA_VISIBLE_DEVICES"]);
    }

    [Theory]
    [InlineData(HostOs.Linux)]
    [InlineData(HostOs.Windows)]
    public async Task Compilers_and_caches_stay_in_the_engines_folder(HostOs os)
    {
        var ((launch, _), folder) = await InstallAndDescribe(Report(os, GpuVendor.Nvidia));
        Assert.All(launch.Environment.Values, value => Assert.StartsWith(folder, value));
        Assert.Equal(os == HostOs.Linux, launch.Environment.ContainsKey("CC"));
        if (os == HostOs.Linux && !OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(launch.Environment["CC"]).HasFlag(UnixFileMode.UserExecute));
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public readonly Dictionary<string, byte[]> Files = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Files[request.RequestUri!.AbsolutePath]) });
    }
}
