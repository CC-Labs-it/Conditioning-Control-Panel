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
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DeeperEditorSelectSyncTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Field(DeeperEditorWindow w, string n) => typeof(DeeperEditorWindow).GetField(n, Private)!.GetValue(w);
    private static void Set(DeeperEditorWindow w, string n, object? v) => typeof(DeeperEditorWindow).GetField(n, Private)!.SetValue(w, v);
    private static void Call(DeeperEditorWindow w, string n, params object?[] a) { typeof(DeeperEditorWindow).GetMethod(n, Private)!.Invoke(w, a); Dispatcher.UIThread.RunJobs(); }
    private static void PressKey(Window w, Key k, KeyModifiers m = KeyModifiers.None) { w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = k, KeyModifiers = m }); Dispatcher.UIThread.RunJobs(); }
    private static void LeftPress(DeeperEditorWindow w, Control t, KeyModifiers mods = KeyModifiers.None)
    {
        var p = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        t.RaiseEvent(new PointerPressedEventArgs(t, p, w, t.TranslatePoint(new Point(2, 2), w) ?? default, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), mods));
        Dispatcher.UIThread.RunJobs();
    }

    private static Task Run(Action<DeeperEditorWindow, Enhancement> test) => AvaloniaTestDispatcher.RunAsync(() =>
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
        try { w = new DeeperEditorWindow(model, null); w.Show(); Dispatcher.UIThread.RunJobs(); w.BtnPlayPause.Focus(); test(w, model); }
        finally
        {
            w?.ForceClose();
            service.SealForReset(); CoreSettings.ServiceProvider = oldProvider;
            var dir = System.IO.Path.GetDirectoryName(path)!;
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, recursive: true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeletingSelectedEffectClearsSelectionSetAndSyncsSummary() => Run((w, model) =>
    {
        Set(w, "_totalSeconds", 30d);
        var effect = new TimelineItem { Id = "fx1", Kind = TimelineItemKind.Effect, EffectType = EffectTypes.Flash, Start = 4, Duration = 0 };
        var region = new Region { Id = "r1", Start = 1, End = 3 };
        model.TimelineItems.Add(effect);
        model.Regions.Add(region);
        w._selectionSet.Add(effect);
        w._selectionSet.Add(region);
        Call(w, "SelectEffect", effect);
        ((DispatcherTimer)Field(w, "_validationTimer")!).Stop();

        w.BtnDeleteFlashEffect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(effect, model.TimelineItems);
        Assert.Empty(w._selectionSet);
        Assert.False(w.HasAnySelection);
        Assert.Equal(Loc.Get("deeper_editor_selection_none"), w.TxtSelectionSummary.Text);
        Assert.True(w.SelectedPlaceholder.IsVisible);
        Assert.True(((DispatcherTimer)Field(w, "_validationTimer")!).IsEnabled);
        w.Undo();
        Assert.Contains(((Enhancement)Field(w, "_enhancement")!).TimelineItems, t => t.Id == "fx1");
    });

    [Fact]
    public Task BulkAndSingleHapticDeleteDropEmptyDefaultTrackOnly() => Run((w, model) =>
    {
        var primary = new HapticTrack { Id = "primary" };
        var custom = new HapticTrack { Id = "custom" };
        var h1 = new HapticEvent { Start = 1, Duration = 1, PatternName = "Pulse" };
        var h2 = new HapticEvent { Start = 3, Duration = 1, PatternName = "Pulse" };
        primary.Events.Add(h1);
        custom.Events.Add(h2);
        model.HapticTracks.Add(primary);
        model.HapticTracks.Add(custom);

        w._selectionSet.Add(h1);
        w._selectionSet.Add(h2);
        w.DeleteSelection();

        Assert.DoesNotContain(model.HapticTracks, t => t.Id == "primary");
        var kept = Assert.Single(model.HapticTracks, t => t.Id == "custom");
        Assert.Empty(kept.Events);
        Assert.Empty(w._selectionSet);

        var p2 = new HapticTrack { Id = "primary" };
        var h3 = new HapticEvent { Start = 5, Duration = 1, PatternName = "Pulse" };
        p2.Events.Add(h3);
        model.HapticTracks.Add(p2);
        w._selectionSet.Add(h3);
        w.SelectHaptic(p2, h3);
        w.BtnDeleteHaptic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(model.HapticTracks, t => t.Id == "primary");
        Assert.Empty(w._selectionSet);
        Assert.False(w.HasAnySelection);
    });

    [Fact]
    public Task CtrlClickOnAllLaneItemsSyncsSelectionSummary() => Run((w, model) =>
    {
        Set(w, "_totalSeconds", 30d);
        var region = new Region { Id = "r1", Start = 1, End = 4 };
        var track = new HapticTrack { Id = "primary" };
        var haptic = new HapticEvent { Start = 5, Duration = 2, PatternName = "Pulse" };
        track.Events.Add(haptic);
        var dotFx = new TimelineItem { Id = "dot", Kind = TimelineItemKind.Effect, EffectType = EffectTypes.Flash, Start = 10, Duration = 0 };
        var segFx = new TimelineItem { Id = "seg", Kind = TimelineItemKind.Effect, EffectType = EffectTypes.Overlay, Start = 15, Duration = 4 };
        model.Regions.Add(region);
        model.HapticTracks.Add(track);
        model.TimelineItems.Add(dotFx);
        model.TimelineItems.Add(segFx);
        w.RefreshSelectionVisuals();

        Control FindByTag(Func<object?, bool> match) => w.TimelineCanvas.Children.OfType<Control>().Single(c => match(c.Tag));

        LeftPress(w, FindByTag(t => ReferenceEquals(t, region)));
        Assert.Single(w._selectionSet);

        LeftPress(w, FindByTag(t => t is ValueTuple<HapticTrack, HapticEvent> tup && ReferenceEquals(tup.Item2, haptic)), KeyModifiers.Control);
        Assert.Equal(2, w._selectionSet.Count);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 2), w.TxtSelectionSummary.Text);

        LeftPress(w, FindByTag(t => ReferenceEquals(t, dotFx)), KeyModifiers.Control);
        Assert.Equal(3, w._selectionSet.Count);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 3), w.TxtSelectionSummary.Text);

        LeftPress(w, FindByTag(t => ReferenceEquals(t, segFx)), KeyModifiers.Control);
        Assert.Equal(4, w._selectionSet.Count);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 4), w.TxtSelectionSummary.Text);

        LeftPress(w, FindByTag(t => ReferenceEquals(t, region)), KeyModifiers.Control);
        Assert.Equal(3, w._selectionSet.Count);
        Assert.DoesNotContain(region, w._selectionSet);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 3), w.TxtSelectionSummary.Text);
    });

    [Fact]
    public Task RubberBandSyncsSummaryItemsListAndRulePinHighlight() => Run((w, model) =>
    {
        Set(w, "_totalSeconds", 30d);
        var region = new Region { Id = "r1", Start = 2, End = 6 };
        var fx = new TimelineItem { Id = "fx1", Kind = TimelineItemKind.Effect, EffectType = EffectTypes.Overlay, Start = 3, Duration = 4 };
        var rule = new EnhancementRule { Trigger = new TimeReachedTrigger { Time = 18 } };
        model.Regions.Add(region);
        model.TimelineItems.Add(fx);
        model.Rules.Add(rule);
        Call(w, "SelectRule", rule);

        Assert.Contains(w.TimelineCanvas.Children.OfType<Polygon>(), p => Equals(p.Stroke, Brushes.White));

        var canvas = w.TimelineCanvas;
        var ptr = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var p0 = canvas.TranslatePoint(new Point(0, 0), w) ?? default;
        var p1 = canvas.TranslatePoint(new Point(canvas.Bounds.Width, canvas.Bounds.Height), w) ?? default;
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas, ptr, w, p0, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.Control));
        canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, canvas, ptr, w, p1, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.Control));
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, ptr, w, p1, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.Control, MouseButton.Left));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, w._selectionSet.Count);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 2), w.TxtSelectionSummary.Text);
        Assert.DoesNotContain(w.TimelineCanvas.Children.OfType<Polygon>(), p => Equals(p.Stroke, Brushes.White));
        var selectedEntry = Assert.IsType<TimelineListEntry>(w.ItemsListBox.SelectedItem);
        Assert.True(ReferenceEquals(selectedEntry.Target, region) || ReferenceEquals(selectedEntry.Target, fx));
    });

    [Fact]
    public Task SelectAllOnTimelineSyncsSelectionSummary() => Run((w, model) =>
    {
        Set(w, "_totalSeconds", 30d);
        var track = new HapticTrack { Id = "primary" };
        track.Events.Add(new HapticEvent { Start = 4, Duration = 2, PatternName = "Pulse" });
        model.Regions.Add(new Region { Id = "r1", Start = 1, End = 3 });
        model.HapticTracks.Add(track);
        model.TimelineItems.Add(new TimelineItem { Id = "fx1", Kind = TimelineItemKind.Effect, EffectType = EffectTypes.Flash, Start = 8 });

        PressKey(w, Key.A, KeyModifiers.Control);

        Assert.Equal(3, w._selectionSet.Count);
        Assert.Contains(Loc.GetF("deeper_editor_selection_multi_total", 3), w.TxtSelectionSummary.Text);
    });

    [Fact]
    public Task ResetCurveSeedsFlatDefaultAndSchedulesValidation() => Run((w, model) =>
    {
        var track = new HapticTrack { Id = "primary" };
        var ev = new HapticEvent
        {
            Start = 2,
            Duration = 1,
            PatternName = "Steady",
            CustomPattern = new List<double[]> { new[] { 0.0, 0.9 }, new[] { 1.0, 0.1 } }
        };
        track.Events.Add(ev);
        model.HapticTracks.Add(track);
        w.SelectHaptic(track, ev);
        ((DispatcherTimer)Field(w, "_validationTimer")!).Stop();
        var undoDepth = ((Stack<string>)Field(w, "_undo")!).Count;

        w.BtnResetCurve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(ev.CustomPattern);
        Assert.Equal(5, ev.CustomPattern!.Count);
        Assert.All(ev.CustomPattern, kf => Assert.Equal(0.5, kf[1], 6));
        Assert.True(((DispatcherTimer)Field(w, "_validationTimer")!).IsEnabled);
        // Audit d10 item 2, WPF DeeperEditorWindow.xaml.cs:2749-2756: Reset is not an undo step.
        Assert.Equal(undoDepth, ((Stack<string>)Field(w, "_undo")!).Count);
    });
}
