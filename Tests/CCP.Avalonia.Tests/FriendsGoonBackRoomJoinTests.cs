using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Services/Friends/FriendsLanding.cs:549-616: accepting a friend's Goon or Back Room knock joins that game.
/// Goon opens on the join screen with the code; a window already up gets the code on the clipboard and the
/// <c>friends_land_goon_busy</c> line; no code opens the game and says <c>friends_land_goon_no_code</c>; a launch that
/// throws says <c>friends_land_goon_failed</c>.</summary>
public sealed class FriendsGoonBackRoomJoinTests
{
    private static InboxItem Invite(string dest, string? code) => new(Guid.NewGuid().ToString("N")[..16], SendKind.Invite, "u_friend", "Friend",
        null, null, dest, code, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));

    private sealed class Seams : IDisposable
    {
        private readonly (Func<bool>, Action<string?>, Action<string>, Func<bool>, Action<string, string>, Func<global::Avalonia.Controls.Window?>, Func<global::Avalonia.Controls.Window?>, Action<string>) _old =
            (FriendsLanding.GoonUp, FriendsLanding.LaunchGoon, FriendsLanding.CopyCode, FriendsLanding.EmiOut, FriendsLanding.EmiSays,
             FriendsLanding.Anchor, FriendsLanding.ActiveGameWindow, FriendsLanding.LaunchGame);
        public readonly List<string?> Launched = new();
        public readonly List<string> Copied = new(), Emi = new(), Opened = new();

        public Seams(bool up, bool emi = false, bool throws = false)
        {
            FriendsLanding.GoonUp = () => up;
            FriendsLanding.LaunchGoon = code => { if (throws) throw new InvalidOperationException("boom"); Launched.Add(code); };
            FriendsLanding.CopyCode = Copied.Add;
            FriendsLanding.EmiOut = () => emi;
            FriendsLanding.EmiSays = (line, _) => Emi.Add(line);
            FriendsLanding.Anchor = () => null;
            FriendsLanding.ActiveGameWindow = () => null;
            FriendsLanding.LaunchGame = Opened.Add;
        }

        public void Dispose() => (FriendsLanding.GoonUp, FriendsLanding.LaunchGoon, FriendsLanding.CopyCode, FriendsLanding.EmiOut,
            FriendsLanding.EmiSays, FriendsLanding.Anchor, FriendsLanding.ActiveGameWindow, FriendsLanding.LaunchGame) = _old;
    }

    [Fact]
    public void BothHostsExist_SoBothKnocksOfferJoin()
    {
        Assert.True(GameWindow.Games.ContainsKey(GameWindow.GoonId));
        Assert.True(GameWindow.Games.ContainsKey(GameWindow.BackRoomId));
        Assert.True(FriendsLanding.CanJoin(Invite(InviteDestination.Goon, "ABCD12")));
        Assert.True(FriendsLanding.CanJoin(Invite(InviteDestination.BackRoom, null)));
    }

    [Fact]
    public void AGoonKnockOpensTheJoinScreenWithTheCode()
    {
        using var s = new Seams(up: false);
        const string code = "ABCD12";
        Assert.True(LandingRules.JoinCodeOk(code));
        FriendsLanding.Join(Invite(InviteDestination.Goon, code));
        Assert.Equal(code, Assert.Single(s.Launched));
        Assert.Empty(s.Copied);
        Assert.Empty(s.Emi);
    }

    [Fact]
    public void AGoonWindowAlreadyUp_CopiesTheCodeAndEmiSaysTheBusyLine()
    {
        using var s = new Seams(up: true, emi: true);
        FriendsLanding.Join(Invite(InviteDestination.Goon, "ABCD12"));
        Assert.Equal("ABCD12", Assert.Single(s.Launched));
        Assert.Equal("ABCD12", Assert.Single(s.Copied));
        Assert.Equal(Loc.Get("friends_land_goon_busy"), Assert.Single(s.Emi));
    }

    [Fact]
    public void AGoonKnockWithoutACode_OpensTheGameAndCopiesNothing()
    {
        using var s = new Seams(up: true, emi: true);
        FriendsLanding.Join(Invite(InviteDestination.Goon, null));
        Assert.Null(Assert.Single(s.Launched));
        Assert.Empty(s.Copied);
        Assert.Empty(s.Emi);   // the no-code line is a word where the player looks, never Emi's
    }

    [Fact]
    public void AGoonLaunchThatThrows_IsCaught()
    {
        using var s = new Seams(up: false, throws: true);
        FriendsLanding.Join(Invite(InviteDestination.Goon, "ABCD12"));
        Assert.Empty(s.Launched);
    }

    [Fact]
    public void ABackRoomKnockOpensTheRoom()
    {
        using var s = new Seams(up: false);
        FriendsLanding.Join(Invite(InviteDestination.BackRoom, null));
        Assert.Equal(GameWindow.BackRoomId, Assert.Single(s.Opened));
        Assert.Empty(s.Launched);
    }
}
