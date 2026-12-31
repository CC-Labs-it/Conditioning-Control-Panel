using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.ProfileCard.cs:328-341,357-367: the Showcase's "Next up" line names the
/// first still-locked achievement, skipping hidden and patron-exclusive ones, mod-aware.</summary>
public sealed class ProfileNextUpTests
{
    [Fact]
    public Task NextUpNamesTheFirstLockedFreeAchievement() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = (CoreSettings.ServiceProvider, CoreMods.MakeModAwareProvider);
        var settings = new SettingsService();
        MainShellWindow? shell = null;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.OfflineMode = true;
            CoreMods.MakeModAwareProvider = text => "mod:" + text;
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("discord");
            await Task.Yield();
            var line = shell.ProfilePage!.FindControl<TextBlock>("TxtProfileNextUp")!;

            var free = Achievement.All.Values.Where(a => !a.IsHidden && !a.IsExclusive).ToList();
            var firstHidden = Achievement.All.Values.First(a => a.IsHidden || a.IsExclusive);
            shell.UpdateProfileShowcase(1, free.Count, new HashSet<string> { free[0].Id });
            Assert.True(line.IsVisible);
            Assert.Equal(Loc.GetF("profile_showcase_next_up", "mod:" + free[1].Name), line.Text);

            // Everything free unlocked: nothing is next, hidden/exclusive entries never are.
            var all = free.Select(a => a.Id).ToHashSet();
            Assert.DoesNotContain(firstHidden.Id, all);
            shell.UpdateProfileShowcase(free.Count, free.Count, all);
            Assert.False(line.IsVisible);
            Assert.Equal(string.Empty, line.Text);

            // Someone else's card hands no list: hidden, as WPF.
            shell.UpdateProfileShowcase(3, free.Count, null);
            Assert.False(line.IsVisible);
        }
        finally
        {
            try { shell?.Close(); Dispatcher.UIThread.RunJobs(); }
            finally { (CoreSettings.ServiceProvider, CoreMods.MakeModAwareProvider) = old; }
        }
    });
}
