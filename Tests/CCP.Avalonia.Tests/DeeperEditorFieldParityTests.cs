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
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                var still = new Window { Width = 320, Height = 190, Background = editor.Background, Content = new Border { Padding = new Thickness(12), Child = host } };
                try
                {
                    still.Show(); Dispatcher.UIThread.RunJobs(); still.UpdateLayout();
                    System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
                    HeadlessRendering.RenderLiveTree(still);
                    using var shot = still.CaptureRenderedFrame();
                    shot?.Save("C:/Projects/ccp-p9-proof/y24/15-editor-custom-curve.png");
                }
                finally { still.Close(); }
            }
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    // Unread-list port, WPF xaml.cs:4814-4834: a drop holding media and its .ccpenh.json opens the project, whatever
    // the order of the files in the drop.
    [Fact]
    public Task ADropWithMediaAndItsProjectOpensTheProject() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-editor-drop-").FullName;
        var media = System.IO.Path.Combine(dir, "clip.mp3");
        System.IO.File.WriteAllBytes(media, new byte[4]);
        var project = new Enhancement();
        project.Metadata.Name = "Dropped project";
        var json = System.IO.Path.Combine(dir, "clip.ccpenh.json");
        System.IO.File.WriteAllText(json, EnhancementSerializer.Save(project));
        var settings = ConditioningControlPanel.CoreSettings.Current;
        var lastDir = settings.DeeperLastDirectory;
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        try
        {
            editor.Show(); Dispatcher.UIThread.RunJobs();
            await editor.DropPathsAsync(new[] { media, json });
            Assert.Equal(json, editor.LoadedFilePath);
            Assert.Equal("Dropped project", ((Enhancement)typeof(DeeperEditorWindow).GetField("_enhancement", Private)!.GetValue(editor)!).Metadata.Name);
        }
        finally
        {
            editor.ForceClose();
            settings.DeeperLastDirectory = lastDir;
            System.IO.Directory.Delete(dir, true);
        }
    });

    // Unread-list port, WPF DeeperEditorWindow.xaml:369-432: the editor's drop-downs keep WPF's own chrome.
    [Fact]
    public Task EditorDropDownsWearWpfsEditorChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement(), null);
        Window? still = null;
        try
        {
            var theme = (global::Avalonia.Styling.ControlTheme)editor.FindResource("EditorComboBox")!;
            Assert.Same(theme, editor.FindControl<ComboBox>("CmbHapticPattern")!.Theme);
            var sample = new ComboBox { Theme = theme, Width = 220, ItemsSource = new[] { "Pulse", "Wave" }, SelectedIndex = 0 };
            var hovered = new ComboBox { Theme = theme, Width = 220, ItemsSource = new[] { "Custom curve" }, SelectedIndex = 0 };
            still = new Window { Width = 280, Height = 120, Background = editor.Background,
                Content = new StackPanel { Margin = new Thickness(20), Children = { sample, hovered } } };
            still.Show(); Dispatcher.UIThread.RunJobs();
            ((global::Avalonia.Controls.IPseudoClasses)hovered.Classes).Add(":pointerover");
            still.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
                HeadlessRendering.RenderLiveTree(still);
                using var frame = still.CaptureRenderedFrame();
                frame?.Save("C:/Projects/ccp-p9-proof/y24/20-editor-combo.png");
            }
            global::Avalonia.Media.Color Of(string key) => ((global::Avalonia.Media.ISolidColorBrush)still!.FindResource(key)!).Color;
            global::Avalonia.Media.Color Paint(global::Avalonia.Media.IBrush? b) => Assert.IsAssignableFrom<global::Avalonia.Media.ISolidColorBrush>(b).Color;
            Assert.Equal(240, sample.MaxDropDownHeight);
            Assert.Equal(new Thickness(8, 5, 4, 5), sample.Padding);
            var parts = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sample).ToList();
            var arrow = parts.OfType<global::Avalonia.Controls.Shapes.Path>().Single(p => p.Name == "Arrow");
            Assert.Equal(Of("DeeperAccentBrush"), Paint(arrow.Fill));
            Assert.Equal(0, arrow.StrokeThickness);
            // The template writes the alignment and the list's frame, so only a trigger style may restate them.
            Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Center, arrow.HorizontalAlignment);
            Assert.Equal(20, parts.OfType<Panel>().Single(p => p.Name == "ArrowHost").Width);
            var hoverBox = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(hovered).OfType<Border>().First(b => b.Name == "Background");
            Assert.Equal(Of("DeeperAccentBrush"), Paint(hoverBox.BorderBrush));
            Assert.Equal(0, global::ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowOpacity(hoverBox));
            sample.IsDropDownOpen = true; Dispatcher.UIThread.RunJobs();
            var list = Assert.IsType<Border>(parts.OfType<global::Avalonia.Controls.Primitives.Popup>().Single(p => p.Name == "PART_Popup").Child);
            Assert.Equal(new Thickness(3), list.Padding);
            Assert.Equal(new Thickness(0, 2, 0, 0), list.Margin);
            Assert.Equal(Of("DarkerBgBrush"), Paint(list.Background));
            Assert.Equal(Of("DeeperAccentTransparent40Brush"), Paint(list.BorderBrush));
            sample.IsDropDownOpen = false; Dispatcher.UIThread.RunJobs();
        }
        finally { still?.Close(); editor.ForceClose(); }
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
            Dispatcher.UIThread.RunJobs();
            Set(editor, "_suppressDirty", false);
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
