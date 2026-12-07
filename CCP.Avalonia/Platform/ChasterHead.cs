using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>This head's construction of the Core <see cref="ChasterService"/> (WPF
/// Services/Chaster/ChasterServiceApp.CreateForApp): the same options, read from CoreSettings,
/// with the token in <see cref="SecretChasterTokenStore"/>.
/// <para>Sandbox rule, the same as the catalogue and the updater: a CCP_USERDATA_DIR profile
/// (tests, Keincheck) never reaches the real proxy or api.chaster.app. Only an honoured loopback
/// <see cref="EnvVar"/> is called there; both hosts are rewritten onto it, path and query kept.</para>
/// </summary>
internal static class ChasterHead
{
    internal const string EnvVar = "CCP_CHASTER_API_URL";

    /// <summary>WPF App.Chaster. Null until startup built it (and on the headless render path).</summary>
    internal static ChasterService? Service { get; set; }

    internal static ChasterService Create(string? userDataDir, string? overrideUrl, HttpMessageHandler? inner = null)
    {
        Func<ChasterOptions> options = () =>
        {
            var s = CoreSettings.Current;
            return new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId, new HashSet<string>(s.ChasterPrices ?? new List<string>(), StringComparer.Ordinal),
                TabLimits.FromMinutes(LimitChange.Effective(s.ChasterDayLimit, DateTime.UtcNow),
                    LimitChange.Effective(s.ChasterBacklogLimit, DateTime.UtcNow)),
                // WPF ChasterServiceApp.cs:25: a Remote session open (or ended inside the grace) caps what an add may book.
                RemoteOpen: RemoteOpenNow(),
                PanicArmed: s.PanicKeyEnabled,
                RelockPastEnd: s.ChasterRelockPastEnd,
                Paused: s.ChasterPaused,
                PriceOverrides: new Dictionary<string, int>(s.ChasterPriceOverrides ?? new Dictionary<string, int>(), StringComparer.Ordinal));
        };
        var target = Target(userDataDir, overrideUrl);
        inner ??= new HttpClientHandler();
        var service = new ChasterService(
            new ChasterClient(new Route(target, inner), $"ConditioningControlPanel/{CoreReleaseContent.AppVersion}"),
            new SecretChasterTokenStore(),
            Path.Combine(CorePaths.UserData, "chaster_tab.json"),
            options)
        {
            // WPF ChasterServiceApp: the raffle/ladder lives on the same proxy, so the same Route
            // (loopback-only in a sandbox, fail closed otherwise) carries it.
            LadderApi = new ChasterLadderApi(new HttpClient(new Route(target, inner), disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan },
                FriendsHead.Identity, ChasterClient.ProxyBase),
            RafflePostDays = () => CoreSettings.Current.ChasterRafflePostDays,
            LadderShowName = () => CoreSettings.Current.ChasterLadderShowName,
            // WPF ChasterServiceApp.cs:40,49 MinutesFromDayLog: the day log's minutes, fed by the conditioning-time
            // tracker (MainShellWindow.UiUpdates.cs). Null without a log = "nobody can tell". Also null for a day
            // before the log's first conditioning day: on upgrade that day predates the tracker and reads 0, which
            // would charge an idle day the user may have conditioned (docs/avalonia-decisions.html 2026-10-12).
            MinutesOn = dayKey => App.FeatureDayLog is { } log && log.FirstConditioningDay() is { } first
                                  && string.CompareOrdinal(dayKey, first) >= 0
                ? log.ConditioningMinutesOn(dayKey) : null,
        };
        service.WatchIdentity();
        return service;
    }

    /// <summary>WPF ChasterHooks.Attach, for the events this head raises: quests (and the dailies
    /// board) and level-ups. Every call is inert until the tab is on and the row is priced.
    /// program_done / program_skipped ride <see cref="AttachPrograms"/> (the program service starts later).
    /// Escape: Lockdown tripwires that
    /// EscapeKinds.CostsChaster (WPF ChasterHooks.cs:73).</summary>
    /// Returns the detach (the static LevelUp outlives any one service); a second Attach of the same service is a no-op,
    /// as WPF's _attached guard makes it.
    internal static Action Attach(ChasterService chaster, QuestService? quests)
    {
        if (!Attached.Add(chaster)) return () => { };
        EventHandler<QuestCompletedEventArgs>? done = null, board = null;
        EventHandler? refreshed = null;
        if (quests != null)
        {
            quests.QuestCompleted += done = (_, e) => Safe(() => chaster.Note(e.QuestType == Models.QuestType.Weekly ? "quest_weekly" : "quest"));
            quests.QuestCompleted += board = (_, _) => Safe(() => chaster.NoteQuestBoard(OpenDailies(quests)));
            quests.QuestsRefreshed += refreshed = (_, _) => Safe(() => chaster.NoteQuestBoard(OpenDailies(quests)));
            Safe(() => chaster.NoteQuestBoard(OpenDailies(quests)));
        }
        Action<int> levelUp = _ => Safe(() => chaster.Note("levelup"));
        ProgressionBank.LevelUp += levelUp;
        var lockdown = LockdownService.Current;
        Action<Services.Possession.EscapeAttempt> escape = a => Safe(() => { if (Services.Possession.EscapeKinds.CostsChaster(a.Kind)) chaster.Note("escape"); });
        if (lockdown != null) lockdown.EscapeAttempted += escape;
        return () =>
        {
            ProgressionBank.LevelUp -= levelUp;
            if (lockdown != null) lockdown.EscapeAttempted -= escape;
            if (quests != null) { quests.QuestCompleted -= done; quests.QuestCompleted -= board; quests.QuestsRefreshed -= refreshed; }
            Attached.Remove(chaster);
        };
    }

    internal static string? SlotLineRow(string? line) => line switch
    {
        "melt" => "melt",
        "emi3" => CircesTab.JackpotEventId,
        _ => null,
    };

    internal static void SlotLanded(string? line)
    {
        if (Service is not { } chaster) return;
        switch (SlotLineRow(line))
        {
            case "melt": Safe(() => chaster.Note("melt")); break;
            case CircesTab.JackpotEventId: Safe(() => chaster.Wipe()); break;
        }
    }

    /// <summary>WPF RemoteControlService.cs:1280,1401: book only commands that ran.</summary>
    internal static RemoteRelay WireRemoteNotes(RemoteRelay relay)
    {
        relay.CommandReceived += (_, action) => Safe(() =>
        {
            if (action == "trigger_flash") Service?.Note("remote_media");
            else if (action == "trigger_video") Service?.Note("remote_video");
        });
        return relay;
    }

    /// <summary>WPF RemoteControlService.cs:1401 also books a video trigger dropped during playback.
    /// The relay calls this only after its gate and leave/panic checks, on the command thread.</summary>
    internal static string? ExecuteRemote(string action, Newtonsoft.Json.Linq.JObject? parameters)
    {
        var overlappingVideo = action == "trigger_video" && CoreEngine.Video?.IsPlaying == true;
        var reason = RemoteCommands.Execute(action, parameters);
        if (overlappingVideo && reason != null) Safe(() => Service?.Note("remote_video"));
        return reason;
    }

    private static readonly HashSet<ChasterService> Attached = new();

    /// <summary>WPF ChasterHooks.cs:65-69: a finished program day pays back, a missed one costs. Reads
    /// <see cref="Service"/> at event time, so the order the two services start in does not matter. Returns the detach.</summary>
    internal static Action AttachPrograms(Services.Program.ProgramService programs)
    {
        EventHandler<Services.Program.ProgramDayEventArgs> done = (_, _) => Safe(() => Service?.Note("program_done"));
        EventHandler<Services.Program.ProgramDayEventArgs> missed = (_, _) => Safe(() => Service?.Note("program_skipped"));
        programs.DayCompleted += done;
        programs.DayMissed += missed;
        return () => { programs.DayCompleted -= done; programs.DayMissed -= missed; };
    }

    /// <summary>WPF App.RemoteControl.IsActive / LastEndedUtc: the Remote tab's relay, if it was ever built. Tests swap it.</summary>
    internal static Func<(bool Active, DateTime? EndedUtc)> RemoteState = () =>
        Views.Tabs.RemoteControlTabView.Relay is { IsValueCreated: true, Value: { } relay } ? (relay.IsActive, relay.LastEndedUtc) : (false, null);

    internal static bool RemoteOpenNow()
    {
        try { var (active, ended) = RemoteState(); return ChasterService.RemoteCounts(active, ended, DateTime.UtcNow); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] remote state"); return false; }
    }

    private static int OpenDailies(QuestService quests) => quests.Progress?.DailyQuests?.Count(q => q != null && !q.IsCompleted) ?? 0;

    private static void Safe(Action book)
    {
        try { book(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] hook"); }
    }

    /// <summary>Where calls go: the loopback override, else nowhere in a sandbox (null), else
    /// the real hosts (the base itself).</summary>
    internal static Uri? Target(string? userDataDir, string? overrideUrl) =>
        LoopbackUrl.IsHonoured(overrideUrl, out var u) ? u
        : string.IsNullOrEmpty(userDataDir) ? new Uri(ChasterClient.ProxyBase) : null;

    /// <summary>The consent page URL the browser gets, under the same rule. Null: do not open it.</summary>
    internal static string? BrowserUrl(string url) =>
        Target(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable(EnvVar)) is { } t
            ? Rewrite(new Uri(url), t).ToString() : null;

    private static Uri Rewrite(Uri u, Uri target) =>
        target.Host == new Uri(ChasterClient.ProxyBase).Host ? u
            : new UriBuilder(u) { Scheme = target.Scheme, Host = target.Host, Port = target.Port }.Uri;

    private sealed class Route(Uri? target, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (target is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = r });
            r.RequestUri = Rewrite(r.RequestUri!, target);
            return base.SendAsync(r, ct);
        }
    }
}
