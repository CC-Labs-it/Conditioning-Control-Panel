using System;
using Serilog;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The resumable download the content packs use, lifted out of <see cref="ReleaseContentService"/> as a
    /// pure move so the T&amp;C Llama Expo can share it: a ranged download into a <c>.partial</c> file that
    /// survives a transient failure or a killed app, with backoff, a progress callback, a cancel token,
    /// and a sha256 of the finished file. The caller owns the manifest, the room check, the verify and the
    /// install; this class only moves bytes.
    /// </summary>
    internal sealed class ResumableDownload
    {
        private readonly HttpClient _httpClient;
        private readonly string _tag;
        private readonly int _maxAttempts;

        /// <param name="httpClient">The caller's client (its timeout and user agent apply).</param>
        /// <param name="logTag">Log prefix, so a caller's lines read as before (e.g. "ReleaseContentService").</param>
        /// <param name="maxAttempts">Download attempts before giving up; the partial is kept between them.</param>
        public ResumableDownload(HttpClient httpClient, string logTag, int maxAttempts)
        {
            _httpClient = httpClient;
            _tag = logTag;
            _maxAttempts = maxAttempts;
        }

        /// <summary>A connection that sends nothing for this long is dropped and retried:
        /// <see cref="HttpClient.Timeout"/> does not cover the body.</summary>
        public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

        /// <summary>First wait between attempts; grows to 30 s, and starts over after progress.</summary>
        public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Ranged/resumable download loop with backoff, modelled on ContentPackService's transport:
        /// the <c>.partial</c> file is never deleted on a transient failure, so a killed app (or a
        /// dropped connection) resumes where it left off. GitHub redirects release-asset URLs to
        /// objects.githubusercontent.com, which honours Range on the redirected request.
        /// <paramref name="report"/> gets (percent, received, total) in whole-percent steps.
        /// </summary>
        public async Task<bool> ToPartialAsync(
            string id, string url, long expectedBytes, string partialPath, Action<double, long, long>? report, CancellationToken ct)
        {
            try
            {
                await RunAsync(id, url, expectedBytes, partialPath, null, false, report, ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (DownloadException ex) when (ex.Reason == DownloadFailure.NotFound)
            {
                Log.Warning("{Tag}: {Pack}: {Error}", _tag, id, ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "{Tag}: {Pack} download failed permanently", _tag, id);
                return false;
            }
        }

        /// <summary>
        /// The same loop for pinned files: failures throw a <see cref="DownloadException"/>, the size must be
        /// exactly <paramref name="bytes"/>, progress comes about four times a second, and a small note beside
        /// the partial (<see cref="NotePath"/>) tells a later run which content the partial belongs to.
        /// The ETag decides only without a sha256: CDN hosts can give one file different ETags, and a needless
        /// restart costs gigabytes.
        /// </summary>
        public Task PinnedToPartialAsync(
            string id, string url, long bytes, string? sha256, string partialPath, Action<double, long, long>? report, CancellationToken ct)
            => RunAsync(id, url, bytes, partialPath, sha256?.ToLowerInvariant() ?? url, sha256 == null, report, ct);

        /// <summary>Two lines: the pin (sha256, else the URL) and the server's ETag.</summary>
        public static string NotePath(string partialPath) => partialPath + ".note";

        /// <param name="pin">Null for the older callers, which verify the file themselves.</param>
        private async Task RunAsync(
            string id, string url, long expectedBytes, string partialPath, string? pin, bool checkETag,
            Action<double, long, long>? report, CancellationToken ct)
        {
            var totalBytes = expectedBytes;
            var retryDelay = RetryDelay;
            var furthest = LengthOf(partialPath);
            var restarted = false;
            var attempt = 1;

            void RestartOnce(string why)
            {
                if (restarted) throw new DownloadException(DownloadFailure.Mismatch, $"{id}: {why}, again after a restart");
                Log.Warning("{Tag}: {Pack}: {Why}, restarting", _tag, id, why);
                restarted = true;
                furthest = 0;
                File.Delete(partialPath);
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    var note = pin != null && File.Exists(NotePath(partialPath)) ? File.ReadAllLines(NotePath(partialPath)) : [];
                    if (pin != null && File.Exists(partialPath) && (note.Length == 0 || note[0] != pin))
                    {
                        Log.Information("{Tag}: partial for {Pack} belongs to another version, starting clean", _tag, id);
                        File.Delete(partialPath);
                        furthest = 0;
                    }

                    var resumeFrom = LengthOf(partialPath);
                    if (totalBytes > 0 && resumeFrom > totalBytes)
                    {
                        // Longer than advertised: the asset changed under us. Start clean.
                        Log.Warning("{Tag}: partial for {Pack} is larger than the manifest size, restarting", _tag, id);
                        TryDeleteFile(partialPath);
                        resumeFrom = 0;
                        furthest = 0;
                    }
                    else if (totalBytes > 0 && resumeFrom == totalBytes)
                    {
                        // Already complete from a previous session; let the caller verify it.
                        report?.Invoke(100, resumeFrom, totalBytes);
                        return;
                    }
                    else if (resumeFrom > 0)
                    {
                        Log.Information("{Tag}: resuming {Pack} from byte {Byte} (attempt {Attempt})",
                            _tag, id, resumeFrom, attempt);
                    }

                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    if (resumeFrom > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(resumeFrom, null);
                    }

                    stall.CancelAfter(StallTimeout);
                    using var response = await _httpClient
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token)
                        .ConfigureAwait(false);

                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && resumeFrom > 0)
                    {
                        if (totalBytes > 0)
                        {
                            RestartOnce("the server's file is shorter than the partial");
                            continue;
                        }
                        // The server thinks we already hold the whole file. Verify upstream.
                        Log.Information("{Tag}: server reports {Pack} range complete", _tag, id);
                        return;
                    }
                    if (DownloadException.ForStatus(response.StatusCode, url) is { } refused) throw refused;
                    if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                    {
                        response.EnsureSuccessStatusCode();
                    }

                    // A 200 to a ranged request means the server ignored Range: rewrite from zero.
                    var serverHonouredRange = response.StatusCode == HttpStatusCode.PartialContent;
                    if (resumeFrom > 0 && !serverHonouredRange)
                    {
                        Log.Information("{Tag}: server ignored Range for {Pack}, restarting download", _tag, id);
                        resumeFrom = 0;
                        furthest = 0;
                    }

                    var range = response.Content.Headers.ContentRange;
                    if (range?.From is long from && from != resumeFrom)
                    {
                        RestartOnce("the server sent another range than asked");
                        continue;
                    }
                    var etag = response.Headers.ETag?.ToString() ?? "";
                    if (checkETag && resumeFrom > 0 && note.Length > 1 && note[1] != "" && etag != note[1])
                    {
                        RestartOnce("the file changed on the server");
                        continue;
                    }

                    var contentLength = response.Content.Headers.ContentLength;
                    if (range?.Length is long whole)
                        totalBytes = whole;
                    else if (contentLength.HasValue)
                        totalBytes = resumeFrom + contentLength.Value;
                    if (pin != null && totalBytes != expectedBytes)
                        throw new DownloadException(DownloadFailure.Mismatch, $"{id}: the server has {totalBytes} bytes, expected {expectedBytes}");

                    // Before the first byte, so a partial never exists without its note.
                    if (pin != null && resumeFrom == 0) File.WriteAllLines(NotePath(partialPath), [pin, etag]);

                    var fileMode = resumeFrom > 0 ? FileMode.Append : FileMode.Create;
                    var received = resumeFrom;

                    using (var contentStream = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
                    using (var fileStream = new FileStream(partialPath, fileMode, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        var buffer = new byte[65536];
                        var lastReported = -1.0;
                        var lastReportedAt = Environment.TickCount64;
                        while (true)
                        {
                            stall.CancelAfter(StallTimeout);
                            var read = await contentStream.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                            if (read == 0) break;
                            if (pin != null && received + read > expectedBytes)
                                throw new DownloadException(DownloadFailure.Mismatch, $"{id}: the server sent more than {expectedBytes} bytes");
                            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            received += read;

                            if (totalBytes > 0)
                            {
                                var pct = Math.Min(100.0, received * 100.0 / totalBytes);
                                // Throttled: these events can reach the UI thread. One percent of a pinned model can be 400 MB.
                                if (pin != null ? Environment.TickCount64 - lastReportedAt >= 250 : pct - lastReported >= 1.0 || pct >= 100.0)
                                {
                                    lastReported = pct;
                                    lastReportedAt = Environment.TickCount64;
                                    report?.Invoke(pct, received, totalBytes);
                                }
                            }
                        }
                        // On disk before the caller renames it: a power cut must not leave a full-size file of zeros.
                        fileStream.Flush(flushToDisk: true);
                    }

                    var finalSize = new FileInfo(partialPath).Length;
                    if (totalBytes > 0 && finalSize < totalBytes)
                    {
                        throw new IOException($"Download incomplete: received {finalSize} of {totalBytes} bytes");
                    }

                    report?.Invoke(100, finalSize, totalBytes > 0 ? totalBytes : finalSize);
                    Log.Information("{Tag}: downloaded {Pack} ({Bytes} bytes)", _tag, id, finalSize);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
                {
                    if (IsDiskFull(ex))
                        throw new DownloadException(DownloadFailure.DiskFull, $"{id}: {ex.Message}", ex);

                    var error = stall.IsCancellationRequested ? $"no data for {StallTimeout.TotalSeconds:0} s" : ex.Message;
                    var currentSize = LengthOf(partialPath);
                    if (currentSize > furthest)
                    {
                        furthest = currentSize;
                        attempt = 1;
                        retryDelay = RetryDelay;
                    }
                    Log.Warning(
                        "{Tag}: {Pack} attempt {Attempt}/{Max} failed at {Bytes} bytes: {Error}",
                        _tag, id, attempt, _maxAttempts, currentSize, error);
                    if (attempt >= _maxAttempts)
                        throw new DownloadException(DownloadFailure.Network, $"{id}: gave up after {_maxAttempts} attempts, {error}", ex);
                }

                // The partial stays: the next attempt resumes from it.
                await Task.Delay(retryDelay, ct).ConfigureAwait(false);
                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 1.5, 30));
                attempt++;
            }
        }

        // ENOSPC on Unix, ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows: waiting does not free the disk.
        internal static bool IsDiskFull(Exception ex)
            => ex.HResult is 28 or unchecked((int)0x80070070) or unchecked((int)0x80070027);

        private static long LengthOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

        /// <summary>Lower-case hex sha256 of a file, off the calling thread.</summary>
        public static async Task<string> Sha256Async(string path, CancellationToken ct)
        {
            // HashDataAsync, so a cancel lands inside a 20 GB file.
            return await Task.Run(async () =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
                return Convert.ToHexString(hash).ToLowerInvariant();
            }, ct).ConfigureAwait(false);
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
