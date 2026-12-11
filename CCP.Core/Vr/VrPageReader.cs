// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using CCP.Core.Vr;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>
    /// Reads a HypnoTube video page that is OPEN in the in-app browser (owner rule, 2026-12-10: the real
    /// page, visible and muted, a normal page view): the script below runs in that page, finds the
    /// player's <c>&lt;source&gt;</c> addresses the way the kit's <c>readPage</c> does (serve-cut.mjs: the
    /// largest mp4 source of the plyr player, the poster attribute or og:image, og:title, the page's
    /// ISO duration), pauses and mutes the page's own player so HypnoTube serves the file once, and
    /// answers one JSON object. <see cref="Parse"/> turns that answer into the bridge's
    /// <see cref="VrVideoInfo"/>; <see cref="WaitAsync"/> polls it until the page has a source.
    /// </summary>
    public static class VrPageReader
    {
        /// <summary>How long a page gets to show its player before the resolve answers null.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(25);
        public static readonly TimeSpan DefaultGap = TimeSpan.FromMilliseconds(400);
        /// <summary>After the source shows, how long the read waits for the size (video metadata).</summary>
        public static readonly TimeSpan SizeGrace = TimeSpan.FromSeconds(3);

        /// <summary>The page address the kit opens for an id (serve-cut htTarget: the site reads the id
        /// and ignores the slug, while /video/&lt;id&gt;.html is a 404).</summary>
        public static string PageUrlFor(string id) => $"https://hypnotube.com/video/video-{id}.html";

        /// <summary>
        /// Runs in the open page. Returns null until the player has a source; then pauses the player
        /// (and keeps a page autoplay from restarting it for ten seconds, so the file is served once),
        /// and answers { href, sources:[{src,size}], title, poster, w, h, d, iso }. Reads only.
        /// </summary>
        public const string Script = @"(() => {
  const v = document.querySelector('video#plyr_player') || document.querySelector('video');
  if (!v) return null;
  const sources = [];
  for (const s of v.querySelectorAll('source')) {
    const src = s.src || s.getAttribute('src') || '';
    const type = s.getAttribute('type') || '';
    if (!src || (type && !/mp4/i.test(type))) continue;
    const size = parseInt(s.getAttribute('sizes') || s.getAttribute('size') || s.getAttribute('label') || '0', 10) || 0;
    sources.push({ src: src, size: size });
  }
  if (!sources.length && v.currentSrc) sources.push({ src: v.currentSrc, size: 0 });
  if (!sources.length) return null;
  try {
    v.muted = true;
    v.pause();
    if (!v.__ccpVrHold) {
      v.__ccpVrHold = Date.now();
      v.addEventListener('play', () => { if (Date.now() - v.__ccpVrHold < 10000) { try { v.pause(); } catch (e) {} } });
    }
  } catch (e) {}
  const meta = (n) => { const m = document.querySelector('meta[property=""' + n + '""],meta[name=""' + n + '""]'); return m ? m.getAttribute('content') : null; };
  let iso = null;
  for (const s of document.querySelectorAll('script[type=""application/ld+json""]')) {
    const m = /""duration""\s*:\s*""([^""]+)""/.exec(s.textContent || '');
    if (m) { iso = m[1]; break; }
  }
  return {
    href: location.href,
    sources: sources,
    title: meta('og:title') || document.title || null,
    poster: v.getAttribute('poster') || meta('og:image'),
    w: v.videoWidth || 0,
    h: v.videoHeight || 0,
    d: isFinite(v.duration) ? v.duration : null,
    iso: iso
  };
})()";

        /// <summary>
        /// The same read for an engine whose script call does not hand back JSON for an object (WebKitGTK answers the
        /// raw value): the answer is stringified in the page, so WebView2 answers a JSON string literal and WebKitGTK the
        /// text itself; <see cref="UnwrapAnswer"/> turns either into the object text <see cref="Parse"/> reads.
        /// </summary>
        public static readonly string StringifiedScript = "JSON.stringify(" + Script + ")";

        /// <summary>The answer of <see cref="StringifiedScript"/> on either engine as the object's JSON text, or null.</summary>
        public static string? UnwrapAnswer(string? answer)
        {
            if (string.IsNullOrWhiteSpace(answer)) return null;
            var t = answer!.Trim();
            if (t.Length > 0 && t[0] == '"')
            {
                try { t = JToken.Parse(t).Type == JTokenType.String ? (string?)JToken.Parse(t) ?? "" : t; }
                catch (JsonException) { return null; }
            }
            t = t.Trim();
            return t.Length == 0 || t == "null" || t == "undefined" ? null : t;
        }

        /// <summary>
        /// The script's answer (ExecuteScriptAsync's JSON) as the bridge's video info, or null when the
        /// page has no usable source yet, the page is another video, or a source is not an https address
        /// on hypnotube.com or one of its subdomains. The largest source wins (the kit's pick).
        /// </summary>
        public static VrVideoInfo? Parse(string? json, string id)
        {
            if (string.IsNullOrWhiteSpace(json) || json == "null" || !VrIntent.IsTrackId(id)) return null;
            JObject? o;
            try { o = JToken.Parse(json!) as JObject; }
            catch (JsonException) { return null; }
            if (o == null) return null;

            // The page must be the one asked for: a read that lands on the previous page is "not yet".
            var href = o["href"]?.Type == JTokenType.String ? (string?)o["href"] : null;
            if (Helpers.HtUrlHelper.TryExtractHtVideoId(href) != id) return null;

            Uri? best = null;
            var bestSize = -1;
            if (o["sources"] is JArray arr)
            {
                foreach (var s in arr)
                {
                    if (s is not JObject so) continue;
                    var url = HypnoTubeUri(so["src"]?.Type == JTokenType.String ? (string?)so["src"] : null);
                    if (url == null) continue;
                    var size = so["size"]?.Type == JTokenType.Integer ? so["size"]!.Value<int>() : 0;
                    if (size > bestSize) { best = url; bestSize = size; }
                }
            }
            if (best == null) return null;

            var title = CleanText(o["title"]?.Type == JTokenType.String ? (string?)o["title"] : null);
            var poster = HypnoTubeUri(o["poster"]?.Type == JTokenType.String ? (string?)o["poster"] : null);
            var w = ReadInt(o["w"]);
            var h = ReadInt(o["h"]);
            var d = o["d"]?.Type is JTokenType.Float or JTokenType.Integer ? o["d"]!.Value<double>() : 0;
            if (!(d > 0) || double.IsInfinity(d)) d = IsoSeconds(o["iso"]?.Type == JTokenType.String ? (string?)o["iso"] : null);
            var label = bestSize > 0 ? bestSize.ToString(CultureInfo.InvariantCulture) : (h > 0 ? h.ToString(CultureInfo.InvariantCulture) : "");
            return new VrVideoInfo(id, title ?? "", Math.Round(d, 3), w, h, label, best, poster)
            {
                PageUrl = HypnoTubeUri(href),
            };
        }

        /// <summary>True once a read also carries the size (the video's metadata has loaded).</summary>
        public static bool HasSize(VrVideoInfo info) => info.Width > 0 && info.Height > 0;

        /// <summary>
        /// Polls <paramref name="read"/> (one script run in the open page) until it parses, then waits up
        /// to <see cref="SizeGrace"/> more for the size; null after <paramref name="timeout"/>.
        /// </summary>
        public static async Task<VrVideoInfo?> WaitAsync(Func<CancellationToken, Task<string?>> read, string id,
            TimeSpan timeout, TimeSpan gap, CancellationToken ct, Func<DateTime>? now = null)
        {
            now ??= () => DateTime.UtcNow;
            var until = now() + timeout;
            DateTime? sizeUntil = null;
            VrVideoInfo? got = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                string? json = null;
                try { json = await read(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { json = null; }
                var info = Parse(json, id);
                if (info != null)
                {
                    got = info;
                    if (HasSize(info)) return info;
                    sizeUntil ??= now() + SizeGrace;
                    if (now() >= sizeUntil) return got;
                }
                if (now() >= until) return got;
                await Task.Delay(gap, ct).ConfigureAwait(false);
            }
        }

        /// <summary>An https address on hypnotube.com or a subdomain, no user info, default port; else null.</summary>
        public static Uri? HypnoTubeUri(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort) return null;
            var host = u.IdnHost.ToLowerInvariant().TrimEnd('.');
            return host == "hypnotube.com" || host.EndsWith(".hypnotube.com", StringComparison.Ordinal) ? u : null;
        }

        /// <summary>An ISO 8601 duration (PT1H2M3S) in seconds, 0 when unreadable.</summary>
        public static double IsoSeconds(string? iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return 0;
            try { return XmlConvert.ToTimeSpan(iso.Trim()).TotalSeconds; }
            catch (FormatException) { return 0; }
            catch (OverflowException) { return 0; }
        }

        private static int ReadInt(JToken? t) =>
            t?.Type == JTokenType.Integer ? Math.Max(0, t.Value<int>())
            : t?.Type == JTokenType.Float ? Math.Max(0, (int)t.Value<double>())
            : 0;

        private static string? CleanText(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var chars = new System.Text.StringBuilder(s.Length);
            foreach (var c in s) if (!char.IsControl(c)) chars.Append(c);
            var t = chars.ToString().Trim();
            if (t.Length > 200) t = t.Substring(0, 200).TrimEnd();
            return t.Length == 0 ? null : t;
        }
    }
}
