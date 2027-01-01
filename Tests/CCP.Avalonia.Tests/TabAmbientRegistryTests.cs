using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class TabAmbientRegistryTests
{
    [Fact]
    public Task PremiumRoomRegistersOnceAndParksThroughRealNavigation() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode);
        MainShellWindow? shell = null;
        try
        {
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode) = (MotionLevel.Full, false, false);
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show(); shell.Activate(); Settle();
            var registry = (Dictionary<string, List<AmbientFxCanvas>>)typeof(MainShellWindow)
                .GetField("_tabFxCanvases", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
            var mosaic = shell.Named<SettingsTabView>("SettingsTab")!.FindControl<AmbientFxCanvas>("MosaicFx")!;
            Assert.Contains(mosaic, registry["settings"]);

            // The old Exclusives key reaches Home > Premium, as on WPF. The canvas belongs
            // to that destination, rather than being an orphan outside the shell's governor.
            shell.ShowTab("exclusives"); Settle();
            var view = shell.Named<ExclusivesTabView>("ExclusivesTab")!;
            var room = view.FindControl<AmbientFxCanvas>("ExclusivesAmbientFx")!;
            Assert.True(registry.ContainsKey("premium"));
            Assert.Same(room, Assert.Single(registry["premium"]));
            Assert.True(room.IsTicking);
            Assert.False(mosaic.IsTicking);
            Assert.True(room.Layers.HasFlag(AmbientFxLayers.VaultMotes));
            view.UpdateVaultZones();
            var zones = (VaultZone[])typeof(AmbientFxCanvas).GetField("_vaultZones", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(room)!;
            Assert.NotEmpty(zones);
            Assert.All(zones, z => Assert.True(z.Bounds.Bottom >= 0 && z.Bounds.Top <= room.Bounds.Height));
            var card = view.GetVisualDescendants().OfType<Control>().First(c => c.Name == "ExCard" &&
                c.TranslatePoint(default, room) is { Y: >= 0 } at && at.Y <= room.Bounds.Height);
            var cardRect = new Rect(card.TranslatePoint(default, room)!.Value, card.Bounds.Size);
            Assert.Equal(((ExclusiveCardRow)card.DataContext!).IsLocked ? 1 : 2, zones.Count(z => z.Bounds == cardRect));
            Assert.Contains(zones, z => !z.Diamond && z.Color == global::Avalonia.Media.Color.Parse("#FFC85A"));

            int updates = view.VaultZoneUpdates;
            view.QueueVaultZones(); view.QueueVaultZones(); view.QueueVaultZones();
            Assert.Equal(updates, view.VaultZoneUpdates); // queued, never synchronous
            Settle(); Assert.Equal(updates + 1, view.VaultZoneUpdates);
            updates = view.VaultZoneUpdates;
            shell.InvalidateArrange(); Settle();
            Assert.Equal(updates, view.VaultZoneUpdates); // unrelated window layout
            var scroll = view.FindControl<ScrollViewer>("ContentScroll")!;
            scroll.Offset = new Vector(0, 60); scroll.Offset = new Vector(0, 90);
            Settle(); Assert.True(view.VaultZoneUpdates > updates);
            updates = view.VaultZoneUpdates;
            double roomHeight = room.Bounds.Height;
            view.Height = view.Bounds.Height - 20; Settle();
            Assert.NotEqual(roomHeight, room.Bounds.Height);
            Assert.True(view.VaultZoneUpdates > updates); // actual viewport, not Viewbox scaling
            view.Height = double.NaN; Settle();
            // Headless does not transfer activation between windows. Use Avalonia's real
            // platform notification handlers so the window and ambient gate change together.
            typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, null);
            Assert.False(shell.IsActive);
            Assert.False(room.IsTicking);
            Assert.True(view.IsEffectivelyVisible);
            updates = view.VaultZoneUpdates;
            double oldOffset = scroll.Offset.Y;
            scroll.Offset = new Vector(0, oldOffset + 60); Settle();
            Assert.NotEqual(oldOffset, scroll.Offset.Y);
            view.Height = view.Bounds.Height - 20; Settle();
            Assert.Equal(updates, view.VaultZoneUpdates); // inactive work stays pending
            typeof(WindowBase).GetMethod("HandleActivated", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, null);
            Assert.True(shell.IsActive);
            Assert.True(room.IsTicking);
            Settle(); Assert.Equal(updates + 1, view.VaultZoneUpdates);
            cardRect = new Rect(card.TranslatePoint(default, room)!.Value, card.Bounds.Size);
            zones = (VaultZone[])typeof(AmbientFxCanvas).GetField("_vaultZones", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(room)!;
            Assert.Contains(zones, z => z.Bounds == cardRect); // refreshed to the new scroll position
            view.Height = double.NaN; Settle();
            updates = view.VaultZoneUpdates;
            view.QueueVaultZones(); // queued while shown, executed after leaving
            shell.ShowTab("settings"); Settle();
            Assert.False(room.IsTicking);
            Assert.Equal(updates, view.VaultZoneUpdates);
            view.UpdateVaultZones(); view.QueueVaultZones();
            shell.InvalidateArrange(); Settle();
            Assert.Equal(updates, view.VaultZoneUpdates);
            Assert.True(mosaic.IsTicking);
            settings.MotionLevel = MotionLevel.Reduced;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            // The registry pause survives another visibility change until navigation resumes it.
            view.IsVisible = true; Settle();
            Assert.False(room.IsTicking);
            view.UpdateVaultZones(); view.QueueVaultZones(); Settle();
            Assert.Equal(updates, view.VaultZoneUpdates); // visible but registry-paused
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle();
            Assert.False(room.IsTicking); // recomposition also preserves the registry pause
            shell.ShowTab("premium"); Settle();
            Assert.Equal(AmbientFxLayers.VaultMotes, room.Layers);
            Assert.True(room.IsTicking);
            Assert.Single(registry["premium"]);

            // WPF RefreshAmbientMotion (UiUpdates.cs:2575-2582) parks the current tab's canvas too
            // when ambient loops close, and only the next tab visit resumes it.
            settings.MotionLevel = MotionLevel.Reduced;
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle();
            Assert.False(room.IsTicking);
            shell.ShowTab("premium"); Settle();
            Assert.True(room.IsTicking); // Reduced runs only the few slow vault motes.
            Assert.Equal(AmbientFxLayers.VaultMotes, room.Layers);
            settings.MotionLevel = MotionLevel.Off;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.False(room.IsTicking);
            settings.MotionLevel = MotionLevel.Full;
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle();
            Assert.False(room.IsTicking); // held until the next visit
            shell.ShowTab("premium"); Settle();
            Assert.True(room.IsTicking);
            settings.PerformanceMode = true;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.False(room.IsTicking);

            // WPF retired Play's Rabbit Hole canvas on 2026-09-18: no replacement loop.
            shell.ShowTab("playeyes"); Settle();
            Assert.Empty(shell.Named<PlayTabView>("PlayTab")!.GetVisualDescendants().OfType<AmbientFxCanvas>());
            Assert.False(registry.ContainsKey("play"));
        }
        finally
        {
            shell?.Close(); Settle();
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode) = old;
        }
        return Task.CompletedTask;
    });

    // WPF registers settings (DashboardFx.cs:142,145), enhancements (EnhancementsFx.cs:98) and
    // availablesubjects (SubjectsFx.cs:71); SwitchTabFx (AmbientFx.cs:38) parks every other key.
    [Fact]
    public Task DashboardSkillTreeAndRosterCanvasesRegisterAndParkByTab() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode);
        MainShellWindow? shell = null;
        try
        {
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode) = (MotionLevel.Full, false, false);
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show(); shell.Activate(); Settle();
            var registry = (Dictionary<string, List<AmbientFxCanvas>>)typeof(MainShellWindow)
                .GetField("_tabFxCanvases", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
            var paused = typeof(AmbientFxCanvas).GetField("_paused", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var home = shell.Named<SettingsTabView>("SettingsTab")!;
            var dash = new[] { home.FindControl<AmbientFxCanvas>("MosaicFx")!, home.FindControl<AmbientFxCanvas>("FavoritesDrawerFx")! };
            Assert.Equal(dash, registry["settings"]);

            shell.ShowTab("enhancements"); Settle();
            var tree = shell.Named<EnhancementsTabView>("EnhancementsTab")!.FindControl<AmbientFxCanvas>("SkillTreeFx")!;
            Assert.Same(tree, Assert.Single(registry["enhancements"]));
            Assert.Equal(AmbientFxLayers.DustField, tree.Layers);
            Assert.True(tree.IsTicking);
            Assert.All(dash, c => Assert.True((bool)paused.GetValue(c)!));

            shell.ShowTab("availablesubjects"); Settle();
            var roster = shell.Named<AvailableSubjectsTabView>("AvailableSubjectsTab")!.FindControl<AmbientFxCanvas>("SubjectsAmbientFx")!;
            Assert.Same(roster, Assert.Single(registry["availablesubjects"]));
            Assert.False((bool)paused.GetValue(roster)!);
            Assert.True((bool)paused.GetValue(tree)!);
            Assert.False(tree.IsTicking);

            // WPF registers the Account & Plans copy under "appsettings" (Exclusives.cs:349); here it
            // parks by visibility and the lit pill (ExclusivesTabView.PlansActive) instead.
            shell.ShowTab("appsettings"); Settle();
            var page = shell.Named<AppSettingsTabView>("AppSettingsTab")!;
            page.FocusSection("account"); Settle();
            var plans = page.FindControl<global::ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AccountSettingsSection>("SectionAccount")!
                .FindControl<ExclusivesTabView>("PlansView")!.FindControl<AmbientFxCanvas>("ExclusivesAmbientFx")!;
            Assert.True(plans.IsTicking);
            Assert.False(registry.ContainsKey("appsettings"));

            shell.ShowTab("settings"); Settle();
            Assert.False(plans.IsTicking);
            Assert.All(dash, c => Assert.False((bool)paused.GetValue(c)!));
            Assert.True((bool)paused.GetValue(roster)!);
            // WPF ApplyDashboardFxLoops (DashboardFx.cs:182-185) resumes Home's fog when loops reopen.
            Assert.True(dash[0].IsTicking);
            settings.MotionLevel = MotionLevel.Off;
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle();
            Assert.False(dash[0].IsTicking);
            settings.MotionLevel = MotionLevel.Full;
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle();
            Assert.True(dash[0].IsTicking);
            // WPF resumes only the fog there; the drawer canvas waits for the next visit (SettingsTabView.xaml.cs:73).
            Assert.False(dash[1].IsTicking);
            shell.ShowTab("enhancements"); Settle();
            Assert.Single(registry["enhancements"]); // composed once, never re-registered
            Assert.True(tree.IsTicking);
        }
        finally
        {
            shell?.Close(); Settle();
            (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode) = old;
        }
        return Task.CompletedTask;
    });

    private static void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}
