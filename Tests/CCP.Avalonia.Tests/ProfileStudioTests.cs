using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ProfileStudioTests
{
    [Fact]
    public void UndoRestoresTransformsAndSavedLooksWithoutSharingReferences()
    {
        var draft = new ProfileStudioDraft(null);
        var card = new ProfileCosmetics { AvatarDeco = "bambi_silk_bow", DecoTransform = new CosmeticTransform { X = .2 } };
        Assert.True(draft.Record(card));
        Assert.False(draft.Record(card));
        draft.Store(card);
        Assert.True(draft.Record(card));
        Assert.False(draft.CanStore(card));
        card.DecoTransform.X = .5;
        draft.Record(card);
        Assert.Equal(.2, draft.Shelf.Single().DecoTransform!.X);
        Assert.Equal(.2, draft.Move(false).DecoTransform!.X);
        var first = draft.Move(false);
        Assert.Empty(draft.Shelf);
        Assert.True(draft.CanRedo);
        draft.Move(true);
        Assert.Single(draft.Shelf);
        first.AvatarDeco = null;
        draft.Record(first);
        Assert.False(draft.CanRedo);
    }

    [Fact]
    public void TheShelfWaitsForSaveAndScopesEachFileToTheCurrentAccount()
    {
        var root = Directory.CreateTempSubdirectory("ccp-studio-");
        try
        {
            var path = ProfileStudioDraft.FileFor(root.FullName, "a");
            Assert.NotEqual(path, ProfileStudioDraft.FileFor(root.FullName, "b"));
            Assert.NotEqual(path, ProfileStudioDraft.FileFor(root.FullName, null));
            var draft = new ProfileStudioDraft(path);
            draft.Store(new ProfileCosmetics { BannerId = "drone_control", FrameId = "profile.frame.gilt" });
            Assert.False(File.Exists(path));
            draft.Save();
            var reload = new ProfileStudioDraft(path);
            reload.Load(c => { c.FrameId = null; return c; });
            var look = Assert.Single(reload.Shelf);
            Assert.Equal("drone_control", look.BannerId);
            Assert.Null(look.FrameId);
            reload.Remove(0);
            reload.Save();
            reload.Load(c => c);
            Assert.Empty(reload.Shelf);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public Task UnsyncedLooksAreOptInAndResetRemovesEverySelection() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var root = Directory.CreateTempSubdirectory("studio-recovery-");
        var file = ProfileStudioDraft.FileFor(root.FullName, "member");
        ProfileStudioRecovery.Store(file, new ProfileCosmetics { BannerId = "drone_control", AvatarId = "avatar_drone_3" });
        var original = new ProfileCosmetics { BannerId = "lock_vault", AvatarId = "avatar_circe_1" };
        var dialog = new ProfileCustomizeDialog(original, null, displayName: "Example", shelfFile: file);
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            dialog.Show();
            var saved = dialog.FindControl<StackPanel>("SavedLooks")!;
            Assert.True(dialog.FindControl<StackPanel>("LooksSection")!.IsVisible);
            Assert.Equal("lock_vault", dialog.Result.BannerId);
            Press(saved.GetLogicalDescendants().OfType<Button>().First());
            Assert.Equal("drone_control", dialog.Result.BannerId);
            Press(dialog.FindControl<Button>("BtnReset")!);
            Assert.True(dialog.Result.IsEmpty);
            Assert.Null(ProfilePlate.ThemeFor(dialog.Result.BannerId));
            Assert.Null(ProfilePlate.PortraitFor(dialog.Result, null));
            Press(dialog.FindControl<Button>("BtnUndo")!);
            Assert.Equal("drone_control", dialog.Result.BannerId);
            Press(saved.GetLogicalDescendants().OfType<Button>().Last());
            Assert.Empty(saved.Children);
            Press(dialog.FindControl<Button>("BtnUndo")!);
            Assert.NotEmpty(saved.Children);
            Press(dialog.FindControl<Button>("BtnCancel")!);
            Assert.NotNull(ProfileStudioRecovery.Read(file));
            Assert.Equal("lock_vault", original.BannerId);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            root.Delete(recursive: true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ApplyingALookIsOneUndoStepAndSharingHidesIdentity() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var original = new ProfileCosmetics { BannerId = "lock_vault", AvatarId = "avatar_circe_1" };
        var dialog = new ProfileCustomizeDialog(original, null, displayName: "Example", level: "42") { StillCurrent = () => false };
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            dialog.Show();
            dialog.SelectSection("looks");
            var choices = dialog.FindControl<StackPanel>("Presets")!;
            Assert.Equal(3, choices.Children.Count);
            Press(choices.Children[0].GetLogicalDescendants().OfType<Button>().First());
            Assert.Equal("bambi_arcade", dialog.Result.BannerId);
            Assert.Equal("avatar_bambi_3", dialog.Result.AvatarId);
            Assert.Contains("bambi_plush_bunny", dialog.Result.Charms);
            var arrange = new WardrobeEditorDialog(dialog.Result, null, studioName: "Example", level: "42");
            try
            {
                var stage = arrange.FindControl<Canvas>("Stage")!;
                var plate = Assert.Single(stage.Children.OfType<ProfilePlate>());
                var charm = Assert.Single(stage.Children.OfType<Image>());
                Assert.Equal(3, plate.Width / plate.Height, 6);
                var (x, y) = ProfilePlate.Anchor("bambi_arcade", "bambi_plush_bunny", 0);
                Assert.Equal(x * plate.Width, Canvas.GetLeft(charm) + charm.Width / 2, 4);
                Assert.Equal(y * plate.Height, Canvas.GetTop(charm) + charm.Height / 2, 4);
            }
            finally { arrange.Close(); }
            Assert.Equal("lock_vault", original.BannerId);
            Press(dialog.FindControl<Button>("BtnUndo")!);
            Assert.Equal("lock_vault", dialog.Result.BannerId);
            Press(dialog.FindControl<Button>("BtnRedo")!);
            Assert.Equal("bambi_arcade", dialog.Result.BannerId);
            dialog.SetPreview("share");
            var labels = dialog.FindControl<Control>("StudioPlate")!.GetLogicalDescendants()
                .OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(ProfilePlate.AnonymousMark, labels);
            Assert.Contains(Loc.Get("profile_studio_anonymous"), dialog.FindControl<TextBlock>("StudioNotice")!.Text);
            Assert.DoesNotContain("Example", labels);
            Assert.DoesNotContain("42", labels);
            Press(dialog.FindControl<Button>("BtnSave")!);
            Assert.True(dialog.IsVisible);
            Assert.Equal(Loc.Get("profile_studio_changed"), dialog.FindControl<TextBlock>("StudioNotice")!.Text);
        }
        finally { dialog.Close(); }
        return Task.CompletedTask;
    });
}
