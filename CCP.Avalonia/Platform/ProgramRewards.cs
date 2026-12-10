using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Program;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Program;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Program/ProgramRewardService.cs, ported whole: finishing a chapter files the reward
// session in Sessions, installs the reward phrases into the subliminal pool and toasts, once; every
// launch silently re-materialises what is banked. The rules are the same lines as WPF; only the real
// surfaces (AppProgramRewardSurfaces) reach this head's session rack, settings and toast host.

/// <summary>WPF ProgramRewardEntry: one possession the user owns, resolved for display.</summary>
public class ProgramRewardEntry
{
    public string RewardId { get; init; } = "";
    public string ProgramId { get; init; } = "";
    public string ProgramTitle { get; init; } = "";
    public string ChapterName { get; init; } = "";
    public string Description { get; init; } = "";
    public DateTime? GrantedAt { get; init; }
    public string? SessionName { get; init; }
    public IReadOnlyList<string> Phrases { get; init; } = Array.Empty<string>();
}

/// <summary>WPF ProgramRewardGrant: what one grant actually did.</summary>
public class ProgramRewardGrant
{
    public bool Materialised { get; set; }
    public string? SessionName { get; set; }
    public IReadOnlyList<string> Phrases { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> InstalledPhrases { get; set; } = Array.Empty<string>();
}

/// <summary>WPF IProgramRewardSurfaces: everything a reward grant is allowed to touch, behind one seam.</summary>
public interface IProgramRewardSurfaces
{
    bool SessionIsFiled(string sessionId);
    void FileSession(Session session);
    bool PhraseIsInstalled(string phrase);
    void InstallPhrases(IReadOnlyList<string> phrases, bool enableExisting);
    void Celebrate(string message);
}

/// <summary>WPF ProgramRewardService (App.ProgramRewards, App.xaml.cs:3044).</summary>
public class ProgramRewardService : IDisposable
{
    private readonly ProgramService? _programs;
    private readonly IProgramRewardSurfaces _surfaces;
    private bool _disposed;

    /// <summary>Prefix on every filed reward session's id.</summary>
    public const string SessionIdPrefix = "program_reward_";

    public ProgramRewardService(ProgramService? programs = null, IProgramRewardSurfaces? surfaces = null)
    {
        _programs = programs ?? App.Programs;
        _surfaces = surfaces ?? new AppProgramRewardSurfaces();

        if (_programs == null) return;

        _programs.ChapterCompleted += OnChapterCompleted;

        // WPF :117-122: catch up on everything already banked, silently.
        try { MaterialiseBanked(); }
        catch (Exception ex) { Log.Warning(ex, "Program reward catch-up failed"); }
    }

    public IReadOnlyList<ProgramRewardEntry> GetBankedRewards() =>
        GetBankedRewards(_programs?.State, id => _programs?.GetProgram(id));

    public static IReadOnlyList<ProgramRewardEntry> GetBankedRewards(
        ProgramState? state, Func<string, ProgramDefinition?> lookup)
    {
        var entries = new List<ProgramRewardEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var enrollment in Enrollments(state))
        {
            var program = lookup(enrollment.ProgramId);
            if (program == null) continue;

            foreach (var rewardId in enrollment.BankedRewards)
            {
                if (string.IsNullOrWhiteSpace(rewardId)) continue;
                if (!seen.Add(rewardId)) continue;

                var chapter = FindChapter(program, rewardId);
                if (chapter == null) continue;

                entries.Add(new ProgramRewardEntry
                {
                    RewardId = rewardId,
                    ProgramId = program.Id,
                    ProgramTitle = program.Title,
                    ChapterName = chapter.Name,
                    Description = chapter.RewardDescription ?? "",
                    GrantedAt = enrollment.RewardGrantedAt.TryGetValue(rewardId, out var at) ? at : null,
                    SessionName = chapter.RewardSavesFinalSession
                        ? BankedSessionName(program, FinalDay(chapter))
                        : null,
                    Phrases = chapter.RewardPhrases.ToList()
                });
            }
        }

        return entries;
    }

    /// <summary>WPF :185: idempotent and deliberately silent (runs at startup).</summary>
    public int MaterialiseBanked() =>
        MaterialiseBanked(_programs?.State, id => _programs?.GetProgram(id));

    public int MaterialiseBanked(ProgramState? state, Func<string, ProgramDefinition?> lookup)
    {
        var materialised = 0;

        foreach (var enrollment in Enrollments(state))
        {
            var program = lookup(enrollment.ProgramId);
            if (program == null) continue;

            foreach (var rewardId in enrollment.BankedRewards.ToList())
            {
                if (string.IsNullOrWhiteSpace(rewardId)) continue;

                var chapter = FindChapter(program, rewardId);
                if (chapter == null)
                {
                    Log.Debug("Banked reward '{Reward}' has no chapter in {Program} - skipped", rewardId, program.Id);
                    continue;
                }

                var firstGrant = !enrollment.RewardGrantedAt.ContainsKey(rewardId);
                if (Grant(program, chapter, enrollment, firstGrant).Materialised) materialised++;
            }
        }

        if (materialised > 0)
            Log.Information("Program rewards: materialised {Count} banked reward(s)", materialised);

        return materialised;
    }

    /// <summary>WPF :231: only a first grant may switch a phrase the user turned off back on.</summary>
    public ProgramRewardGrant Grant(
        ProgramDefinition program, ProgramChapter chapter, ProgramEnrollment? enrollment, bool firstGrant)
    {
        var grant = new ProgramRewardGrant();
        if (program == null || chapter == null) return grant;

        var rewardId = chapter.RewardId;
        if (string.IsNullOrWhiteSpace(rewardId)) return grant;

        if (chapter.RewardSavesFinalSession) FileRewardSession(program, chapter, rewardId!, grant);
        if (chapter.RewardPhrases.Count > 0) InstallRewardPhrases(chapter, rewardId!, firstGrant, grant);

        if (enrollment != null && !enrollment.RewardGrantedAt.ContainsKey(rewardId!))
        {
            enrollment.RewardGrantedAt[rewardId!] = DateTime.Now;
            _programs?.MarkDirty();
        }

        return grant;
    }

    private void FileRewardSession(
        ProgramDefinition program, ProgramChapter chapter, string rewardId, ProgramRewardGrant grant)
    {
        var day = FinalDay(chapter);
        if (day == null)
        {
            Log.Warning("Chapter '{Chapter}' promises a saved session but has no days", chapter.Id);
            return;
        }

        grant.SessionName = BankedSessionName(program, day);

        var sessionId = SessionIdPrefix + rewardId;
        if (_surfaces.SessionIsFiled(sessionId)) return;

        try
        {
            var session = BuildBankedSession(program, day, sessionId, grant.SessionName);
            _surfaces.FileSession(session);
            grant.Materialised = true;
            Log.Information("Program reward '{Reward}' filed session '{Name}' ({Id})", rewardId, session.Name, session.Id);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Program reward '{Reward}' could not file its session", rewardId);
        }
    }

    private void InstallRewardPhrases(
        ProgramChapter chapter, string rewardId, bool firstGrant, ProgramRewardGrant grant)
    {
        var authored = chapter.RewardPhrases.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        grant.Phrases = authored;

        var pending = firstGrant
            ? authored
            : authored.Where(p => !_surfaces.PhraseIsInstalled(p)).ToList();

        if (pending.Count == 0) return;

        try
        {
            _surfaces.InstallPhrases(pending, enableExisting: firstGrant);
            grant.InstalledPhrases = pending;
            grant.Materialised = true;
            Log.Information("Program reward '{Reward}' installed {Count} phrase(s)", rewardId, pending.Count);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Program reward '{Reward}' could not install its phrases", rewardId);
        }
    }

    /// <summary>WPF :315-333.</summary>
    internal void OnChapterCompleted(object? sender, ProgramChapterEventArgs e)
    {
        try
        {
            if (e?.Chapter == null || string.IsNullOrWhiteSpace(e.RewardId)) return;
            if (e.AlreadyBanked) return;

            var grant = Grant(e.Program, e.Chapter, _programs?.ActiveEnrollment, firstGrant: true);
            _surfaces.Celebrate(CelebrationText(e.Program, e.Chapter, grant));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Program chapter reward grant failed");
        }
    }

    /// <summary>WPF :339-354: one toast, one line per thing the user now has.</summary>
    public static string CelebrationText(
        ProgramDefinition program, ProgramChapter chapter, ProgramRewardGrant grant)
    {
        var lines = new List<string>
        {
            Loc.GetF("programs_reward_toast", program.Title, chapter.RewardDescription ?? chapter.Name)
        };

        if (!string.IsNullOrWhiteSpace(grant.SessionName))
            lines.Add(Loc.GetF("programs_reward_toast_session", grant.SessionName!));

        if (grant.Phrases.Count > 0)
            lines.Add(Loc.GetF("programs_reward_toast_phrases", string.Join(", ", grant.Phrases)));

        return string.Join("\n", lines);
    }

    private static IEnumerable<ProgramEnrollment> Enrollments(ProgramState? state)
    {
        if (state == null) yield break;
        if (state.Active != null) yield return state.Active;
        for (var i = state.History.Count - 1; i >= 0; i--)
            yield return state.History[i];
    }

    private static ProgramChapter? FindChapter(ProgramDefinition program, string rewardId) =>
        program.Chapters.FirstOrDefault(c =>
            !string.IsNullOrWhiteSpace(c.RewardId) &&
            string.Equals(c.RewardId, rewardId, StringComparison.OrdinalIgnoreCase));

    private static ProgramDay? FinalDay(ProgramChapter chapter) =>
        chapter.Days.Count == 0 ? null : chapter.Days.OrderByDescending(d => d.DayIndex).First();

    /// <summary>WPF :389: "Kept · Day 28", screened through the reserved-substring check.</summary>
    public static string BankedSessionName(ProgramDefinition program, ProgramDay? day)
    {
        if (day == null) return program.Title;

        var name = $"{program.Title} · Day {day.DayIndex}";
        if (!ProgramSessionBuilder.ContainsReserved(name)) return name;

        return $"{program.Id} · Day {day.DayIndex}";
    }

    /// <summary>WPF :407: the final day, never carrying the transient program session id.</summary>
    public static Session BuildBankedSession(
        ProgramDefinition program, ProgramDay day, string sessionId, string name)
    {
        var session = ProgramSessionBuilder.Build(program, day);
        session.Id = sessionId;
        session.Name = name;
        session.Source = SessionSource.Custom;
        return session;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_programs != null) _programs.ChapterCompleted -= OnChapterCompleted;
        GC.SuppressFinalize(this);
    }
}

/// <summary>WPF AppProgramRewardSurfaces (ProgramRewardService.cs:433-537) on this head's surfaces.</summary>
internal sealed class AppProgramRewardSurfaces : IProgramRewardSurfaces
{
    public bool SessionIsFiled(string sessionId)
    {
        try { return File.Exists(PathFor(sessionId)); }
        catch (Exception ex)
        {
            Log.Debug("Program reward session probe failed: {Error}", ex.Message);
            return false;
        }
    }

    public void FileSession(Session session)
    {
        var fileService = new SessionFileService();
        fileService.EnsureCustomFolderExists();

        var path = PathFor(session.Id);
        session.Source = SessionSource.Custom;
        session.SourceFilePath = path;
        fileService.ExportSession(session, path);

        // WPF :456-474: tell the running app, not just the disk. Before the shell exists (startup
        // catch-up) the catalogue load picks the file up.
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    var presets = Views.Windows.MainShellWindow.Current?.Named<Views.Tabs.PresetsTabView>("PresetsTab");
                    presets?.RegisterExternallySavedSession(session, path);   // WPF :466 -> OnSessionAdded: selected, "Session loaded"
                }
                catch (Exception ex) { Log.Warning(ex, "Program reward session saved but the Sessions list refresh failed"); }
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Program reward session saved but the Sessions list refresh failed");
        }
    }

    public bool PhraseIsInstalled(string phrase)
    {
        if (!CoreSettings.HasProvider) return false;
        var pool = CoreSettings.Current?.SubliminalPool;
        return pool != null && pool.ContainsKey(phrase);
    }

    public void InstallPhrases(IReadOnlyList<string> phrases, bool enableExisting)
    {
        if (!CoreSettings.HasProvider) return;
        var settings = CoreSettings.Current;
        if (settings == null || phrases == null || phrases.Count == 0) return;

        var pool = new Dictionary<string, bool>(settings.SubliminalPool ?? new Dictionary<string, bool>());
        var changed = false;

        foreach (var phrase in phrases)
        {
            if (string.IsNullOrWhiteSpace(phrase)) continue;

            if (!pool.TryGetValue(phrase, out var enabled))
            {
                pool[phrase] = true;
                changed = true;
            }
            else if (enableExisting && !enabled)
            {
                pool[phrase] = true;
                changed = true;
            }
        }

        if (!changed) return;

        // WPF :509-513: ASSIGN, never mutate in place (the assignment raises INPC).
        settings.SubliminalPool = pool;
    }

    public void Celebrate(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Dispatcher.UIThread.Post(() =>
            App.Notifications.Show(message, Helpers.NotificationType.Success, TimeSpan.FromSeconds(12)));
    }

    private static string PathFor(string sessionId)
    {
        var safe = string.Join("_",
            sessionId.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return Path.Combine(SessionFileService.CustomSessionsFolder, safe + ".session.json");
    }
}
