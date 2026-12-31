using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services.Leash;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Controls/Leash/LeashSurfaces.cs:230-245 and Explain/LeashExplainer.cs:220-234:
/// drawer Look and help own their windows to the drawer OwnerWindow rather than opening unowned from PopupRoot.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashDrawerOwnerTests
{
    private const string OfferId = "0123456789abcdef";

    private sealed class StubWire : ILeashApi
    {
        public Task<JObject?> CallAsync(string op, JObject body, CancellationToken ct = default) =>
            Task.FromResult<JObject?>(new JObject { ["ok"] = true });
    }

    private static void Init()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static LeashService ServiceWithOffer()
    {
        var svc = new LeashService(new StubWire(), () => "u_me", cutSafety: () => { });
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        svc.ApplyBlock(new JObject
        {
            ["me"] = null,
            ["holding"] = new JArray(),
            ["events"] = new JArray(),
            ["offers"] = new JArray
            {
                new JObject
                {
                    ["id"] = OfferId,
                    ["from"] = new JObject { ["id"] = "u_juno", ["name"] = "Juno", ["avatar"] = null },
                    ["at"] = at.ToString("o"),
                    ["expires_at"] = at.AddDays(7).ToString("o"),
                },
            },
        });
        return svc;
    }

    private static Button FindButton(Control root, string tag) =>
        root.GetLogicalDescendants().OfType<Button>().Single(b => b.Tag as string == tag);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task DrawerLookOwnsAskToOwnerWindowWhenTopLevelIsNotAWindow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        var oldLeash = LeashHead.Service;
        var leash = ServiceWithOffer();
        using var friends = FriendsDrawerTests.Service().Svc;
        await friends.RefreshAsync();
        LeashHead.Service = leash;
        var owner = new Window { Width = 500, Height = 600 };
        var drawer = new FriendsDrawer(friends);
        drawer.OwnerWindow = () => owner;
        owner.Show();
        try
        {
            drawer.OnOpened();
            Dispatcher.UIThread.RunJobs();
            var section = Assert.IsType<LeashTabView>(drawer.LeashSection);
            Assert.Null(TopLevel.GetTopLevel(section) as Window);
            Assert.Same(owner, drawer.OwnerWindow());

            Click(FindButton(section, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            Assert.True(ask.IsVisible);
            Assert.Same(owner, ask.Owner);
            Assert.Contains(ask, owner.OwnedWindows);
            Assert.Equal(WindowStartupLocation.CenterOwner, ask.WindowStartupLocation);
        }
        finally
        {
            drawer.OnClosed();
            LeashAskWindow.CloseCurrent();
            foreach (var w in owner.OwnedWindows.ToArray()) w.Close();
            owner.Close();
            LeashHead.Service = oldLeash;
        }
    });

    [Fact]
    public Task DrawerHelpOwnsExplainerToOwnerWindowWhenTopLevelIsNotAWindow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        var oldLeash = LeashHead.Service;
        var leash = ServiceWithOffer();
        using var friends = FriendsDrawerTests.Service().Svc;
        await friends.RefreshAsync();
        LeashHead.Service = leash;
        var owner = new Window { Width = 500, Height = 600 };
        var drawer = new FriendsDrawer(friends);
        drawer.OwnerWindow = () => owner;
        owner.Show();
        try
        {
            drawer.OnOpened();
            Dispatcher.UIThread.RunJobs();
            var section = Assert.IsType<LeashTabView>(drawer.LeashSection);
            Assert.Null(TopLevel.GetTopLevel(section) as Window);
            Assert.Same(owner, drawer.OwnerWindow());

            var help = Assert.IsType<Button>(section.HelpHost.Child);
            Assert.Equal("leash-help:leashed", help.Tag);
            Click(help);

            var explain = Assert.Single(owner.OwnedWindows.OfType<LeashExplainWindow>());
            Assert.True(explain.IsVisible);
            Assert.Same(owner, explain.Owner);
            Assert.Equal(WindowStartupLocation.CenterOwner, explain.WindowStartupLocation);
        }
        finally
        {
            drawer.OnClosed();
            foreach (var w in owner.OwnedWindows.ToArray()) w.Close();
            owner.Close();
            LeashHead.Service = oldLeash;
        }
    });

    [Fact]
    public Task RailChipPopupUsesDrawerOwnerWindowForLookAndHelp() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Init();
        var oldLeash = LeashHead.Service;
        var leash = ServiceWithOffer();
        using var friends = FriendsDrawerTests.Service().Svc;
        await friends.RefreshAsync();
        LeashHead.Service = leash;
        var chip = new FriendsRailChip(friends);
        var railHost = new Window { Content = chip, Width = 500, Height = 600 };
        var explicitOwner = new Window { Width = 500, Height = 600 };
        railHost.Show();
        explicitOwner.Show();
        try
        {
            Assert.Same(railHost, chip.Drawer.OwnerWindow());
            // Headless Popup falls back to OverlayPopupHost inside railHost; reassigning OwnerWindow
            // proves LeashTabView resolves Drawer.OwnerWindow instead of TopLevel.GetTopLevel(this).
            chip.Drawer.OwnerWindow = () => explicitOwner;
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chip.IsOpen);
            var section = Assert.IsType<LeashTabView>(chip.Drawer.LeashSection);

            Click(FindButton(section, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            Assert.Same(explicitOwner, ask.Owner);
            Assert.Contains(ask, explicitOwner.OwnedWindows);
            LeashAskWindow.CloseCurrent();

            Click(Assert.IsType<Button>(section.HelpHost.Child));
            var explain = Assert.Single(explicitOwner.OwnedWindows.OfType<LeashExplainWindow>());
            Assert.Same(explicitOwner, explain.Owner);
            Assert.Equal(WindowStartupLocation.CenterOwner, explain.WindowStartupLocation);
        }
        finally
        {
            LeashAskWindow.CloseCurrent();
            foreach (var w in explicitOwner.OwnedWindows.ToArray()) w.Close();
            foreach (var w in railHost.OwnedWindows.ToArray()) w.Close();
            explicitOwner.Close();
            railHost.Close();
            LeashHead.Service = oldLeash;
        }
    });

    [Fact]
    public void PageHostedLeashTabViewLookAndHelpFallBackToTopLevelWindow() => AvaloniaTestDispatcher.Run(() =>
    {
        Init();
        var leash = ServiceWithOffer();
        var page = new LeashTabView(() => leash);
        var host = new Window { Content = page, Width = 700, Height = 600 };
        host.Show();
        try
        {
            page.OnShown();
            Dispatcher.UIThread.RunJobs();

            Click(FindButton(page, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            Assert.True(ask.IsVisible);
            Assert.Same(host, ask.Owner);
            Assert.Contains(ask, host.OwnedWindows);
            Assert.Equal(WindowStartupLocation.CenterOwner, ask.WindowStartupLocation);
            LeashAskWindow.CloseCurrent();

            Click(FindButton(page, "leash-help:leashed"));
            var explain = Assert.Single(host.OwnedWindows.OfType<LeashExplainWindow>());
            Assert.True(explain.IsVisible);
            Assert.Same(host, explain.Owner);
            Assert.Equal(WindowStartupLocation.CenterOwner, explain.WindowStartupLocation);
        }
        finally
        {
            LeashAskWindow.CloseCurrent();
            foreach (var w in host.OwnedWindows.ToArray()) w.Close();
            host.Close();
        }
    });
}
