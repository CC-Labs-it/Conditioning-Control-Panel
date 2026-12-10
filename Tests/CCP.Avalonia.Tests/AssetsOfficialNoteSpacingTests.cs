using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.LogicalTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e5 item 15: WPF AssetsTabView.xaml:302-305 writes the official note's Runs touching (no line break between
/// them), so the note reads title + three spaces + body + one space + plan. Avalonia's inline collection keeps the
/// whitespace between elements on separate lines as extra spaces, so the twin must touch too; the meter line's
/// Runs (WPF builds them in code, MainWindow.OnlineMeter.cs:396-421) carry no spacer either.
/// </summary>
public sealed class AssetsOfficialNoteSpacingTests
{
    [Fact]
    public Task Official_note_and_meter_line_carry_no_whitespace_runs() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        OnlineMeterTestPlatform.EnsureApplication();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            var tab = new AssetsTabView();
            var noon = new DateTime(2026, 10, 23, 12, 0, 0);
            tab.PaintOnlineMeter(OnlineMeterRules.For("mixed", true, true, 10, false, ScrolllerPlan.Free, true, false), noon, noon.Date.AddDays(1));
            Assert.True(tab.OnlineOfficialNote.IsVisible);
            var note = tab.OnlineOfficialNote.GetLogicalDescendants().OfType<TextBlock>()
                .Single(t => t.Inlines != null && t.Inlines.Contains(tab.TxtOnlineOfficialPlan));
            var runs = note.Inlines!.ToList();
            Assert.Equal(5, runs.Count);
            Assert.Equal(Loc.Get("online_official_title") + "   " + Loc.Get("online_official_body") + " " + tab.TxtOnlineOfficialPlan.Text,
                string.Concat(runs.OfType<Run>().Select(r => r.Text)));
            // Summary, upsell, the "   " before See plans, and the See plans button: nothing between them.
            Assert.Equal(4, tab.TxtOnlineMeterLine.Inlines!.Count);
        }
        finally { LocalizationManager.Instance.SetLanguage(language); }
        return Task.CompletedTask;
    });
}
