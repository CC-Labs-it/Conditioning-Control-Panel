using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.LocalLlm;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The app's one local AI manager and engine supervisor; the AI page drives it.</summary>
internal static class LocalAiHead
{
    static LocalAiHead() => LocalStressTest.DefaultSyncDirectory = SyncDirectory;

    private static readonly Lazy<EngineSupervisor> SupervisorLazy = new(() => new EngineSupervisor(
        new LocalEngineProcessHost(Path.Combine(CorePaths.UserData, "engines", "running.json")),
        // No proxy: with http_proxy set, .NET sends even 127.0.0.1 there. The supervisor times each check itself.
        new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }));

    private static readonly Lazy<LocalAiManager> Lazy = new(() =>
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };   // a model takes hours; the downloader has its own stall limit
        var engines = Path.Combine(CorePaths.UserData, "engines");
        return new LocalAiManager([new BasaltEngine(http, engines), new ExLlamaV3Engine(http, engines), new LlamaCppEngine(http, engines)], LocalModelCatalog.Models,
            new HardwareProbe(), Supervisor, http, () => CoreSettings.Current, () => CoreSettings.Save(),
            CorePaths.UserData, () => MayRun(App.SplashOnStartup, SandboxNet.Active));
    });

    internal static EngineSupervisor Supervisor => SupervisorLazy.Value;
    internal static LocalAiManager Manager => Lazy.Value;

    /// <summary>Only a real launch loads a model or downloads one.</summary>
    internal static bool MayRun(bool realLaunch, bool sandboxed) => realLaunch && !sandboxed;

    /// <summary>Before the first AI call: until then Core sends Local to Ollama, as WPF does.</summary>
    internal static void Start(SettingsService settings)
    {
        LocalStressTest.DefaultSyncDirectory = SyncDirectory;
        LocalEndpointSource.Shared = Manager.Source;
        settings.SaveReachedDisk += _ => Manager.SettingsChanged();
        Manager.SettingsChanged();
    }

    /// <summary>Fsyncs the parent directory on Linux so atomic file renames survive a hard power loss.</summary>
    internal static void SyncDirectory(string dir)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        var fd = open(dir, 0);   // O_RDONLY == 0 across Linux architectures
        if (fd < 0) return;
        try { _ = fsync(fd); }
        finally { _ = close(fd); }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);
    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    /// <summary>Bounded: a server still there afterwards dies with this process. Skips instantiation if never started.</summary>
    internal static void StopOnExit()
    {
        if (Lazy.IsValueCreated)
            Lazy.Value.CloseAsync().Wait(TimeSpan.FromSeconds(4));
        else if (SupervisorLazy.IsValueCreated)
            SupervisorLazy.Value.StopAsync().Wait(TimeSpan.FromSeconds(4));
    }
}
