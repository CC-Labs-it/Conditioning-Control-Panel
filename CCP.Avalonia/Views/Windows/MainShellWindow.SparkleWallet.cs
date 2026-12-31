using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>WPF MainWindow/MainWindow.SparkleWallet.cs: the header wallet shows the one Sparkle
    /// Point balance (AppSettings.SkillPoints), refreshes on every change to it and on a profile swap
    /// (CurrentReplaced), and plays the reward cue only for a settled local credit
    /// (SparklePointRewards.Awarded, Core). WPF's QueueSkillTreeBalanceRefresh is not needed here:
    /// EnhancementsTabView already redraws itself on SkillPoints (EnhancementsTabView.axaml.cs:116).</summary>
    public partial class MainShellWindow : Games.ICounterSheetDoor
    {
        // WPF MountCounterSheet: the counter sheet slides down under the header bar the wallet sits in (the wallet's
        // Grid inside the row-1 header Border), laid on the root grid outside the Viewbox. Mounted with the wallet (WPF
        // InitializeSparkleWallet -> MountCounterSheet), so its page warms 1.2 s after the panel shows.
        private CounterSheetView? _counterSheet;

        CounterSheetView? Games.ICounterSheetDoor.CounterSheet =>
            _counterSheet ??= HeaderWallet?.Parent?.Parent is Control bar && Named<Grid>("RootGrid") is { } root
                ? CounterSheetView.Mount(this, root, bar, ConditioningControlPanel.Services.PrizeCounter.CounterSheetRules.FromWallet, () => HeaderWallet, zIndex: 9990)   // WPF MainWindow.SparkleWallet.cs:21
                : null;

        private AppSettings? _sparkleWalletSettings;
        private bool _sparkleWalletActive;

        private SparkleWallet? HeaderWallet => Named<SparkleWallet>("HeaderSparkleWallet");

        private void InitializeSparkleWallet()
        {
            if (HeaderWallet is not { } wallet) return;
            _sparkleWalletActive = true;
            _ = ((Games.ICounterSheetDoor)this).CounterSheet;   // WPF MountCounterSheet
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += ReplaceSparkleWalletSettings;
            SparklePointRewards.Awarded += OnSparklePointAwarded;
            wallet.VisitRequested += VisitFromSparkleWallet;
            wallet.CounterRequested += OpenCounterFromSparkleWallet;
            Closed += (_, _) => ShutdownSparkleWallet();
            Deactivated += (_, _) => HeaderWallet?.ClosePopup();
            InitializeSparkleFly();   // MainShellWindow.SparkleFly.cs (WPF MainWindow.SparkleFly.cs)
            AccountSeed.ProfileLoaded += OnSparkleWalletProfileLoaded;
            ReplaceSparkleWalletSettings();
            SparkleWalletBootRead.Refresh();
        }

        private void OnSparkleWalletProfileLoaded()
        {
            if (_sparkleWalletActive) SparkleWalletBootRead.Refresh();
        }

        private void ReplaceSparkleWalletSettings()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ReplaceSparkleWalletSettings); return; }
            if (!_sparkleWalletActive) return;
            if (_sparkleWalletSettings != null) _sparkleWalletSettings.PropertyChanged -= OnSparkleWalletSettingChanged;
            _sparkleWalletSettings = CoreSettings.Current;
            _sparkleWalletSettings.PropertyChanged += OnSparkleWalletSettingChanged;
            RefreshSparkleWalletBalance();
        }

        private void OnSparkleWalletSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.SkillPoints) || string.IsNullOrEmpty(e.PropertyName))
                RefreshSparkleWalletBalance();
        }

#if DEBUG
        internal static Func<bool> WalletPreviewOn { get; set; } = () => global::ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.Enabled;
        internal static Func<int> WalletPreviewSp { get; set; } = () => global::ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.Shared.Sp;
#endif

        /// <summary>WPF MainWindow.SparkleWallet.cs:100 HeaderWalletValue (Core <c>SheetHostRules.HeaderWallet</c>): what a header
        /// wallet shows, the real balance signed in, or in the DEBUG shop preview the preview's own wallet, shown signed in or
        /// not, marked (never negative, never the real balance).</summary>
        internal static (bool Show, int Value, bool PreviewMark) HeaderWalletValue(int real)
        {
            bool preview = false; int previewSp = 0;
#if DEBUG
            if (WalletPreviewOn()) { preview = true; previewSp = WalletPreviewSp(); }
#endif
            return global::ConditioningControlPanel.Services.PrizeCounter.SheetHostRules.HeaderWallet(preview, CoreAccount.IsLoggedIn, real, previewSp);
        }

        internal static int WalletDisplayBalance(int real) => HeaderWalletValue(real).Value;

        internal void RefreshSparkleWalletBalance()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RefreshSparkleWalletBalance); return; }
            if (_sparkleWalletActive) HeaderWallet?.SetBalance(WalletDisplayBalance(CoreSettings.Current.SkillPoints));
        }

        private void OnSparklePointAwarded(object? sender, SparklePointAward award)
        {
            var creditedSettings = CoreSettings.Current;
            void Present()
            {
                if (!_sparkleWalletActive || !ReferenceEquals(CoreSettings.Current, creditedSettings)) return;
                // Read the current ledger: another purchase or award may have occurred while queued.
                RefreshSparkleWalletBalance();
                // WPF :118: a flight showing (or owed) this credit wins over the "+N" badge; asked by the award's own balance.
                if (IsVisible && WindowState != WindowState.Minimized && !Games.SparkleFlightDirector.Covers(award.Balance))
                    HeaderWallet?.ShowReward(award.Amount);
            }
            if (Dispatcher.UIThread.CheckAccess()) Present();
            else Dispatcher.UIThread.Post(Present);
        }

        /// <summary>WPF MainWindow.SparkleWallet.cs:85 -> MainWindow.Lab.cs:306.</summary>
        private void VisitFromSparkleWallet(object? sender, EventArgs e) => OpenBillboardBackRoom();

        internal void RequestBackRoomSignIn() => _ = OpenUnifiedLoginDialog();

        /// <summary>WPF MainWindow.SparkleWallet.cs:118: the wallet pill opens the Prize Counter (the sheet under this
        /// header); the Back Room keeps its own doors.</summary>
        private void OpenCounterFromSparkleWallet(object? sender, EventArgs e) => Games.GameWindow.LaunchPrizeCounter(from: "wallet");

        private void ShutdownSparkleWallet()
        {
            _sparkleWalletActive = false;
            AccountSeed.ProfileLoaded -= OnSparkleWalletProfileLoaded;
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= ReplaceSparkleWalletSettings;
            SparklePointRewards.Awarded -= OnSparklePointAwarded;
            if (_sparkleWalletSettings != null) _sparkleWalletSettings.PropertyChanged -= OnSparkleWalletSettingChanged;
            _sparkleWalletSettings = null;
            ShutdownSparkleFly();
            if (HeaderWallet is { } wallet) { wallet.VisitRequested -= VisitFromSparkleWallet; wallet.CounterRequested -= OpenCounterFromSparkleWallet; wallet.ClosePopup(); }
        }
    }
}
