using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ConditioningControlPanel.Services.Tc;

/// <summary>
/// The pure half of the one-time import of a Terms &amp; Conditioning save from the old WPF app (7.4.7) into this app
/// (handoff-1216/safety-749/SAVE-IMPORT-PLAN.md). WPF ran the page at <c>https://ccp.game</c> in its own profile
/// <c>browser_data_tc</c>; this head runs it on a loopback origin in another folder, so the page's localStorage (its save)
/// stayed behind. The head reads the old origin's keys from a COPY of that storage, keeps the T&amp;C ones here
/// (<see cref="Filter"/>), and seeds them into the new origin with a document-start script (<see cref="SeedScript"/>) that
/// only ever writes a key nobody wrote yet. No I/O here except the storage copy and the small state file.
/// </summary>
internal static class TcLegacySave
{
    /// <summary>The page's save key and size cap (Assets/web/fuzz/sim/save.js SAVE_KEY, parse).</summary>
    public const string SaveKey = "fuzz.save.v2";
    public const int MaxSaveChars = 400_000;
    public const int SaveVersion = 2;

    /// <summary>The page's own backup key for a save it replaced (Assets/web/fuzz/main.js acceptCarried).</summary>
    public const string BackupKey = SaveKey + ".bak";
    // The game overwrites .bak on a normal import, so the 7.4.9 backup needs its own slot.
    public const string ReplacedKey = SaveKey + ".avalonia749";

    /// <summary>Where a parked 7.4.7 save sits beside a 7.4.9 save: no page code reads this key.</summary>
    public const string ParkKey = SaveKey + ".wpf747";

    /// <summary>Set once by the seed on the new origin, whatever it did; it stops every later seed, "Forget everything"
    /// included (that removes only <see cref="SaveKey"/>).</summary>
    public const string MarkerKey = "ccp.import.747";
    public const string MarkSeeded = "seeded", MarkParked = "parked", MarkReplaced = "replaced";

    /// <summary>The key families the page writes (fuzz.save.v2, its .once flags, fuzz.tips.v1, fuzz.expo.visit.2,
    /// expo.camera.v1, tc.meta-count.v1.*): every key with one of these prefixes comes across.</summary>
    public static readonly IReadOnlyList<string> Prefixes = new[] { "fuzz.", "expo.", "tc." };

    /// <summary>Any one value other than the save, and all values together, in characters. Over = that key stays behind.</summary>
    public const int MaxValueChars = MaxSaveChars;
    public const int MaxTotalChars = 2_000_000;

    public const string OldProfileFolder = "browser_data_tc";
    public const string HostFileName = "tc-747-save.json";
    public const string StateFileName = "tc-import-747.state";

    /// <summary>What happens when the player has a save on BOTH apps. Owner decision A (SAVE-IMPORT-PLAN.md) is open,
    /// so the safe rule is the default: the 7.4.9 save stays and the old one is parked beside it.</summary>
    public enum BothSaves { Park, PreferFurther }
    public const BothSaves BothSavesRule = BothSaves.Park;

    public enum Verdict { Nothing, Seed, Park, Replace }

    /// <summary>The old origin's keys as the import page read them, kept only when the save is one the page would load
    /// (<see cref="AcceptsSave"/>). Null = nothing to import.</summary>
    public static IReadOnlyDictionary<string, string>? Filter(IEnumerable<KeyValuePair<string, string?>>? map)
    {
        if (map == null) return null;
        var kept = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in map)
            if (key != null && value != null && Prefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)))
                kept[key] = value;
        if (!kept.TryGetValue(SaveKey, out var save) || !AcceptsSave(save)) return null;
        // The marker and the keys the seed writes itself never come across from the old origin.
        kept.Remove(MarkerKey); kept.Remove(ParkKey); kept.Remove(BackupKey); kept.Remove(ReplacedKey);
        var total = save.Length;
        var result = new Dictionary<string, string>(StringComparer.Ordinal) { [SaveKey] = save };
        foreach (var (key, value) in kept)
        {
            if (key == SaveKey || value.Length > MaxValueChars || total + value.Length > MaxTotalChars) continue;
            total += value.Length;
            result[key] = value;
        }
        return result;
    }

    /// <summary>The import page's answer (a JSON object of string values) through <see cref="Filter"/>. Null on anything else.</summary>
    public static IReadOnlyDictionary<string, string>? FilterJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var pairs = new List<KeyValuePair<string, string?>>();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String) continue;
                // A value holding a lone surrogate cannot be read as a .NET string here: that one key stays behind.
                try { pairs.Add(new(p.Name, p.Value.GetString())); }
                catch (InvalidOperationException) { }
            }
            return Filter(pairs);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>sim/save.js parse: a string of at most 400,000 characters that JSON.parse reads as an object with
    /// <c>v === 2</c>. System.Text.Json is as strict as JSON.parse (no comments, no trailing commas); a duplicate key
    /// counts its last value, as JSON.parse does. Anything it refuses that JSON.parse would take (a very deep save) is
    /// refused here too, which leaves both saves alone.</summary>
    public static bool AcceptsSave(string? raw) => ParseSave(raw) is { } root && root.Version == SaveVersion;

    /// <summary>How far a save got: finished runs (sim/save.js parseLife, <c>Math.floor(num(life.runs))</c>) and the
    /// milliseconds played in the current run (parseRun, <c>num(run.clock)</c>; economy.js tick only ever adds a step of
    /// 0 to 1000 ms to it, and it starts at 0 with each run). num() takes a finite number clamped to 0..2^53-1, else 0;
    /// a missing or non-object <c>life</c> or <c>run</c> gives 0. A save the page would refuse has no progress.</summary>
    public readonly record struct SaveProgress(double Runs, double Clock)
    {
        /// <summary>Strictly further: more finished runs, or as many and a longer current run. Equal is not further.</summary>
        public bool IsFurtherThan(SaveProgress other) => Runs > other.Runs || (Runs == other.Runs && Clock > other.Clock);
    }

    public static SaveProgress Progress(string? raw)
        => ParseSave(raw) is { Version: SaveVersion } root ? new SaveProgress(root.Runs, root.Clock) : default;

    /// <summary>JavaScript's Number.MAX_SAFE_INTEGER, the top of sim/save.js num().</summary>
    private const double MaxSafeInteger = 9007199254740991d;

    private readonly record struct SaveHead(double Version, double Runs, double Clock);

    private static SaveHead? ParseSave(string? raw)
    {
        if (raw == null || raw.Length > MaxSaveChars || raw.Length == 0 || raw[0] == '\uFEFF') return null;
        try
        {
            using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 256 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            double v = double.NaN, runs = 0, clock = 0;
            // A duplicate key counts its last value, as JSON.parse does: each life or run starts again from 0.
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name == "v") v = Number(p.Value) ?? double.NaN;
                else if (p.Name == "life") runs = Math.Floor(Field(p.Value, "runs"));
                else if (p.Name == "run") clock = Field(p.Value, "clock");
            }
            return new SaveHead(v, runs, clock);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>sim/save.js num(src[name]) on an object; 0 when it is not one (an array has no such field either).</summary>
    private static double Field(JsonElement o, string name)
    {
        var value = 0d;
        if (o.ValueKind != JsonValueKind.Object) return value;
        foreach (var q in o.EnumerateObject())
            if (q.Name == name) value = Number(q.Value) is { } n ? Math.Min(MaxSafeInteger, Math.Max(0, n)) : 0;
        return value;
    }

    private static double? Number(JsonElement e)
        => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>The seed's rule as a model (<see cref="SeedScript"/> carries the same branches into the page, where the new
    /// origin's save is known). <paramref name="newSave"/> is the new origin's <c>fuzz.save.v2</c>, null when it has none.
    /// Under <see cref="BothSaves.PreferFurther"/> the old save replaces the new one only when it is strictly further
    /// (<see cref="SaveProgress.IsFurtherThan"/>); a new save the page would refuse counts as no progress, and an old save
    /// with no progress (no finished run, clock 0) therefore never replaces anything.</summary>
    public static Verdict Decide(IReadOnlyDictionary<string, string>? old, string? newSave, BothSaves rule = BothSavesRule)
    {
        if (old == null || !old.TryGetValue(SaveKey, out var save) || !AcceptsSave(save)) return Verdict.Nothing;
        if (newSave == null) return Verdict.Seed;
        if (rule == BothSaves.PreferFurther && Progress(save).IsFurtherThan(Progress(newSave))) return Verdict.Replace;
        return Verdict.Park;
    }

    /// <summary>The document-start script for the T&amp;C window. It runs in the top frame of <paramref name="origin"/> only,
    /// does nothing once <see cref="MarkerKey"/> is set, writes no key that already exists (except, under
    /// <see cref="BothSaves.PreferFurther"/>, the save it backs up first), sets the marker and swallows every error.
    /// Every key and value is an ASCII-only JavaScript string literal (<see cref="JsString"/>).</summary>
    public static string SeedScript(IReadOnlyDictionary<string, string> old, string origin, BothSaves rule = BothSavesRule)
    {
        if (!old.TryGetValue(SaveKey, out var save)) throw new ArgumentException("no save to seed", nameof(old));
        var data = new StringBuilder("[");
        foreach (var (key, value) in old.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (data.Length > 1) data.Append(',');
            data.Append('[').Append(JsString(key)).Append(',').Append(JsString(value)).Append(']');
        }
        data.Append(']');
        return "(function(){try{"
            + "if(window.top!==window||location.origin!==" + JsString(origin) + ")return;"
            + "var s=window.localStorage,M=" + JsString(MarkerKey) + ",S=" + JsString(SaveKey) + ";"
            + "if(s.getItem(M)!==null){window.__ccp747='found';return;}"
            // The save is carried once, in D; O points at it.
            + "var D=" + data + ",O=null,R=" + JsString(rule == BothSaves.PreferFurther ? "further" : "park")
            + ",c=s.getItem(S),i,m;"
            + "for(i=0;i<D.length;i++)if(D[i][0]===S)O=D[i][1];"
            + "function put(){for(i=0;i<D.length;i++)if(s.getItem(D[i][0])===null)s.setItem(D[i][0],D[i][1]);}"
            // Progress, as SaveProgress reads it: sim/save.js parse (a string of at most 400,000 characters, v === 2),
            // parseLife Math.floor(num(life.runs)) and parseRun num(run.clock); a refused save is [0,0].
            + "function num(v){return typeof v==='number'&&isFinite(v)?Math.min(" + MaxSafeInteger.ToString("R", CultureInfo.InvariantCulture) + ",Math.max(0,v)):0;}"
            + "function prog(t){try{if(typeof t!=='string'||t.length>" + MaxSaveChars.ToString(CultureInfo.InvariantCulture) + ")return[0,0];"
            + "var o=JSON.parse(t);if(!o||typeof o!=='object'||o.v!==" + SaveVersion.ToString(CultureInfo.InvariantCulture) + ")return[0,0];"
            + "var l=o.life,r=o.run;return[l&&typeof l==='object'?Math.floor(num(l.runs)):0,r&&typeof r==='object'?num(r.clock):0];}catch(e){return[0,0];}}"
            + "function further(a,b){return a[0]>b[0]||(a[0]===b[0]&&a[1]>b[1]);}"
            + "if(c===null){put();m=" + JsString(MarkSeeded) + ";}"
            + "else if(R==='further'&&further(prog(O),prog(c))){var b=" + JsString(ReplacedKey) + ";if(s.getItem(b)===null)s.setItem(b,c);s.setItem(S,O);put();m=" + JsString(MarkReplaced) + ";}"
            + "else{if(s.getItem(" + JsString(ParkKey) + ")===null)s.setItem(" + JsString(ParkKey) + ",O);m=" + JsString(MarkParked) + ";}"
            + "s.setItem(M,m);window.__ccp747='set';"
            + "}catch(e){}})();";
    }

    /// <summary>What the T&amp;C window asks the page once it loaded: the marker, or an empty string.</summary>
    public const string MarkerProbeScript = "(function(){try{return window.__ccp747==='found'?(window.localStorage.getItem(\"" + MarkerKey + "\")||''):'';}catch(e){return '';}})()";

    /// <summary>The probe's answer (a JSON string from WebView2, or the bare text on other adapters): the marker when it is
    /// one the seed writes, else null.</summary>
    public static string? ReadMarker(string? answer)
    {
        var t = (answer ?? "").Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
        {
            try { using var doc = JsonDocument.Parse(t); t = doc.RootElement.GetString() ?? ""; }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }
        return t is MarkSeeded or MarkParked or MarkReplaced ? t : null;
    }

    /// <summary>A double-quoted JavaScript string literal of pure ASCII: a double quote or backslash gets a backslash, and
    /// every character outside printable ASCII, every single quote, angle bracket, ampersand, slash and backtick, is a
    /// <c>\uXXXX</c> escape. A closing script tag,
    /// U+2028/U+2029 and lone surrogates therefore survive exactly and cannot end the literal or the script.</summary>
    public static string JsString(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var ch in value)
        {
            if (ch >= 0x20 && ch < 0x7F && ch is not ('"' or '\\' or '<' or '>' or '&' or '\'' or '/' or '`'))
                sb.Append(ch);
            else if (ch is '"' or '\\')
                sb.Append('\\').Append(ch);   // the save is JSON: its many quotes stay two characters, not six
            else
                sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
        }
        return sb.Append('"').ToString();
    }

    /// <summary>The old app's T&amp;C storage folder. WPF kept its profiles under its user data folder; a CCP_USERDATA_DIR
    /// sandbox kept them under the sandbox (App.UserDataPath honours the same variable), so a sandbox reads only there.</summary>
    public static string OldStorageFolder(string userData, string wpfUserData, bool sandboxed)
        => Path.Combine(sandboxed ? userData : wpfUserData, OldProfileFolder, "EBWebView", "Default", "Local Storage");

    // ----- the host file: the filtered keys, written by the reader, read by the T&C window -----

    public static string ToHostJson(IReadOnlyDictionary<string, string> keys)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var (k, v) in keys.OrderBy(p => p.Key, StringComparer.Ordinal)) w.WriteString(k, v);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The host file back, through <see cref="Filter"/> again. Null when it is missing its save or unreadable.</summary>
    public static IReadOnlyDictionary<string, string>? FromHostJson(string? json) => FilterJson(json);

    // ----- the state file -----

    public enum Stage { Pending, Read, Done, None }
    public readonly record struct State(Stage Stage, int Tries);
    public const int MaxTries = 3;

    /// <summary>pending (with its failed tries) until a read wrote the host file; read until the page confirmed the
    /// marker; done after; none when there is nothing to import or three starts failed. A missing or empty file is a
    /// first try (a write that failed on a full disk leaves 0 bytes); any other text is none, which touches nothing.</summary>
    public static State ParseState(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return new(Stage.Pending, 0);
        var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts[0] switch
        {
            "pending" when parts.Length == 1 => new(Stage.Pending, 0),
            "pending" when parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < MaxTries
                => new(Stage.Pending, n),
            "read" => new(Stage.Read, 0),
            "done" => new(Stage.Done, 0),
            _ => new(Stage.None, 0),
        };
    }

    public static string FormatState(State s) => s.Stage switch
    {
        Stage.Pending => "pending " + s.Tries.ToString(CultureInfo.InvariantCulture),
        Stage.Read => "read",
        Stage.Done => "done",
        _ => "none",
    };

    /// <summary>A read that failed (timeout, error, no engine): one more try at the next start, none after the third.</summary>
    public static State AfterFailure(State s) => s.Tries + 1 >= MaxTries ? new(Stage.None, 0) : new(Stage.Pending, s.Tries + 1);

    /// <summary>The reader runs only while pending, or when a read state lost its host file.</summary>
    public static bool ShouldRead(State s, bool hostFileExists) => s.Stage == Stage.Pending || (s.Stage == Stage.Read && !hostFileExists);

    /// <summary>The T&amp;C window installs the seed while the host file exists and the page has not confirmed it.</summary>
    public static bool ShouldSeed(State s, bool hostFileExists) => hostFileExists && s.Stage == Stage.Read;

    // ----- copy first -----

    /// <summary>Copies the old storage folder (its leveldb files) into <paramref name="target"/>, skipping every <c>LOCK</c>
    /// file. Each source file is opened for reading only and shared for read, write and delete, so the old folder is never
    /// locked, written or deleted. Returns the bytes copied, or -1 when the folder holds more than
    /// <paramref name="maxBytes"/> (nothing is copied then).</summary>
    public static long CopyStorage(string source, string target, long maxBytes = 64L * 1024 * 1024)
    {
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "LOCK", StringComparison.OrdinalIgnoreCase)).ToList();
        long total = 0;
        foreach (var f in files) total += new FileInfo(f).Length;
        if (total > maxBytes) return -1;
        long copied = 0;
        foreach (var f in files)
        {
            var to = Path.Combine(target, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var from = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var into = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            from.CopyTo(into);
            copied += into.Length;
        }
        return copied;
    }
}
