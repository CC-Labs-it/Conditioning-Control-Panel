using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Arcademy;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane z28: WPF ArcademyHostService.WalletOwnsSku (:882) reads an open Arcademy's live wallet first.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void Arcademy_MidnightGlassReadsTheOpenArcademysLiveWallet()
    {
        ArcademyReadyFrames(null, (w, _) =>
        {
            // Inside the harness: Run seeds its own settings, so read CoreSettings here.
            var s = CoreSettings.Current;
            bool oldGlass = s.TubeMidnightGlass;
            var store = w.ArcademyMetaForTests!;
            var before = store.WalletSnapshot();
            try
            {
                s.TubeMidnightGlass = true;
                Assert.False(ArcademyMetaStore.WalletOwnsOnDisk(ArcademyEconomy.SkuTubeMidnight));
                Assert.False(AvatarTubeWindow.MidnightGlassWanted());
                // A prize bought a moment ago: in the live store, not yet on disk (the save is debounced).
                var wallet = (JObject)before.DeepClone();
                wallet["inv"] = new JObject { [ArcademyEconomy.SkuTubeMidnight] = new JObject { ["n"] = 1 } };
                store.Set(ArcademyMetaStore.WalletKey, wallet);
                Assert.False(ArcademyMetaStore.WalletOwnsOnDisk(ArcademyEconomy.SkuTubeMidnight));
                Assert.True(GameWindow.ArcademyWalletOwnsSku(ArcademyEconomy.SkuTubeMidnight));
                Assert.True(AvatarTubeWindow.MidnightGlassWanted());   // WPF Windowing.cs:2053
                Assert.False(GameWindow.ArcademyWalletOwnsSku(""));
            }
            finally
            {
                store.Set(ArcademyMetaStore.WalletKey, before);   // nothing bought here reaches the saved file
                s.TubeMidnightGlass = oldGlass;
            }
        });
        // Closed: the saved file answers again, and it never held the test's prize.
        Assert.False(GameWindow.ArcademyWalletOwnsSku(ArcademyEconomy.SkuTubeMidnight));
    }
}
