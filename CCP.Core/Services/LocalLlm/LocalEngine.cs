using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>A server to start and how to reach it once it is ready. Both hold the same random key.</summary>
public sealed record LocalEngineStart(EngineLaunch Launch, LocalEndpoint Endpoint);

/// <summary>One kind of engine: what it needs on this PC, its install, and how to start it.</summary>
public interface ILocalEngine
{
    LocalEngineKind Kind { get; }

    /// <summary>What an install downloads on this PC, or null when this engine does not run here.</summary>
    IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc);

    /// <summary>What the installed engine takes on the disk, or 0 when it does not run here. During the install the download
    /// is there too.</summary>
    long UnpackedBytes(HardwareReport pc);

    bool IsInstalled(HardwareReport pc);

    /// <summary>Downloads and unpacks the engine; does nothing when it is installed. After a cancel or a failure, call it
    /// again to continue. One call at a time. Throws <see cref="DownloadException"/>, or an IO error from unpacking.</summary>
    Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Describes one start, with a new key every time. Call it from <see cref="EngineSupervisor.StartAsync"/>,
    /// which chooses the port.</summary>
    /// <param name="modelFolder">The folder that holds the build's files.</param>
    /// <param name="reserveMib">VRAM in MiB to keep free for games and other apps (0 means engine default).</param>
    LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib);
}
