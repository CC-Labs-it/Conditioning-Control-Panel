using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacPermissionsPanelTests
{
    // Review fixture only, from docs/macos-port/WORDING-DRAFT.md at e6b6d529.
    private static MacPermissionsText Draft() => new(
        "Permissions",
        "Choose which features can use your Mac. You can change access in System Settings.",
        "Open System Settings",
        new Dictionary<MacAccess, (string, string)>
        {
            [MacAccess.InputMonitoring] = ("Input Monitoring",
                "Your custom key needs Input Monitoring while another app is active."),
            [MacAccess.ScreenCapture] = ("Screen capture",
                "Screen awareness stays off without screen recording access."),
            [MacAccess.Microphone] = ("Microphone",
                "Voice commands stay off without microphone access."),
            [MacAccess.Camera] = ("Camera",
                "Gaze and blink controls stay off without camera access. Camera processing stays on your Mac."),
            [MacAccess.Bluetooth] = ("Bluetooth",
                "Check Bluetooth access in your device companion."),
            [MacAccess.LocalNetwork] = ("Local network",
                "Local devices may need network access. Hosted phone pairing uses the relay."),
        },
        new Dictionary<MacGrant, string>
        {
            [MacGrant.Unknown] = "Check System Settings",
            [MacGrant.NotDetermined] = "Not requested",
            [MacGrant.Denied] = "Access denied",
            [MacGrant.Restricted] = "Restricted by your Mac",
            [MacGrant.Granted] = "Access allowed",
            [MacGrant.Companion] = "Managed by your companion app",
        });

    private static MacGrant Sample(MacAccess access) => access switch
    {
        MacAccess.InputMonitoring => MacGrant.Granted,
        MacAccess.Microphone => MacGrant.Denied,
        MacAccess.Camera => MacGrant.NotDetermined,
        MacAccess.Bluetooth => MacGrant.Companion,
        _ => MacGrant.Unknown
    };

    private static Button[] Buttons(MacPermissionsPanel panel) =>
        panel.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is MacAccess).ToArray();

    private static string? Status(MacPermissionsPanel panel, MacAccess key) =>
        panel.GetVisualDescendants().OfType<TextBlock>().Single(t => Equals(t.Tag, key)).Text;

    [Fact]
    public void MissingCopyNeverFallsBackToEnumNames() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var text = Draft();
        var incomplete = new Dictionary<MacGrant, string>(text.States);
        incomplete.Remove(MacGrant.Restricted);
        Assert.ThrowsAny<ArgumentException>(() => new MacPermissionsPanel(text with { States = incomplete }, Sample, _ => false));
        var rows = new Dictionary<MacAccess, (string, string)>(text.Rows);
        rows.Remove(MacAccess.LocalNetwork);
        Assert.ThrowsAny<ArgumentException>(() => new MacPermissionsPanel(text with { Rows = rows }, Sample, _ => false));
        Assert.Throws<ArgumentException>(() => new MacPermissionsPanel(text with { OpenSettings = " " }, Sample, _ => false));
    });

    [Fact]
    public void RefreshAndWindowActivationOnlyReadWhileAnExplicitClickOpensSettings() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var text = Draft();
        var calls = new List<MacAccess>();
        var launches = new List<MacAccess>();
        var camera = MacGrant.NotDetermined;
        var panel = new MacPermissionsPanel(text,
            access => { calls.Add(access); return access == MacAccess.Camera ? camera : Sample(access); },
            access => { launches.Add(access); return false; });
        Assert.Empty(calls);
        var host = new Window { Width = 780, Height = 840, Content = panel };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var access in Enum.GetValues<MacAccess>())
                Assert.Equal(text.States[Sample(access)], Status(panel, access));
            calls.Clear();
            camera = MacGrant.Restricted;
            panel.Refresh();
            Assert.Equal(Enum.GetValues<MacAccess>(), calls);
            Assert.Equal(text.States[MacGrant.Restricted], Status(panel, MacAccess.Camera));
            Assert.Empty(launches);
            var buttons = Buttons(panel);
            Assert.Equal(5, buttons.Length);
            Assert.DoesNotContain(buttons, b => Equals(b.Tag, MacAccess.Bluetooth));
            foreach (var button in buttons)
            {
                var access = Assert.IsType<MacAccess>(button.Tag);
                Assert.Contains(text.Rows[access].Title, AutomationProperties.GetName(button) ?? string.Empty);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Assert.Equal(Enum.GetValues<MacAccess>().Where(a => a != MacAccess.Bluetooth), launches);
            Assert.Equal(text.States[MacGrant.Restricted], Status(panel, MacAccess.Camera));
            camera = MacGrant.Granted;
            panel.OwnerActivated(host, EventArgs.Empty);
            Assert.Equal(text.States[MacGrant.Granted], Status(panel, MacAccess.Camera));
            host.Content = null;
            Dispatcher.UIThread.RunJobs();
            calls.Clear();
            panel.OwnerActivated(host, EventArgs.Empty);
            Assert.Empty(calls);
            Assert.Equal(5, launches.Count);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void CompactLayoutKeepsActionsBelowTheirLabels() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var panel = new MacPermissionsPanel(Draft(), Sample, _ => throw new InvalidOperationException());
        var host = new Window { Width = 386, Height = 980, Content = panel };
        try
        {
            host.Show();
            HeadlessRendering.RenderLiveTree(host);
            var buttons = Buttons(panel);
            Assert.Equal(5, buttons.Length);
            Assert.All(buttons, button =>
            {
                Assert.Equal(1, Grid.GetRow(button));
                Assert.Equal(1, Grid.GetColumn(button));
                Assert.True(button.Bounds.Width > 0);
            });
        }
        finally { host.Close(); }
    });

    [Fact]
    public void WideLayoutAndOptionalPrivateCiPreview() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var panel = new MacPermissionsPanel(Draft(), Sample, _ => throw new InvalidOperationException());
        var surface = new Border
        {
            [!Border.BackgroundProperty] = new DynamicResourceExtension("DarkerBgBrush"),
            Padding = new Thickness(24), VerticalAlignment = VerticalAlignment.Top, Child = panel
        };
        var host = new Window { Width = 780, Height = 840, Content = surface };
        try
        {
            host.Show();
            HeadlessRendering.RenderLiveTree(host);
            var buttons = Buttons(panel);
            Assert.Equal(5, buttons.Length);
            Assert.All(buttons, button =>
            {
                Assert.Equal(0, Grid.GetRow(button));
                Assert.Equal(2, Grid.GetColumn(button));
            });
            Assert.True(panel.Bounds.Height > 300);
            var target = Environment.GetEnvironmentVariable("CCP_MAC_PERMISSIONS_PNG");
            if (string.IsNullOrEmpty(target) || (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" &&
                Environment.GetEnvironmentVariable("CI") != "true")) return;
            Assert.True(Path.IsPathFullyQualified(target));
            Assert.Equal(".png", Path.GetExtension(target));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var pixels = new PixelSize((int)Math.Ceiling(surface.Bounds.Width * 2), (int)Math.Ceiling(surface.Bounds.Height * 2));
            using var image = new RenderTargetBitmap(pixels, new Vector(192, 192));
            image.Render(surface);
            using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) image.Save(file);
            Assert.True(new FileInfo(target).Length > 0);
        }
        finally { host.Close(); }
    });
}
