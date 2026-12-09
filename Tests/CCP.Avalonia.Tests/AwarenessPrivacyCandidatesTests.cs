using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using Xunit;

namespace CCP.Avalonia.Tests;

public class AwarenessPrivacyCandidatesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RetainedAppsCanBePickedWithoutKeywordTriggers(bool allow) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("ccp-candidates-").FullName;
        var path = Path.Combine(dir, "ledger.json");
        var now = DateTime.Now;
        var previous = AwarenessLive.Ledger;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.KeywordTriggersEnabled = false;
        CoreSettings.Current.AwarenessTitleAllowList = new();
        CoreSettings.Current.AwarenessDenyList = new();
        CoreSettings.Current.AwarenessDenySeeded = true;
        MainShellWindow? shell = null;
        try
        {
            using (var seed = new ActivityLedger(path, () => now, () => 30))
            {
                seed.Start();
                seed.NoteFocus("retained-app", "test", ActivityCategory.Unknown, now.AddMinutes(-5));
                seed.NoteFocusEnd(now.AddMinutes(-4));
                seed.SaveNow();
            }
            using var ledger = new ActivityLedger(path, () => now, () => 30);
            ledger.Start();
            AwarenessLive.Ledger = ledger;
            Assert.Empty(ledger.RecentTransitions); // cold launch, persisted source only
            shell = new MainShellWindow();
            shell.Show();
            var vm = new AwarenessPrivacyViewModel(() => shell);
            if (allow) vm.AllowPageTitles = true;
            else vm.AddDenyCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            var picker = Assert.Single(shell.OwnedWindows.OfType<AwarenessAppPickerDialog>());
            var rows = picker.FindControl<ItemsControl>("ItemList")!.ItemsSource!.Cast<AwarenessPickRow>();
            var row = Assert.Single(rows, r => r.Raw == "retained-app");
            Assert.False(row.IsListed); // offering a candidate never widens either list
            row.IsListed = true;
            picker.FindControl<Button>("BtnSave")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await vm.Pending;
            for (var i = 0; i < 100 && !(allow ? CoreSettings.Current.AwarenessTitleAllowList : CoreSettings.Current.AwarenessDenyList).Contains("retained-app"); i++)
            { Dispatcher.UIThread.RunJobs(); await Task.Yield(); }
            Assert.Contains("retained-app", allow ? CoreSettings.Current.AwarenessTitleAllowList : CoreSettings.Current.AwarenessDenyList);
        }
        finally
        {
            shell?.Close();
            AwarenessLive.Ledger = previous;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public void KeywordRingFeedsSeenAndCandidates()
    {
        var previousProvider = CoreSettings.ServiceProvider;
        var ring = (System.Collections.Generic.LinkedList<string>)typeof(KeywordAudioRuntime).GetField("_seenApps", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(KeywordTriggerHead.Engine)!;
        var prior = ring.ToArray();
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            var s = CoreSettings.Current;
            s.KeywordTriggersEnabled = true;
            s.AwarenessDenySeeded = true;
            s.AwarenessDenyList = new();
            ring.Clear();
            ring.AddFirst("ring-test-app");
            var vm = new AwarenessPrivacyViewModel(() => null);
            Assert.Contains(vm.SeenApps, c => c.Label == "ring-test-app");
            Assert.Contains("ring-test-app", AwarenessPrivacyViewModel.Candidates(Array.Empty<string>()));
            s.AwarenessDenyList = new() { "ring-test-app" };
            vm.Sync();
            Assert.DoesNotContain(vm.SeenApps, c => c.Label == "ring-test-app");
            Assert.DoesNotContain("ring-test-app", AwarenessPrivacyViewModel.Candidates(s.AwarenessDenyList));
        }
        finally
        {
            ring.Clear();
            foreach (var app in prior) ring.AddLast(app);
            CoreSettings.ServiceProvider = previousProvider;
        }
    }

    [Fact]
    public void TransitionCandidatesAreSanitizedExcludedDeduplicatedAndCapped()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-candidates-").FullName;
        var previous = AwarenessLive.Ledger;
        var now = DateTime.Now;
        using var ledger = new ActivityLedger(Path.Combine(dir, "ledger.json"), () => now, () => 30);
        var ring = (System.Collections.Generic.LinkedList<string>)typeof(KeywordAudioRuntime).GetField("_seenApps", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(KeywordTriggerHead.Engine)!;
        var priorRing = ring.ToArray();
        try
        {
            // What a full run left behind once (load flake, 9 Dec): the real foreground app in the keyword ring.
            ring.AddFirst("chrome");
            ledger.Start();
            AwarenessLive.Ledger = ledger;
            for (var i = 0; i < 50; i++)
                ledger.NoteFocus($"app{i}.exe", "test", ActivityCategory.Unknown, now.AddSeconds(i));
            // Candidates also reads two live sources first and last (WPF AwarenessAppCandidates.Gather):
            // the legacy poll's CurrentServiceName, which Stop() keeps, so any earlier test that ran
            // the poll for a tick leaves the real foreground app there, and the keyword ring. Listing
            // them keeps this test about the ledger's order, exclusion, dedupe and cap.
            var result = AwarenessPrivacyViewModel.Candidates(new[] { "  APP0.EXE  " }.Concat(LiveSources()));
            Assert.Equal(Enumerable.Range(1, 40).Select(i => $"app{i}.exe"), result);
            var tail = AwarenessPrivacyViewModel.Candidates(Enumerable.Range(0, 45).Select(i => $"APP{i}.EXE").Concat(LiveSources()));
            Assert.Equal(Enumerable.Range(45, 5).Select(i => $"app{i}.exe"), tail);

        }
        finally
        {
            ring.Clear();
            foreach (var app in priorRing) ring.AddLast(app);
            AwarenessLive.Ledger = previous; ledger.Dispose(); Directory.Delete(dir, true);
        }
    }

    private static string[] LiveSources() =>
        new[] { ConditioningControlPanel.Avalonia.App.WindowAwareness.CurrentServiceName }
            .Concat(KeywordTriggerHead.Engine.GetRecentForegroundApps())
            .Where(app => !string.IsNullOrWhiteSpace(app)).ToArray();
}
