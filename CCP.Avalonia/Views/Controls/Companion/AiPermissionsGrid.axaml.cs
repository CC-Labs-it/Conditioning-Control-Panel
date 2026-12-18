using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion
{
    /// <summary>
    /// "What she's allowed to do" — the single AI-permissions surface, ported from the WPF head.
    ///
    /// <para>On WPF every control here is a one-line shim to the identically named
    /// <c>MainWindow.Patreon.cs</c> handler, which reads and writes
    /// <c>App.Settings.Current.CompanionPrompt</c>. <c>CompanionPromptSettings</c> is in Core now
    /// (CCP.Core/Models/CompanionPromptSettings.cs), so the effect permissions, the master switch
    /// and the haptic cap are restored against <see cref="CoreSettings"/>: seeded under
    /// <c>_isLoading</c> (WPF's <c>SyncLabEffectPermsUI</c>) and compared before writing, because
    /// Avalonia raises <c>IsCheckedChanged</c> on a programmatic set too.</para>
    ///
    /// <para>WPF MainWindow.UiUpdates.cs:909: tier changes repaint the effective checkbox
    /// and permissions lock band while preserving the saved preference.</para>
    ///
    /// <para><see cref="ApplyTierGate"/> and the master toggle's refusal now call the real
    /// <c>TierGate</c> (CCP.Core/Services/TierGate.cs), not a local stand-in, over the providers
    /// <c>AccountSeed</c> installs. Like WPF (AiPermissionsGrid.xaml.cs:53 IsVisibleChanged,
    /// MainWindow.UiUpdates.cs:951 on a tier change) the band repaints on becoming visible and on
    /// either provider's <c>TierChanged</c>, so a mid-session sign-in or upgrade unlocks it, and on
    /// <c>AccountSeed.GraceClosed</c> (WPF OnGraceClosed), so a confirmed lapse locks it.</para>
    ///
    /// <para>Motion budget: zero.</para>
    /// </summary>
    public partial class AiPermissionsGrid : UserControl
    {
        /// <summary>Opacity of the effects half while it is behind the lockband.</summary>
        private const double LockedOpacity = 0.32;

        /// <summary>Raised while the seed writes the controls, so an echo is not a user edit.</summary>
        private bool _isLoading = true;
        private bool _isPreview;

        /// <summary>WPF's preview is not MainWindow: all its permission shims are no-ops and no
        /// shell seeds the controls. Keep those markup defaults, and local edits across state swaps.</summary>
        internal void UsePreview()
        {
            if (_isPreview) return;
            _isPreview = true;
            ChkCapEffects.IsChecked = false;
            EffectPermsPanel.IsVisible = false;
            foreach (var box in new[] { ChkAllowFlash, ChkAllowVideo, ChkAllowAudio, ChkAllowBubbles,
                ChkAllowSubliminal, ChkAllowOverlay, ChkAllowLockCard, ChkAllowBounce, ChkAllowHaptic, ChkAllowGetBackToMe })
                box.IsChecked = false;
            SliderMaxHapticIntensity.Value = 0.6;
            TxtMaxHapticIntensity.Text = "60%";
            ChkChatMemoryEnabled.IsChecked = true;
            LabEffectsNeedsLocalNotice.IsVisible = false;   // WPF: only MainWindow ever shows it
            WatchSettings(null);
        }

        public AiPermissionsGrid()
        {
            InitializeComponent();
            if (global::ConditioningControlPanel.Services.Companion.CompanionExperience.IsV2Enabled)
            {
                // WPF's V2 sheet stacks its two permission groups instead of squeezing columns.
                PermissionColumns.ColumnDefinitions.Clear();
                PermissionColumns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                PermissionColumns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(MemoryPane, 0);
                Grid.SetRow(MemoryPane, 1);
                MemoryPane.Margin = new global::Avalonia.Thickness(0, 16, 0, 0);
                PreviewBetaTag.IsVisible = false;
                HeaderTierTag.IsVisible = false;
            }
            Helpers.ModArt.BindFeaturePlates(this, "features/lab_aimemory_hero.png", null, LabAiMemoryHeroArt);
            SyncFromSettings();
            Loaded += (_, _) => ApplyTierGate();
        }

        protected override void OnAttachedToVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (!_isPreview && CoreSettings.Service is { } svc) svc.CurrentReplaced += OnCurrentReplaced;
            if (!_isPreview) WatchSettings(CoreSettings.Current);
            if (global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon is { } p) p.TierChanged += OnTierChanged;
            if (global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar is { } ss) ss.TierChanged += OnTierChanged;
            // WPF OnGraceClosed -> UpdateUnlockablesVisibility: a closed grace is not a TierChanged, same repaint.
            global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.GraceClosed += RepaintEntitlement;
            SyncFromSettings();
            ApplyTierGate();
        }

        protected override void OnPropertyChanged(global::Avalonia.AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && IsVisible) ApplyTierGate();
        }

        // Providers raise this off the UI thread (a poll or a sign-in callback).
        private void OnTierChanged(object? sender, global::ConditioningControlPanel.Models.PatreonTier tier) => RepaintEntitlement();

        /// <summary>The effective tick and the lockband, from a tier change or a grace close.</summary>
        private void RepaintEntitlement() => Dispatcher.UIThread.Post(() => { SyncFromSettings(); ApplyTierGate(); });

        protected override void OnDetachedFromVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnCurrentReplaced;
            WatchSettings(null);
            if (global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon is { } p) p.TierChanged -= OnTierChanged;
            if (global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar is { } ss) ss.TierChanged -= OnTierChanged;
            global::ConditioningControlPanel.Avalonia.Platform.AccountSeed.GraceClosed -= RepaintEntitlement;
            base.OnDetachedFromVisualTree(e);
        }

        // A cloud restore or a factory reset swaps the instance; repaint from it, on the UI thread.
        private void OnCurrentReplaced() => Dispatcher.UIThread.Post(() =>
        {
            if (!_isPreview && this.IsAttachedToVisualTree()) WatchSettings(CoreSettings.Current);
            SyncFromSettings();
        });

        /// <summary>
        /// WPF's <c>MainWindow.SyncLabEffectPermsUI</c>: paint every control from the stored
        /// permissions. Without this the grid showed its markup defaults, which is a control
        /// lying about what the companion is actually allowed to do.
        /// </summary>
        internal void SyncFromSettings()
        {
            if (_isPreview) return;
            _isLoading = true;
            try
            {
                var p = CoreSettings.Current.CompanionPrompt;
                if (p == null) return;

                // The EFFECTIVE value (WPF MainWindow.Patreon.cs:1964, #1307): unticked while Lab
                // access is not live, without touching the saved choice.
                var effectsOn = global::ConditioningControlPanel.Services.Companion.AiEffectControlGate.IsOnNow;
                ChkCapEffects.IsChecked = effectsOn;
                EffectPermsPanel.IsVisible = effectsOn;

                ChkAllowFlash.IsChecked = p.AllowAiFlash;
                ChkAllowVideo.IsChecked = p.AllowAiVideo;
                ChkAllowAudio.IsChecked = p.AllowAiAudio;
                ChkAllowBubbles.IsChecked = p.AllowAiBubbles;
                ChkAllowSubliminal.IsChecked = p.AllowAiSubliminal;
                ChkAllowOverlay.IsChecked = p.AllowAiOverlay;
                ChkAllowLockCard.IsChecked = p.AllowAiLockCard;
                ChkAllowBounce.IsChecked = p.AllowAiBounce;
                ChkAllowHaptic.IsChecked = p.AllowAiHaptic;
                ChkAllowGetBackToMe.IsChecked = p.AllowAiGetBackToMe;

                SliderMaxHapticIntensity.Value = p.MaxAiHapticIntensity;
                TxtMaxHapticIntensity.Text = $"{(int)(p.MaxAiHapticIntensity * 100)}%";

                ChkChatMemoryEnabled.IsChecked = p.ChatMemoryEnabled;

                SyncNeedsLocalNotice();
            }
            catch (Exception ex)
            {
                Log.Debug("AiPermissionsGrid.SyncFromSettings failed: {E}", ex.Message);
            }
            finally
            {
                _isLoading = false;
            }
        }

        /// <summary>WPF MainWindow.Patreon.cs:2012-2029 UpdateAiBrainPills: the "needs a local model" notice and its
        /// button show whenever chat is off or the provider is Cloud (only Local and OpenAI-compatible run effects).</summary>
        internal void SyncNeedsLocalNotice()
        {
            if (_isPreview) return;
            var s = CoreSettings.Current;
            var p = s.CompanionPrompt;
            if (p == null) return;
            LabEffectsNeedsLocalNotice.IsVisible = !(s.AiChatEnabled && ProviderSupportsEffects(p.AiProvider));
        }

        internal static bool ProviderSupportsEffects(global::ConditioningControlPanel.Models.AiProviderType provider)
            => provider is global::ConditioningControlPanel.Models.AiProviderType.Local
                or global::ConditioningControlPanel.Models.AiProviderType.OpenAiCompatible;

        // WPF re-reads the notice only on a Companion tab visit and after the wizard, so a provider pick on the same
        // page left it stale; here every provider pick (it always writes AiChatEnabled) repaints it, after the
        // provider itself is written.
        private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(global::ConditioningControlPanel.Models.AppSettings.AiChatEnabled))
                Dispatcher.UIThread.Post(SyncNeedsLocalNotice);
        }

        private global::ConditioningControlPanel.Models.AppSettings? _watched;

        private void WatchSettings(global::ConditioningControlPanel.Models.AppSettings? next)
        {
            if (ReferenceEquals(_watched, next)) return;
            if (_watched != null) _watched.PropertyChanged -= OnSettingChanged;
            _watched = next;
            if (_watched != null) _watched.PropertyChanged += OnSettingChanged;
        }

        /// <summary>
        /// Paints the Tier 2 verdict onto the effects half: disabled and dimmed under a violet
        /// lockband when the account does not clear the bar, untouched when it does. Deliberately
        /// does NOT touch the memory half - chat memory is Tier 1.
        ///
        /// <para>The verdict is <see cref="TierGate.RequiresLab"/> itself now (it is in Core, over
        /// the <c>CoreEntitlement</c> seam), band copy included - so this band and the refusal
        /// toast cannot say different things. Unseeded on this head, so still closed.</para>
        /// </summary>
        internal void ApplyTierGate()
        {
            try
            {
                var verdict = TierGate.RequiresLab(Loc.Get("lab_ai_effects_memory_title"));
                var allowed = verdict.Allowed;

                // WPF MainWindow.UiUpdates.cs:915-928: paint the effective choice on both
                // entitlement verdicts without writing the saved permission.
                SyncFromSettings();
                EffectsGateHost.IsEnabled = allowed;
                EffectsGateHost.Opacity = allowed ? 1.0 : LockedOpacity;
                EffectsLockBand.IsVisible = !allowed;
                TxtEffectsLockCopy.Text = verdict.Reason;
            }
            catch (Exception ex)
            {
                // A lockband that throws would take the whole Companion tab down with it.
                Log.Debug("AiPermissionsGrid.ApplyTierGate failed: {E}", ex.Message);
            }
        }

        // The retired route refused under Lockdown; WPF's CTA does not, and ShowTab has no Lockdown
        // check either - a Patreon/account page is not an escape from a lock.
        /// <remarks>Not a MainWindow-only shim: WPF (AiPermissionsGrid.xaml.cs:104) goes through App.MainWindowRef, so the
        /// CTA also works in the room preview. Same here: the preview window falls back to the live shell.</remarks>
        private void BtnEffectsLockCta_Click(object? sender, RoutedEventArgs e)
            => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow ?? Windows.MainShellWindow.Current)?.ShowTab("patreon");

        /// <summary>WPF MainWindow.Patreon.cs BtnClearChatMemory_Click: confirm, then the brain forgets the
        /// conversation (session.json + live turn log), local-provider history and live-actions feed are cleared.</summary>
        private async void BtnClearChatMemory_Click(object? sender, RoutedEventArgs e)
        {
            if (_isPreview) return;
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            if (!await Dialogs.MessageDialog.AskConsentAsync(owner, Loc.Get("btn_forget_everything"),
                    Loc.Get("dialog_forget_everything_prompt"), Dialogs.MessageIcon.Warning)) return;
            try
            {
                App.Brain?.ForgetConversation();
                (App.Ai as Services.AIService.AiServiceStrategy)?.ClearLocalHistory();
                App.AiLiveActions.Clear();
                await Dialogs.MessageDialog.ShowAsync(owner, Loc.Get("btn_forget_everything"),
                    Loc.Get("dialog_forget_everything_done"), Dialogs.MessageIcon.Information);
            }
            catch (Exception ex) { Log.Warning(ex, "BtnClearChatMemory_Click failed"); }
        }

        /// <summary>WPF BtnLabEffectsSetupLocal_Click (MainWindow.Patreon.cs:1628): Companion > AI (the
        /// Engine Room's page under v2), reveal the drawer, then the same local-AI wizard its own
        /// "set up local" button runs.</summary>
        private void BtnLabEffectsSetupLocal_Click(object? sender, RoutedEventArgs e)
        {
            if (_isPreview) return;
            var shell = TopLevel.GetTopLevel(this) as Windows.MainShellWindow;
            shell?.ShowTab("companionai");
            var room = shell?.RoomView() ?? this.FindAncestorOfType<CompanionRoomView>();
            try { room?.RevealEngineRoom(); }
            catch (Exception ex) { Log.Debug("BtnLabEffectsSetupLocal_Click: {E}", ex.Message); }
            (room?.FindControl<EngineRoomDrawer>("EngineZone")?.DataContext as EngineRoomVm)?.SetupLocalCommand.Execute(null);
        }

        /// <summary>One handler for the ten effect boxes; the Tag names the permission, as on WPF.</summary>
        private void ChkAllowEffect_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading || _isPreview) return;
            if (sender is not CheckBox cb) return;
            var p = CoreSettings.Current.CompanionPrompt;
            if (p == null) return;
            var on = cb.IsChecked == true;
            switch (cb.Tag as string)
            {
                case "Flash":       if (p.AllowAiFlash == on) return; p.AllowAiFlash = on; break;
                case "Video":       if (p.AllowAiVideo == on) return; p.AllowAiVideo = on; break;
                case "Audio":       if (p.AllowAiAudio == on) return; p.AllowAiAudio = on; break;
                case "Bubbles":     if (p.AllowAiBubbles == on) return; p.AllowAiBubbles = on; break;
                case "Subliminal":  if (p.AllowAiSubliminal == on) return; p.AllowAiSubliminal = on; break;
                case "Overlay":     if (p.AllowAiOverlay == on) return; p.AllowAiOverlay = on; break;
                case "LockCard":    if (p.AllowAiLockCard == on) return; p.AllowAiLockCard = on; break;
                case "Bounce":      if (p.AllowAiBounce == on) return; p.AllowAiBounce = on; break;
                case "Haptic":
                    if (p.AllowAiHaptic == on) return;
                    p.AllowAiHaptic = on;
                    if (!on) ConditioningControlPanel.Services.Commands.AiCommandService.CancelAll();
                    break;
                case "GetBackToMe": if (p.AllowAiGetBackToMe == on) return; p.AllowAiGetBackToMe = on; break;
                default: return;
            }
            CoreSettings.Save();
        }

        private void ChkCapEffects_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading || _isPreview) return;
            var on = ChkCapEffects.IsChecked == true;
            // WPF's own guard, verbatim (MainWindow.Patreon.cs:1662). DemandLab both decides and
            // tells; with no entitlement seeded on this head it denies and only logs, which is a
            // quieter refusal than Windows gives but the same refusal.
            if (on && !TierGate.DemandLab(Loc.Get("lab_ai_effects_memory_title")))
            {
                // A refusal must not write: put the switch back and leave the panel closed. The
                // guard is raised around the snap-back because Avalonia re-enters this handler on
                // a programmatic set, and that re-entry would otherwise persist false.
                _isLoading = true;
                try { ChkCapEffects.IsChecked = false; }
                finally { _isLoading = false; }
                return;
            }
            EffectPermsPanel.IsVisible = on;

            var p = CoreSettings.Current.CompanionPrompt;
            if (p == null) return;
            p.AllowAiToControlEffects = on;
            if (!on) ConditioningControlPanel.Services.Commands.AiCommandService.CancelAll();   // pending follow-ups die with the consent
            CoreSettings.Save();
        }

        /// <summary>
        /// WPF MainWindow.Patreon.cs ChkChatMemoryEnabled_Changed: persist, and turning memory OFF also
        /// erases what is already saved (<c>App.Brain.ForgetConversation</c>: session.json and the live
        /// turn log), not merely stops persisting new turns.
        /// </summary>
        private void ChkChatMemoryEnabled_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading || _isPreview) return;
            var p = CoreSettings.Current.CompanionPrompt;
            if (p == null) return;
            var on = ChkChatMemoryEnabled.IsChecked == true;
            if (p.ChatMemoryEnabled == on) return;
            p.ChatMemoryEnabled = on;
            CoreSettings.Save();
            if (on) return;
            try { App.Brain?.ForgetConversation(); }
            catch (Exception ex) { Log.Warning(ex, "ChkChatMemoryEnabled_Changed: brain wipe failed"); }
            try { (App.Ai as Services.AIService.AiServiceStrategy)?.ClearLocalHistory(); }
            catch (Exception ex) { Log.Warning(ex, "ChkChatMemoryEnabled_Changed: local wipe failed"); }
        }

        private void SliderMaxHapticIntensity_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isPreview) return;
            TxtMaxHapticIntensity.Text = $"{(int)(e.NewValue * 100)}%";
            if (_isLoading) return;
            var p = CoreSettings.Current.CompanionPrompt;
            if (p == null || Math.Abs(p.MaxAiHapticIntensity - e.NewValue) < 0.0001) return;
            p.MaxAiHapticIntensity = e.NewValue;
            CoreSettings.Save();   // the debounced save: a slider fires per tick
        }
    }
}
