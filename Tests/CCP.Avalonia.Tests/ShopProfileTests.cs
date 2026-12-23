using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class ShopProfileTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    private static void Activate(Control tile) => tile.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    [Fact]
    public Task LockedTilesCannotEquip_ResetClearsAllSlotsAndUndoRestoresTheDraft() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var old = PrizeOwnership.IsGranted;
        var raw = new ProfileCosmetics();
        ProfileCustomizeDialog? dialog = null;
        try
        {
            // Seven sold items and one gift (the 7.4.4 Year One frame), which a picker lists only when owned.
            Assert.Equal(8, ShopCosmeticsRegistry.Items.Count);
            Assert.Single(ShopCosmeticsRegistry.Items, i => i.Gift);
            Assert.All(ShopCosmeticsRegistry.Frames, item => Assert.NotNull(ModArt.ShopFrame(item.Id)));
            Assert.All(ShopCosmeticsRegistry.Avatars, item => Assert.NotNull(ModArt.AvatarPreset(item.Id)));
            PrizeOwnership.IsGranted = _ => false;
            dialog = new ProfileCustomizeDialog(raw, null);
            var frames = dialog.FindControl<WrapPanel>("FrameHost")!;
            var avatars = dialog.FindControl<WrapPanel>("AvatarHost")!;
            Assert.Equal(6, frames.Children.Count);
            Activate(frames.Children[1]);
            Activate(avatars.Children.Last());
            Assert.Null(dialog.Result.FrameId);
            Assert.Null(dialog.Result.AvatarId);
            dialog.Close();
            PrizeOwnership.IsGranted = _ => true;
            dialog = new ProfileCustomizeDialog(raw, null);
            Assert.Equal(7, dialog.FindControl<WrapPanel>("FrameHost")!.Children.Count);
            Activate(dialog.FindControl<WrapPanel>("FrameHost")!.Children[1]);
            Activate(dialog.FindControl<WrapPanel>("AvatarHost")!.Children.Last());
            var equippedFrame = dialog.Result.FrameId;
            Assert.NotNull(equippedFrame);
            Assert.NotNull(dialog.Result.AvatarId);
            dialog.Result.Accent = "#FFD700";
            dialog.FindControl<Button>("BtnReset")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.Result.IsEmpty);
            Assert.Null(dialog.Result.FrameId);
            Assert.Null(dialog.Result.AvatarId);
            Assert.Null(dialog.Result.Accent);
            dialog.FindControl<Button>("BtnUndo")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(equippedFrame, dialog.Result.FrameId);
            Assert.NotNull(dialog.Result.AvatarId);
            Assert.Null(raw.FrameId);
            Assert.Null(raw.AvatarId);
        }
        finally { dialog?.Close(); PrizeOwnership.IsGranted = old; }
        return Task.CompletedTask;
    });

    /// <summary>WPF Dialogs/ProfileCustomizeDialog.xaml.cs:287-296: every avatar tile, preset or shop, is painted
    /// UniformToFill (a shop avatar was a plain Uniform brush here, letterboxed inside its circle).</summary>
    [Fact]
    public Task EveryAvatarTileFillsItsCircle() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var old = PrizeOwnership.IsGranted;
        ProfileCustomizeDialog? dialog = null;
        try
        {
            PrizeOwnership.IsGranted = _ => true;
            dialog = new ProfileCustomizeDialog(new ProfileCosmetics(), null);
            var brushes = dialog.FindControl<WrapPanel>("AvatarHost")!.Children
                .SelectMany(tile => global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(tile).OfType<Border>())
                .Select(b => b.Background).OfType<global::Avalonia.Media.ImageBrush>().ToList();
            Assert.True(brushes.Count >= ShopCosmeticsRegistry.Avatars.Count(i => !i.Gift));
            Assert.NotEmpty(brushes);
            Assert.All(brushes, b => Assert.Equal(global::Avalonia.Media.Stretch.UniformToFill, b.Stretch));
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                System.IO.Directory.CreateDirectory(evidence);
                dialog.SelectSection("avatar");
                dialog.Show();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                dialog.FindControl<WrapPanel>("AvatarHost")!.Children.Last().BringIntoView();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var frame = dialog.CaptureRenderedFrame();
                frame?.Save(System.IO.Path.Combine(evidence, "ProfileCustomize-avatar-tiles.png"));
            }
        }
        finally { dialog?.Close(); PrizeOwnership.IsGranted = old; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FrameGeometryAndWireLooks_ClearUnknownArt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var frame = ShopCosmeticsRegistry.Frames.First().Id;
        var avatar = ShopCosmeticsRegistry.Avatars.First().Id;
        var adorned = new AdornedAvatar { FrameId = frame, AvatarSize = 40 };
        var layer = adorned.FindControl<Image>("FrameLayer")!;
        Assert.NotNull(layer.Source);
        Assert.Equal(40 / ShopCosmeticsRegistry.FrameWindowRatio, layer.Width, 6);
        adorned.FrameId = "unknown";
        Assert.Null(layer.Source);
        Assert.False(layer.IsVisible);
        var parsed = PlayerLook.From(Newtonsoft.Json.Linq.JObject.Parse($$"""{"avatar_id":"{{avatar}}","frame_id":"{{frame}}"}"""));
        Assert.Equal(frame, parsed.FrameId); // App seeds the wire allowlist.
        var drawn = Assert.IsType<Grid>(FriendsDrawer.Avatar("Other", 28, null, parsed));
        Assert.Null(Assert.IsType<Border>(drawn.Children[0]).Child);
        Assert.NotNull(Assert.Single(drawn.Children.OfType<Image>()).Source);
        var plain = Assert.IsType<Grid>(FriendsDrawer.Avatar("Old server", 28, null, PlayerLook.None));
        Assert.Empty(plain.Children.OfType<Image>());
        Assert.NotNull(Assert.IsType<Border>(plain.Children[0]).Child);
        return Task.CompletedTask;
    });
}
