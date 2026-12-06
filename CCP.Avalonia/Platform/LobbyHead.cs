using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Lobby;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF App.xaml.cs:1272,3272: one app-owned service shared by all Lobby consumers.
internal static class LobbyHead
{
    private static LobbyPoll? _service;
    internal static LobbyPoll Get() => _service ??= Create();

    internal static LobbyPoll Create()
    {
        var remote = new RemoteLobbyApi();
        return new LobbyPoll(new FriendsHead.Timer(), () => FriendsHead.Identity() != null,
            () => FriendsHead.Service?.Snapshot.Friends ?? Array.Empty<Friend>(),
            () => new PbpLobbyApi().FetchAsync(), () => GoonOpenTables.RefreshAsync(), () => remote.FetchAsync(),
            () => LobbyWire.DefaultBaseUrl() is { } url
                ? new RaceOpenApi(identity: LobbyWire.DefaultIdentity, baseUrl: url).FetchAsync()
                : Task.FromResult(RaceOpenReply.Empty));
    }

    internal static void Stop()
    {
        _service?.Dispose();
        _service = null;
    }
}
