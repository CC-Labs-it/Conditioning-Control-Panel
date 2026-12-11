using System.IO;
using System.Text.Json;

namespace CCP.Core.Vr
{
    /// <summary>
    /// The own-library part of serve-dtrh's /__media/manifest.json, built from the app's own files: browser-decodable
    /// formats only, 50 MB / 500 MB caps, at most 5000 entries with a ratio-keeping sample. Every file is addressed by
    /// an opaque id (<c>/__media/own/&lt;id&gt;.&lt;ext&gt;</c>); no path or file name is ever in the answer. The
    /// extension stays on the address because the page reads the kind (gif or still) from it.
    /// </summary>
    internal sealed class VrOwnLibrary
    {
        public sealed record Entry(string FullPath, string Ext, VrOwnKind Kind);

        public IReadOnlyDictionary<string, Entry> Files { get; }
        public byte[] ManifestJson { get; }

        private VrOwnLibrary(IReadOnlyDictionary<string, Entry> files, byte[] json)
        {
            Files = files;
            ManifestJson = json;
        }

        public static VrOwnLibrary Build(IReadOnlyList<VrOwnFile>? files, VrMediaSettings? settings, byte[] idKey,
                                         Func<string, long>? lengthOf = null)
        {
            lengthOf ??= LengthOnDisk;
            var images = new List<(string Id, Entry E)>();
            var videos = new List<(string Id, Entry E)>();
            var byId = new Dictionary<string, Entry>(StringComparer.Ordinal);
            int skipped = 0;
            foreach (var f in files ?? Array.Empty<VrOwnFile>())
            {
                if (f == null || string.IsNullOrEmpty(f.FullPath)) continue;
                var ext = VrBridgeRules.OwnExtension(f.FullPath, f.Kind);
                if (ext == null) { skipped++; continue; }
                long len = lengthOf(f.FullPath);
                long cap = f.Kind == VrOwnKind.Image ? VrBridgeRules.MaxImageBytes : VrBridgeRules.MaxVideoBytes;
                if (len <= 0 || len > cap) { skipped++; continue; }
                var id = VrBridgeRules.OwnId(idKey, f.FullPath);
                if (byId.ContainsKey(id)) continue;
                var e = new Entry(f.FullPath, ext, f.Kind);
                byId[id] = e;
                (f.Kind == VrOwnKind.Image ? images : videos).Add((id, e));
            }

            bool truncated = false;
            int total = images.Count + videos.Count;
            if (total > VrBridgeRules.MaxEntries)
            {
                int keepImg = (int)Math.Round((double)VrBridgeRules.MaxEntries * images.Count / total);
                Sample(images, keepImg);
                Sample(videos, VrBridgeRules.MaxEntries - keepImg);
                truncated = true;
                byId = new Dictionary<string, Entry>(StringComparer.Ordinal);
                foreach (var x in images) byId[x.Id] = x.E;
                foreach (var x in videos) byId[x.Id] = x.E;
            }

            return new VrOwnLibrary(byId, Write(images, videos, skipped, truncated, settings));
        }

        private static long LengthOnDisk(string path)
        {
            try { var fi = new FileInfo(path); return fi.Exists ? fi.Length : -1; }
            catch { return -1; }
        }

        private static void Sample(List<(string, Entry)> list, int keep)
        {
            keep = Math.Max(0, Math.Min(keep, list.Count));
            for (int i = 0; i < keep; i++)
            {
                int j = i + Random.Shared.Next(list.Count - i);
                (list[i], list[j]) = (list[j], list[i]);
            }
            list.RemoveRange(keep, list.Count - keep);
        }

        public static string NormaliseSource(string? s)
            => s == "online" || s == "mixed" || s == "local" ? s : "local";

        private static byte[] Write(List<(string Id, Entry E)> images, List<(string Id, Entry E)> videos, int skipped,
                                    bool truncated, VrMediaSettings? settings)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                WriteList(w, "images", images);
                WriteList(w, "videos", videos);
                w.WriteNumber("skipped", skipped);
                w.WriteBoolean("truncated", truncated);
                w.WriteStartObject("web");
                w.WriteNumber("local", images.Count + videos.Count);
                w.WriteNumber("scrolller", 0);
                w.WriteStartObject("scrolllerState");
                w.WriteBoolean("wanted", false);
                w.WriteString("reason", "the CCP bridge serves no Scrolller");
                w.WriteEndObject();
                w.WriteString("source", NormaliseSource(settings?.Source));
                w.WriteBoolean("consent", settings?.Consent == true);
                w.WriteBoolean("offline", settings?.Offline == true);
                w.WriteStartObject("own");
                WriteList(w, "images", images);
                WriteList(w, "videos", videos);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }
            return ms.ToArray();
        }

        private static void WriteList(Utf8JsonWriter w, string name, List<(string Id, Entry E)> list)
        {
            w.WriteStartArray(name);
            foreach (var (id, e) in list)
            {
                w.WriteStartObject();
                w.WriteString("name", id + "." + e.Ext);
                w.WriteString("url", "/__media/own/" + id + "." + e.Ext);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
    }
}
