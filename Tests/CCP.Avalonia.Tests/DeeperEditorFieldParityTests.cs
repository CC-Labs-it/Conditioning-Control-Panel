using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c21 findings 12-16, each against the WPF editor (Views/Deeper/DeeperEditorWindow.xaml.cs).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorFieldParityTests
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static object? Call(DeeperEditorWindow editor, string name, params object?[] args) =>
        typeof(DeeperEditorWindow).GetMethod(name, Private)!.Invoke(editor, args);

    private static void Set(DeeperEditorWindow editor, string field, object? value) =>
        typeof(DeeperEditorWindow).GetField(field, Private)!.SetValue(editor, value);

    private static DispatcherTimer Validation(DeeperEditorWindow editor) =>
        (DispatcherTimer)typeof(DeeperEditorWindow).GetField("_validationTimer", Private)!.GetValue(editor)!;

    private static int UndoDepth(DeeperEditorWindow editor) =>
        ((Stack<string>)typeof(DeeperEditorWindow).GetField("_undo", Private)!.GetValue(editor)!).Count;

    // Finding 12, WPF xaml.cs:3785: the Speak field reads "Times to say it (1–5)" with an en dash.
    [Fact]
    public Task SpeakRepsLabelIsWpfsText() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        try
        {
            var host = new StackPanel();
            Call(editor, "AddSpeakActionFields", host, new TriggerEffectAction());
            Assert.Contains(host.Children.OfType<TextBlock>(), t => t.Text == "Times to say it (1–5)");
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    // Finding 13, WPF xaml.cs:3036-3067: the rule's band Start and End both clamp to 0..duration.
    [Fact]
    public Task RuleBandFieldsClampBothEndsToTheDuration() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var region = new Region { Id = "band", Start = 20, End = 50 };
        var rule = new EnhancementRule { RegionConstraint = region.Id };
        var enhancement = new Enhancement(); enhancement.Regions.Add(region); enhancement.Rules.Add(rule);
        var editor = new DeeperEditorWindow(enhancement, null);
        try
        {
            editor.Show();
            Set(editor, "_totalSeconds", 100d);
            Set(editor, "_selectedRule", rule);
            editor.TxtRuleBandEnd.Text = "250"; Dispatcher.UIThread.RunJobs();
            Assert.Equal(100, region.End);
            editor.TxtRuleBandStart.Text = "-4"; Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, region.Start);
            editor.TxtRuleBandStart.Text = "130"; Dispatcher.UIThread.RunJobs();
            Assert.Equal(100, region.Start);
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    // Finding 14, WPF xaml.cs:1927-1928: a new region takes the palette colour the fewest regions use.
    [Fact]
    public Task NewRegionTakesTheLeastUsedPaletteColour() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var enhancement = new Enhancement();
        enhancement.Regions.Add(new Region { Id = "r1", Color = "#FF69B4" });
        var editor = new DeeperEditorWindow(enhancement, null);
        try
        {
            Assert.Equal("#7B5CFF", Call(editor, "NextRegionColor"));
            enhancement.Regions.Add(new Region { Id = "r2", Color = "#7B5CFF" });
            Assert.Equal("#5CFFB7", Call(editor, "NextRegionColor"));
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    // Finding 15, WPF xaml.cs:3849-3974: the custom curve is a 100 px canvas in a radius-3 frame and Reset is not an
    // undo step.
    [Fact]
    public Task CustomCurveEditorIsWpfsSizeAndResetIsNotAnUndoStep() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        try
        {
            editor.Show();
            var host = new StackPanel();
            var haptic = new HapticEvent { CustomPattern = StockHapticPatterns.SeedCustomFrom(null) };
            Call(editor, "BuildCurveEditor", host, haptic);
            var frame = host.Children.OfType<Border>().Single();
            Assert.Equal(new CornerRadius(3), frame.CornerRadius);
            Assert.Equal(100, Assert.IsType<Canvas>(frame.Child).Height);
            var reset = host.Children.OfType<Button>().Single();
            Assert.Equal(11, reset.FontSize);
            var before = UndoDepth(editor);
            haptic.CustomPattern![0][1] = 0.123;
            reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(before, UndoDepth(editor));
            Assert.NotEqual(0.123, haptic.CustomPattern![0][1]);
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    // Finding 16, WPF xaml.cs:2590-2597: the haptic intensity slider marks the file changed and re-validates.
    [Fact]
    public Task HapticIntensitySliderRevalidates() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        try
        {
            editor.Show();
            var haptic = new HapticEvent { Intensity = 1 };
            Set(editor, "_selectedHaptic", haptic);
            Validation(editor).Stop();
            editor.SliderHapticIntensity.Value = 0.4;
            Assert.Equal(0.4, haptic.Intensity, 3);
            Assert.True(Validation(editor).IsEnabled);
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });
}
