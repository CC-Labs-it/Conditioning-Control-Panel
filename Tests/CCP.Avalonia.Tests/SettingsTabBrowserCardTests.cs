using System;
using Avalonia.Controls;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class SettingsTabBrowserCardTests
{
    private sealed class Core : HomeBrowserWebView2Settings.ICore
    {
        public bool IsStatusBarEnabled { get; set; } = true;
        public bool AreDefaultContextMenusEnabled { get; set; }
        public bool AreDevToolsEnabled { get; set; } = true;
        public bool IsZoomControlEnabled { get; set; }
        public bool AreHostObjectsAllowed { get; set; } = true;
        public bool IsWebMessageEnabled { get; set; }
        public bool AreBrowserAcceleratorKeysEnabled { get; set; }
    }

    [Fact]
    public void SettingsMatchWpf()
    {
        var core = new Core();
        HomeBrowserWebView2Settings.Apply(core);
        Assert.False(core.IsStatusBarEnabled);
        Assert.True(core.AreDefaultContextMenusEnabled);
        Assert.False(core.AreDevToolsEnabled);
        Assert.True(core.IsZoomControlEnabled);
        Assert.False(core.AreHostObjectsAllowed);
        Assert.True(core.IsWebMessageEnabled);
        Assert.True(core.AreBrowserAcceleratorKeysEnabled);
        HomeBrowserWebView2Settings.Attach(null);
    }

    [Fact]
    public void HomeBrowserInstallsNativeSettings() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var tab = new SettingsTabView();
        var host = tab.FindControl<WebHost>("BrowserWebHost")!;
        Assert.Equal((Action<IPlatformHandle?>)HomeBrowserWebView2Settings.Attach, host.ConfigureNative);
    });
}
