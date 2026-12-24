using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Companion > Personality, Permissions, Links and AI in the roomy look (owner 2026-12-24): each opens with a sign,
/// the look is picked on picture cards, and every permission is one switch beside its name and a line about it.
/// Frames go to CCP_PROOF_SHOTS.
/// </summary>
public sealed class CompanionRoomyPagesTests
{
    [Theory]
    [InlineData("en", 1532, 1002)]
    [InlineData("de", 1131, 900)]
    [InlineData("ru", 1131, 900)]
    public Task FourPagesReadAtAGlance(string language, int width, int height) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options()).ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var previous = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.Welcomed = s.HasAcceptedAgeVerification = true;
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        s.AvatarEnabled = s.AvatarMuted = true;
        s.AwarenessModeEnabled = false;
        var loc = LocalizationManager.Instance;
        var was = loc.CurrentLanguage;
        loc.SetLanguage(language);
        var w = new MainShellWindow { Width = width, Height = height };
        try
        {
            w.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var key in new[] { "personality", "permissions", "companionlinks", "companionai" })
            {
                w.ShowTab(key);
                Dispatcher.UIThread.RunJobs();
                var page = w.GetVisualDescendants().OfType<UserControl>().Single(c => c.IsEffectivelyVisible && c is PersonalityPage or PermissionsPage or LinksPage or AiPage && c.IsEffectivelyVisible);
                Assert.Single(page.GetVisualDescendants().OfType<PageSign>());
                if (page is PersonalityPage)
                {
                    var picker = page.GetVisualDescendants().OfType<CompanionPickerCard>().Single();
                    var looks = picker.FindControl<WrapPanel>("LookCards")!.Children.OfType<RadioButton>().ToArray();
                    var names = picker.FindControl<ComboBox>("CmbAvatar")!;
                    if (picker.FindControl<Control>("LookPanel")!.IsVisible)
                    {
                        Assert.Equal(names.Items.Count, looks.Length);
                        Assert.Equal(names.SelectedIndex, System.Array.IndexOf(looks, Assert.Single(looks, c => c.IsChecked == true)));
                        // A card press goes through the same door as the box, and the light follows it.
                        looks[^1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Dispatcher.UIThread.RunJobs();
                        Assert.Equal(looks.Length - 1, names.SelectedIndex);
                        Assert.True(Assert.Single(looks, c => c.IsChecked == true) == looks[^1]);
                    }
                }
                if (page is PermissionsPage)
                {
                    var grid = page.GetVisualDescendants().OfType<AiPermissionsGrid>().Single();
                    grid.FindControl<Control>("EffectPermsPanel")!.IsVisible = true;
                    grid.FindControl<Control>("EffectsLockBand")!.IsVisible = false;
                    Dispatcher.UIThread.RunJobs();
                    var boxes = grid.FindControl<Control>("EffectPermsPanel")!.GetVisualDescendants().OfType<CheckBox>().ToArray();
                    Assert.Equal(10, boxes.Length);
                    Assert.All(boxes, b =>
                    {
                        var row = Assert.IsType<Grid>(b.Parent);
                        Assert.IsType<RowColumns>(row.Parent);
                        Assert.Single(row.GetVisualDescendants().OfType<RowLabel>());
                        Assert.True(b.Bounds.Width > 0 && b.Bounds.Right <= row.Bounds.Width + 1);
                    });
                }
                Shot(w, $"{key}-{language}");
                var scroll = page.GetVisualDescendants().OfType<ScrollViewer>().First();
                Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                if (language == "en" || scroll.Extent.Height > scroll.Viewport.Height * 1.2)
                {
                    scroll.Offset = new Vector(0, scroll.Extent.Height);
                    Dispatcher.UIThread.RunJobs();
                    Shot(w, $"{key}-{language}-end");
                }
            }
        }
        finally
        {
            loc.SetLanguage(was);
            foreach (var o in w.OwnedWindows.ToList()) o.Close();
            w.RequestExit();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = previous;
        }
        return Task.CompletedTask;
    });

    private static void Shot(MainShellWindow w, string name)
    {
        if (System.Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is not { Length: > 0 } dir) return;
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, "companion-" + name + ".png"));
    }
}
