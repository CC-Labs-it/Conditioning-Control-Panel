using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>Z7B-R #3: the Deeper editor and player markup compared property by property with WPF 7.4.5.
/// Icon stand-ins take WPF's number (FontSize, or the Twemoji Image's Width) where that moves the drawn ink
/// toward WPF's; the typographic −, +, × and ● keep their sizes, because a Fluent icon at WPF's FontSize draws
/// about twice the ink of the Segoe UI character (measured headless: ● 14 = 6 dip, Circle 14 = 14 dip).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class DeeperMarkupPropertyParityTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void SaveStill(Window window, string name)
    {
        if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    private static double SizeOf(Window w, IconKind kind) =>
        w.GetLogicalDescendants().OfType<IconGlyph>().Single(g => g.Kind == kind && g.Name is null or "").Size;

    private static double SizeOf(Window w, string name) => w.FindControl<IconGlyph>(name)!.Size;

    private static double InButton(Window w, string button) =>
        w.FindControl<Button>(button)!.GetLogicalDescendants().OfType<IconGlyph>().Single().Size;

    [Fact]
    public Task EditorIconsAndTooltipsFollowWpf() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement { MediaSource = "*" }, null) { Width = 1400, Height = 900 };
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            editor.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // DeeperEditorWindow.xaml:536 📄 Image 15, :553 🔍 13, :572 📁 FontSize 12, :605 🎬 13, :759 ▶ 13,
            // :850 ▦ 11, :870 ✨ Image 13, :890 📳 Image 13, :980 drawer ▶ 10.
            Assert.Equal(15, SizeOf(editor, IconKind.Document));
            Assert.Equal(13, SizeOf(editor, IconKind.Search));
            Assert.Equal(12, SizeOf(editor, IconKind.FolderOpen));
            Assert.Equal(13, SizeOf(editor, "TxtLinkedMediaIcon"));
            Assert.Equal(13, SizeOf(editor, "PlayPauseGlyph"));
            Assert.Equal(11, SizeOf(editor, IconKind.Grid));
            Assert.Equal(13, SizeOf(editor, IconKind.Sparkle));
            Assert.Equal(13, SizeOf(editor, IconKind.PhoneVibrate));
            Assert.Equal(10, SizeOf(editor, "MetadataDrawerChevron"));
            // Kept: ● FontSize 14 draws a 6 dip dot, the Fluent Circle at 9 a 9 dip one.
            Assert.Equal(9, SizeOf(editor, "TxtDirty"));

            // Player-readable English, character for character (:1091, :1711).
            Assert.Equal("Group by item kind (rules · regions · haptics · effects)",
                ToolTip.GetTip(editor.FindControl<RadioButton>("RbItemsSortKind")!));
            Assert.Equal("How many correct reps are required (1–5).",
                ToolTip.GetTip(editor.FindControl<ComboBox>("CmbSpeakReps")!));

            SaveStill(editor, "deeper-editor-icon-sizes.png");
        }
        finally { editor.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PlayerIconsFollowWpfAndAnEventRowTrimsAsOneLine() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var player = new EnhancementPlayerWindow(null, null) { Width = 1000, Height = 1000 };
        try
        {
            player.Show();
            Dispatcher.UIThread.RunJobs();

            // EnhancementPlayerWindow.xaml: 💧 Image 24, media-type emoji 20, 🔍 13, popup 📄 🌐 ✨ ✕ at 11, ▶ 15,
            // ⏹ 13, 🔊 14, ⧉ 11, 📋 13, 🗑 10. The −/+ (FontSize 13 Bold, 6 dip of ink) keep 12.
            Assert.Equal(24, SizeOf(player, IconKind.Water));
            Assert.Equal(20, SizeOf(player, "MediaTypeIcon"));
            Assert.Equal(13, SizeOf(player, IconKind.Search));
            Assert.Equal(12, SizeOf(player, IconKind.Subtract));
            Assert.Equal(12, SizeOf(player, IconKind.Add));
            Assert.Equal(11, InButton(player, "BtnPickEnhancement"));
            Assert.Equal(11, InButton(player, "BtnLoadUrl"));
            Assert.Equal(11, InButton(player, "BtnCreateNewEnhancement"));
            Assert.Equal(11, InButton(player, "BtnUnloadEnhancement"));
            Assert.Equal(15, SizeOf(player, "TxtPlayPauseGlyph"));
            Assert.Equal(13, SizeOf(player, IconKind.Stop));
            Assert.Equal(14, SizeOf(player, IconKind.Speaker2));
            Assert.Equal(11, SizeOf(player, IconKind.Open));
            Assert.Equal(13, SizeOf(player, IconKind.Clipboard));
            Assert.Equal(10, SizeOf(player, IconKind.Delete));

            // WPF :757-766: rule label and description are two Runs of ONE TextBlock (the line break between them
            // is a space Run on both heads), so a long line ends in
            // one ellipsis inside the * column instead of running under the "open in editor" button.
            var events = player.FindControl<ItemsControl>("LstEvents")!;
            events.ItemsSource = new List<EventLogEntry>
            {
                new()
                {
                    Category = EventLogEntry.EventLogCategory.Action,
                    RuleLabel = "[warm-up rule]",
                    Description = string.Concat(Enumerable.Repeat("pink filter faded in over the region, ", 12)),
                },
            };
            Dispatcher.UIThread.RunJobs();
            player.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var row = events.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Inlines is { Count: 3 });
            Assert.Equal(TextTrimming.CharacterEllipsis, row.TextTrimming);
            Assert.Equal(TextWrapping.NoWrap, row.TextWrapping);
            var label = Assert.IsType<Run>(row.Inlines![0]);
            Assert.Equal("[warm-up rule]", label.Text);
            Assert.Equal(FontWeight.SemiBold, label.FontWeight);
            Assert.Equal(" ", Assert.IsType<Run>(row.Inlines[1]).Text);
            Assert.StartsWith("pink filter", Assert.IsType<Run>(row.Inlines[2]).Text);
            Assert.True(row.Bounds.Width < events.Bounds.Width, $"row {row.Bounds.Width} list {events.Bounds.Width}");
            Assert.Contains(row.TextLayout.TextLines, l => l.HasCollapsed);

            SaveStill(player, "deeper-player-icons-and-event-row.png");
        }
        finally { player.Close(); }
        return Task.CompletedTask;
    });
}
