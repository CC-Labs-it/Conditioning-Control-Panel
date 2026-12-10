// Writes the bought 3D companion's encrypted pack (Core Avatar3dPack) that the Avalonia head ships in Resources/avatar3d/.
//
//   dotnet run --project tools/avatar3d-pack -c Release -- [--source <root>] [--emotes <dir>] [--tube <dir>] [--room <dir>] [--out <dir>]
//
// --source (or env CCP_AVATAR3D_SOURCE) is a root holding emotes/, tube/ and room/; --emotes, --tube and --room name the
// three folders one by one instead (her tube clips, her 3D tube layers, her dressing room set: only what the room page may
// load is taken). --out defaults to <repo>/Assets/avatar3d_pack, which CCP.Avalonia.csproj ships and .gitignore keeps out
// of git. With no source at all it packs nothing and exits 0: a build without her stays a build without her.
// It prints file counts and sizes only, never a key.
using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Services.Companion;

static string RepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Version.props"))) dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}

var opts = new Dictionary<string, string>(StringComparer.Ordinal);
for (int i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
    {
        Console.Error.WriteLine($"avatar3d-pack: unexpected argument {args[i]}");
        return 2;
    }
    opts[args[i][2..]] = args[++i];
}

string? root = opts.GetValueOrDefault("source") ?? Environment.GetEnvironmentVariable("CCP_AVATAR3D_SOURCE");
string? Pick(string name)
{
    if (opts.TryGetValue(name, out var dir)) return dir;
    if (string.IsNullOrWhiteSpace(root)) return null;
    var under = Path.Combine(root, name);
    return Directory.Exists(under) ? under : null;
}

var emotes = Pick("emotes");
var tube = Pick("tube");
var room = Pick("room");
var output = opts.GetValueOrDefault("out") ?? Path.Combine(RepoRoot(), "Assets", "avatar3d_pack");

if (emotes == null && tube == null && room == null)
{
    Console.WriteLine("avatar3d-pack: no source given (--source, CCP_AVATAR3D_SOURCE, --emotes, --tube, --room): nothing packed.");
    return 0;
}

try
{
    var result = Avatar3dPack.Build(output, emotes, tube, room);
    var pack = Avatar3dPack.Open(output) ?? throw new InvalidDataException("the pack just written does not open");
    int Count(string prefix) { int n = 0; foreach (var p in pack.Paths) if (p.StartsWith(prefix, StringComparison.Ordinal)) n++; return n; }
    Console.WriteLine($"avatar3d-pack: {result.Files} files into {Path.GetFullPath(output)}");
    Console.WriteLine($"  clips {Count(Avatar3dPack.EmotesPrefix)}, tube layers {Count(Avatar3dPack.TubePrefix)}, dressing room {Count(Avatar3dPack.RoomPrefix)}");
    Console.WriteLine($"  plain {result.PlainBytes / 1048576.0:F1} MB, encrypted {result.PackBytes / 1048576.0:F1} MB");
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine($"avatar3d-pack: {ex.Message}");
    return 1;
}
