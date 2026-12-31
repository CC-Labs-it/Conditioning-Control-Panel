using System;
using System.Linq;
using System.Net.Http;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The Core <see cref="FriendsService"/> on this head (WPF FriendsServiceApp). Sandbox rule as
/// <see cref="ChasterHead"/>: with CCP_USERDATA_DIR set only a loopback <see cref="EnvVar"/> is called;
/// with none the service is not built and the drawer reads signed out.</summary>
internal static class FriendsHead
{
    // WPF Services/Session/SessionEngine.cs:396: all session exits restore the activity beneath it.
    internal static void WatchSessionStop(SessionRunner runner) =>
        runner.Stopped += (_, _) => Service?.LeaveActivity(PresenceActivity.Session);

    internal const string EnvVar = "CCP_FRIENDS_API_URL";

    /// <summary>WPF App.Friends. Null until startup built it.</summary>
    internal static IFriendsService? Service { get; set; }
    internal static string? PictureBase { get; private set; }

    /// <summary>WPF App.FriendsFeed: the "What happened" lines, built with the service at startup.</summary>
    internal static FriendsFeed? Feed { get; set; }

    /// <summary>WPF BackRoomApi.AppIdentity: null offline or without an id and a token.</summary>
    internal static (string UnifiedId, string Token)? Identity()
    {
        try { var s = CoreSettings.Current; return s.OfflineMode || string.IsNullOrWhiteSpace(s.UnifiedId) || string.IsNullOrWhiteSpace(s.AuthToken) ? null : (s.UnifiedId!, s.AuthToken!); }
        catch { return null; }
    }

    internal static string? BaseUrl(string? userDataDir, string? overrideUrl) =>
        LoopbackUrl.IsHonoured(overrideUrl, out var u) ? u.ToString().TrimEnd('/')
        : string.IsNullOrEmpty(userDataDir) ? "https://codebambi-proxy.vercel.app" : null;

    /// <summary>The invites wire rides the same proxy and door; a sandbox without a loopback url gets none.</summary>
    internal static void SeedInvites(string? userDataDir, string? overrideUrl)
    {
        var url = BaseUrl(userDataDir, overrideUrl);
        Services.Invites.InviteApi.DefaultIdentity = Identity;
        Services.Invites.InviteApi.DefaultBaseUrl = () => url;
        // WPF App.xaml.cs:459: the open-tables listing (GoonOpenTables) rides the same proxy and door.
        Services.Lobby.LobbyWire.DefaultIdentity = Identity;
        Services.Lobby.LobbyWire.DefaultBaseUrl = () => url;
    }

    internal static FriendsService? Create(string? userDataDir, string? overrideUrl, HttpClient? http = null)
    {
        PictureBase = BaseUrl(userDataDir, overrideUrl);
        if (PictureBase is not { } url) return null;
        return new FriendsService(new FriendsApi(http, Identity, url, MergedAccountRecovery.TryHandle), () => Identity()?.UnifiedId, AnyWindowActive);
    }

    /// <summary>WPF FriendsServiceApp.AnyAppWindowActive.</summary>
    private static bool AnyWindowActive() =>
        global::Avalonia.Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
        && d.Windows.Any(w => w.IsActive);

    /// <summary>The poll's timer (WPF FriendsServiceApp.Timer): background priority, UI thread.</summary>
    internal sealed class Timer : IUiTimer
    {
        private readonly DispatcherTimer _t = new(DispatcherPriority.Background);

        public TimeSpan Interval { get => _t.Interval; set => _t.Interval = value; }
        public event EventHandler? Tick { add => _t.Tick += value; remove => _t.Tick -= value; }
        public void Start() => _t.Start();
        public void Stop() => _t.Stop();

        public void OnUiThread(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
        }
    }
}
