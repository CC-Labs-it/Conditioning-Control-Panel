using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion.Brain;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit d9 item 3. WPF attaches <c>CompanionWheelRelay</c> to the Engine Room's live-actions feed
/// (EngineRoomDrawer.xaml.cs:19) and to the chat thread (ChatThresholdView.xaml.cs:38): a notch the capped
/// list can still use moves the list, and a notch it cannot use (top going up, bottom going down) moves the
/// page (<c>CompanionWheelLogic.ShouldForward</c>). This head relies on Avalonia's scroll chaining for the
/// same result; these tests drive a real wheel at both ends and in the middle of each list.
/// </summary>
public sealed class CompanionWheelRelayParityTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    /// <summary>Hosts <paramref name="view"/> in a page ScrollViewer with room above and below, then wheels
    /// over <paramref name="listName"/> at its top, its middle and its bottom.</summary>
    private static void AssertWheelRelays(Control view, string listName)
    {
        var page = new ScrollViewer
        {
            Content = new StackPanel { Children = { new Border { Height = 600 }, view, new Border { Height = 2000 } } }
        };
        var window = new Window { Width = 700, Height = 600, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var list = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == listName);
            var inner = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(inner.Extent.Height > inner.Viewport.Height + 40, $"{listName} must overflow for this test");

            // Park the page so the list sits mid-window with room to scroll the page both ways.
            var listTop = list.TranslatePoint(new Point(0, 0), (Visual)page.Content!)!.Value.Y;
            var parked = Math.Max(1, listTop - 200);
            page.Offset = new Vector(0, parked);
            Dispatcher.UIThread.RunJobs();
            Point Centre() => list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height / 2), window)!.Value;
            var at = Centre();
            Assert.True(at.Y > 0 && at.Y < window.Height, $"{listName} centre {at} off screen");

            // Top of the list, wheel up: the list has nothing to give, the page moves up.
            inner.Offset = new Vector(0, 0);
            Dispatcher.UIThread.RunJobs();
            window.MouseWheel(Centre(), new Vector(0, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, inner.Offset.Y);
            Assert.True(page.Offset.Y < parked, $"{listName}: a notch up at the list's top did not scroll the page");

            // Middle of the list, wheel down: the list keeps the notch, the page stays.
            page.Offset = new Vector(0, parked);
            inner.Offset = new Vector(0, (inner.Extent.Height - inner.Viewport.Height) / 2);
            Dispatcher.UIThread.RunJobs();
            var mid = inner.Offset.Y;
            window.MouseWheel(Centre(), new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            Assert.True(inner.Offset.Y > mid, $"{listName}: a usable notch did not move the list");
            Assert.Equal(parked, page.Offset.Y);

            // Bottom of the list, wheel down: the list is spent, the page moves on.
            inner.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            var end = inner.Offset.Y;
            window.MouseWheel(Centre(), new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(end, inner.Offset.Y);
            Assert.True(page.Offset.Y > parked, $"{listName}: a notch down at the list's bottom did not scroll the page");

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                page.Offset = new Vector(0, parked);
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, $"wheel-relay-{listName}.png"));
            }
        }
        finally { window.Close(); }
    }

    [Fact]
    public Task LiveActionsFeedHandsASpentNotchToThePageAtBothEnds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var previousSettings = CoreSettings.ServiceProvider;
        var previousLines = AvApp.AiLiveActions.ToArray();
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            CoreSettings.Current.AiChatEnabled = true;
            CoreSettings.Current.CompanionPrompt.AiProvider = AiProviderType.Local;   // the feed shows for a local engine
            AvApp.AiLiveActions.Clear();
            for (var i = 0; i < 30; i++) AvApp.AiLiveActions.Add($"12:{i:00}  flash fired ({i})");
            var drawer = new EngineRoomDrawer();
            var vm = (EngineRoomVm)drawer.DataContext!;
            vm.Sync();
            vm.IsExpanded = true;
            Assert.True(vm.ShowLiveActions);
            AssertWheelRelays(drawer, "LiveActionsFeed");
            return Task.CompletedTask;
        }
        finally
        {
            AvApp.AiLiveActions.Clear();
            foreach (var line in previousLines) AvApp.AiLiveActions.Add(line);
            CoreSettings.ServiceProvider = previousSettings;
        }
    });

    [Fact]
    public Task ChatThreadHandsASpentNotchToThePageAtBothEnds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var previousSettings = CoreSettings.ServiceProvider;
        var previousBrain = AvApp.Brain;
        var previousAccount = CoreAccount.UnifiedUserId;
        var directory = Directory.CreateTempSubdirectory("ccp-wheel-relay-").FullName;
        ChatThresholdViewModel? vm = null;
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            CoreSettings.Current.UseCompanionBrain = true;
            CoreSettings.Current.AiChatEnabled = true;
            CoreAccount.UnifiedUserId = "wheel-relay-test";
            CoreSettings.Current.CompanionPrompt.AiProvider = AiProviderType.Cloud;
            using var brain = new CompanionBrain(new AiService("http://127.0.0.1:1"),
                memory: new MemoryStore(Path.Combine(directory, "memory.json")),
                store: new CompanionSessionStore(Path.Combine(directory, "session.json"), Path.Combine(directory, "legacy.json")));
            AvApp.Brain = brain;
            var longLine = string.Join(' ', Enumerable.Repeat("a long line that wraps across the thread", 20));
            for (var i = 0; i < 4; i++) brain.Session.Append(TurnKind.AssistantChat, longLine);
            vm = ChatThresholdViewModel.CreateLive();
            AssertWheelRelays(new ChatThresholdView { ViewModel = vm }, "ThreadList");
            return Task.CompletedTask;
        }
        finally
        {
            vm?.Detach();
            AvApp.Brain = previousBrain;
            CoreAccount.UnifiedUserId = previousAccount;
            CoreSettings.ServiceProvider = previousSettings;
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    });
}
