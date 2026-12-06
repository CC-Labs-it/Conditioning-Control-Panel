using System;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Services.Looks;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Prizes.AccountLooks;
using ConditioningControlPanel.SuperCore;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row game-prize-counter, worn looks (see #6312; WPF AccountLookStore): the account's Prize Counter reply
/// puts its worn word style on the effects that draw words on this head (Afterglow here), a different account reads
/// the free row again, and the headless still shows the worn look.</summary>
public partial class AfterglowOverlayTests
{
    [Fact]
    public Task AnAccountsWornWordStyleDrawsTheAfterglowLine() => With(premium: true, s =>
    {
        var (oldSource, oldProvider) = (WornLooks.Source, PrizeCounterRelay.LooksProvider);
        var account = "acct-1";
        var store = new AccountLookStore(() => account, id => id == "cos.fx.word.chalk");
        try
        {
            store.Wire();
            ((IShopLookSink)store).FromCounter("acct-1", JObject.Parse("""{"ok":true,"equip":{"word":"fx.word.chalk"}}"""), null);
            Assert.Equal(WordStyle.Chalk, WornWordStyle.Current);

            AfterglowLineOverlay.WordShown("Deeper");
            AfterglowLineOverlay.Step(AfterglowLine.LandSeconds);
            var canvas = Assert.IsType<AfterglowLineCanvas>(AfterglowLineOverlay.Canvas);
            using var surface = SKSurface.Create(new SKImageInfo(800, 600));
            surface.Canvas.Clear(new SKColor(0x14, 0x0C, 0x1E));
            canvas.Draw(surface.Canvas);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(dir, "worn-look-afterglow-chalk.png"), png.ToArray());
            }

            account = "acct-2";   // another account signed in: its free row until its own reply
            WornLooks.Raise(WornLooks.Word);
            Assert.Equal(WordStyle.Classic, WornWordStyle.Current);
        }
        finally
        {
            store.Unwire();
            (WornLooks.Source, PrizeCounterRelay.LooksProvider) = (oldSource, oldProvider);
            WornLooks.Raise(WornLooks.Word);
        }
    });
}
