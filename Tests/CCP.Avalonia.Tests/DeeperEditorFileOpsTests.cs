using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;
using AppA = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorFileOpsTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static object? Call(DeeperEditorWindow w, string name, params object?[] args)
    {
        var result = typeof(DeeperEditorWindow).GetMethod(name, Private)!.Invoke(w, args);
        Dispatcher.UIThread.RunJobs();
        return result;
    }

    private static (IDisposable scope, SaveExportPickerProxy picker) BindSavePicker(string dir, string savePath)
    {
        var folder = DispatchProxy.Create<IStorageFolder, NewEnhancementSourceTests.ItemProxy>();
        ((NewEnhancementSourceTests.ItemProxy)(object)folder).PathValue = new Uri(dir + Path.DirectorySeparatorChar);
        var file = DispatchProxy.Create<IStorageFile, NewEnhancementSourceTests.ItemProxy>();
        ((NewEnhancementSourceTests.ItemProxy)(object)file).PathValue = new Uri(savePath);
        var provider = DispatchProxy.Create<IStorageProvider, SaveExportPickerProxy>();
        var picker = (SaveExportPickerProxy)(object)provider;
        picker.Folder = folder;
        picker.SaveResult = file;
        return (NewEnhancementSourceTests.BindStorageProvider(new NewEnhancementSourceTests.Factory(provider)), picker);
    }

    private static byte[] MinimalWav()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8); bw.Write(40); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
        bw.Write(8000); bw.Write(16000); bw.Write((short)2); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(4); bw.Write(0);
        return ms.ToArray();
    }

    [Fact]
    public Task SaveAndSaveAsDelegateToDeeperLibraryAndRaiseLibraryChanged() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-fileops-").FullName;
        var directPath = Path.Combine(dir, "direct.ccpenh.json");
        var saveAsPath = Path.Combine(dir, "picked.ccpenh.json");
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new ConditioningControlPanel.Services.SettingsService(Path.Combine(dir, "settings.json"))
            { SaveDebounceDueTimeMilliseconds = System.Threading.Timeout.Infinite };
        CoreSettings.ServiceProvider = () => service;
        var settings = service.Current;
        var (storageScope, picker) = BindSavePicker(dir, saveAsPath);
        using var _ = storageScope;
        var editor = new DeeperEditorWindow(new Enhancement
        {
            MediaType = MediaTypes.Audio, MediaSource = "*",
            Metadata = new EnhancementMetadata { Name = "My/Clip" },
        }, null);
        int changedCount = 0;
        void OnChanged(object? s, EventArgs e) => changedCount++;

        try
        {
            settings.HasSeededDeeperDemos = true;
            settings.DeeperLastDirectory = "";
            editor.Show(); Dispatcher.UIThread.RunJobs();

            // Without the app library, WPF's fallback name and the editor's own writer and reader apply.
            Assert.Null(AppA.DeeperLibrary);
            await (Task)Call(editor, "SaveAsAsync")!;
            Assert.Equal("Untitled" + EnhancementLibrary.FileSuffix, picker.SaveOptions!.SuggestedFileName);
            Assert.True(File.Exists(saveAsPath));
            await (Task)Call(editor, "OpenProjectAsync", saveAsPath)!;
            Assert.Equal(saveAsPath, editor.LoadedFilePath);
            Assert.Equal(dir, settings.DeeperLastDirectory);
            File.Delete(saveAsPath);
            settings.DeeperLastDirectory = "";

            AppA.StartDeeperLibrary();
            var library = AppA.DeeperLibrary!;
            library.LibraryChanged += OnChanged;

            await (Task)Call(editor, "SaveAsAsync")!;
            var model = (Enhancement)typeof(DeeperEditorWindow).GetField("_enhancement", Private)!.GetValue(editor)!;
            Assert.Equal(library.SuggestedFileName(model), picker.SaveOptions!.SuggestedFileName);
            Assert.Equal(Path.GetFullPath(library.LibraryFolder),
                picker.RequestedFolder!.LocalPath.TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal(1, changedCount);
            Assert.True(File.Exists(saveAsPath));
            Assert.Equal(dir, library.LastDirectory);

            await (Task)Call(editor, "SaveToAsync", directPath)!;
            Assert.Equal(2, changedCount);
            Assert.Contains(Path.GetFullPath(directPath), library.RecentFiles);

            await (Task)Call(editor, "OpenProjectAsync", saveAsPath)!;
            Assert.Equal(saveAsPath, editor.LoadedFilePath);
            Assert.Equal(Path.GetFullPath(saveAsPath), library.RecentFiles[0]);
        }
        finally
        {
            if (AppA.DeeperLibrary != null) AppA.DeeperLibrary.LibraryChanged -= OnChanged;
            foreach (var w in editor.OwnedWindows.ToArray()) w.Close();
            editor.ForceClose();
            AppA.StopDeeperLibrary();
            CoreSettings.ServiceProvider = oldProvider;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task ExportSuccessShowsToastWithoutModalDialog() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-deeper-export-").FullName;
        var srcWav = Path.Combine(dir, "clip.wav");
        var destWav = Path.Combine(dir, "clip (CCP).wav");
        File.WriteAllBytes(srcWav, MinimalWav());

        var oldNotifications = AppA.Notifications;
        var toastHost = new StackPanel();
        var notifications = new NotificationService();
        notifications.AttachHost(toastHost);
        AppA.Notifications = notifications;

        var (storageScope, _) = BindSavePicker(dir, destWav);
        using var _scope = storageScope;
        var editor = new DeeperEditorWindow(new Enhancement
        {
            MediaType = MediaTypes.Audio, MediaSource = srcWav,
            Metadata = new EnhancementMetadata { Name = "ExportTest" },
        }, null);

        try
        {
            editor.Show(); Dispatcher.UIThread.RunJobs();
            var exportTask = (Task)Call(editor, "ExportEnhancedAsync")!;
            Dispatcher.UIThread.RunJobs();

            Assert.True(exportTask.IsCompletedSuccessfully, "Export success should complete without waiting on a modal dialog");
            Assert.Empty(editor.OwnedWindows);
            Assert.True(File.Exists(destWav));

            var toast = Assert.Single(toastHost.Children.OfType<Border>());
            Assert.Equal(Loc.GetF("deeper_editor_export_success_fmt", destWav),
                Assert.IsType<Grid>(toast.Child).Children.OfType<TextBlock>().First().Text);
            Assert.Equal(Color.Parse("#4CAF50"), Assert.IsType<SolidColorBrush>(toast.BorderBrush).Color);
            Assert.Equal(TimeSpan.FromSeconds(8), Assert.IsType<DispatcherTimer>(toast.Tag).Interval);
        }
        finally
        {
            foreach (var b in toastHost.Children.OfType<Border>())
                if (b.Tag is DispatcherTimer t) t.Stop();
            foreach (var w in editor.OwnedWindows.ToArray()) w.Close();
            editor.ForceClose();
            AppA.Notifications = oldNotifications;
            Directory.Delete(dir, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RefreshValidationResetsTooltipWhenIssuesBecomeClean() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var model = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "*" };
        model.TimelineItems.Add(new TimelineItem { Id = "bad", Kind = TimelineItemKind.Effect, Start = -5 });
        var editor = new DeeperEditorWindow(model, null);
        try
        {
            editor.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("deeper_editor_validation_click_for_details_tip"), ToolTip.GetTip(editor.TxtValidationSummary));

            model.TimelineItems.Clear();
            Call(editor, "RefreshValidation");
            Assert.True(editor.TxtValidationClean.IsVisible);
            Assert.Equal(Loc.Get("deeper_editor_tt_validation"), ToolTip.GetTip(editor.TxtValidationSummary));
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    public class SaveExportPickerProxy : DispatchProxy
    {
        internal IStorageFolder Folder = null!;
        internal IStorageFile? SaveResult;
        internal Uri? RequestedFolder;
        internal FilePickerSaveOptions? SaveOptions;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "TryGetFolderFromPathAsync" => RecordFolder((Uri)args![0]!),
            "SaveFilePickerAsync" => RecordSave((FilePickerSaveOptions)args![0]!),
            "get_CanSave" => true,
            "get_CanOpen" or "get_CanPickFolder" => false,
            "Dispose" => null,
            _ => throw new NotSupportedException(method?.Name),
        };

        private Task<IStorageFolder?> RecordFolder(Uri uri) { RequestedFolder = uri; return Task.FromResult<IStorageFolder?>(Folder); }
        private Task<IStorageFile?> RecordSave(FilePickerSaveOptions options) { SaveOptions = options; return Task.FromResult(SaveResult); }
    }
}
