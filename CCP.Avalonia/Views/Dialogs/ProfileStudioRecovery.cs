using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs;

/// <summary>One unsent look per account beside its six saved slots. Only Studio reads this
/// copy, so signing back in can never publish it over a newer account revision.</summary>
internal static class ProfileStudioRecovery
{
    internal sealed record Snapshot(Guid Version, ProfileCosmetics Look);

    private static readonly object Gate = new();
    // A read-only disk must not block logout. Keep the look available in this process.
    private static readonly Dictionary<string, Snapshot> InMemory = new(StringComparer.Ordinal);

    private static string FileFor(string shelfFile) => Path.ChangeExtension(shelfFile, ".recovery.json");

    internal static void Store(string shelfFile, ProfileCosmetics look)
    {
        var file = FileFor(shelfFile);
        var snapshot = new Snapshot(Guid.NewGuid(), look.Clone());
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file + ".tmp", JsonConvert.SerializeObject(snapshot));
                File.Move(file + ".tmp", file, overwrite: true);
                InMemory.Remove(file);
            }
            catch (Exception ex)
            {
                InMemory[file] = snapshot;
                Log.Warning(ex, "Keeping pending Profile Studio look in memory for this session");
            }
        }
    }

    internal static Snapshot? Read(string shelfFile)
    {
        var file = FileFor(shelfFile);
        lock (Gate)
        {
            if (InMemory.TryGetValue(file, out var saved)) return saved with { Look = saved.Look.Clone() };
            if (!File.Exists(file)) return null;
            if (new FileInfo(file).Length > 256 * 1024) throw new InvalidDataException();
            var snapshot = JsonConvert.DeserializeObject<Snapshot>(File.ReadAllText(file));
            return snapshot?.Look != null && snapshot.Version != Guid.Empty ? snapshot : null;
        }
    }

    internal static void Remove(string shelfFile, Guid version)
    {
        lock (Gate)
        {
            // A conflict may have replaced this copy while the editor was open.
            if (Read(shelfFile)?.Version != version) return;
            var file = FileFor(shelfFile);
            File.Delete(file);
            File.Delete(file + ".tmp");
            InMemory.Remove(file);
        }
    }

    internal static void DeleteAccount(string shelfFile)
    {
        var file = FileFor(shelfFile);
        lock (Gate)
        {
            InMemory.Remove(file);
            foreach (var path in new[] { file, file + ".tmp", shelfFile, shelfFile + ".tmp" })
            {
                try { File.Delete(path); }
                catch (Exception ex) { Log.Warning(ex, "Could not remove local Profile Studio data for deleted account"); }
            }
        }
    }
}
