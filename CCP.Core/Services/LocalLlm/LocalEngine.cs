using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>A server to start and how to reach it once it is ready. Both hold the same random key.</summary>
public sealed record LocalEngineStart(EngineLaunch Launch, LocalEndpoint Endpoint);

/// <summary><c>SystemTooOld</c>: the Linux C library is older than the engine needs.</summary>
public enum CudaProblemKind { CardTooOld, DriverTooOld, SystemTooOld }

/// <summary>Why an engine's CUDA package cannot run on this PC's NVIDIA card.</summary>
/// <param name="NeedsDriver">With <see cref="CudaProblemKind.DriverTooOld"/>: the first driver branch that works, such as 580.</param>
/// <param name="NeedsDriverText">Exact minimum driver version text (such as "615.71.09") when a point release is required.</param>
public sealed record CudaProblem(CudaProblemKind Kind, int? NeedsDriver = null, string? NeedsDriverText = null)
{
    public string? DriverDisplay => NeedsDriverText ?? NeedsDriver?.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>One kind of engine: what it needs on this PC, its install, and how to start it.</summary>
public interface ILocalEngine
{
    /// <summary>Ends the name of a folder in <see cref="Folders"/> that is being unpacked. No install continues it.</summary>
    const string UnpackingSuffix = ".unpacking";

    LocalEngineKind Kind { get; }

    /// <summary>What an install downloads on this PC, or null when this engine does not run here.</summary>
    IReadOnlyList<DownloadFile>? PackagesFor(HardwareReport pc);

    /// <summary>Bytes an install still has to fetch, less than the packages when an earlier one stopped halfway.</summary>
    long LeftToDownload(HardwareReport pc) => IsInstalled(pc) ? 0 : PackagesFor(pc)?.Sum(f => f.Size) ?? 0;

    /// <summary>Null when CUDA runs here, when nobody can tell, or when the strongest card is not NVIDIA's. An engine with a
    /// package that needs no CUDA still runs here: <see cref="PackagesFor"/> decides that.</summary>
    CudaProblem? CudaProblem(HardwareReport pc) => null;

    /// <summary>What the installed engine takes on the disk, or 0 when it does not run here. During the install the download
    /// is there too.</summary>
    long UnpackedBytes(HardwareReport pc);

    bool IsInstalled(HardwareReport pc);

    /// <summary>Every folder on the disk that holds this engine: any release or variant, and unfinished downloads.</summary>
    IReadOnlyList<string> Folders => [];

    /// <summary>Downloads and unpacks the engine; does nothing when it is installed. After a cancel or a failure, call it
    /// again to continue. One call at a time. Throws <see cref="DownloadException"/>, or an IO error from unpacking.</summary>
    Task InstallAsync(HardwareReport pc, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Describes one start, with a new key every time. Call it from <see cref="EngineSupervisor.StartAsync"/>,
    /// which chooses the port.</summary>
    /// <param name="modelFolder">The folder that holds the build's files.</param>
    /// <param name="reserveMib">VRAM in MiB to keep free for games and other apps (0 means engine default).</param>
    /// <param name="offload">One of the build's own choices. Null: all of it on the card.</param>
    LocalEngineStart Describe(HardwareReport pc, LocalModelBuild build, string modelFolder, int context, int port, int reserveMib = 0, LocalOffload? offload = null);
}
