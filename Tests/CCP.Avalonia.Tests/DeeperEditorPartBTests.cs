using System;
using System.Collections.Generic;
using System.IO;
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
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;
using IOPath = System.IO.Path;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorPartBTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Field(DeeperEditorWindow w, string n) => typeof(DeeperEditorWindow).GetField(n, Private)!.GetValue(w);
    private static void SetField(DeeperEditorWindow w, string n, object? v) => typeof(DeeperEditorWindow).GetField(n, Private)!.SetValue(w, v);
    private static object? Call(DeeperEditorWindow w, string n, params object?[] a) { var r = typeof(DeeperEditorWindow).GetMethod(n, Private)!.Invoke(w, a); Dispatcher.UIThread.RunJobs(); return r; }
    private static Enhancement Model(DeeperEditorWindow w) => (Enhancement)Field(w, "_enhancement")!;
    private static void PressKey(Window w, Key k, KeyModifiers m = KeyModifiers.None) { w.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = k, KeyModifiers = m }); Dispatcher.UIThread.RunJobs(); }
    private static void Click(MenuItem item) { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
    private static void RightPress(DeeperEditorWindow w, Control t) { t.RaiseEvent(new PointerPressedEventArgs(t, new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true), w, t.TranslatePoint(new Point(2, 2), w) ?? default, 0, new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None)); Dispatcher.UIThread.RunJobs(); }
    private sealed class Scope(Action onDispose) : IDisposable { public void Dispose() => onDispose(); }
    private static Task RunEditorAsync(Enhancement model, Func<DeeperEditorWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var editor = new DeeperEditorWindow(model, null);
        try { editor.Show(); Dispatcher.UIThread.RunJobs(); await body(editor); } finally { editor.ForceClose(); }
    });
    private static Task RunEditor(Enhancement model, Action<DeeperEditorWindow> body) => RunEditorAsync(model, e => { body(e); return Task.CompletedTask; });

    [Fact]
    public Task SaveRecordsMeasuredDurationAndShowsSavedStripMessage() => RunEditorAsync(new Enhancement { MediaSource = "*", Metadata = new EnhancementMetadata { MediaDurationSeconds = 42.0 } }, async editor =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-editor-save-").FullName; var path = IOPath.Combine(dir, "saved.ccpenh.json");
        try
        {
            await (Task)Call(editor, "SaveToAsync", path)!;
            Assert.Equal(42.0, EnhancementSerializer.LoadFromFile(path)!.Metadata.MediaDurationSeconds);
            Assert.True(editor.TxtValidationSummary.IsVisible && !editor.TxtValidationClean.IsVisible);
            Assert.Equal(Loc.Get("deeper_editor_saved_inline"), editor.TxtValidationSummary.Text);
            SetField(editor, "_totalSeconds", 123.46d); await (Task)Call(editor, "SaveToAsync", path)!;
            Assert.Equal(123.5, EnhancementSerializer.LoadFromFile(path)!.Metadata.MediaDurationSeconds);
        }
        finally { Directory.Delete(dir, true); }
    });

    [Fact]
    public Task DuplicateSelectionPlacesCopyAfterEndPreservesClipboardAndDuplicatesRule()
    {
        var region = new Region { Id = "r1", Label = "A", Start = 10, End = 20 }; var haptic = new HapticEvent { Start = 12, Duration = 3 };
        var track = new HapticTrack { Id = "primary", Events = [haptic] }; var band = new Region { Id = "rb", Label = "Band", Start = 30, End = 35 };
        var rule = new EnhancementRule { Trigger = new TimeReachedTrigger { Time = 5 }, RegionConstraint = "rb" };
        var model = new Enhancement { MediaSource = "*" }; model.Regions.AddRange([region, band]); model.HapticTracks.Add(track); model.Rules.Add(rule);
        var sentinel = new TimelineItem { Id = "keep", Kind = TimelineItemKind.Effect, Start = 1 };
        return RunEditor(model, editor =>
        {
            DeeperEditorWindow.DeeperClipboard.Items = [sentinel]; DeeperEditorWindow.DeeperClipboard.Regions = new(); DeeperEditorWindow.DeeperClipboard.Haptics = new(); DeeperEditorWindow.DeeperClipboard.AnchorSeconds = 1;
            try
            {
                SetField(editor, "_totalSeconds", 100d); editor.BtnPlayPause.Focus(); editor._selectionSet.Add(region); editor._selectionSet.Add(haptic);
                PressKey(editor, Key.D, KeyModifiers.Control);
                Assert.Equal(3, model.Regions.Count); Assert.Equal((20d, 30d), (model.Regions.Last().Start, model.Regions.Last().End));
                Assert.Equal(22d, track.Events.Last().Start, 6); Assert.Same(sentinel, Assert.Single(DeeperEditorWindow.DeeperClipboard.Items));
                editor._selectionSet.Clear(); Call(editor, "SelectRule", rule); PressKey(editor, Key.D, KeyModifiers.Control);
                Assert.Equal(2, model.Rules.Count); var dupRule = model.Rules[1];
                Assert.Equal(6d, ((TimeReachedTrigger)dupRule.Trigger).Time, 6); Assert.NotEqual("rb", dupRule.RegionConstraint);
                var dupBand = Assert.Single(model.Regions, r => r.Id == dupRule.RegionConstraint); Assert.Equal((35d, 40d), (dupBand.Start, dupBand.End));
                editor.Undo(); Assert.Single(Model(editor).Rules);
            }
            finally { DeeperEditorWindow.DeeperClipboard.Items.Clear(); DeeperEditorWindow.DeeperClipboard.Regions.Clear(); DeeperEditorWindow.DeeperClipboard.Haptics.Clear(); }
        });
    }

    [Fact]
    public Task RightClickOnItemsOpensItemMenuAndEmptyCanvasRestoresAddMenu()
    {
        var region = new Region { Id = "r1", Label = "Band", Start = 10, End = 20 }; var rule = new EnhancementRule { Trigger = new TimeReachedTrigger { Time = 3 } };
        var model = new Enhancement { MediaSource = "*" }; model.Regions.Add(region); model.Rules.Add(rule);
        return RunEditor(model, editor =>
        {
            SetField(editor, "_totalSeconds", 100d); SetField(editor, "_currentSeconds", 0d); editor.UpdateLayout(); Call(editor, "RebuildRegionVisuals"); Call(editor, "RebuildRuleVisuals");
            RightPress(editor, editor.TimelineCanvas.Children.OfType<Rectangle>().Single(r => ReferenceEquals(r.Tag, region)));
            var itemMenu = editor.TimelineCanvas.ContextMenu!; Assert.NotSame(editor.TimelineCtxMenu, itemMenu); Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
            var items = itemMenu.Items.OfType<MenuItem>().ToDictionary(m => m.Name ?? ""); Assert.True(items["CtxItemCopy"].IsEnabled && items["CtxItemCut"].IsEnabled);
            Click(items["CtxItemJump"]); Assert.Equal(10d, (double)Field(editor, "_currentSeconds")!, 6);
            Click(items["CtxItemDuplicate"]); Assert.Equal(2, model.Regions.Count); Call(editor, "RebuildRuleVisuals");
            RightPress(editor, editor.TimelineCanvas.Children.OfType<Rectangle>().Single(r => ReferenceEquals(r.Tag, rule)));
            Assert.Same(itemMenu, editor.TimelineCanvas.ContextMenu); Assert.False(items["CtxItemCopy"].IsEnabled || items["CtxItemCut"].IsEnabled);
            Click(items["CtxItemDelete"]); Assert.Empty(model.Rules);
            RightPress(editor, editor.TimelineCanvas); Assert.Same(editor.TimelineCtxMenu, editor.TimelineCanvas.ContextMenu);
        });
    }

    [Fact]
    public Task ApplyChangedMediaProbesLibraryAndHonorsYesNoCancel() => RunEditorAsync(new Enhancement { MediaSource = "original.mp3", Metadata = new EnhancementMetadata { Name = "Original" } }, async editor =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-editor-match-").FullName; var mediaPath = IOPath.Combine(dir, "clip.mp3"); var libEnhPath = IOPath.Combine(dir, "other_folder_match.ccpenh.json");
        File.WriteAllBytes(mediaPath, Array.Empty<byte>());
        File.WriteAllText(libEnhPath, EnhancementSerializer.Save(new Enhancement { MediaSource = mediaPath, MediaType = MediaTypes.Audio, Metadata = new EnhancementMetadata { Name = "LibraryMatch" } }));
        var oldProvider = EnhancementResolver.LibraryMatchProvider;
        EnhancementResolver.LibraryMatchProvider = (src, _) => string.Equals(src, mediaPath, StringComparison.OrdinalIgnoreCase) ? new EnhancementLibraryEntry { FilePath = libEnhPath, Name = "LibraryMatch" } : null;
        try
        {
            editor.ReplaceProjectPromptOverride = () => Task.FromResult(UnsavedChangesDialog.Choice.Cancel);
            await (Task)Call(editor, "ApplyChangedMediaAsync", mediaPath, true)!; Assert.Equal(("Original", "original.mp3"), (Model(editor).Metadata.Name, Model(editor).MediaSource));
            editor.ReplaceProjectPromptOverride = () => Task.FromResult(UnsavedChangesDialog.Choice.Discard);
            await (Task)Call(editor, "ApplyChangedMediaAsync", mediaPath, true)!; Assert.Equal(("Original", mediaPath), (Model(editor).Metadata.Name, Model(editor).MediaSource));
            SetField(editor, "_isDirty", false); editor.ReplaceProjectPromptOverride = () => Task.FromResult(UnsavedChangesDialog.Choice.Save);
            await (Task)Call(editor, "ApplyChangedMediaAsync", mediaPath, true)!; Assert.Equal(("LibraryMatch", libEnhPath), (Model(editor).Metadata.Name, (string?)Field(editor, "_filePath")));
        }
        finally { EnhancementResolver.LibraryMatchProvider = oldProvider; Directory.Delete(dir, true); }
    });

    [Fact]
    public Task PreviewAcceleratorsRouteEditorShortcutsAndTranslateKeys() => RunEditor(new Enhancement { MediaSource = "*" }, editor =>
    {
        Assert.Equal((Key.Space, KeyModifiers.None), WebKeySignal.FromGdk(0x020, 0)); Assert.Equal((Key.D, KeyModifiers.Control), WebKeySignal.FromGdk(0x064, 4));
        Assert.Equal((Key.Z, KeyModifiers.Control | KeyModifiers.Shift), WebKeySignal.FromGdk(0x05a, 5)); Assert.Equal((Key.Right, KeyModifiers.Shift), WebKeySignal.FromGdk(0xff53, 1));
        Assert.Equal((Key.D, KeyModifiers.Control), WebKeySignal.FromVirtualKey(0x44, true, false, false)); Assert.Equal((Key.End, KeyModifiers.None), WebKeySignal.FromVirtualKey(0x23, false, false, false));
        Assert.Equal(Key.None, WebKeySignal.FromVirtualKey(0x31, true, false, false).Item1);
        SetField(editor, "_totalSeconds", 60d); SetField(editor, "_currentSeconds", 10d); var wants = editor.BrowserPreview.NativeKeyFilter!;
        Assert.True(wants(Key.Home, KeyModifiers.None) && wants(Key.Right, KeyModifiers.Shift));
        // WPF handles Delete, Escape, F11 and Ctrl+D only when it acts on them: with no selection and no fullscreen they reach the page.
        Assert.False(wants(Key.Delete, KeyModifiers.None) || wants(Key.Escape, KeyModifiers.None) || wants(Key.F11, KeyModifiers.None) || wants(Key.D, KeyModifiers.Control));
        SetField(editor, "_isPreviewFullscreen", true); Assert.True(wants(Key.Escape, KeyModifiers.None) && wants(Key.F11, KeyModifiers.None));
        Assert.False(wants(Key.Delete, KeyModifiers.None) || wants(Key.D, KeyModifiers.Control)); 
        // WPF's fullscreen window leaves Ctrl+0 to the page: the hidden editor's timeline zoom stays put.
        SetField(editor, "_zoomFactor", 2.0); editor.BrowserPreview.OnWebMessage("ccp_editor_zoom_fit"); Assert.Equal(2.0, (double)Field(editor, "_zoomFactor")!, 6);
        SetField(editor, "_isPreviewFullscreen", false);
        Assert.False(wants(Key.D0, KeyModifiers.None) || wants(Key.D1, KeyModifiers.Control));
        // WPF only sees WebView2 accelerator keys: typing keys, and Ctrl+C/X with nothing selected, stay with the page.
        Assert.False(wants(Key.R, KeyModifiers.None) || wants(Key.H, KeyModifiers.None) || wants(Key.Space, KeyModifiers.None) || wants(Key.OemOpenBrackets, KeyModifiers.None));
        Assert.False(wants(Key.C, KeyModifiers.Control) || wants(Key.X, KeyModifiers.Control));
        editor.BrowserPreview.OnWebMessage("ccp_editor_key:R:0:0"); Assert.Empty(Model(editor).Regions);
        editor.BrowserPreview.OnNativeKeyDown(Key.R, KeyModifiers.None); Assert.Single(Model(editor).Regions);
        Assert.True(wants(Key.Delete, KeyModifiers.None) && wants(Key.Escape, KeyModifiers.None) && wants(Key.D, KeyModifiers.Control) && !wants(Key.F11, KeyModifiers.None));
        SetField(editor, "_isPreviewFullscreen", true); Assert.True(wants(Key.Escape, KeyModifiers.None) && wants(Key.F11, KeyModifiers.None));
        Assert.False(wants(Key.Left, KeyModifiers.None) || wants(Key.Delete, KeyModifiers.None) || wants(Key.Z, KeyModifiers.Control)); SetField(editor, "_isPreviewFullscreen", false);
        editor.BrowserPreview.OnNativeKeyDown(Key.D, KeyModifiers.Control); Assert.Equal(2, Model(editor).Regions.Count);
        editor.BrowserPreview.OnNativeKeyDown(Key.Z, KeyModifiers.Control); Assert.Single(Model(editor).Regions);
        editor.BrowserPreview.OnNativeKeyDown(Key.A, KeyModifiers.Control); Assert.True(wants(Key.C, KeyModifiers.Control) && wants(Key.X, KeyModifiers.Control));
        editor.BrowserPreview.OnNativeKeyDown(Key.Delete, KeyModifiers.None); Assert.Empty(Model(editor).Regions);
        editor.BrowserPreview.OnNativeKeyDown(Key.End, KeyModifiers.None); Assert.Equal(60d, (double)Field(editor, "_currentSeconds")!, 6);
        editor.BrowserPreview.OnWebMessage("ccp_editor_key:Home:0:0"); Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
        editor.BrowserPreview.OnWebMessage("ccp_editor_key:End:1:0"); Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
    });

    [Fact]
    public Task CtrlRAndCtrlHStillCreateRegionAndHapticInTheEditor() => RunEditor(new Enhancement { MediaSource = "*" }, editor =>
    {
        // WPF DeeperEditorWindow.xaml.cs:5063 and :5070 have no Ctrl check.
        SetField(editor, "_totalSeconds", 60d); SetField(editor, "_currentSeconds", 10d);
        PressKey(editor, Key.R, KeyModifiers.Control); Assert.Single(Model(editor).Regions);
        PressKey(editor, Key.H, KeyModifiers.Control); Assert.Single(Model(editor).HapticTracks.SelectMany(t => t.Events));
    });

    [Fact]
    public Task PageMessagesCannotEditTheTimeline() => RunEditor(new Enhancement { MediaSource = "*" }, editor =>
    {
        SetField(editor, "_totalSeconds", 60d); SetField(editor, "_currentSeconds", 10d);
        editor.BrowserPreview.OnNativeKeyDown(Key.R, KeyModifiers.None); var region = Assert.Single(Model(editor).Regions); var start = region.Start;
        // A page script can post any key; only seek and fullscreen keys are relayed, never select, delete, undo, paste or save.
        foreach (var m in new[] { "ccp_editor_key:A:1:0", "ccp_editor_key:Delete:0:0", "ccp_editor_key:Z:1:0", "ccp_editor_key:V:1:0", "ccp_editor_key:Right:0:1" })
            editor.BrowserPreview.OnWebMessage(m);
        Assert.Same(region, Assert.Single(Model(editor).Regions)); Assert.Equal(start, region.Start);
        editor.BrowserPreview.OnWebMessage("ccp_editor_key:Escape:0:0"); editor.BrowserPreview.OnWebMessage("ccp_editor_key:Right:0:1"); Assert.Equal(11d, (double)Field(editor, "_currentSeconds")!, 6);
        editor.BrowserPreview.OnWebMessage("ccp_editor_key:Home:0:0"); Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!, 6);
    });

    [Fact]
    public Task SaveAfterMediaSwapKeepsStoredDurationNotPreviousClip() => RunEditorAsync(new Enhancement { MediaSource = "*", Metadata = new EnhancementMetadata { MediaDurationSeconds = 42.0 } }, async editor =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-editor-swap-").FullName; var path = IOPath.Combine(dir, "swapped.ccpenh.json");
        try
        {
            SetField(editor, "_totalSeconds", 123.4d); SetField(editor, "_currentSeconds", 50d);
            Call(editor, "TeardownPreview"); // WPF xaml.cs:5252 zeroes the clip length here
            Assert.Equal(0d, (double)Field(editor, "_totalSeconds")!); Assert.Equal(0d, (double)Field(editor, "_currentSeconds")!);
            await (Task)Call(editor, "SaveToAsync", path)!;
            Assert.Equal(42.0, EnhancementSerializer.LoadFromFile(path)!.Metadata.MediaDurationSeconds);
        }
        finally { Directory.Delete(dir, true); }
    });

    [Fact]
    public Task PreviewFullscreenReparentsAndExitsOnSignalMessageAndEscape() => RunEditor(new Enhancement { MediaSource = "https://example.com/video" }, editor =>
    {
        var scripts = new List<string>(); int reparentScopes = 0, activeScopes = 0; bool shownInScope = false;
        editor.BrowserPreview.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
        editor.PreviewMoveOverride = () => { reparentScopes++; activeScopes++; return new Scope(() => { if (((Window?)Field(editor, "_previewFullscreenWindow"))?.IsVisible == true) shownInScope = true; activeScopes--; }); };
        editor.BrowserPreview.OnNavigationCompleted(new Uri("https://example.com/video"));
        Assert.Contains(scripts, s => s.Contains("ccp_exit_fullscreen", StringComparison.Ordinal) && s.Contains("dblclick", StringComparison.Ordinal));
        editor.BrowserPreview.OnNativeFullscreenEntered(); Dispatcher.UIThread.RunJobs();
        var fsWin = Assert.IsType<Window>(Field(editor, "_previewFullscreenWindow"));
        Assert.True((bool)Field(editor, "_isPreviewFullscreen")! && fsWin.Topmost && fsWin.WindowDecorations == WindowDecorations.None && shownInScope);
        Assert.Equal((1, 0), (reparentScopes, activeScopes)); Assert.Same(editor.BrowserPreview, fsWin.Content); Assert.DoesNotContain(editor.BrowserPreview, editor.PreviewHost.Children);
        Assert.Contains(scripts, s => s.Contains("window._ccpForcedFs = true", StringComparison.Ordinal));
        editor.BrowserPreview.OnWebMessage("ccp_exit_fullscreen"); Dispatcher.UIThread.RunJobs();
        Assert.False((bool)Field(editor, "_isPreviewFullscreen")! || fsWin.Topmost); Assert.Null(Field(editor, "_previewFullscreenWindow"));
        Assert.Equal((2, 0), (reparentScopes, activeScopes)); Assert.Same(editor.BrowserPreview, editor.PreviewHost.Children[0]);
        Assert.Contains(scripts, s => s.Contains("window._ccpForcedFs = false", StringComparison.Ordinal) && s.Contains("webkitExitFullscreen", StringComparison.Ordinal));
        editor.BrowserPreview.OnNativeFullscreenEntered(); Dispatcher.UIThread.RunJobs();
        PressKey(Assert.IsType<Window>(Field(editor, "_previewFullscreenWindow")), Key.Escape);
        Assert.Null(Field(editor, "_previewFullscreenWindow")); Assert.Same(editor.BrowserPreview, editor.PreviewHost.Children[0]);
    });

    [Fact]
    public Task PanicExitsPreviewFullscreenAndRestoresBrowserPreview() => RunEditor(new Enhancement { MediaSource = "https://example.com/video" }, editor =>
    {
        editor.BrowserPreview.ScriptInvoker = _ => Task.FromResult<string?>(null);
        editor.BrowserPreview.OnNativeFullscreenEntered(); Dispatcher.UIThread.RunJobs();
        Assert.True((bool)Field(editor, "_isPreviewFullscreen")!); Assert.IsType<Window>(Field(editor, "_previewFullscreenWindow"));
        PanicSurfaces.StopAll("test"); Dispatcher.UIThread.RunJobs();
        Assert.False((bool)Field(editor, "_isPreviewFullscreen")!); Assert.Null(Field(editor, "_previewFullscreenWindow"));
        Assert.Same(editor.BrowserPreview, editor.PreviewHost.Children[0]);
    });
}
