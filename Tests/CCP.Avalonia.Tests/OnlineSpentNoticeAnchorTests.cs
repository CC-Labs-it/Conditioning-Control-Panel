using System.IO;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c23 item 13: the online meter's spent notice lands through WPF's FriendsLanding.NoticeAnchor
/// (:159, used at MainWindow.OnlineMeter.cs:530): the game in front, else the panel or launcher, else null.</summary>
public sealed class OnlineSpentNoticeAnchorTests
{
    [Fact]
    public void NoticeAnchorPrefersTheGameThenThePanel() => AvaloniaTestDispatcher.Run(() =>
    {
        var (anchor, game) = (FriendsLanding.Anchor, FriendsLanding.ActiveGameWindow);
        try
        {
            var panel = new Window();
            var front = new Window();
            FriendsLanding.Anchor = () => panel;
            FriendsLanding.ActiveGameWindow = () => front;
            Assert.Same(front, FriendsLanding.NoticeAnchor());
            FriendsLanding.ActiveGameWindow = () => null;
            Assert.Same(panel, FriendsLanding.NoticeAnchor());
            FriendsLanding.Anchor = () => null;
            Assert.Null(FriendsLanding.NoticeAnchor());
        }
        finally { (FriendsLanding.Anchor, FriendsLanding.ActiveGameWindow) = (anchor, game); }
    });

    [Fact]
    public void TheSpentNoticeUsesNoticeAnchor()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "Platform"))) dir = dir.Parent;
        var src = File.ReadAllText(Path.Combine(dir!.FullName, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.OnlineMeter.cs"));
        Assert.Contains("FriendNotices.Present(FriendsLanding.NoticeAnchor(), notice,", src);
    }
}
