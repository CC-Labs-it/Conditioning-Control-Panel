using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Readable Rows on the tab pages of lane R3 (parity push 2026-12-09): each page reads as its WPF 7.4.5
/// twin, every option row a <see cref="RowLabel"/> with its WPF emblem, and no pre-7.4 hand-styled label
/// (13 px SemiBold TextBlock) is left in an option row. With CCP_TEST_EVIDENCE_DIR set, each page is also
/// drawn whole at 1100 px wide for the eye check.
/// </summary>
public sealed class TabRowsR3Tests
{
    private static void Boot()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    internal static Control Make(string page) => page switch
    {
        "BambiTakeoverTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView(),
        "HapticsTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.HapticsTabView(),
        "AwarenessTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.AwarenessTabView(),
        "LockdownTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.LockdownTabView(),
        "ChasterTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.ChasterTabView(),
        "RemoteControlTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.RemoteControlTabView(),
        "SheListeningTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.SheListeningTabView(),
        "SettingsTabView" => new global::ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView(),
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    };

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>
    /// The Dollhouse setup rows (WPF 7.4.5 16876c9d44), checked as TEXT: building ChaosHubWindow starts its
    /// menu music, and a render test must be silent (AGENTS.md), so the window is never constructed here.
    /// </summary>
    [Fact]
    public void Dollhouse_setup_rows_wear_readable_rows_checked_as_text()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Chaos", "ChaosHubWindow.axaml"));
        Assert.Contains("<StackPanel x:Name=\"SetupBody\" rows:RowHue.Hue=\"#FFE84393\">", xaml);
        var labels = System.Text.RegularExpressions.Regex.Matches(xaml, "<rows:RowLabel [^>]*Emblem=\"\\w+\"");
        Assert.Equal(20, labels.Count);
        foreach (var chk in new[] { "ChkShake", "ChkFlashes", "ChkSkiaFx", "ChkPinTop", "ChkSharedHost", "ChkAnnouncer",
                     "ChkNarrative", "ChkBackdrop", "ChkTunnel", "ChkDarters", "ChkBoonDraft", "ChkCurses" })
        {
            Assert.Contains($"IsOn=\"{{Binding #{chk}.IsChecked}}\"", xaml);
            Assert.DoesNotMatch($"<CheckBox x:Name=\"{chk}\"[^>]*Content=", xaml);
        }
        foreach (var old in new[] { "Text=\"Length\" Theme=\"{StaticResource Lbl}\"", "Text=\"Toy 1\" Theme=\"{StaticResource Lbl}\"",
                     "Text=\"Effect intensity\" Foreground", "Text=\"Backdrop opacity\" Foreground", "Text=\"Loops\" Foreground" })
            Assert.DoesNotContain(old, xaml);
    }

    /// <summary>The page's option rows as WPF 7.4.5 writes them (RowLabels in the page's own markup).</summary>
    [Theory]
    [InlineData("BambiTakeoverTabView", 27)]
    [InlineData("HapticsTabView", 21)]
    [InlineData("AwarenessTabView", 10)]
    [InlineData("LockdownTabView", 10)]
    [InlineData("ChasterTabView", 5)]
    [InlineData("RemoteControlTabView", 5)]
    [InlineData("SheListeningTabView", 2)]
    [InlineData("SettingsTabView", 1)]
    public Task Page_reads_as_its_WPF_rows(string page, int rowLabels) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var view = Make(page);
        var window = new Window { Width = 1100, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var labels = view.GetLogicalDescendants().OfType<RowLabel>().ToList();
            Assert.True(rowLabels == labels.Count, $"{labels.Count} labels: " + string.Join(" | ", labels.Select(l => l.Text)));
            Assert.All(labels, l => Assert.NotNull(l.Emblem));
            Assert.All(labels, l => Assert.False(string.IsNullOrWhiteSpace(l.ShownText), "a row label drew no text"));

            // No pre-7.4 label left: a 13 px SemiBold TextBlock sitting directly in an option row grid.
            var oldLabels = view.GetLogicalDescendants().OfType<TextBlock>()
                .Where(t => t.Parent is Grid g && g.MinHeight >= 46 && t.FontSize == 13 && t.FontWeight == global::Avalonia.Media.FontWeight.SemiBold)
                .Select(t => t.Text).ToList();
            Assert.Empty(oldLabels);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                view.Measure(new Size(1100, double.PositiveInfinity));
                window.Height = Math.Max(400, Math.Ceiling(view.DesiredSize.Height));
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                using (var frame = window.CaptureRenderedFrame())
                    frame?.Save(Path.Combine(evidence, $"{page}.png"));

                // Second still with every fold open, so the rows behind a fold get an eye check too.
                foreach (var ex in view.GetLogicalDescendants().OfType<Expander>()) ex.IsExpanded = true;
                foreach (var fold in view.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Views.Features.MoreFold>()) fold.IsOpen = true;
                Dispatcher.UIThread.RunJobs();
                view.InvalidateMeasure();
                view.Measure(new Size(1100, double.PositiveInfinity));
                window.Height = Math.Max(400, Math.Ceiling(view.DesiredSize.Height));
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                using (var open = window.CaptureRenderedFrame())
                    open?.Save(Path.Combine(evidence, $"{page}-open.png"));

                // Settings: its one row (the Home click choice) lives in a popup, drawn on its own.
                if (view.FindControl<Border>("ClickChoiceBody") is { } body)
                {
                    var popup = view.FindControl<global::Avalonia.Controls.Primitives.Popup>("ClickChoicePopup")!;
                    popup.Child = null;
                    var still = new Window { Width = 320, Height = 400, Content = body, SizeToContent = SizeToContent.Height };
                    still.Show();
                    Dispatcher.UIThread.RunJobs();
                    using (var frame = still.CaptureRenderedFrame())
                        frame?.Save(Path.Combine(evidence, $"{page}-clickchoice.png"));
                    still.Close();
                }
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>The side card is the Live Preview frame (WPF 7.4.5): dark ground, the scene host inside,
    /// and the mod art parked in Tag so nothing shows behind the preview.</summary>
    [Theory]
    [InlineData("BambiTakeoverTabView", "TakeoverSideArt", "takeover", false)]
    [InlineData("HapticsTabView", "HapticsSideArt", "haptics", true)]
    [InlineData("SheListeningTabView", "SheListeningSideArt", "voice", false)]
    public Task Side_card_hosts_the_live_preview(string page, string card, string scene, bool wakes) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var view = Make(page);
        var window = new Window { Width = 1100, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var frame = view.FindControl<Border>(card)!;
            var preview = Assert.IsType<global::ConditioningControlPanel.Controls.Preview.EffectPreview>(frame.Child);
            Assert.Equal(scene, preview.Scene);
            Assert.Equal(wakes, preview.WakeOnPageInput);
            Assert.Equal(global::Avalonia.Media.Color.Parse("#06050D"), Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(frame.Background).Color);
            Assert.IsNotType<global::Avalonia.Media.ImageBrush>(frame.Background);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    // WPF 04e98156d9: the editor's one option row (duration) is a Readable Row with the Long emblem.
    [Fact]
    public Task Session_editor_duration_is_a_readable_row() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var editor = new global::ConditioningControlPanel.Avalonia.Views.Windows.SessionEditorWindow(
            new global::ConditioningControlPanel.Models.TimelineSession());
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            var label = Assert.Single(editor.GetLogicalDescendants().OfType<RowLabel>());
            Assert.Equal(global::ConditioningControlPanel.Emblems.EmblemKind.Long, label.Emblem);
            Assert.NotNull(editor.FindControl<RowValue>("TxtDurationValue"));
            Assert.True(label.FindLogicalAncestorOfType<Grid>()!.MinHeight >= 46);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                Dispatcher.UIThread.RunJobs();
                using var frame = editor.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "SessionEditorWindow.png"));
            }
        }
        finally { editor.Close(); }
        return Task.CompletedTask;
    });
}
