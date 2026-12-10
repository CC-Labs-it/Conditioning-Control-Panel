using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Emblems;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Settings > Devices > "Panic key &amp; shortcuts" (WPF DevicesSettingsSection.xaml SafetyCard): each row is a
/// RowLabel with WPF's loc key and emblem, in WPF's order, and its button reads what WPF's code paints there.</summary>
public sealed class DevicesShortcutRowsTests
{
    [Fact]
    public void TheShortcutRowsReadAsWpfLabelsThem() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var section = new DevicesSettingsSection();
        var window = new Window { Width = 1100, Height = 3200, Content = new ScrollViewer { Content = section } };
        try
        {
            window.Show();
            section.SyncFromSettings();
            Dispatcher.UIThread.RunJobs();
            var card = section.FindControl<Border>("SafetyCard")!;
            var labels = card.GetVisualDescendants().OfType<RowLabel>().Select(l => (l.Text, l.Emblem)).ToList();
            Assert.Equal(new (string?, EmblemKind?)[]
            {
                (Loc.Get("btn_escape"), EmblemKind.Safe),
                (Loc.Get("setting_panic_overrides_all"), EmblemKind.Safe),
                (Loc.Get("setting_pause_key"), EmblemKind.Safe),
                (Loc.Get("setting_no_panic"), EmblemKind.Safe),
                (Loc.Get("tooltip_change_chat_shortcut"), EmblemKind.Click),
                (Loc.Get("tooltip_change_camera_shortcut"), EmblemKind.Cam),
            }, labels);
            // Drawn as WPF's RowLabel draws them: with an emblem the leading emoji goes ("🔑 Escape" reads "Escape").
            Assert.Equal(new[] { "Escape", "No Panic" },
                card.GetVisualDescendants().OfType<RowLabel>().Where(l => l.Text is { } t && (t == Loc.Get("btn_escape") || t == Loc.Get("setting_no_panic")))
                    .Select(l => l.ShownText).Select(t => t.Trim()));

            // The No Panic consequence line keeps WPF's leading warning sign, as a glyph, then the bare text.
            var consequence = section.FindControl<TextBlock>("TxtNoPanicConsequence")!;
            var inlines = consequence.Inlines!.ToList();
            var glyph = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.IconGlyph>(Assert.IsType<global::Avalonia.Controls.Documents.InlineUIContainer>(inlines[0]).Child);
            Assert.Equal("⚠", glyph.Emoji);
            Assert.Equal(ConditioningControlPanel.Avalonia.Controls.IconText.Bare(Loc.Get("tooltip_danger_completely_disables_panic_key_you_won")),
                Assert.IsType<global::Avalonia.Controls.Documents.Run>(inlines[2]).Text);

            if (Environment.GetEnvironmentVariable("CCP_H8_PROOF_DIR") is { Length: > 0 } dir)
            {
                var y = card.TranslatePoint(new Point(0, 0), window)!.Value.Y;
                window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "DevicesSettingsSection-full.png"));
                File.WriteAllText(Path.Combine(dir, "DevicesSettingsSection-safety-y.txt"), $"{y:0} {card.Bounds.Height:0}");
            }
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
