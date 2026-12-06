using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class NativeWindowOwnerTests
{
    [Theory]
    [InlineData(0, false, 42, "0,8")]
    [InlineData(1, true, 42, "0,8")]
    [InlineData(1, false, 42, "")]
    [InlineData(1, true, 0, "")]
    public void ControllerFailureBouncesTheChild(int controller, bool throws, int child, string expected)
    {
        var calls = new List<int>();
        Action<IntPtr> setVisible = _ => { if (throws) throw new InvalidOperationException(); };
        Action<IntPtr, int> show = (_, command) => calls.Add(command);
        NativeWindowOwner.ResyncWebView(new IntPtr(controller), new IntPtr(child), setVisible, show);
        Assert.Equal(expected, string.Join(",", calls));
    }
}
