using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c38 items 14 and 15: the session editor's segment popup. "+ Add" opens WPF's PhraseInputDialog
/// (FeatureSettingsPopup.xaml.cs:534-538, :628-709: "Add Phrase", "Enter a new phrase:", Add then Cancel, Enter
/// adds, Escape cancels, 350 wide) for both segment kinds, and the empty-pool Import notice (:603) is a modal box
/// titled "Import" with the Information icon, awaited before the popup goes on.</summary>
public sealed class FeatureSettingsPopupPhraseTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static string? Text(Button b) => b.Content switch
        {
            TextBlock t => t.Text, string s => s, global::ConditioningControlPanel.Avalonia.Controls.IconLabel l => l.Text, _ => null,
        };

    private static (Window Host, FeatureSettingsPopup Popup, List<string> Phrases) Open(string featureId)
    {
        var popup = new FeatureSettingsPopup();
        var host = new Window { Content = popup, Width = 500, Height = 700 };
        host.Show();
        var phrases = new List<string>();
        bool sub = featureId == "subliminal";
        popup.LoadEvent(new TimelineEvent { FeatureId = featureId, EventType = TimelineEventType.Start }, 60,
            sub ? phrases : null, sub ? null : phrases);
        Dispatcher.UIThread.RunJobs();
        return (host, popup, phrases);
    }

    private static Button PhraseButton(FeatureSettingsPopup popup, string text) =>
        popup.FindControl<StackPanel>("SettingsPanel")!.GetVisualDescendants().OfType<Button>().First(b => Text(b) == text);

    [Theory]
    [InlineData("subliminal", Key.Enter)]
    [InlineData("subliminal", Key.Escape)]
    [InlineData("bouncing_text", Key.Enter)]
    [InlineData("bouncing_text", Key.Escape)]
    public Task AddOpensWpfsPhraseDialog_EnterAddsAndEscapeCancels(string featureId, Key key) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var (host, popup, phrases) = Open(featureId);
        try
        {
            PhraseButton(popup, Loc.Get("btn_add_2")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(host.OwnedWindows.OfType<PhraseInputDialog>());
            Assert.Equal("Add Phrase", dialog.Title);
            Assert.Equal(350, dialog.Width);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Enter a new phrase:");
            Assert.Equal("Add", Text(dialog.AddButton));
            Assert.Equal("Cancel", Text(dialog.CancelButton));
            var row = (StackPanel)dialog.AddButton.Parent!;
            Assert.True(row.Children.IndexOf(dialog.AddButton) < row.Children.IndexOf(dialog.CancelButton));
            Assert.True(dialog.AddButton.IsDefault);
            Assert.False(dialog.AddButton.IsCancel);
            Assert.True(dialog.CancelButton.IsCancel);
            Assert.False(dialog.CancelButton.IsDefault);

            dialog.Input.Text = "good thoughts";
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = dialog.Input });
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.IsVisible);
            if (key == Key.Enter) Assert.Equal(new[] { "good thoughts" }, phrases);
            else Assert.Empty(phrases);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ThePhraseDialogRendersAsWpfs() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var dialog = new PhraseInputDialog("Add Phrase", "Enter a new phrase:");
        try
        {
            dialog.Show();
            dialog.Input.Text = "good thoughts";
            for (int i = 0; i < 3; i++) { dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(350, dialog.Bounds.Width);
            if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                System.IO.Directory.CreateDirectory(dir);
                dialog.CaptureRenderedFrame()?.Save(System.IO.Path.Combine(dir, "y40-add-phrase.png"));
            }
        }
        finally { dialog.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ImportWithAnEmptyPoolAwaitsAnInformationBoxTitledImport() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var saved = CoreSettings.Current.SubliminalPool;
        CoreSettings.Current.SubliminalPool = new Dictionary<string, bool> { ["off"] = false };
        var (host, popup, phrases) = Open("subliminal");
        try
        {
            var noticeOpen = new TaskCompletionSource();
            Window? noticeOwner = null;
            popup.ImportNotice = owner => { noticeOwner = owner; return noticeOpen.Task; };
            int changes = 0;
            popup.SettingsChanged += (_, _) => changes++;
            PhraseButton(popup, "Import from Global Settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(host, noticeOwner);
            Assert.Empty(phrases);
            Assert.Equal(0, changes);
            noticeOpen.SetResult();
            Dispatcher.UIThread.RunJobs();
        }
        finally { host.Close(); CoreSettings.Current.SubliminalPool = saved; }

        // The real notice: WPF's MessageBox("No enabled phrases found in global settings.", "Import", OK, Information).
        var notice = FeatureSettingsPopup.BuildImportNotice();
        Assert.Equal("Import", notice.Title);
        Assert.Equal(MessageIcon.Information, notice.Icon);
        Assert.Equal("No enabled phrases found in global settings.", notice.FindControl<TextBlock>("TxtMessage")!.Text);
        Assert.True(notice.FindControl<Button>("BtnOk")!.IsVisible);
        Assert.False(notice.FindControl<Button>("BtnCancel")!.IsVisible);
        return Task.CompletedTask;
    });
}
