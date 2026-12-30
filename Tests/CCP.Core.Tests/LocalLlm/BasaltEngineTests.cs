using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

/// <summary>What differs from the other engines; <see cref="LlamaCppEngineTests"/> covers the shared install.</summary>
public sealed class BasaltEngineTests : IDisposable
{
    private static readonly LocalModelBuild Build = new("nyx-basalt", LocalEngineKind.Basalt, "org/nyx", new string('a', 40),
        [new(16384, 5000, false), new(65536, 7000, false)], [new("README.md", 1), new("Nyx.basalt", 2)]);

    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-basalt-").FullName;
    private readonly FakeServer _server = new();

    public void Dispose() => Directory.Delete(_dir, true);

    private static HardwareReport Report(HostOs os, uint? card = 0x2b85, int? driver = 580, string? glibc = "2.38") =>
        new(os, [new GpuInfo(GpuVendor.Nvidia, "card", 32768, 32000, card is { } id && NvidiaSmi.IsBlackwell(id), false) { DeviceId = card, DriverMajor = driver }], null, null)
        { Glibc = glibc == null ? null : Version.Parse(glibc) };

    private BasaltEngine Shipped() => new(new HttpClient(_server), _dir);

    private async Task<(LocalEngineStart Start, string Folder)> InstallAndDescribe(HostOs os, int reserveMib = 1024, int? gpuIndex = null, Func<string, string?>? getEnv = null, int cores = 8, LocalOffload? offload = null)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true)) zip.CreateEntry("python/python");
        _server.File = data.ToArray();
        var pc = Report(os) with { PhysicalCores = cores };
        if (gpuIndex != null) pc = pc with { Gpus = [pc.Gpus[0] with { Index = gpuIndex }] };
        var engine = new BasaltEngine(new HttpClient(_server), _dir)
        {
            Variants = [new("basalt-fake", os, GpuVendor.Nvidia, "python/python", ["cublas", "cudart"], 1000,
                [new("https://example.test/a.zip", "a.zip", data.Length, Convert.ToHexString(SHA256.HashData(data.ToArray())))])],
            GetEnv = getEnv ?? (_ => null),
        };
        await engine.InstallAsync(pc);
        return (engine.Describe(pc, Build, Path.Combine(_dir, "models"), 16384, 4242, reserveMib, offload), Path.Combine(_dir, "basalt-fake"));
    }

    [Theory]
    [InlineData(HostOs.Linux, "linux-x64.tar.gz")]
    [InlineData(HostOs.Windows, "windows-x64.zip")]
    public void Every_part_is_pinned_and_comes_from_its_own_publisher(HostOs os, string release)
    {
        var packages = Shipped().PackagesFor(Report(os))!;
        Assert.All(packages, p =>
        {
            Assert.Matches("^[0-9a-f]{64}$", p.Sha256);
            Assert.True(p.Size > 0);
            Assert.Matches("^https://(files\\.pythonhosted\\.org/packages|github\\.com/(astral-sh/python-build-standalone|jesdga95/basalt)/releases/download)/", p.Url);
        });
        Assert.Equal(packages.Count, packages.Select(p => p.Path).Distinct().Count());
        Assert.Contains(packages, p => p.Path == "basalt-v0.10.0-" + release);   // the launch expects its folder
        Assert.Equal(["https://docs.nvidia.com/cuda/eula/index.html"], packages.Select(p => p.Terms).OfType<string>());
        Assert.InRange(Shipped().UnpackedBytes(Report(os)), 800_000_000, 1_500_000_000);
    }

    [Theory]
    [InlineData(0x2b85u, 580, "2.38", null, null)]      // RTX 5090
    [InlineData(0x2f04u, 620, "2.44", null, null)]      // RTX 5070
    [InlineData(0x2d58u, null, null, null, null)]       // unreadable is not too old
    [InlineData(0x2b85u, 579, "2.38", CudaProblemKind.DriverTooOld, 580)]
    [InlineData(0x2b85u, 580, "2.37", CudaProblemKind.SystemTooOld, null)]
    public void A_pc_that_cannot_run_it_gets_nothing_and_a_reason(uint card, int? driver, string? glibc, CudaProblemKind? kind, int? needs)
    {
        var pc = Report(HostOs.Linux, card, driver, glibc);
        Assert.Equal(kind is { } k ? new CudaProblem(k, needs) : null, Shipped().CudaProblem(pc));
        Assert.Equal(kind != null, Shipped().PackagesFor(pc) == null);
    }

    [Theory]
    [InlineData(0x2684u)]   // RTX 4090
    [InlineData(0x2901u)]   // B200: Blackwell with other kernels
    [InlineData(0x2e12u)]   // DGX Spark: another build
    public void A_card_it_is_not_made_for_gets_nothing_and_no_note(uint card)
    {
        Assert.Null(Shipped().PackagesFor(Report(HostOs.Linux, card)));
        Assert.Null(Shipped().CudaProblem(Report(HostOs.Linux, card, 500)));
    }

    [Theory]
    [InlineData(HostOs.Linux, "615.71.05", "615.71.09")]   // every reply loops
    [InlineData(HostOs.Linux, "615.71.09", null)]
    [InlineData(HostOs.Windows, "615.71", null)]
    [InlineData(HostOs.Linux, "580.95.04", "580.95.05")]   // older than its Linux minimum
    [InlineData(HostOs.Linux, "580.95.05", null)]
    [InlineData(HostOs.Linux, "579.99.01", "580")]
    [InlineData(HostOs.Windows, "580.88", null)]
    public void Drivers_it_does_not_run_on_are_refused_on_linux(HostOs os, string driver, string? needs)
    {
        var version = Version.Parse(driver);
        var pc = Report(os, driver: version.Major, glibc: null);
        pc = pc with { Gpus = [pc.Gpus[0] with { DriverVersion = version }] };
        Assert.Equal(needs, Shipped().CudaProblem(pc)?.DriverDisplay);
        Assert.Equal(needs != null, Shipped().PackagesFor(pc) == null);
    }

    [Fact]
    public void Another_vendors_card_gets_nothing_and_no_reason()
    {
        var pc = new HardwareReport(HostOs.Linux, [new GpuInfo(GpuVendor.Amd, "card", 24560, 24000, false, false)], null, null);
        Assert.Null(Shipped().PackagesFor(pc));
        Assert.Null(Shipped().CudaProblem(pc));
    }

    [Fact]
    public async Task The_key_is_in_a_private_file_and_not_on_the_command_line()
    {
        var ((launch, endpoint), _) = await InstallAndDescribe(HostOs.Linux);
        var file = launch.Arguments[launch.Arguments.ToList().IndexOf("--api-key-file") + 1];
        Assert.Matches("^[0-9A-F]{64}$", endpoint.ApiKey);
        Assert.Equal(endpoint.ApiKey, File.ReadAllText(file));
        Assert.DoesNotContain(endpoint.ApiKey, string.Join(' ', launch.Arguments.Concat(launch.Environment.Values)));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.NotEqual(endpoint.ApiKey, (await InstallAndDescribe(HostOs.Linux)).Start.Endpoint.ApiKey);
    }

    [Theory]
    [InlineData(HostOs.Linux, "basalt", "LD_LIBRARY_PATH", "HOME", ':')]
    [InlineData(HostOs.Windows, "basalt.exe", "PATH", "USERPROFILE", ';')]
    public async Task Launch_listens_on_this_pc_and_keeps_its_files_in_its_folder(HostOs os, string program, string libraries, string home, char sep)
    {
        var ((launch, endpoint), folder) = await InstallAndDescribe(os, reserveMib: 1024, gpuIndex: 1, getEnv: name => name == libraries ? "/existing/lib" : null);
        var release = Path.Combine(folder, $"basalt-v0.10.0-{(os == HostOs.Linux ? "linux" : "windows")}-x64");
        Assert.Equal(Path.Combine(folder, "python/python"), launch.Executable);
        Assert.Equal(["-E", "-s", "-u", "-X", "utf8", "-m", "serve.server", "--engine-bin", Path.Combine(release, "bin", program),
            "--model", Path.Combine(_dir, "models", "Nyx.basalt"), "--alias", "nyx-basalt", "--host", "127.0.0.1", "--port", "4242",
            "--api-key-file", Path.Combine(folder, "api-key"), "--health-loading", "503", "--max-context", "16384", "--kv", "int8",
            "--temperature", "0.8", "--top-k", "40", "--top-p", "0.95", "--min-p", "0.05", "--vram-reserve-mib", "1024"], launch.Arguments);
        Assert.Equal(release, launch.WorkingDirectory);
        Assert.Equal($"{Path.Combine(folder, "cublas")}{sep}{Path.Combine(folder, "cudart")}{sep}/existing/lib", launch.Environment[libraries]);
        Assert.StartsWith(folder, launch.Environment[home]);
        Assert.True(Directory.Exists(launch.Environment[home]));
        Assert.StartsWith(folder, launch.Environment["CUDA_CACHE_PATH"]);
        Assert.Equal("PCI_BUS_ID", launch.Environment["CUDA_DEVICE_ORDER"]);
        Assert.Equal("1", launch.Environment["CUDA_VISIBLE_DEVICES"]);
        Assert.Equal("http://127.0.0.1:4242/health", launch.HealthUrl.AbsoluteUri);
        Assert.Equal(("http://127.0.0.1:4242/v1", "nyx-basalt", 16384), (endpoint.BaseUri.AbsoluteUri, endpoint.Model, endpoint.ContextTokens));
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(8, "6")]
    [InlineData(9, "7")]
    [InlineData(24, "8")]
    public async Task Offload_enables_auto_expert_cache_and_caps_pool_workers(int cores, string workers)
    {
        var offload = new LocalOffload(8, [new(16384, 6350, false, 15128, 22063), new(65536, 6350, false, 15696, 22647)]);
        var plain = (await InstallAndDescribe(HostOs.Linux, cores: cores)).Start.Launch.Arguments;
        var split = (await InstallAndDescribe(HostOs.Linux, cores: cores, offload: offload)).Start.Launch.Arguments;
        Assert.DoesNotContain("--expert-cache", plain);
        Assert.DoesNotContain("--pool-workers", plain);
        Assert.Equal([.. plain, "--expert-cache", "auto", "--pool-workers", workers], split);
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public byte[] File = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(File) });
    }
}
