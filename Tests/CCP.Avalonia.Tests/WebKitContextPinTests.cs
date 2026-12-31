using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

// Exit SIGABRT (cores 2609421, 2625298): WebKitGTK's static default context must never reach its last unref inside exit().
// The pin takes exactly one reference per context, so repeated views on the shared default context add no more.
public class WebKitContextPinTests
{
    [Fact]
    public void PinsEachContextOnceAndSkipsNull()
    {
        var refs = new List<IntPtr>();
        IntPtr Ref(IntPtr p) { refs.Add(p); return p; }
        var shared = new IntPtr(0x7ead_0000 + Random.Shared.Next(1, 0xffff) * 16);   // unique per run: the set is process-wide

        Assert.True(WebKitContextPin.PinContext(shared, Ref));
        Assert.False(WebKitContextPin.PinContext(shared, Ref));
        Assert.False(WebKitContextPin.PinContext(IntPtr.Zero, Ref));
        Assert.Equal(new[] { shared }, refs);
    }

    [Fact]
    public void WebHostPinsTheContextWhenItAppliesNativeSettings()
    {
        // Every NativeWebView is built by WebHost (ScrolllerWebGateTests); its adapter-created path must take the pin.
        var source = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Controls", "WebHost.axaml.cs"));
        var apply = source.IndexOf("private void ApplyNativeSettings(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var body = source.Substring(apply, source.IndexOf("private void AttachFailureWatch(", apply, StringComparison.Ordinal) - apply);
        Assert.Contains("Platform.WebKitContextPin.Pin(handle);", body);
    }

    private static string RepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
