using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Studio edits are local until accepted by equip. Ordinary sync still handles legacy loadouts.</summary>
public sealed partial class AccountSeedTests
{
    [Fact]
    public void CustomizeSave_RepaintsButWithholdsPendingStudioEditsAndClears() => WithFreshInstall(() => WithEquipWire(async equip =>
    {
        ProfileEquipSync.ReadyForTests = _ => false;
        var s = CoreSettings.Current;
        var old = s.ProfileCosmetics;
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Null(Assert.Single(wire.Syncs)["cosmetics"]);          // (a) fresh install: the empty loadout is left out

        async Task<JObject> NextSync(int count)
        {
            for (var i = 0; i < 100 && wire.Syncs.Count() < count; i++) await Task.Delay(20);
            return wire.Syncs.ElementAt(count - 1);
        }

        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var shell = new MainShellWindow();
                shell.Show();
                try
                {
                    sync.UtcNow = () => T0.AddMinutes(1);
                    shell.PersistOwnCosmetics(new ProfileCosmetics { AvatarDeco = "bambi_silk_bow", Charms = { "bambi_plush_bunny" } });
                    Assert.Equal("bambi_silk_bow", s.ProfileCosmetics.AvatarDeco);              // saved
                    Assert.NotNull(shell.ProfilePage!.ProfileCharmSlot1.Source);                  // repainted
                    var body = await NextSync(2);
                    Assert.True(s.ProfileStudioPushOwed);
                    Assert.Null(body["cosmetics"]);

                    // Pending edits also stay out of ordinary heartbeats.
                    sync.UtcNow = () => T0.AddMinutes(2);
                    Assert.True(await sync.PushAsync("level-up"));
                    Assert.Null(wire.Syncs.ElementAt(2)["cosmetics"]);

                    // Clearing every slot must pass the same equip validation.
                    sync.UtcNow = () => T0.AddMinutes(3);
                    shell.PersistOwnCosmetics(new ProfileCosmetics());
                    Assert.Null((await NextSync(4))["cosmetics"]);
                    Assert.False(shell.ProfilePage!.ProfileCharmSlot1.IsVisible);
                    Assert.False(sync.PendingCosmeticsClear);
                    Assert.True(s.ProfileStudioPushOwed);
                    Assert.Empty(equip.Seen);
                }
                finally { shell.Close(); Dispatcher.UIThread.RunJobs(); }
            });
        }
        finally { s.ProfileCosmetics = old; }
    }));

    [Fact]
    public void LegacyCosmeticsSync_SanitizesAndSendsOnlyAnExplicitClear() => WithFreshInstall(async () =>
    {
        var s = CoreSettings.Current;
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        Assert.True(await AccountSeed.LoadProfileAsync());
        s.ProfileCosmetics = new ProfileCosmetics { AvatarDeco = "bambi_silk_bow", Charms = { "bambi_plush_bunny", "not_a_real_charm" } };
        sync.UtcNow = () => T0.AddMinutes(1);
        Assert.True(await sync.PushAsync("level-up"));
        var look = wire.Syncs.Last()["cosmetics"]!;
        Assert.Equal("bambi_silk_bow", (string?)look["avatar_deco"]);
        Assert.Equal(new[] { "bambi_plush_bunny" }, look["charms"]!.Values<string>());

        s.ProfileCosmetics = new ProfileCosmetics();
        sync.UtcNow = () => T0.AddMinutes(2);
        Assert.True(await sync.PushCosmeticsAsync(s.ProfileCosmetics));
        Assert.True(JToken.DeepEquals(JObject.Parse(JsonConvert.SerializeObject(new ProfileCosmetics())),
            wire.Syncs.Last()["cosmetics"]));
        Assert.False(sync.PendingCosmeticsClear);
        sync.UtcNow = () => T0.AddMinutes(3);
        Assert.True(await sync.PushAsync("level-up"));
        Assert.Null(wire.Syncs.Last()["cosmetics"]);

        Assert.False(await sync.PushCosmeticsAsync(s.ProfileCosmetics));
        Assert.True(sync.PendingCosmeticsClear);
        sync.Reset();
        Assert.False(sync.PendingCosmeticsClear);
    });
}
