// PORTED from ConditioningControlPanel/Services/Tc/TcHostService.Stickers.cs (7.4.5): Sticker Sparkles.
// page -> host `achievement {id}` (CONTRACT.md section 1): a sticker went in this save's book for the first time. The host
// claims it (SPARKLES-WIRE.md, mode `sticker`), signed in only, one claim at a time through Core TcStickerQueue. The server
// prices it once per account per id; a credited receipt moves the wallet through the claim service's own adoption
// (SparklesHead.AdoptSp: the raise-only rule, AGENTS.md "Wallet rule") and goes back to the page as `sparkles-receipt`.
// already / unknown / retired / sticker_cap / shadow / refusals post nothing and are logged once a window, never per sticker.
using System;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Sparkles.Claims;
using ConditioningControlPanel.Services.Tc;
using ConditioningControlPanel.Services.Tc.Claims;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        // One queue for the app run, as WPF's static TcHostService._stickers: an id settled in an earlier window stays settled.
        private static TcStickerQueue? s_tcStickers;
        private bool _tcStickerSignedOutSaid;

        /// <summary>Test seam: the gap between two sticker claims (WPF Task.Delay(TcStickerRules.Gap)).</summary>
        internal static Func<TimeSpan, Task> TcStickerDelay { get; set; } = wait => Task.Delay(wait);

        internal static TcStickerQueue TcStickers => s_tcStickers ??= new TcStickerQueue(
            async claim => SparklesHead.Service is { } svc ? await svc.ClaimAsync(claim).ConfigureAwait(false) : null,
            wait => TcStickerDelay(wait),
            OnTcStickerSettled);

        /// <summary>Test seam: forget the app run's queue (a fresh run).</summary>
        internal static void ResetTcStickerRun() => s_tcStickers = null;

        /// <summary>WPF ResetStickers at launch: a new window may offer every id again (the server keeps the once-ever rule).</summary>
        private void ResetTcStickers()
        {
            _tcStickerSignedOutSaid = false;
            s_tcStickers?.ResetWindow();
        }

        /// <summary>WPF OnAchievement.</summary>
        private void OnTcAchievement(TcPageFrame f)
        {
            if (!_tcOpen || _closing || string.IsNullOrEmpty(f.Id)) return;
            if (!TcSparklesOn)
            {
                if (!_tcStickerSignedOutSaid)
                {
                    _tcStickerSignedOutSaid = true;
                    Log.Information("Tc: signed out, stickers earn no Sparkles this window");
                }
                return;
            }
            TcStickers.Offer(f.Id, this);
        }

        /// <summary>Worker thread: one sticker claim settled. The same slip the ending posts (localised stamp, gentle switch,
        /// the higher of receipt and local wallet), posted only to the window that earned it while it is still open.</summary>
        private static void OnTcStickerSettled(TcStickerQueue.Settled s)
        {
            if (!s.Post)
            {
                if (s.FirstQuiet)
                    Log.Information("Tc: a sticker claim paid nothing ({Reason}); more like it stay unlogged this window",
                        TcStickerRules.QuietKey(s.Outcome));
                return;
            }
            Log.Information("Tc: sticker {Id} credited {Credited}", s.Id, s.Outcome?.Receipt?.Credited ?? 0);
            if (s.Owner is GameWindow owner) owner.DeliverSparkles(Task.FromResult(s.Outcome));
        }
    }
}
