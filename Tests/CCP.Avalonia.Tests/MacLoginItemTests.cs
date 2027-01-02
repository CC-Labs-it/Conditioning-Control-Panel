using ConditioningControlPanel.Avalonia.Platform;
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

    [Fact]
    public void MissingServiceAndRefusedRequestsNeverReportSuccess()
    {
        Assert.False(MacLoginItem.Change(true, () => State.NotFound, _ => throw new System.Exception()));
        Assert.False(MacLoginItem.Change(false, () => State.Unavailable, _ => throw new System.Exception()));
        Assert.False(MacLoginItem.Change(true, () => State.Off, _ => false));
        Assert.False(MacLoginItem.Change(true, () => State.Off, _ => true));
    }
}
