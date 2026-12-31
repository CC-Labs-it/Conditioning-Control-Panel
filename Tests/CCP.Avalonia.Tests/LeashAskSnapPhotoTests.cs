using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Controls/Leash/LeashAskCard.cs:78 and LeashSnapCard.cs:57,68 pass AvatarUrl to
/// FriendsLook.Avatar (FriendsLook.cs:184,205,244) so proxy photos paint over initials.</summary>
public sealed class LeashAskSnapPhotoTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static Task RunAsync(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        await body();
    });

    private static Border[] Discs(Control root, double radius) =>
        root.GetLogicalDescendants().OfType<Border>()
            .Where(b => Math.Abs(b.CornerRadius.TopLeft - radius) < 0.01)
            .ToArray();

    private static Image[] Frames(Control root) =>
        root.GetLogicalDescendants().OfType<Image>()
            .Where(i => i.Tag as string == "friends-frame")
            .ToArray();

    [Fact] // WPF Controls/Leash/LeashAskCard.cs:78
    public Task AskCardLoadsSendersPhotoAndKeepsFrame() => RunAsync(async () =>
    {
        var id = Guid.NewGuid().ToString("N");
        var frameId = ShopCosmeticsRegistry.Frames.First().Id;
        Assert.NotNull(ModArt.ShopFrame(frameId));
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromResult(Png); };
        try
        {
            var from = new LeashPerson("u_juno", "Juno", $"/img/{id}.png") { Look = new PlayerLook(null, frameId) };
            var card = new LeashAskCard(new LeashOffer(from, Now, Now.AddDays(7)), () => null);
            var disc = Assert.Single(Discs(card, 30));
            await FriendsDrawerTests.Until(() => disc.Background is ImageBrush);

            Assert.IsType<ImageBrush>(disc.Background);
            Assert.Null(disc.Child);
            Assert.Equal(new[] { ProviderSubscription.ProxyBaseUrl + $"/img/{id}.png" }, fetched);
            Assert.Single(Frames(card));
        }
        finally { KnockCard.FetchPicture = oldFetch; }
    });

    [Fact] // WPF Controls/Leash/LeashAskCard.cs:78, Controls/Friends/FriendsLook.cs:205,278
    public Task AskCardPhotoUrlReservesDiscOverPresetWhenFetchFails() => RunAsync(async () =>
    {
        var id = Guid.NewGuid().ToString("N");
        var avatarId = ShopCosmeticsRegistry.Avatars.First().Id;
        var frameId = ShopCosmeticsRegistry.Frames.First().Id;
        Assert.NotNull(ModArt.AvatarPreset(avatarId));
        Assert.NotNull(ModArt.ShopFrame(frameId));
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromException<byte[]>(new InvalidOperationException("offline")); };
        try
        {
            var from = new LeashPerson("u_juno", "Juno", $"/img/{id}.png") { Look = new PlayerLook(avatarId, frameId) };
            var card = new LeashAskCard(new LeashOffer(from, Now, Now.AddDays(7)), () => null);
            await FriendsDrawerTests.Until(() => fetched.Count > 0);

            var disc = Assert.Single(Discs(card, 30));
            Assert.Equal(new[] { ProviderSubscription.ProxyBaseUrl + $"/img/{id}.png" }, fetched);
            Assert.IsNotType<ImageBrush>(disc.Background);
            Assert.IsType<TextBlock>(disc.Child);
            Assert.Single(Frames(card));
        }
        finally { KnockCard.FetchPicture = oldFetch; }
    });

    [Fact] // WPF Controls/Leash/LeashSnapCard.cs:57,68
    public Task SnapCardLoadsHolderAndLeashedPhotos() => RunAsync(async () =>
    {
        var holderId = Guid.NewGuid().ToString("N");
        var leashedId = Guid.NewGuid().ToString("N");
        var frameId = ShopCosmeticsRegistry.Frames.First().Id;
        Assert.NotNull(ModArt.ShopFrame(frameId));
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromResult(Png); };
        try
        {
            var holder = new LeashPerson("u_juno", "Juno", $"/img/{holderId}.png") { Look = new PlayerLook(null, frameId) };
            var leashed = new LeashPerson("u_mia", "Mia", $"https://example.com/{leashedId}.png") { Look = new PlayerLook(null, frameId) };
            var card = new LeashSnapCard(holder, leashed);
            var discs = Discs(card, 34);
            Assert.Equal(2, discs.Length);
            await FriendsDrawerTests.Until(() => discs[0].Background is ImageBrush && discs[1].Background is ImageBrush);

            Assert.IsType<ImageBrush>(discs[0].Background);
            Assert.Null(discs[0].Child);
            Assert.IsType<ImageBrush>(discs[1].Background);
            Assert.Null(discs[1].Child);
            Assert.Contains(ProviderSubscription.ProxyBaseUrl + $"/img/{holderId}.png", fetched);
            Assert.Contains($"https://example.com/{leashedId}.png", fetched);
            Assert.Equal(2, Frames(card).Length);
        }
        finally { KnockCard.FetchPicture = oldFetch; }
    });

    [Fact] // WPF Controls/Leash/LeashSnapCard.cs:57,68, Controls/Friends/FriendsLook.cs:205,278
    public Task SnapCardPhotoUrlReservesBothDiscsOverPresetsWhenFetchFails() => RunAsync(async () =>
    {
        var holderId = Guid.NewGuid().ToString("N");
        var leashedId = Guid.NewGuid().ToString("N");
        var avatarId = ShopCosmeticsRegistry.Avatars.First().Id;
        var frameId = ShopCosmeticsRegistry.Frames.First().Id;
        Assert.NotNull(ModArt.AvatarPreset(avatarId));
        Assert.NotNull(ModArt.ShopFrame(frameId));
        var fetched = new List<string>();
        var oldFetch = KnockCard.FetchPicture;
        KnockCard.FetchPicture = url => { fetched.Add(url); return Task.FromException<byte[]>(new InvalidOperationException("offline")); };
        try
        {
            var holder = new LeashPerson("u_juno", "Juno", $"/img/{holderId}.png") { Look = new PlayerLook(avatarId, frameId) };
            var leashed = new LeashPerson("u_mia", "Mia", $"https://example.com/{leashedId}.png") { Look = new PlayerLook(avatarId, frameId) };
            var card = new LeashSnapCard(holder, leashed);
            await FriendsDrawerTests.Until(() => fetched.Count == 2);

            var discs = Discs(card, 34);
            Assert.Equal(2, discs.Length);
            Assert.Contains(ProviderSubscription.ProxyBaseUrl + $"/img/{holderId}.png", fetched);
            Assert.Contains($"https://example.com/{leashedId}.png", fetched);
            Assert.IsNotType<ImageBrush>(discs[0].Background);
            Assert.IsType<TextBlock>(discs[0].Child);
            Assert.IsNotType<ImageBrush>(discs[1].Background);
            Assert.IsType<TextBlock>(discs[1].Child);
            Assert.Equal(2, Frames(card).Length);
        }
        finally { KnockCard.FetchPicture = oldFetch; }
    });
}
