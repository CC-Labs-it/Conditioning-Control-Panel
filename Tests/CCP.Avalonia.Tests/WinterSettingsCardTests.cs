using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class WinterSettingsCardTests
{
    private sealed class WinterScope : IDisposable
    {
        private readonly Func<DateTime> _clock = WinterSeason.Clock;
        private readonly Func<bool>? _ambient = WinterSeason.AllowAmbientLoopsProvider;
        private readonly Func<bool>? _engine = CoreSession.IsEngineRunningProvider;
        private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
        private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-winter-card-" + Guid.NewGuid().ToString("N"));
        public Window? Host;

        public WinterScope(DateTime? now = null, bool ensureApp = true)
        {
            if (ensureApp && Application.Current is null)
                Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            System.IO.Directory.CreateDirectory(_dir);
            var settings = new SettingsService(System.IO.Path.Combine(_dir, "settings.json"));
            CoreSettings.ServiceProvider = () => settings;
            if (now.HasValue) WinterSeason.Clock = () => now.Value;
            WinterSeason.SetServer(true, null, null);
        }

        public Window Show(Control content)
        {
            Host = new Window { Content = content };
            Host.Show();
            Dispatcher.UIThread.RunJobs();
            return Host;
        }

        public void Dispose()
        {
            Host?.Close();
            WinterSeason.Clock = _clock;
            WinterSeason.AllowAmbientLoopsProvider = _ambient;
            CoreSession.IsEngineRunningProvider = _engine;
            WinterSeason.SetServer(true, null, null);
            CoreSettings.ServiceProvider = _provider;
            try { System.IO.Directory.Delete(_dir, true); } catch { }
        }
    }

    [Fact]
    public void BuildingCard_DoesNotCrashOrClobberSavedSettings() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current;
        // Opposite of every XAML default (30a8e20b7a regression guard).
        (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.WinterSoundsMuted) = (false, false, true, true);

        var card = new WinterSettingsCard();
        scope.Show(card);

        Assert.False(s.WinterLook || s.WinterSnowfall);
        Assert.True(s.WinterHeavySnow && s.WinterSoundsMuted);
        Assert.False(card.FindControl<CheckBox>("ChkWinterLook")!.IsChecked);
        Assert.False(card.FindControl<CheckBox>("ChkWinterSnowfall")!.IsChecked);
        Assert.True(card.FindControl<CheckBox>("ChkWinterHeavy")!.IsChecked);
        Assert.False(card.FindControl<CheckBox>("ChkWinterSounds")!.IsChecked); // inverse of Muted
    });

    [Fact]
    public void CardVisibility_FollowsSeasonActive_AndUpdatesLive() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterScope(new DateTime(2027, 1, 7)); // outside built-in window
        var card = new WinterSettingsCard();
        scope.Show(card);
        Assert.False(card.IsVisible);

        WinterSeason.SetServer(true, new DateTime(2027, 1, 1), new DateTime(2027, 1, 10));
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsVisible);

        WinterSeason.SetServer(false, new DateTime(2027, 1, 1), new DateTime(2027, 1, 10));
        Dispatcher.UIThread.RunJobs();
        Assert.False(card.IsVisible);
    });

    [Fact]
    public void TogglingEachCheckbox_UpdatesSettings_AndRaisesChangeNotifications() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterScope(new DateTime(2026, 12, 20));
        var s = CoreSettings.Current;
        (s.WinterLook, s.WinterSnowfall, s.WinterHeavySnow, s.WinterSoundsMuted) = (true, true, false, false);
        var card = new WinterSettingsCard();
        scope.Show(card);

        int seasonChanges = 0, muteChanges = 0;
        Action onSeason = () => seasonChanges++, onMute = () => muteChanges++;
        WinterSeason.Changed += onSeason;
        WinterAudio.MutedChanged += onMute;
        try
        {
            var chkLook = card.FindControl<CheckBox>("ChkWinterLook")!;
            var chkSnow = card.FindControl<CheckBox>("ChkWinterSnowfall")!;
            var chkHeavy = card.FindControl<CheckBox>("ChkWinterHeavy")!;
            var chkSounds = card.FindControl<CheckBox>("ChkWinterSounds")!;
            chkLook.IsChecked = false; Dispatcher.UIThread.RunJobs();
            Assert.False(s.WinterLook); Assert.Equal(1, seasonChanges);
            chkSnow.IsChecked = false; Dispatcher.UIThread.RunJobs();
            Assert.False(s.WinterSnowfall); Assert.Equal(2, seasonChanges);
            chkHeavy.IsChecked = true; Dispatcher.UIThread.RunJobs();
            Assert.True(s.WinterHeavySnow); Assert.Equal(3, seasonChanges);
            chkSounds.IsChecked = false; Dispatcher.UIThread.RunJobs();
            Assert.True(s.WinterSoundsMuted && WinterAudio.Muted);
            Assert.Equal((1, 4), (muteChanges, seasonChanges));
            WinterAudio.Muted = false; Dispatcher.UIThread.RunJobs();
            Assert.True(chkSounds.IsChecked); Assert.Equal(2, muteChanges);
        }
        finally { WinterSeason.Changed -= onSeason; WinterAudio.MutedChanged -= onMute; }
    });

    [Fact]
    public void GeneralSettingsSection_HostsWinterCard_AndRefreshesOnSectionShown() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new WinterScope(new DateTime(2026, 6, 1));
        var section = new GeneralSettingsSection();
        scope.Show(section);
        var card = section.GetLogicalDescendants().OfType<WinterSettingsCard>().SingleOrDefault();
        Assert.NotNull(card);
        Assert.False(card!.IsVisible);
        WinterSeason.Clock = () => new DateTime(2026, 12, 24);
        section.OnSectionShown();
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsVisible);
    });

    [Fact]
    public void PanicAndStopSubsets_IncludeWinter_AndRaiseWinterSeasonPanic()
    {
        Assert.Contains("winter", MainShellWindow.BlinkStopIds);
        Assert.Contains("winter", RemoteStopPass.RemoteStopIds);
        int panics = 0; Action onPanic = () => panics++;
        WinterSeason.Panic += onPanic;
        try { PanicSurfaces.All.Single(s => s.Id == "winter").Stop(null); Assert.Equal(1, panics); }
        finally { WinterSeason.Panic -= onPanic; }
    }

    [Fact]
    public void SeedWinter_ConnectsMotionGate_AndStandsDownForTheShowOrALockdown()
    {
        using var scope = new WinterScope(new DateTime(2026, 12, 20), ensureApp: false);
        var s = CoreSettings.Current;
        // WPF MotionFx.QuietRule(show, lockdown) has no Auto performance input (ccp-bugs #1808).
        (s.WinterLook, s.WinterSnowfall, s.GentleVisuals, s.AutoPerformanceMode) = (true, true, false, false);
        int changes = 0; Action onChanged = () => changes++;
        var (oldLd, oldRunning) = (LockdownService.Current, LockdownService.RunningChanged);
        var ld = LockdownService.Current = new LockdownService();
        App.SeedWinter();
        WinterSeason.Changed += onChanged;
        try
        {
            AmbientFxCanvas.Env.RaiseMotionGateChanged(); Assert.Equal(1, changes);
            Assert.True(AmbientFxCanvas.Env.AllowAmbientLoops);   // so the stand-down asserts mean something
            Assert.True(WinterSeason.SnowfallOn);
            CoreSession.IsEngineRunningProvider = () => true; Assert.False(WinterSeason.SnowfallOn);
            CoreSession.IsEngineRunningProvider = () => false; Assert.True(WinterSeason.SnowfallOn);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.Equal(2, changes);
            Assert.False(WinterSeason.SnowfallOn);
            ld.Deactivate();
            Assert.Equal(3, changes);
            Assert.True(WinterSeason.SnowfallOn);
        }
        finally
        {
            WinterSeason.Changed -= onChanged;
            AmbientFxCanvas.Env.MotionGateChanged -= WinterSeason.RaiseChanged;
            if (ld.IsActive) ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = oldLd;
            LockdownService.RunningChanged = oldRunning;
        }
    }
}
