using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 titles every Settings card with `SettingsCardTitle` (Resources/Theme/MainWindow.xaml:621:
/// Fredoka 22 SemiBold, wrapping, in the section hue). The Account section's four cards still read 14 Bold here.</summary>
public sealed class SettingsCardTitleTests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>Every Settings section and card carries as many `SettingsCardTitle` titles as its WPF twin.</summary>
    [Fact]
    public void EverySettingsSectionTitlesItsCardsAsWpfDoes()
    {
        var wpfDir = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Views", "Controls", "AppSettings");
        var avDir = Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Controls", "AppSettings");
        var checkedFiles = 0;
        foreach (var wpf in Directory.GetFiles(wpfDir, "*.xaml"))
        {
            var av = Path.Combine(avDir, Path.GetFileNameWithoutExtension(wpf) + ".axaml");
            Assert.True(File.Exists(av), $"{Path.GetFileName(wpf)} has a twin on this head");
            int wpfCount = Regex.Matches(File.ReadAllText(wpf), "Style=\"\\{StaticResource SettingsCardTitle\\}\"").Count;
            int avCount = Regex.Matches(File.ReadAllText(av), "Theme=\"\\{StaticResource SettingsCardTitle\\}\"").Count;
            Assert.True(wpfCount == avCount, $"{Path.GetFileName(av)}: {avCount} SettingsCardTitle, WPF has {wpfCount}");
            checkedFiles++;
        }
        Assert.True(checkedFiles >= 11, $"saw {checkedFiles} section files");
    }

    [Fact]
    public void TheAccountCardsWearTheCardTitle() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var section = new AccountSettingsSection();
        var window = new Window { Width = 1100, Height = 2600, Content = new ScrollViewer { Content = section } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var hue = Application.Current!.FindResource("SectionHueAccountBrush") as ISolidColorBrush;
            foreach (var key in new[] { "label_link_accounts", "label_cloud_settings_backup", "label_data_privacy", "section_support_development" })
            {
                var title = section.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Loc.Get(key));
                Assert.Equal(22, title.FontSize);
                Assert.Equal(FontWeight.SemiBold, title.FontWeight);
                Assert.Equal(TextWrapping.Wrap, title.TextWrapping);
                Assert.Contains("Fredoka", title.FontFamily.ToString());
                Assert.Equal(hue?.Color, (title.Foreground as ISolidColorBrush)?.Color);
            }
            if (Environment.GetEnvironmentVariable("CCP_H8_PROOF_DIR") is { Length: > 0 } dir)
            {
                // The proof still shows the three signed-in cards too (they start hidden, as on WPF).
                foreach (var name in new[] { "AccountLinkingSection", "CloudSettingsBackupSection", "DataPrivacySection" })
                    section.FindControl<Border>(name)!.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "AccountSettingsSection-cards.png"));
            }
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
