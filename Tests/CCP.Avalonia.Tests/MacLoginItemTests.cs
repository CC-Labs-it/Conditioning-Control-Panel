using ConditioningControlPanel.Avalonia.Platform;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using Xunit;
using State = ConditioningControlPanel.Avalonia.Platform.MacLoginItem.State;

namespace CCP.Avalonia.Tests;

public sealed class MacLoginItemTests
{
    [Theory]
    [InlineData("/Applications/CCP.app/Contents/MacOS/CCP.Avalonia", true)]
    [InlineData("/Users/test/Applications/CCP.app/Contents/MacOS/CCP.Avalonia", true)]
    [InlineData("/Users/test/Downloads/CCP.app/Contents/MacOS/CCP.Avalonia", false)]
    [InlineData("/Volumes/CCP/CCP.app/Contents/MacOS/CCP.Avalonia", false)]
    [InlineData("/Applications/CCP.app/Contents/MacOS/Helper", false)]
    [InlineData("/Applications/../tmp/CCP.app/Contents/MacOS/CCP.Avalonia", false)]
    [InlineData("/usr/local/bin/CCP.Avalonia", false)]
    public void OnlyAnInstalledMainExecutableQualifies(string path, bool expected) =>
        Assert.Equal(expected, MacLoginItem.Installed(path, "/Users/test"));

    [Fact]
    public void MustObserveTheNewStateAndNeverRetryAnApproval()
    {
        int calls = 0;
        var state = State.Off;
        bool Submit(bool enable)
        {
            calls++;
            state = enable ? State.RequiresApproval : State.Off;
            return true;
        }
        Assert.False(MacLoginItem.Change(true, () => state, Submit));
        Assert.False(MacLoginItem.Change(true, () => state, Submit));
        Assert.Equal(1, calls);
        state = State.Enabled;
        Assert.True(MacLoginItem.Change(true, () => state, Submit));
        Assert.Equal(1, calls);
        Assert.True(MacLoginItem.Change(false, () => state, Submit));
        Assert.Equal(State.Off, state);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void PendingIsIndeterminateAndTheNextClickCanWithdrawIt()
    {
        Assert.Null(MacLoginItem.Checked(State.RequiresApproval));
        Assert.False(MacLoginItem.Checked(State.Off));
        Assert.True(MacLoginItem.Checked(State.Enabled));
        var state = State.RequiresApproval;
        int calls = 0;
        var want = MacLoginItem.Requested(state, true);
        Assert.False(want);
        Assert.True(MacLoginItem.Change(want, () => state, enabled =>
        {
            Assert.False(enabled);
            calls++;
            state = State.Off;
            return true;
        }));
        Assert.Equal(1, calls);
        Assert.Equal(State.Off, state);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, null)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void HiddenStartupCannotMissPendingOrRecentlyApprovedRequests(bool pending, bool active, bool? displayed)
    {
        var state = active ? State.Enabled : pending ? State.RequiresApproval : State.Off;
        Assert.True(MacLoginItem.WarnForHiddenStartup(state, displayed));
        Assert.False(MacLoginItem.WarnForHiddenStartup(State.Off, false));
    }

    [Fact]
    public void PendingPositionIsDistinctFromOffAndClearsAfterWithdrawal() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var toggle = new CheckBox
        {
            [!CheckBox.ThemeProperty] = new DynamicResourceExtension("ToggleStyle"), IsChecked = null
        };
        MacLoginItem.ShowPendingPosition(toggle);
        var host = new Window { Width = 140, Height = 80, Content = toggle };
        try
        {
            host.Show();
            HeadlessRendering.RenderLiveTree(host);
            var thumb = toggle.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "thumb");
            Assert.Equal(14, thumb.Margin.Left);
            toggle.IsChecked = false;
            HeadlessRendering.RenderLiveTree(host);
            Assert.Equal(3, thumb.Margin.Left);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void MissingServiceAndRefusedRequestsNeverReportSuccess()
    {
        Assert.False(MacLoginItem.Change(true, () => State.NotFound, _ => throw new System.Exception()));
        Assert.False(MacLoginItem.Change(false, () => State.Unavailable, _ => throw new System.Exception()));
        Assert.False(MacLoginItem.Change(true, () => State.Off, _ => false));
        Assert.False(MacLoginItem.Change(true, () => State.Off, _ => true));
    }
}
