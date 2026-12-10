using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Lane z21 (audit e4, App Settings, Presets and Data): the places this head read differently from WPF 7.4.5.</summary>
public sealed class AppSettingsPresetsZ21Tests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    /// <summary>e4 item 5: the file pickers carry WPF's filter names (MainWindow.PresetIO.cs:71, 101;
    /// MainWindow.CloudBackup.cs:211), All files included on the phrase import.</summary>
    [Fact]
    public void FilePickersCarryWpfFilterNames()
    {
        var data = Source("CCP.Avalonia/Views/Controls/AppSettings/DataSettingsSection.axaml.cs");
        Assert.Equal(2, CountOf(data, "new FilePickerFileType(\"Phrase backup (*.ccpphrases.json)\")"));
        Assert.Equal(1, CountOf(data, "new FilePickerFileType(\"All files (*.*)\")"));
        Assert.DoesNotContain("FilePickerFileType(Loc.Get(\"set2_data_phrase_backup_title\"))", data);
        var account = Source("CCP.Avalonia/Views/Controls/AppSettings/AccountSettingsSection.axaml.cs");
        Assert.Contains("new FilePickerFileType(\"JSON files (*.json)\")", account);
    }

    private static int CountOf(string text, string needle)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(needle, i, System.StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    /// <summary>e4 item 6: WPF PresetsTabView.xaml.cs:76-81 re-mixes the two label inks every time the tab is
    /// shown, not only when it first attaches, so a mod retheme lands on the next visit.</summary>
    [Fact]
    public Task PresetInksRemixOnEveryShow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var view = new PresetsTabView();
        var window = new Window { Content = view, Width = 1400, Height = 1000 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var painted = Assert.IsAssignableFrom<ISolidColorBrush>(view.Resources["SdPresetInk"]).Color;
            var stale = new ImmutableSolidColorBrush(Colors.Lime);
            view.Resources["SdPresetInk"] = stale;
            view.Resources["SdSessionInk"] = stale;
            view.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Same(stale, view.Resources["SdPresetInk"]);   // hidden: nothing repaints
            view.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(painted, Assert.IsAssignableFrom<ISolidColorBrush>(view.Resources["SdPresetInk"]).Color);
            Assert.NotSame(stale, view.Resources["SdSessionInk"]);
            // Evidence still for the lane report (only when asked for).
            if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, "z21-presets-reshown.png"));
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
