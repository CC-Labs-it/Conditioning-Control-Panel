using System;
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
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AccountSeedTests
{
    [Fact]
    public void StudioJourney_ProfileButtonsPersistCancelResetAndExport() => WithFreshInstall(() => WithEquipWire(async wire =>
    {
        ProfileEquipSync.ReadyForTests = _ => false;
        string account = "studio-" + Guid.NewGuid().ToString("N");
        SignIn(account, L40Profile(account));
        var settings = CoreSettings.Current;
        settings.UserDisplayName = "Long Name With Spaces 1234567890";
        var login = CoreAccount.IsLoggedInProvider;
        var directory = Environment.GetEnvironmentVariable("CCP_PLATE_PROOF_DIR");
        var shelf = ProfileStudioDraft.FileFor(CorePaths.UserData, account);
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current == null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var shell = new MainShellWindow { Width = 1280, Height = 720 };
                static void Click(Button b)
                {
                    Assert.True(b.IsEffectivelyEnabled, b.Name);
                    Assert.True(b.IsEffectivelyVisible, b.Name);
                    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                }
                async Task Frame(Window w, string id)
                {
                    if (directory == null) return;
                    Directory.CreateDirectory(directory);
                    for (int i = 0; i < 10; i++)
                    {
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                        Dispatcher.UIThread.RunJobs();
                        await Task.Delay(32);
                    }
                    HeadlessRendering.RenderLiveTree(w);
                    using var frame = w.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    frame.Save(Path.Combine(directory, "journey-" + id + ".png"));
                }
                try
                {
                    shell.Show();
                    shell.ShowTab("discord");
                    var page = shell.ProfilePage!;
                    page.DisplayOwnProfile();
                    shell.RefreshProfileShareButton();
                    Dispatcher.UIThread.RunJobs();
                    await Frame(shell, "before");
                    ProfileCustomizeDialog Open()
                    {
                        Click(page.FindControl<Button>("BtnProfileCustomize")!);
                        return Assert.Single(shell.OwnedWindows.OfType<ProfileCustomizeDialog>());
                    }
                    var editor = Open();
                    await Frame(editor, "first");
                    Assert.True(editor.Result.IsEmpty);
                    var tabs = editor.FindControl<Panel>("SectionTabs")!;
                    Assert.Equal(7, tabs.Children.Count);
                    for (int i = 0; i < tabs.Children.Count; i++)
                    {
                        Click((Button)tabs.Children[i]);
                        await Frame(editor, "tab-" + i);
                    }
                    var scenes = editor.FindControl<Grid>("Scenes")!;
                    for (int i = 0; i < 12; i++)
                        Click(scenes.Children.OfType<Button>().ElementAt(i % 3));
                    var chosen = editor.Result.BannerId;
                    Assert.False(string.IsNullOrEmpty(chosen));
                    Click(editor.FindControl<Button>("BtnStore")!);
                    Click(editor.FindControl<Button>("BtnReset")!);
                    Assert.True(editor.Result.IsEmpty);
                    Click(editor.FindControl<Button>("BtnUndo")!);
                    Assert.Equal(chosen, editor.Result.BannerId);
                    Click(editor.FindControl<Button>("BtnRedo")!);
                    Assert.True(editor.Result.IsEmpty);
                    Click(editor.FindControl<Button>("BtnUndo")!);
                    await Frame(editor, "undo");
                    // The preceding save was acknowledged without changing the open card.
                    settings.ProfileStudioRevision++;
                    Click(editor.FindControl<Button>("BtnSave")!);
                    for (var i = 0; i < 40 && settings.ProfileCosmetics.BannerId != chosen; ++i)
                        await Task.Delay(10);
                    Assert.Equal(chosen, settings.ProfileCosmetics.BannerId);
                    Assert.True(settings.ProfileStudioPushOwed);
                    Assert.True(File.Exists(shelf));
                    await Frame(shell, "saved");
                    editor = Open();
                    Assert.Equal(chosen, editor.Result.BannerId);
                    Click(editor.FindControl<Button>("BtnReset")!);
                    // A legacy sync can replace the look without changing the revision.
                    var savedLook = settings.ProfileCosmetics;
                    settings.ProfileCosmetics = new();
                    Click(editor.FindControl<Button>("BtnSave")!);
                    Assert.True(editor.IsVisible);
                    settings.ProfileCosmetics = savedLook;
                    Click(editor.FindControl<Button>("BtnCancel")!);
                    Assert.Equal(chosen, settings.ProfileCosmetics.BannerId);
                    Click(page.FindControl<Button>("BtnProfileShare")!);
                    var share = Assert.Single(shell.OwnedWindows.OfType<ProfileCardExport>());
                    await Frame(share, "share");
                    Assert.All(share.GetVisualDescendants().OfType<CheckBox>(), b => Assert.False(b.IsChecked));
                    var picker = Assert.Single(share.GetVisualDescendants().OfType<ComboBox>());
                    var sizes = new[] { (1200, 630), (1080, 1080), (1080, 1350), (1080, 1920) };
                    for (var i = 0; i < sizes.Length; ++i)
                    {
                        picker.SelectedIndex = i;
                        Dispatcher.UIThread.RunJobs();
                        var size = share.Output!.PixelSize;
                        Assert.Equal(sizes[i], (size.Width, size.Height));
                        if (directory != null) share.Output.Save(Path.Combine(directory, $"journey-card-{i}.png"));
                    }
                    share.Close(false);
                    Dispatcher.UIThread.RunJobs();
                    editor = Open();
                    Click(editor.FindControl<Button>("BtnReset")!);
                    Click(editor.FindControl<Button>("BtnSave")!);
                    for (var i = 0; i < 40 && !settings.ProfileCosmetics.IsEmpty; ++i)
                        await Task.Delay(10);
                    Assert.True(settings.ProfileCosmetics.IsEmpty);
                    Assert.True(settings.ProfileStudioPushOwed);
                    Assert.Empty(wire.Seen);
                }
                finally
                {
                    foreach (var window in shell.OwnedWindows.ToArray()) window.Close();
                    shell.Close();
                }
            });
        }
        finally
        {
            CoreAccount.IsLoggedInProvider = login;
            ProfileStudioRecovery.DeleteAccount(shelf);
        }
    }));
}
