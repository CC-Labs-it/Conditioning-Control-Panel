using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;
using Row = ConditioningControlPanel.Avalonia.Controls.WpfItemWheel.Row;

namespace CCP.Avalonia.Tests;

/// <summary>Lane zdesk2: a list that ports a WPF ListBox with WPF's default item scrolling (CanContentScroll, a
/// VirtualizingStackPanel with ScrollUnit Item) moves SystemParameters.WheelScrollLines = 3 rows a notch, the top row
/// aligned, where Avalonia moved every list 50 DIP (48 since zdesk1).</summary>
public sealed class WpfItemWheelTests
{
    private static Row[] Uniform(int count, double h) => Enumerable.Range(0, count).Select(i => new Row(i, i * h, h)).ToArray();

    [Fact]
    public void A_whole_notch_moves_three_rows_and_lands_aligned()
    {
        var rows = Uniform(20, 30);
        Assert.Equal(90, WpfItemWheel.Target(rows, 0, -1));
        Assert.Equal(180, WpfItemWheel.Target(rows, 90, -1));
        Assert.Equal(90, WpfItemWheel.Target(rows, 180, 1));
        Assert.Equal(0, WpfItemWheel.Target(rows, 30, 1));     // never above the first row
        Assert.Equal(180, WpfItemWheel.Target(rows, 0, -2));   // a two-notch message moves six rows
        // a viewer left between rows (its scrollbar was dragged) counts the half-hidden row as the top one
        Assert.Equal(120, WpfItemWheel.Target(rows, 45, -1));
        Assert.Equal(0, WpfItemWheel.Target(rows, 45, 1));
        Assert.Equal(30, WpfItemWheel.Target(rows, 105, 1));
    }

    [Fact]
    public void Rows_of_different_heights_move_by_count_not_by_pixels()
    {
        var rows = new[] { new Row(0, 0, 20), new Row(1, 20, 60), new Row(2, 80, 20), new Row(3, 100, 40), new Row(4, 140, 20) };
        Assert.Equal(100, WpfItemWheel.Target(rows, 0, -1));
        Assert.Equal(20, WpfItemWheel.Target(rows, 140, 1));
    }

    [Fact]
    public void A_row_past_the_realised_ones_is_reached_by_the_average_pitch_and_a_touchpad_moves_its_share()
    {
        var realised = new[] { new Row(10, 300, 30), new Row(11, 330, 30), new Row(12, 360, 30) };
        Assert.Equal(390, WpfItemWheel.Target(realised, 300, -1));   // row 13 = last top + pitch
        Assert.Equal(210, WpfItemWheel.Target(realised, 300, 1));    // row 7 = first top - 3 pitches
        Assert.Equal(300 + 0.25 * 3 * 30, WpfItemWheel.Target(realised, 300, -0.25));
        Assert.Null(WpfItemWheel.Target(Array.Empty<Row>(), 0, -1));
        Assert.Equal(3, WpfItemWheel.WheelScrollLines);
    }

    private static void Setup()
    {
        var builder = global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp();
        if (Application.Current == null)
            builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        else
            builder.AfterSetupCallback(builder);
        WpfWheelStep.Install();
    }

    private static PointerWheelEventArgs Wheel(Control source, TopLevel root, double dy) =>
        new(source, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), root, default, 0, default, KeyModifiers.None, new Vector(0, dy));

    [Fact]
    public void A_ListBox_moves_three_rows_a_notch_and_hands_the_end_on() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var list = new ListBox { Height = 200, Width = 300, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = Enumerable.Range(0, 40).Select(i => "Row " + i).ToArray(),
            ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, Height = 30 }) };
        list.Styles.Add(new global::Avalonia.Styling.Style(x => global::Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        { Setters = { new global::Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(0)), new global::Avalonia.Styling.Setter(ListBoxItem.MinHeightProperty, 0d) } });
        WpfItemWheel.ThreeRows(list);
        var window = new Window { Content = list, Width = 400, Height = 300 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var sv = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            var row = (Control)list.ContainerFromIndex(1)!;
            double pitch = row.Bounds.Height;
            Assert.Equal(30, pitch, 3);
            var down = Wheel(row, window, -1);
            row.RaiseEvent(down);
            Assert.True(down.Handled);
            Assert.Equal(3 * pitch, sv.Offset.Y, 3);
            row.RaiseEvent(Wheel(row, window, -1));
            Assert.Equal(6 * pitch, sv.Offset.Y, 3);
            row.RaiseEvent(Wheel(row, window, 1));
            Assert.Equal(3 * pitch, sv.Offset.Y, 3);

            double max = sv.Extent.Height - sv.Viewport.Height;
            sv.Offset = sv.Offset.WithY(max); Dispatcher.UIThread.RunJobs();
            var atEnd = Wheel(row, window, -1);
            row.RaiseEvent(atEnd);
            Assert.Equal(max, sv.Offset.Y, 3);   // nothing left: the notch went on to the presenter (and its chaining)
        }
        finally { window.Close(); }
    });

    [Fact]
    public void The_grouped_phrase_list_moves_three_rows_a_notch_a_header_counting_as_one() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var oldProvider = global::ConditioningControlPanel.CoreSettings.ServiceProvider;
        var service = new global::ConditioningControlPanel.Services.SettingsService();   // the CCP_USERDATA_DIR sandbox
        global::ConditioningControlPanel.CoreSettings.ServiceProvider = () => service;
        var seeded = Enumerable.Range(0, 40).Select(i => new global::ConditioningControlPanel.Models.CustomCompanionPhrase
            { Id = "wheel-probe-" + i, Text = "Wheel probe " + i, Enabled = true, Category = i < 5 ? "Probe A" : "Probe B" }).ToList();
        service.Current.CustomCompanionPhrases.AddRange(seeded);
        CompanionPhraseEditorDialog? dialog = null;
        try
        {
            dialog = new CompanionPhraseEditorDialog { Height = 600 };
            dialog.Show(); Dispatcher.UIThread.RunJobs();
            var list = dialog.FindControl<ItemsControl>("PhraseList")!;
            var sv = Assert.IsType<ScrollViewer>(list.Parent);
            Assert.True(sv.Extent.Height > sv.Viewport.Height, "the built-in phrases overflow the list");
            var rows = list.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains("phraserow") || b.Classes.Contains("phrasehead"))
                .Select(b => (B: b, Top: b.TranslatePoint(default, (Visual)sv.Content!)!.Value.Y - b.Margin.Top))
                .OrderBy(r => r.Top).ToList();
            Assert.True(rows[0].B.Classes.Contains("phrasehead"));
            var source = rows[1].B;
            source.RaiseEvent(Wheel(source, dialog, -1));
            Assert.Equal(Math.Min(rows[3].Top, sv.Extent.Height - sv.Viewport.Height), sv.Offset.Y, 3);
        }
        finally
        {
            dialog?.Close();
            foreach (var p in seeded) service.Current.CustomCompanionPhrases.Remove(p);
            global::ConditioningControlPanel.CoreSettings.ServiceProvider = oldProvider;
        }
    });

    private static string Head()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "CCP.Avalonia"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, "CCP.Avalonia");
    }

    /// <summary>Each Avalonia port of a WPF ListBox on item scrolling (WPF file named) takes the three-row step.</summary>
    [Theory]
    [InlineData("Views/Controls/Companion/KnowledgeLinksEditor.axaml.cs", "ThreeRows(LstKnowledgeLinks)")]   // KnowledgeLinksEditor.xaml:36
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml.cs", "ThreeRows(ItemsListBox)")]                      // DeeperEditorWindow.xaml:1103
    [InlineData("Views/Dialogs/ModManagerDialog.axaml.cs", "ThreeRows(_modList)")]                           // ModManagerDialog.xaml:97
    [InlineData("Views/Tabs/RemoteControlTabView.axaml.cs", "ThreeRows(LstRemoteCommandLog)")]               // RemoteControlTabView.xaml:418
    [InlineData("Views/Windows/EmiCodexWindow.axaml.cs", "ThreeRows(_chapterList)")]                         // EmiCodexWindow.xaml:85
    [InlineData("Views/Windows/SettingsPaletteWindow.axaml.cs", "ThreeRows(_listResults)")]                  // SettingsPaletteWindow.xaml:103
    [InlineData("Views/Windows/FeatureSettingsPopup.axaml.cs", "ThreeRows(listBox)")]                        // FeatureSettingsPopup.xaml.cs:441
    [InlineData("Views/Dialogs/CompanionPhraseEditorDialog.axaml.cs", "ThreeRows(phraseScroll")]             // CompanionPhraseEditorDialog.xaml:296
    public void An_item_scrolling_list_takes_three_rows(string file, string needle) =>
        Assert.Contains(needle, File.ReadAllText(Path.Combine(Head(), file)));
}
