using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF SessionCompleteWindow.xaml.cs:188: a media row on the recap reveals its file with the file
/// SELECTED in the file manager (ExplorerLauncher.RevealInExplorer), and settles for the folder only
/// when the file is gone (#998).</summary>
public sealed class SessionCompleteRevealTests
{
    [Fact]
    public void AMediaRowSelectsItsFileInTheFileManager() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ccp-s12-recap-" + Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(dir, "clip one.mp4");
        File.WriteAllBytes(file, new byte[] { 1 });
        var selected = new List<string>();
        var opened = new List<string>();
        var (oldShell, oldSelect) = (ExternalOpener.Shell, ExternalOpener.SelectInFileManager);
        ExternalOpener.Shell = target => { opened.Add(target); return true; };
        ExternalOpener.SelectInFileManager = target => { selected.Add(target); return true; };
        var log = new SessionLog
        {
            SessionId = "recap", SessionName = "Recap", Completed = true,
            Media = new List<MediaLogEntry> { new() { Type = MediaType.Video, FilePath = file, SessionTimeSeconds = 3 } },
        };
        var window = new SessionCompleteWindow(log, playSound: false);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var row = window.FindControl<ItemsControl>("MediaList")!.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Tag as string == file);   // the real row the recap drew
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { Path.GetFullPath(file) }, selected);
            Assert.Empty(opened);   // the folder alone was the gap

            File.Delete(file);   // gone since the recap opened: its folder, as WPF's fallback
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(selected);
            Assert.Equal(new[] { dir }, opened);
        }
        finally
        {
            (ExternalOpener.Shell, ExternalOpener.SelectInFileManager) = (oldShell, oldSelect);
            window.Close();
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    /// <summary>Lane s12: an online picture is logged by its URL (as WPF). WPF's RevealInExplorer finds no file, no
    /// folder and no parent folder for a URL and returns false, so the recap says the file was not found and names
    /// it; nothing opens and nothing is selected.</summary>
    [Fact]
    public void ARemotePictureRowSaysNotFoundAsWpfDoes() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        const string url = "https://example.invalid/media/pic.jpg";
        var selected = new List<string>();
        var opened = new List<string>();
        var (oldShell, oldSelect) = (ExternalOpener.Shell, ExternalOpener.SelectInFileManager);
        ExternalOpener.Shell = target => { opened.Add(target); return true; };
        ExternalOpener.SelectInFileManager = target => { selected.Add(target); return true; };
        var log = new SessionLog
        {
            SessionId = "recap-url", SessionName = "Recap", Completed = true,
            Media = new List<MediaLogEntry> { new() { Type = MediaType.Image, FilePath = url, SessionTimeSeconds = 3 } },
        };
        var window = new SessionCompleteWindow(log, playSound: false);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var row = window.FindControl<ItemsControl>("MediaList")!.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Tag as string == url);
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(selected);
            Assert.Empty(opened);
            var dialog = Assert.Single(window.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>());
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").Contains(url));
            dialog.Close();
        }
        finally
        {
            (ExternalOpener.Shell, ExternalOpener.SelectInFileManager) = (oldShell, oldSelect);
            foreach (var w in window.OwnedWindows.ToList()) w.Close();
            window.Close();
        }
    });
}
