using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit d10 items 2 to 5, each against the WPF editor (Views/Deeper/DeeperEditorWindow.xaml.cs).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorD10Tests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Field(DeeperEditorWindow w, string n) => typeof(DeeperEditorWindow).GetField(n, Private)!.GetValue(w);
    private static void Set(DeeperEditorWindow w, string n, object? v) => typeof(DeeperEditorWindow).GetField(n, Private)!.SetValue(w, v);
    private static DispatcherTimer Validation(DeeperEditorWindow w) => (DispatcherTimer)Field(w, "_validationTimer")!;
    private static int UndoDepth(DeeperEditorWindow w) => ((Stack<string>)Field(w, "_undo")!).Count;

    private static Task Run(Func<DeeperEditorWindow, Enhancement, Task> test) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var path = System.IO.Path.Combine(TestUserDataProfile.Root, Guid.NewGuid().ToString("N"), "settings.json");
        var service = new ConditioningControlPanel.Services.SettingsService(path);
        CoreSettings.ServiceProvider = () => service;
        var model = new Enhancement();
        DeeperEditorWindow? w = null;
        try
        {
            w = new DeeperEditorWindow(model, null) { Width = 1500, Height = 1300 };
            w.Show(); Dispatcher.UIThread.RunJobs();
            await test(w, model);
        }
        finally
        {
            w?.ForceClose();
            service.SealForReset(); CoreSettings.ServiceProvider = oldProvider;
            var dir = System.IO.Path.GetDirectoryName(path)!;
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, recursive: true);
        }
    });

    private static (HapticTrack track, HapticEvent ev) AddHaptic(Enhancement model, string? pattern, List<double[]>? custom)
    {
        var track = new HapticTrack { Id = "primary" };
        var ev = new HapticEvent { Start = 2, Duration = 3, PatternName = pattern, CustomPattern = custom };
        track.Events.Add(ev);
        model.HapticTracks.Add(track);
        return (track, ev);
    }

    private static Point Centre(Control dot, TopLevel top) => dot.TranslatePoint(new Point(5, 5), top)!.Value;

    /// <summary>Press on a dot, three moves well away from where each redraw puts the dot, release, then hover another
    /// dot with no button held. The keyframe follows the pointer to the release and nothing moves after it.</summary>
    private static void DragAndCheck(TopLevel top, Canvas canvas, List<double[]> pattern, DeeperEditorWindow editor)
    {
        Dispatcher.UIThread.RunJobs();
        var dots = canvas.Children.OfType<Ellipse>().ToList();
        Assert.Equal(pattern.Count, dots.Count);
        var h = canvas.Bounds.Height;
        Assert.True(h > 0);
        var start = Centre(dots[2], top);
        var origin = canvas.TranslatePoint(new Point(0, 0), top)!.Value;
        Validation(editor).Stop();
        top.MouseMove(start);
        top.MouseDown(start, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        foreach (var y in new[] { 0.80 * h, 0.55 * h, 0.15 * h })
        {
            top.MouseMove(new Point(start.X + 30, origin.Y + y), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1.0 - y / h, pattern[2][1], 3);
            Assert.True(Validation(editor).IsEnabled); // WPF :2740 / :3936: every move re-validates
            Validation(editor).Stop();
        }
        // Past the canvas edge the value clamps and the drag still holds.
        top.MouseMove(new Point(start.X, origin.Y - 40), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1.0, pattern[2][1], 3);
        top.MouseUp(new Point(start.X, origin.Y - 40), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        var held = pattern[2][1];
        var other = pattern[4][1];
        var hover = Centre(canvas.Children.OfType<Ellipse>().ToList()[4], top);
        top.MouseMove(hover);
        top.MouseMove(new Point(hover.X, hover.Y + 20));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(held, pattern[2][1], 6);
        Assert.Equal(other, pattern[4][1], 6);
    }

    // Item 5, haptic panel curve (WPF xaml.cs:2711-2747).
    [Fact]
    public Task HapticPanelCurveDragFollowsThePointerToRelease() => Run((w, model) =>
    {
        var (track, ev) = AddHaptic(model, null, StockHapticPatterns.SeedCustomFrom(null));
        w.SelectHaptic(track, ev);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.CurveEditorPanel.IsVisible);
        w.CurveCanvas.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        DragAndCheck(w, w.CurveCanvas, ev.CustomPattern!, w);
        return Task.CompletedTask;
    });

    // Item 5, rule action curve (WPF xaml.cs:3874-3949).
    [Fact]
    public Task RuleCurveDragFollowsThePointerToRelease() => Run((w, _) =>
    {
        var host = new StackPanel();
        var target = new HapticEvent { CustomPattern = StockHapticPatterns.SeedCustomFrom(null) };
        typeof(DeeperEditorWindow).GetMethod("BuildCurveEditor", Private)!.Invoke(w, new object[] { host, target });
        var still = new Window { Width = 320, Height = 200, Content = new Border { Padding = new Thickness(12), Child = host } };
        try
        {
            still.Show(); Dispatcher.UIThread.RunJobs(); still.UpdateLayout();
            var canvas = (Canvas)host.Children.OfType<Border>().Single().Child!;
            DragAndCheck(still, canvas, target.CustomPattern!, w);
        }
        finally { still.Close(); }
        return Task.CompletedTask;
    });

    // Item 4, WPF xaml.cs:2600-2632: a pattern change redraws the haptic blocks and re-validates; a target change
    // re-validates.
    [Fact]
    public Task HapticPatternRedrawsBlocksAndTargetRevalidates() => Run((w, model) =>
    {
        Set(w, "_totalSeconds", 30d);
        var (track, ev) = AddHaptic(model, StockHapticPatterns.Names[0], null);
        w.SelectHaptic(track, ev);
        Dispatcher.UIThread.RunJobs();
        Set(w, "_suppressDirty", false);
        Set(w, "_suppressPatternSync", false);
        string? Tip() => ((IEnumerable<Control>)Field(w, "_hapticVisuals")!).Select(ToolTip.GetTip).OfType<string>().Single();
        Assert.Contains(StockHapticPatterns.Names[0], Tip());
        Validation(w).Stop();
        w.CmbHapticPattern.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StockHapticPatterns.Names[1], ev.PatternName);
        Assert.Contains(StockHapticPatterns.Names[1], Tip());
        Assert.True(Validation(w).IsEnabled);
        // Custom: the curve seeds from the named pattern it replaces (WPF :2609).
        w.CmbHapticPattern.SelectedIndex = StockHapticPatterns.Names.Count;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(ev.PatternName);
        Assert.Equal(StockHapticPatterns.SeedCustomFrom(StockHapticPatterns.Names[1]).Select(k => k[1]), ev.CustomPattern!.Select(k => k[1]));
        Assert.Contains("custom", Tip());
        Validation(w).Stop();
        w.CmbHapticTarget.SelectedIndex = w.CmbHapticTarget.ItemCount - 1;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Validation(w).IsEnabled);
        return Task.CompletedTask;
    });

    // Item 3, WPF xaml.cs:4978-4991: clearing the linked media is no undo step and runs no validation pass.
    [Fact]
    public Task ClearingLinkedMediaIsNoUndoStepAndNoValidation() => Run(async (w, model) =>
    {
        model.MediaType = MediaTypes.Audio;
        model.MediaSource = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "d10-missing.mp3");
        var depth = UndoDepth(w);
        Validation(w).Stop();
        w.FindControl<Button>("BtnLinkedMediaClear")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(w.OwnedWindows.OfType<MessageDialog>()).Close(true);
        for (var i = 0; i < 20 && model.MediaSource != ""; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal("", model.MediaSource);
        Assert.Equal(depth, UndoDepth(w));
        Assert.False(Validation(w).IsEnabled);
    });
}
