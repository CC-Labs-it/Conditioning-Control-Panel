using System;
using System.Net;

namespace ConditioningControlPanel.Services;

public enum DownloadFailure
{
    /// <summary>Every attempt failed without new bytes. The partial is kept.</summary>
    Network,
    /// <summary>HTTP 401 or 403: a gated or private file. Hugging Face also answers 401 for a missing repo.</summary>
    AccessDenied,
    /// <summary>HTTP 404.</summary>
    NotFound,
    DiskFull,
    /// <summary>Size, sha256 or identity differs from the pin.</summary>
    Mismatch,
    /// <summary>A relative path leaves the target folder.</summary>
    UnsafePath,
}

/// <summary>Why a download stopped. The message is for the log; views translate <see cref="Reason"/>.</summary>
public sealed class DownloadException(DownloadFailure reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public DownloadFailure Reason { get; } = reason;

    /// <summary>The refusal for a status that a retry cannot change, else null.</summary>
    internal static DownloadException? ForStatus(HttpStatusCode status, string url) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            new(DownloadFailure.AccessDenied, $"HTTP {(int)status} from {Logging.UrlLog.Host(url)}: access refused"),
        HttpStatusCode.NotFound => new(DownloadFailure.NotFound, $"HTTP 404 from {Logging.UrlLog.Host(url)}: not found"),
        _ => null,
    };
}
