using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;

namespace ConditioningControlPanel.Services.Haptics;

/// <summary>WPF LockdownDoseKeeper.cs:519-575, extracted from the old fin-views-tab-lockdown
/// lane. Recovery changes saved flags only, before the head starts any feature.</summary>
public static class LockdownDoseRecovery
{
    public static void RecoverIfNeeded()
    {
        // Never consume a recovery record into CoreSettings' unsaved fallback model.
        if (CoreSettings.Service is not { } settings) return;
        Recover(RecordPath, settings.Current, () => settings.TrySaveImmediate());
    }

    internal const string FileName = "lockdown-dose.json";
    private static string RecordPath => Path.Combine(CorePaths.UserData, FileName);
    internal static bool HasRecord => File.Exists(RecordPath);

    /// <summary>WPF WriteRecoveryFile. Call BEFORE switching the features on, and switch nothing on when it
    /// answers false: a feature is never borrowed without a record that gives it back after a kill.</summary>
    internal static bool Write(IEnumerable<string> flipped)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(CorePaths.UserData);
            tmp = RecordPath + ".tmp";
            var json = JsonConvert.SerializeObject(new RecoveryState { Flipped = new(flipped) });
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, RecordPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            if (tmp != null) try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            Serilog.Log.Warning(ex, "Lockdown dose: recovery record not written");
            return false;
        }
    }

    /// <summary>The live flags are the user's own again: drop the record once they reached disk. True when no
    /// record is left; false keeps it for the next launch.</summary>
    internal static bool Settle()
    {
        try
        {
            if (!File.Exists(RecordPath)) return true;
            if (CoreSettings.TrySaveImmediate())
            {
                File.Delete(RecordPath);
                return true;
            }
            Serilog.Log.Warning("Lockdown dose: settings save failed; recovery record kept");
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Lockdown dose: recovery record not settled"); }
        return false;
    }

    private sealed class RecoveryState
    {
        public List<string>? Flipped { get; set; }
    }

    /// <param name="save">True when the flags reached disk; SaveImmediate swallows failures, so the record is
    /// consumed only on a confirmed save (review 2026-11-06).</param>
    internal static void Recover(string path, AppSettings settings, Func<bool> save)
    {
        try
        {
            if (!File.Exists(path)) return;
            var state = JsonConvert.DeserializeObject<RecoveryState>(File.ReadAllText(path));
            if (state?.Flipped == null) return;
            ApplyFlipped(state.Flipped, settings);
            // Stricter than the old lane: keep the record if parsing or saving fails.
            if (!save())
            {
                Serilog.Log.Warning("Lockdown dose recovery: settings save failed; record kept for the next launch");
                return;
            }
            File.Delete(path);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Lockdown dose recovery failed"); }
    }

    // WPF LockdownDoseKeeper.cs at 2e5f0092e:558-567. Both heads share the borrowed-key mapping;
    // each keeps its own recovery-file and save/cleanup policy.
    internal static void ApplyFlipped(IEnumerable<string> keys, AppSettings settings)
    {
        foreach (var key in keys)
        {
            switch (key)
            {
                case "flash": settings.FlashEnabled = false; break;
                case "subliminal": settings.SubliminalEnabled = false; break;
                case "spiral": settings.SpiralEnabled = false; break;
                case "pinkfilter": settings.PinkFilterEnabled = false; break;
                case "bouncingtext": settings.BouncingTextEnabled = false; break;
                case "bubbles": settings.BubblesEnabled = false; break;
                case "video": settings.MandatoryVideosEnabled = false; break;
            }
        }
    }
}
