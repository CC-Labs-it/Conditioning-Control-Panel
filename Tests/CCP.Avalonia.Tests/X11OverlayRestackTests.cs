using System;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public class X11OverlayRestackTests
{
    [Theory]
    [InlineData(0, 42)]
    [InlineData(1, 42)]
    [InlineData(1, 0)]
    public void RestackMessagePreservesDetailAndSibling(int detail, int sibling)
    {
        var e = Marshal.AllocHGlobal(192);
        try
        {
            X11Overlay.FillRestackEvent(e, (IntPtr)10, (IntPtr)20, (IntPtr)30, (IntPtr)sibling, detail);
            Assert.Equal((IntPtr)20, Marshal.ReadIntPtr(e, 32));
            Assert.Equal((IntPtr)30, Marshal.ReadIntPtr(e, 40));
            Assert.Equal((IntPtr)sibling, Marshal.ReadIntPtr(e, 64));
            Assert.Equal((IntPtr)detail, Marshal.ReadIntPtr(e, 72));
        }
        finally { Marshal.FreeHGlobal(e); }
    }
}
