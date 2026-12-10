using System.IO;
using System.Text;
using System.Threading;

namespace CCP.Core.Vr
{
    /// <summary>A request the bridge read: no body is ever accepted.</summary>
    internal sealed class VrHttpRequest
    {
        public string Method { get; init; } = "";
        public string Path { get; init; } = "";
        public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
        public bool KeepAlive { get; init; }

        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
        public string? QueryValue(string name) => Query.TryGetValue(name, out var v) ? v : null;
    }

    /// <summary>A request the bridge refuses before routing (bad shape, too large, a body); the connection closes.</summary>
    internal sealed class VrHttpError : Exception
    {
        public int Status { get; }
        public VrHttpError(int status) : base("http " + status) { Status = status; }
    }

    /// <summary>
    /// HTTP/1.1 over one stream: reads request heads (at most <see cref="MaxHead"/> bytes, at most 64 headers), keeps
    /// bytes a client sent ahead for the next request, and writes fixed-length answers. Bodies are refused (every
    /// bridge route is a GET), so a request with Content-Length above zero or any Transfer-Encoding is a 400.
    /// </summary>
    internal sealed class VrHttpConnection
    {
        public const int MaxHead = 16 * 1024;
        public const int MaxHeaders = 64;

        private readonly Stream _stream;
        private readonly byte[] _buf = new byte[MaxHead];
        private int _start, _end;

        public VrHttpConnection(Stream stream) { _stream = stream; }

        public Stream Stream => _stream;

        /// <summary>The next request, or null when the client closed cleanly between requests.</summary>
        public async Task<VrHttpRequest?> ReadRequestAsync(CancellationToken ct)
        {
            while (true)
            {
                int headEnd = IndexOfHeadEnd();
                if (headEnd >= 0)
                {
                    var text = Encoding.ASCII.GetString(_buf, _start, headEnd - _start);
                    _start = headEnd + 4;
                    if (_start == _end) _start = _end = 0;
                    return Parse(text);
                }
                if (_start > 0)
                {
                    Buffer.BlockCopy(_buf, _start, _buf, 0, _end - _start);
                    _end -= _start;
                    _start = 0;
                }
                if (_end >= _buf.Length) throw new VrHttpError(431);
                int n = await _stream.ReadAsync(_buf.AsMemory(_end, _buf.Length - _end), ct).ConfigureAwait(false);
                if (n <= 0)
                {
                    if (_end == 0) return null;
                    throw new VrHttpError(400);
                }
                _end += n;
            }
        }

        private int IndexOfHeadEnd()
        {
            for (int i = _start; i + 3 < _end; i++)
                if (_buf[i] == '\r' && _buf[i + 1] == '\n' && _buf[i + 2] == '\r' && _buf[i + 3] == '\n') return i;
            return -1;
        }

        internal static VrHttpRequest Parse(string head)
        {
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length != 3 || first[0].Length == 0 || !first[1].StartsWith('/')) throw new VrHttpError(400);
            var version = first[2];
            if (version != "HTTP/1.1" && version != "HTTP/1.0") throw new VrHttpError(505);
            if (lines.Length - 1 > MaxHeaders) throw new VrHttpError(431);

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new VrHttpError(400);
                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();
                headers[name] = headers.TryGetValue(name, out var had) ? had + ", " + value : value;
            }
            if (headers.ContainsKey("Transfer-Encoding")) throw new VrHttpError(400);
            if (headers.TryGetValue("Content-Length", out var cl) && cl != "0") throw new VrHttpError(400);

            var target = first[1];
            int q = target.IndexOf('?');
            var path = q < 0 ? target : target.Substring(0, q);
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            if (q >= 0)
            {
                foreach (var pair in target.Substring(q + 1).Split('&'))
                {
                    if (pair.Length == 0) continue;
                    int eq = pair.IndexOf('=');
                    var k = Unescape(eq < 0 ? pair : pair.Substring(0, eq));
                    var v = eq < 0 ? "" : Unescape(pair.Substring(eq + 1));
                    query.TryAdd(k, v);
                }
            }
            var conn = headers.TryGetValue("Connection", out var c) ? c : "";
            bool keepAlive = version == "HTTP/1.1"
                ? !conn.Contains("close", StringComparison.OrdinalIgnoreCase)
                : conn.Contains("keep-alive", StringComparison.OrdinalIgnoreCase);
            return new VrHttpRequest { Method = first[0], Path = path, Query = query, Headers = headers, KeepAlive = keepAlive };
        }

        private static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
            catch { return s; }
        }

        /// <summary>The status line and headers. <paramref name="contentLength"/> null = no length: the answer is
        /// delimited by closing the connection, so the caller must close after the body.</summary>
        public Task WriteHeadAsync(int status, IEnumerable<KeyValuePair<string, string>> headers, long? contentLength,
                                   bool keepAlive, CancellationToken ct)
        {
            var sb = new StringBuilder(256);
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
            foreach (var h in headers)
            {
                if (h.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0) continue;   // never split a header
                sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            }
            if (contentLength.HasValue) sb.Append("Content-Length: ").Append(contentLength.Value).Append("\r\n");
            sb.Append("Connection: ").Append(keepAlive && contentLength.HasValue ? "keep-alive" : "close").Append("\r\n\r\n");
            var bytes = Encoding.ASCII.GetBytes(sb.ToString());
            return _stream.WriteAsync(bytes, 0, bytes.Length, ct);
        }

        public static string Reason(int status) => status switch
        {
            200 => "OK", 204 => "No Content", 206 => "Partial Content",
            400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
            405 => "Method Not Allowed", 408 => "Request Timeout", 413 => "Payload Too Large",
            416 => "Range Not Satisfiable", 431 => "Request Header Fields Too Large",
            500 => "Internal Server Error", 502 => "Bad Gateway", 503 => "Service Unavailable",
            504 => "Gateway Timeout", 505 => "HTTP Version Not Supported",
            _ => "Status",
        };
    }
}
