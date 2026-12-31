using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// One look's bake, without the web view (owner pick 2026-12-10, "local bake on close"). The bake page answers the
    /// host's <c>bake</c> with the clips it renders (<c>{type:"baking", w, h, fps, clips:[{name, frames}]}</c>, or
    /// <c>start: true</c> for her start look); this job picks the clips of her shipped set the page renders frame for
    /// frame alike (same name, size, fps and length as the shipped clip, so the tube's timing JSON stays true), asks for
    /// their frames in order, encodes each finished clip (<see cref="Avatar3dClipWriter"/>) and hands it to the look's
    /// encrypted pack (<see cref="Avatar3dLookCache.Writer"/>) as <c>emotes/&lt;clip&gt;.webp</c>, the shipped pack's
    /// path. Clips already in the pack (a bake cut and started again) are skipped; a clip the page renders otherwise
    /// than the shipped one is left out, so the tube plays the shipped clip for it.
    /// <para>Thread-agnostic and not thread-safe: the host calls it from one place at a time.</para>
    /// </summary>
    public sealed class Avatar3dLookBakeJob
    {
        /// <summary>The pack folder her tube clips live in (the shipped pack's <c>emotes/</c>).</summary>
        public const string ClipPrefix = Avatar3dPack.EmotesPrefix;

        /// <summary>Where her body stands in this look's clips (<see cref="TubePoke.Stand"/>), beside them in the pack.</summary>
        public const string StandFile = ClipPrefix + "stand.json";

        private readonly Avatar3dLookCache.Writer _writer;
        private readonly IReadOnlyDictionary<string, int> _shipped;
        private readonly List<(string Name, int Frames)> _todo = new();
        private int _clip, _frame, _w, _h, _fps;
        private Avatar3dClipWriter? _current;

        /// <param name="writer">The look's pack, started or resumed.</param>
        /// <param name="shippedDurationsMs">Her shipped clips by name, with their length in ms (clip_timing.json).</param>
        public Avatar3dLookBakeJob(Avatar3dLookCache.Writer writer, IReadOnlyDictionary<string, int> shippedDurationsMs)
        {
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            _shipped = shippedDurationsMs ?? throw new ArgumentNullException(nameof(shippedDurationsMs));
        }

        /// <summary>The shipped clip size and rate a page's clips must match.</summary>
        public const int Width = 384, Height = 618, Fps = 15;

        /// <summary>Clips this run renders (after resume and the shipped-set check).</summary>
        public IReadOnlyList<(string Name, int Frames)> Clips => _todo;

        /// <summary>Clips the page offered that are left to the shipped set (another length, not shipped, already in).</summary>
        public IReadOnlyList<string> Skipped { get; private set; } = Array.Empty<string>();

        /// <summary>Frames this run renders in all, and those done.</summary>
        public int FramesTotal { get; private set; }
        public int FramesDone { get; private set; }

        /// <summary>Frames of the clips an earlier run already wrote into this look's pack.</summary>
        public int FramesAlreadyIn { get; private set; }

        /// <summary>0..1 over the whole look: the clips already in count as done, so a resumed bake starts part way
        /// (preview bug 34). 1 when nothing is left.</summary>
        public double Progress => FramesTotal == 0 ? 1 : (double)(FramesAlreadyIn + FramesDone) / (FramesAlreadyIn + FramesTotal);

        /// <summary>True once every clip is in.</summary>
        public bool Done => _clip >= _todo.Count;

        /// <summary>The frame to ask for next, or null when done.</summary>
        public (string Clip, int Frame)? Next => Done ? null : (_todo[_clip].Name, _frame);

        /// <summary>
        /// Reads the page's <c>baking</c> answer. Her start look (<c>start: true</c>) has nothing to render: the job is
        /// done at once, and an empty finished pack then says "the shipped clips" for that look. Throws
        /// <see cref="InvalidDataException"/> on an answer of another shape.
        /// </summary>
        public void Start(JObject baking)
        {
            if ((bool?)baking["start"] == true) { Skipped = Array.Empty<string>(); return; }
            _w = (int?)baking["w"] ?? 0; _h = (int?)baking["h"] ?? 0; _fps = (int?)baking["fps"] ?? 0;
            if (_w != Width || _h != Height || _fps != Fps)
                throw new InvalidDataException($"the page bakes {_w}x{_h} at {_fps} fps, the tube plays {Width}x{Height} at {Fps}");
            if (TubePoke.Stand.Read(baking["stand"]) is { } stand && !_writer.Has(StandFile))
                _writer.Add(StandFile, System.Text.Encoding.UTF8.GetBytes(stand.ToJson()));
            var skipped = new List<string>();
            int alreadyIn = 0;
            foreach (var c in baking["clips"] as JArray ?? new JArray())
            {
                var name = (string?)c["name"];
                int frames = (int?)c["frames"] ?? 0;
                if (string.IsNullOrEmpty(name) || frames <= 0 || frames > 2000 || !IsClipName(name)) continue;
                if (!_shipped.TryGetValue(name, out int ms) || Avatar3dClipWriter.FrameDurations(frames, _fps).Sum() != ms)
                {
                    skipped.Add(name);
                    continue;
                }
                if (_writer.Has(ClipPrefix + name + ".webp"))
                {
                    skipped.Add(name);
                    alreadyIn += frames;
                    continue;
                }
                _todo.Add((name, frames));
            }
            Skipped = skipped;
            FramesAlreadyIn = alreadyIn;
            FramesTotal = _todo.Sum(c => c.Frames);
        }

        /// <summary>
        /// Takes the page's <c>frame</c> answer for <see cref="Next"/>: straight RGBA, deflated (zlib) or raw, base64. A
        /// clip's last frame encodes the clip and writes it into the pack. Returns false for a frame that is not the
        /// one asked for (it is dropped); throws <see cref="InvalidDataException"/> on bad bytes.
        /// </summary>
        public bool AddFrame(JObject frame)
        {
            if (Next is not { } want || (string?)frame["clip"] != want.Clip || (int?)frame["i"] != want.Frame) return false;
            if ((int?)frame["w"] != _w || (int?)frame["h"] != _h) throw new InvalidDataException("a frame of another size");
            var rgba = Decode((string?)frame["enc"], (string?)frame["data"], _w * _h * 4);
            _current ??= new Avatar3dClipWriter(_w, _h, _fps);
            _current.AddFrame(rgba);
            FramesDone++;
            if (++_frame < _todo[_clip].Frames) return true;
            _writer.Add(ClipPrefix + want.Clip + ".webp", _current.Build());
            _current = null;
            _frame = 0;
            _clip++;
            return true;
        }

        /// <summary>Marks the look's pack finished.</summary>
        public void Complete()
        {
            if (!Done) throw new InvalidOperationException("the bake has clips left");
            _writer.Complete();
        }

        /// <summary>A frame's bytes: base64, then zlib (<c>deflate</c>, as the browser's CompressionStream writes it) or
        /// <c>raw</c>; exactly <paramref name="length"/> bytes or it is refused.</summary>
        public static byte[] Decode(string? enc, string? data, int length)
        {
            if (string.IsNullOrEmpty(data)) throw new InvalidDataException("a frame without bytes");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(data); }
            catch (FormatException) { throw new InvalidDataException("a frame that is not base64"); }
            if (enc == "raw") return bytes.Length == length ? bytes : throw new InvalidDataException("a frame of the wrong length");
            if (enc != "deflate") throw new InvalidDataException("a frame in an unknown encoding");
            var plain = new byte[length];
            using var z = new ZLibStream(new MemoryStream(bytes), CompressionMode.Decompress);
            int read = 0, n;
            while (read < length && (n = z.Read(plain, read, length - read)) > 0) read += n;
            if (read != length || z.ReadByte() != -1) throw new InvalidDataException("a frame of the wrong length");
            return plain;
        }

        /// <summary>A clip name as her shipped set writes them (lowercase letters, digits, underscores).</summary>
        public static bool IsClipName(string name)
            => name.Length is >= 1 and <= 48 && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

        /// <summary>Her shipped clips by name with their length, from the shipped pack (<c>emotes/*.webp</c> and
        /// <c>emotes/clip_timing.json</c>). Empty when the pack carries no timing.</summary>
        public static IReadOnlyDictionary<string, int> ShippedClips(Avatar3dPack pack)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            const string timing = ClipPrefix + "clip_timing.json";
            if (!pack.Has(timing)) return result;
            JObject json;
            using (var s = pack.ReadToMemory(timing))
            using (var r = new StreamReader(s)) json = JObject.Parse(r.ReadToEnd());
            foreach (var path in pack.Paths)
            {
                if (!path.StartsWith(ClipPrefix, StringComparison.Ordinal) || !path.EndsWith(".webp", StringComparison.Ordinal)) continue;
                var name = path[ClipPrefix.Length..^5];
                if (IsClipName(name) && (int?)json[name]?["durationMs"] is int ms and > 0) result[name] = ms;
            }
            return result;
        }
    }
}
