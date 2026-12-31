using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    internal Func<LobbyPoll?> GetLobby = LobbyHead.Get;
    private LobbyPoll? _badgeLobby;
    private IDisposable? _lobbyBadgeLease;

    /// <summary>The shell's shared lobby poll once bound (read by the LIVE billboard card).</summary>
    internal LobbyPoll? BillboardLobby => _badgeLobby;

    /// <summary>WPF MainWindow.Lobby.cs:75-80: current lobby gates as each game reads them today.</summary>
    internal static LobbyGates CurrentLobbyGates() => LobbyGates.From(
        FriendsHead.Identity() != null,
        TierGate.HasPremium,
        TierGate.RequiresPremium(Loc.Get("tab_remote_control"), "remote").Allowed);

    // WPF MainWindow.Lobby.cs:38-68: visible, non-minimized panel owns a rail lease.
    private void HookLobbyBadge()
    {
        PropertyChanged += OnLobbyWindowPropertyChanged;
        Closed += (_, _) =>
        {
            PropertyChanged -= OnLobbyWindowPropertyChanged;
            _lobbyBadgeLease?.Dispose();
            _lobbyBadgeLease = null;
            if (_badgeLobby != null) _badgeLobby.Changed -= PaintLobbyBadge;
            _badgeLobby = null;
        };
    }

    private void OnLobbyWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) SyncLobbyBadgeLease();
    }

    internal void SyncLobbyBadgeLease()
    {
        bool offline = CoreSettings.HasProvider && CoreSettings.Current.OfflineMode;
        if (PlatformImpl != null && IsVisible && WindowState != WindowState.Minimized && !offline)
        {
            bool firstHook = _badgeLobby == null;
            if (firstHook)
            {
                _badgeLobby = GetLobby?.Invoke();
                if (_badgeLobby == null) return;
                _badgeLobby.Changed += PaintLobbyBadge;
            }
            _lobbyBadgeLease ??= _badgeLobby!.WatchBadge();
            PaintLobbyBadge(_badgeLobby!.Snapshot);
            if (firstHook) _billboardHost?.MarkDirty();
        }
        else
        {
            _lobbyBadgeLease?.Dispose();
            _lobbyBadgeLease = null;
            if (offline) PaintLobbyBadge(LobbySnapshot.Empty);
        }
    }

    // WPF MainWindow.Lobby.cs:98 sets the badge from Changed; the count moves only on the UI thread here,
    // whichever thread the poll's timer used to deliver Changed.
    private void PaintLobbyBadge(LobbySnapshot snapshot)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => PaintLobbyBadge(snapshot)); return; }
        if (CoreSettings.HasProvider && CoreSettings.Current.OfflineMode) snapshot = LobbySnapshot.Empty;
        NavBadges.Set(NavSections.Social, snapshot.OpenCount);
    }
}
