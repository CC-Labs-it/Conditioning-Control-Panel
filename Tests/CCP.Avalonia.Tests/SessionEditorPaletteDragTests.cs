using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c38 item 12, WPF SessionEditorWindow.xaml.cs:242-264: a palette icon arms on the left press and
/// starts the copy drag on the first move with the button still down, so a plain click drags nothing.</summary>
public sealed class SessionEditorPaletteDragTests
{
    [Fact]
    public Task APressAloneDragsNothing_AMoveStartsOneCopyDrag() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        BubbleMotionPickerTests.Setup();
        var editor = new SessionEditorWindow();
        var drags = new List<(DragDropEffects Effects, string? Id)>();
        editor.FeatureDrag = (press, data, effects) =>
        {
            drags.Add((effects, (press.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Tag is string)?.Tag as string));
            return Task.FromResult(DragDropEffects.None);
        };
        try
        {
            editor.Show();
            for (int i = 0; i < 3; i++) { editor.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var icon = editor.FindControl<Panel>("AudioFeatures")!.Children.OfType<Border>().First(b => b.Tag is string);
            icon.BringIntoView();
            for (int i = 0; i < 3; i++) { editor.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var at = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), editor)!.Value;

            editor.MouseDown(at, MouseButton.Left);
            editor.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(drags);

            editor.MouseDown(at, MouseButton.Right);
            editor.MouseMove(at + new Point(6, 0), RawInputModifiers.RightMouseButton);
            editor.MouseUp(at + new Point(6, 0), MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(drags);

            editor.MouseDown(at, MouseButton.Left);
            // A real move carries the held button; the headless one has to be told.
            editor.MouseMove(at + new Point(6, 0), RawInputModifiers.LeftMouseButton);
            editor.MouseMove(at + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            Dispatcher.UIThread.RunJobs();
            var drag = Assert.Single(drags);
            Assert.Equal(DragDropEffects.Copy, drag.Effects);
            Assert.Equal(icon.Tag, drag.Id);
            editor.MouseUp(at + new Point(12, 0), MouseButton.Left);
        }
        finally { editor.Close(); }
        return Task.CompletedTask;
    });
}
