// THE SUBJECT FILE (init.subject), read by the annex terminal downstairs (shell.js "subject").
// WPF ArcademyHostService.cs:797, :1096-1173 (BuildSubject, SubjectSalt, SubjectWords, SubjectCredentials).
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    /// <summary>Tests only: the achievement ledger the file reads (WPF App.Achievements).</summary>
    internal static Func<AchievementProgress?> ArcademySubjectProgress = () => App.Achievements?.Progress;

    // WPF :1145-1153: deterministic theatre, not security; sixteen words, indexed by a nibble.
    private const string ArcademySubjectSalt = "ccp-annex-subject-2026";
    private static readonly string[] ArcademySubjectWords =
    {
        "paper", "drawer", "folder", "carbon", "staple", "filing", "copier", "binder",
        "archive", "cabinet", "printer", "lamp", "stamp", "memo", "index", "teal",
    };

    /// <summary>WPF BuildSubject (:1096): every number the annex prints, resolved here. Wrapped whole: a throw
    /// costs the file, never init.</summary>
    internal static object ArcademySubject(AppSettings? s)
    {
        try
        {
            var (code, password) = ArcademySubjectCredentials(s);
            var p = ArcademySubjectProgress();
            return new
            {
                code,
                password,
                date = s?.InstallDate,
                level = s?.PlayerLevel ?? 0,
                xp = p?.TotalXPEarned ?? 0,
                minutes = s?.TotalConditioningMinutes ?? 0,
                videoMinutes = p?.TotalVideoMinutes ?? 0,
                spiralMinutes = p?.TotalSpiralMinutes ?? 0,
                // WPF AchievementService.GetUnlockedCount() (no argument): the whole shelf.
                achievements = p?.UnlockedAchievements?.Count ?? 0,
                appStreak = s?.CurrentStreak ?? 0,
                appStreakBest = s?.HighestStreak ?? 0,
                sessionsStarted = p?.TotalSessionsStarted ?? 0,
                flashes = p?.TotalFlashImages ?? 0,
                bubbles = p?.TotalBubblesPopped ?? 0,
                lockCards = p?.TotalLockCardsCompleted ?? 0,
                keywordTriggers = p?.KeywordTriggersFired ?? 0,
            };
        }
        catch (Exception ex)
        {
            Log.Debug("[Arcademy] subject file unavailable: {E}", ex.Message);
            return new { };
        }
    }

    /// <summary>WPF SubjectCredentials (:1161): XXXX-XXXX-XXXX and word-word-NN from one HMAC of the unified id,
    /// or of "offline:&lt;install date&gt;:&lt;offline name&gt;" for an install that never signed in.</summary>
    internal static (string Code, string Password) ArcademySubjectCredentials(AppSettings? s)
    {
        var identity = s?.UnifiedId;
        if (string.IsNullOrWhiteSpace(identity))
            identity = "offline:" + (s?.InstallDate ?? "") + ":" + (s?.OfflineUsername ?? "");
        using var mac = new HMACSHA256(Encoding.UTF8.GetBytes(ArcademySubjectSalt));
        var h = mac.ComputeHash(Encoding.UTF8.GetBytes(identity));
        var hex = Convert.ToHexString(h, 0, 6);
        var code = hex.Substring(0, 4) + "-" + hex.Substring(4, 4) + "-" + hex.Substring(8, 4);
        var password = ArcademySubjectWords[h[6] & 0x0F] + "-" + ArcademySubjectWords[h[7] & 0x0F] + "-"
            + (h[8] % 100).ToString("00", CultureInfo.InvariantCulture);
        return (code, password);
    }
}
