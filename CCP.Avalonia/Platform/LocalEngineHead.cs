using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using ConditioningControlPanel.Services.LocalLlm;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The app's one local AI engine.</summary>
internal static class LocalEngineHead
{
    private static readonly Lazy<EngineSupervisor> Lazy = new(() => new EngineSupervisor(
        new LocalEngineProcessHost(Path.Combine(CorePaths.UserData, "engines", "running.json")),
        // No proxy: with http_proxy set, .NET sends even 127.0.0.1 there. The supervisor times each check itself.
        new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }));

    internal static EngineSupervisor Supervisor => Lazy.Value;

    /// <summary>Bounded: a server still there afterwards dies with this process.</summary>
    internal static void StopOnExit()
    {
        if (Lazy.IsValueCreated) Supervisor.StopAsync().Wait(TimeSpan.FromSeconds(4));
    }
}
