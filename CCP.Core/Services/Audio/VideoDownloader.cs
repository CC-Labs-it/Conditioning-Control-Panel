using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Logging;
using Serilog;

namespace ConditioningControlPanel.Services.Audio
{
    /// <summary>
    /// Downloads video files from URLs for audio extraction.
    /// Supports progress reporting and cancellation.
    /// </summary>
    public class VideoDownloader : IDisposable
    {
        private readonly HttpClient _httpClient;
        private bool _disposed;

        private const int BUFFER_SIZE = 81920; // 80KB buffer
        private const int MAX_RETRIES = 3;
        private const int RETRY_DELAY_MS = 2000;

        /// <summary>
        /// Progress event with bytes downloaded and total bytes (if known)
        /// </summary>
        public event EventHandler<DownloadProgressEventArgs>? ProgressChanged;

        public VideoDownloader()
        {
            // The URL comes from a web page, so the handler checks every address it connects to
            // (redirects included) against AudioSyncUrlRules. No proxy: the check must see the real
            // destination, not a proxy on this machine.
            var handler = new SocketsHttpHandler
            {
                UseProxy = false, // SandboxNet: ConnectToPublicAddressAsync refuses any off-machine address in a sandbox
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                ConnectCallback = ConnectToPublicAddressAsync,
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromMinutes(10) // Long timeout for large videos
            };

            // Set user agent to avoid blocks
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        }

        /// <summary>
        /// Downloads a video URL to a temporary file
        /// </summary>
        /// <param name="videoUrl">URL of the video to download</param>
        /// <param name="ct">Cancellation token</param>
        /// <returns>Path to the downloaded temp file</returns>
        public async Task<string> DownloadAsync(string videoUrl, CancellationToken ct = default)
        {
            var tempPath = Path.Combine(CorePaths.MediaTemp(), $"haptic_video_{Guid.NewGuid()}.tmp");

            Exception? lastException = null;

            for (int attempt = 1; attempt <= MAX_RETRIES; attempt++)
            {
                try
                {
                    await DownloadToFileAsync(videoUrl, tempPath, ct);
                    Log.Information("VideoDownloader: Downloaded video to {Path}", tempPath);
                    return tempPath;
                }
                catch (OperationCanceledException)
                {
                    // Clean up on cancellation
                    TryDeleteFile(tempPath);
                    throw;
                }
                catch (Exception ex) when (FindRefusal(ex) is DownloadRefusedException refused)
                {
                    // A refusal is final: retrying the same URL cannot change the answer.
                    TryDeleteFile(tempPath);
                    Log.Warning("VideoDownloader: Refused download from {Host}: {Reason}",
                        UrlLog.Host(videoUrl), refused.Reason);
                    throw refused;
                }
                catch (Exception ex) when (attempt < MAX_RETRIES)
                {
                    lastException = ex;
                    Log.Warning("VideoDownloader: Download attempt {Attempt} failed: {Error}. Retrying...",
                        attempt, ex.Message);

                    TryDeleteFile(tempPath);
                    await Task.Delay(RETRY_DELAY_MS * attempt, ct);
                }
            }

            throw new AudioSyncException($"Failed to download video after {MAX_RETRIES} attempts", lastException);
        }

        private async Task DownloadToFileAsync(string url, string filePath, CancellationToken ct)
        {
            if (!IsAllowedUrl(url, out var urlReason))
                throw new DownloadRefusedException(urlReason);

            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            // A redirect may have moved the request; the final URL obeys the same rules.
            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri != null && !IsAllowedUrl(finalUri.AbsoluteUri, out var finalReason))
                throw new DownloadRefusedException("redirect-" + finalReason);

            var totalBytes = response.Content.Headers.ContentLength;
            if (AudioSyncUrlRules.ExceedsSizeCap(totalBytes, 0))
                throw new DownloadRefusedException("size");
            long downloadedBytes = 0;

            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, BUFFER_SIZE, true);

            var buffer = new byte[BUFFER_SIZE];
            int bytesRead;
            var lastProgressReport = DateTime.UtcNow;

            while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                downloadedBytes += bytesRead;
                if (AudioSyncUrlRules.ExceedsSizeCap(null, downloadedBytes))
                    throw new DownloadRefusedException("size");
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);

                // Report progress every 100ms
                if ((DateTime.UtcNow - lastProgressReport).TotalMilliseconds > 100)
                {
                    lastProgressReport = DateTime.UtcNow;
                    ProgressChanged?.Invoke(this, new DownloadProgressEventArgs(downloadedBytes, totalBytes));
                }
            }

            // Final progress report
            ProgressChanged?.Invoke(this, new DownloadProgressEventArgs(downloadedBytes, totalBytes));
        }

        /// <summary>
        /// Checks if a URL is likely a video that can be downloaded
        /// </summary>
        public static bool IsLikelyVideoUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return false;

            var lowerUrl = url.ToLowerInvariant();

            // Check for common video extensions
            if (lowerUrl.Contains(".mp4") || lowerUrl.Contains(".webm") ||
                lowerUrl.Contains(".m4v") || lowerUrl.Contains(".mov") ||
                lowerUrl.Contains(".avi") || lowerUrl.Contains(".mkv"))
            {
                return true;
            }

            // Check for common video CDN patterns
            if (lowerUrl.Contains("/video/") || lowerUrl.Contains("/media/") ||
                lowerUrl.Contains("cdn") || lowerUrl.Contains("stream"))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Resolves the host and connects only when every address it resolves to is public, so a
        /// name or a redirect that points at this machine or the local network is refused before
        /// a byte is sent. The checked addresses are the ones connected to (no second lookup).
        /// </summary>
        private static async ValueTask<Stream> ConnectToPublicAddressAsync(SocketsHttpConnectionContext context, CancellationToken ct)
        {
            var host = context.DnsEndPoint.Host;
            if (AudioSyncUrlRules.IsLocalHostName(host))
                throw new DownloadRefusedException("localname");

            var isLiteral = IPAddress.TryParse(host.Trim('[', ']'), out var literal);
            // No default proxy on this client, so the CCP_USERDATA_DIR sandbox is kept here, before any DNS lookup.
            if (SandboxNet.Active && !(isLiteral && IPAddress.IsLoopback(literal!)))
                throw new DownloadRefusedException("sandbox");

            IPAddress[] addresses = isLiteral
                ? new[] { literal! }
                : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

            if (addresses.Length == 0)
                throw new DownloadRefusedException("noaddress");
            foreach (var address in addresses)
            {
                if (AudioSyncUrlRules.IsBlockedAddress(address) && !(TrustLoopbackForTests && IPAddress.IsLoopback(address)))
                    throw new DownloadRefusedException("address");
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>CCP.Core.Tests serve their videos from a loopback HttpListener over http; production never sets this.
        /// Static and never reset: once a test sets it, it stays on for the rest of that test run, so a test of the
        /// loopback refusal itself must set it false first.</summary>
        internal static bool TrustLoopbackForTests;

        internal static bool IsAllowedUrl(string url, out string reason)
        {
            reason = "ok";
            if (TrustLoopbackForTests && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback) return true;
            return AudioSyncUrlRules.IsAllowedDownloadUrl(url, out reason);
        }

        private static DownloadRefusedException? FindRefusal(Exception? ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is DownloadRefusedException refused) return refused;
            }
            return null;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _httpClient.Dispose();
        }
    }

    /// <summary>
    /// Progress event arguments for video download
    /// </summary>
    public class DownloadProgressEventArgs : EventArgs
    {
        public long BytesDownloaded { get; }
        public long? TotalBytes { get; }
        public double? PercentComplete => TotalBytes > 0 ? (double)BytesDownloaded / TotalBytes * 100 : null;

        public DownloadProgressEventArgs(long bytesDownloaded, long? totalBytes)
        {
            BytesDownloaded = bytesDownloaded;
            TotalBytes = totalBytes;
        }
    }

    /// <summary>
    /// Exception for audio sync related errors
    /// </summary>
    public class AudioSyncException : Exception
    {
        public AudioSyncException(string message) : base(message) { }
        public AudioSyncException(string message, Exception? inner) : base(message, inner) { }
    }

    /// <summary>
    /// The haptic sync download was refused by <see cref="Haptics.AudioSyncUrlRules"/> (address,
    /// scheme or size). <see cref="Reason"/> is a short fixed word, safe for logs.
    /// </summary>
    public class DownloadRefusedException : AudioSyncException
    {
        public string Reason { get; }
        public DownloadRefusedException(string reason) : base("Video download refused: " + reason)
        {
            Reason = reason;
        }
    }
}
