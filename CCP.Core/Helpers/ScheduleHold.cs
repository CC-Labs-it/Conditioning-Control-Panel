using System;
using System.IO;
using System.Globalization;

namespace ConditioningControlPanel.Helpers;

// Outside settings so presets and account restores cannot overwrite a local panic.
internal static class ScheduleHold
{
    private static readonly object Gate = new();
    private static string Marker => Path.Combine(CorePaths.UserData, "scheduler-panic.until");
    internal static DateTime Read()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(Marker) && DateTime.TryParseExact(File.ReadAllText(Marker), "O",
                        CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end))
                    return end;
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Scheduler panic hold read failed"); }
            return default;
        }
    }

    internal static void Save(DateTime end)
    {
        lock (Gate)
        {
            try
            {
                if (end == default)
                {
                    if (File.Exists(Marker)) File.Delete(Marker);
                    return;
                }
                Directory.CreateDirectory(CorePaths.UserData);
                File.WriteAllText(Marker + ".tmp", end.ToString("O", CultureInfo.InvariantCulture));
                File.Move(Marker + ".tmp", Marker, true);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Scheduler panic hold write failed"); }
        }
    }
}
