using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane j8's small rows, each against the WPF 7.4.5 line it ports.</summary>
public sealed class J8SmallRowsTests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>WPF Views/Tabs/ChasterTabView.xaml:594-595: the tooltip (chaster_lock_use_tip) sits on the UseLockPill border
    /// around the button, where the q9/q10 Chaster sweeps put it on this head too.</summary>
    [Fact]
    public void The_use_this_lock_pill_says_nothing_goes_to_a_lock_you_did_not_pick() => AvaloniaTestDispatcher.Run(() =>
    {
        var view = new ChasterTabView();
        var pill = view.FindControl<Border>("UseLockPill")!;
        Assert.Equal(Loc.Get("chaster_lock_use_tip"), ToolTip.GetTip(pill));
        Assert.Equal("Nothing goes to a lock you did not pick.", Loc.Get("chaster_lock_use_tip"));
    });

    /// <summary>WPF Windows/SessionEditorWindow.xaml.cs:213-234: the palette tooltips, line for line.</summary>
    [Fact]
    public void The_session_editor_feature_descriptions_match_wpf_brain_drain_localized()
    {
        var brain = FeatureDefinition.GetAllFeatures().Single(f => f.Id == "brain_drain");
        Assert.Equal(Loc.Get("session_feature_brain_drain_desc"), SessionEditorWindow.GetFeatureDescription(brain));
        Assert.NotEqual("Intense visual distortion effect", SessionEditorWindow.GetFeatureDescription(brain));

        // Every other arm reads exactly as WPF's.
        var wpf = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Windows", "SessionEditorWindow.xaml.cs"));
        var arm = new Regex("^\\s*\"([a-z_]+)\" => \"([^\"]*)\",", RegexOptions.Multiline);
        var wpfArms = arm.Matches(wpf).Select(m => (Id: m.Groups[1].Value, Text: m.Groups[2].Value)).ToList();
        Assert.True(wpfArms.Count >= 12);
        foreach (var (id, text) in wpfArms)
        {
            var feature = FeatureDefinition.GetAllFeatures().FirstOrDefault(f => f.Id == id) ?? new FeatureDefinition { Id = id };
            Assert.Equal(text, SessionEditorWindow.GetFeatureDescription(feature));
        }
        Assert.Equal("An effect for your session", SessionEditorWindow.GetFeatureDescription(new FeatureDefinition { Id = "nope" }));
    }

    /// <summary>WPF Dialogs/AwarenessPresetDetailDialog.xaml.cs:1105-1123: the Chaster "Add lock time" row's own
    /// On switch writes the action's Enabled (Off: the trigger never adds lock time); other minute rows have none.</summary>
    [Fact]
    public void The_add_lock_time_row_carries_its_own_on_switch() => AvaloniaTestDispatcher.Run(() =>
    {
        if (global::Avalonia.Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dialog = new ConditioningControlPanel.Avalonia.Views.Dialogs.AwarenessPresetDetailDialog();
        var lockTime = new ChasterAddTimeAction { Minutes = 5, Enabled = false };
        var trigger = new KeywordTrigger { Keyword = "good", Actions = new() { lockTime } };
        var row = dialog.BuildChasterAddTimeRow(trigger, lockTime, editable: true, new Border());
        var on = Assert.Single(global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(row).OfType<CheckBox>(),
            c => c.Tag as string == "chaster-add-time-on");
        Assert.Equal(Loc.Get("chaster_import_action_on"), on.Content);
        Assert.Equal(Loc.Get("chaster_import_action_tip"), ToolTip.GetTip(on));
        Assert.False(on.IsChecked);
        Assert.True(on.IsEnabled);
        on.IsChecked = true;
        Assert.True(lockTime.Enabled);
        on.IsChecked = false;
        Assert.False(lockTime.Enabled);
    });

    /// <summary>WPF Views/Tabs/HapticsTabView.xaml:1225-1231: the Rabbit Hole block points at the routing table's rabbit row.</summary>
    [Fact]
    public void The_rabbit_hole_haptics_block_points_at_the_routing_row() => AvaloniaTestDispatcher.Run(() =>
    {
        if (global::Avalonia.Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var view = new HapticsTabView();
        var pointer = view.FindControl<TextBlock>("TxtDtrhAccentPointer")!;
        Assert.Equal(Loc.Get("haptics_dtrh_accent_pointer"), pointer.Text);
        // Directly under the block's "Down the Rabbit Hole" header, as WPF places it.
        var block = Assert.IsType<StackPanel>(pointer.Parent);
        Assert.Equal(1, block.Children.IndexOf(pointer));
        Assert.Equal(Loc.Get("label_dtrh_haptics"), Assert.IsType<TextBlock>(block.Children[0]).Text);
    });
}
