using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Mode = ConditioningControlPanel.Views.Controls.Companion.CompanionProviderMode;
using Providers = ConditioningControlPanel.Views.Controls.Companion.EngineRoomProviders;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion
{
    /// <summary>
    /// The Engine Room's viewmodel on this head: WPF EngineRoomRuntimeVm
    /// (ConditioningControlPanel/Views/Controls/Companion/Runtime/EngineRoomRuntimeVm.cs) plus the
    /// MainWindow handlers it called (SetAiProviderMode, TestCloudConnection, the two Test buttons in
    /// MainWindow.Patreon.cs). The mapping and both probes are Core <see cref="Providers"/>, so the two
    /// heads cannot drift; the active transport follows the setting through Core AiServiceStrategy.
    ///
    /// <para>The live-actions collection is shared with the command sink, and remains observable.
    /// The BYO API key box writes only to the secret store.</para>
    /// </summary>
    public sealed class EngineRoomVm : INotifyPropertyChanged
    {
        // The same OS/service probe as the wizard; headless tests substitute it before selecting Local.
        internal static Func<string?, Task<Services.AIService.OllamaSetupService.StatusSnapshot>> DetectLocal =
            model => Services.AIService.OllamaSetupService.DetectAsync(targetModel: model);
        private readonly Control _host;
        private bool _isExpanded, _isHealthy, _isLoggedIn, _suppressWrite, _offeringLocalSetup;
        private Mode _provider = Mode.Cloud;
        private string _statusLine = "", _ollamaModel = "", _ollamaHost = "", _customEndpoint = "",
            _customModel = "", _dailyLimitLabel = "";

        public EngineRoomVm(Control host)
        {
            _host = host;
            LoginCommand = new RelayCommand(() => Window?.ShowTab("patreon")); // WPF EngineRoomRuntimeVm.cs:47
            TestConnectionCommand = new RelayCommand(() => _ = TestConnectionAsync());
            SetupLocalCommand = new RelayCommand(() => _ = SetupLocalAsync());
            SamplerSettingsCommand = new RelayCommand(() => { if (!_preview) _ = (host as EngineRoomDrawer)?.OpenSamplerSettingsAsync(); });
            DailyLimitCommand = new RelayCommand(() => _ = DailyLimitAsync());
            ClearConversationCommand = new RelayCommand(() => _ = ClearConversationAsync());
            Sync();
        }

        private MainShellWindow? Window => _preview ? null : TopLevel.GetTopLevel(_host) as MainShellWindow;

        private bool _preview;

        /// <summary>
        /// WPF MockEngineRoomDrawerVm's Collapsed / LoggedOut / Off exhibits for the preview harness,
        /// resting closed as WPF MockCompanionRoomVm.Closed leaves them. Writes stay suppressed for good,
        /// <see cref="Sync"/> is a no-op and every button does nothing (WPF NoOp).
        /// </summary>
        internal static EngineRoomVm CreatePreview(Control host, string exhibit)
        {
            var vm = new EngineRoomVm(host) { _preview = true, _suppressWrite = true };
            vm.IsExpanded = false;
            vm.Provider = exhibit == "Off" ? Mode.Off : Mode.Cloud;
            vm.OllamaModel = "qwen3.5:latest";
            vm.OllamaHost = "http://localhost:11434/";
            vm.CustomEndpoint = vm.CustomModel = "";
            vm.DailyLimitLabel = Loc.GetF("companion_engine_daily_limit_fmt", 200);
            vm.IsLoggedIn = exhibit != "LoggedOut";
            vm.ApplyStatus(available: true, remaining: -1);   // off / signed out / connected, as live
            return vm;
        }

        public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

        /// <summary>The segment. A user pick writes settings exactly as WPF SetAiProviderMode.</summary>
        public Mode Provider
        {
            get => _provider;
            set
            {
                if (!Set(ref _provider, value) || _suppressWrite) return;
                var s = CoreSettings.Current;
                if (s?.CompanionPrompt == null) return;
                var (enabled, provider) = Providers.SettingsFor(value);
                s.AiChatEnabled = enabled;
                if (enabled) s.CompanionPrompt.AiProvider = provider;
                CoreSettings.Save();
                if (Providers.ClearsLiveActions(value)) App.AiLiveActions.Clear();
                Serilog.Log.Information("Companion room: provider set to {Mode}", value);
                Sync();
                if (value == Mode.LocalOllama && MaybeOfferLocalSetupAsync() is { IsCompleted: false } offer) LocalOffer = offer;
            }
        }

        /// <summary>The offer still in flight (detect + dialog); tests await it instead of yielding.</summary>
        internal Task? LocalOffer { get; private set; }

        public string DrawerNote => Loc.Get("companion_engine_drawer_note");
        public bool IsLoggedIn { get => _isLoggedIn; private set => Set(ref _isLoggedIn, value); }
        public string LoginPrompt => Loc.Get("companion_engine_login_prompt");
        public string LoginButtonLabel => Loc.Get("companion_engine_login_button");
        public string StatusLine
        {
            get => _statusLine;
            private set { if (Set(ref _statusLine, value)) { Raise(nameof(StatusGlyph)); Raise(nameof(StatusText)); } }
        }
        /// <summary>The status line's leading ●/✓/❌, drawn as an icon by the drawer; the rest wraps (WPF EngineRoomDrawer.xaml:89).</summary>
        public string StatusGlyph => IconText.Split(_statusLine).Icons is { Length: > 0 } icons ? icons[0] : "";
        public string StatusText => IconText.Bare(_statusLine);
        public bool IsHealthy { get => _isHealthy; private set => Set(ref _isHealthy, value); }

        public string OllamaModel
        {
            get => _ollamaModel;
            set { if (Set(ref _ollamaModel, value ?? "") && !_suppressWrite) Write(p => p.AiModel = _ollamaModel.Trim()); }
        }

        public string OllamaHost
        {
            get => _ollamaHost;
            set
            {
                if (!Set(ref _ollamaHost, value ?? "") || _suppressWrite) return;
                if (string.IsNullOrWhiteSpace(_ollamaHost) || Services.AIService.LocalAiHost.TryNormalize(_ollamaHost, out _))
                    Write(p => p.AiOllamaHost = _ollamaHost.Trim());
                else { var (text, healthy) = Providers.InvalidHostStatus; SetStatus(text, healthy); }
            }
        }

        public string CustomEndpoint
        {
            get => _customEndpoint;
            set { if (Set(ref _customEndpoint, value ?? "") && !_suppressWrite) Write(p => p.OpenAiCompatibleEndpoint = _customEndpoint.Trim()); }
        }

        /// <summary>One-way, including an explicit clear; Sync never rehydrates the key box.</summary>
        public string CustomApiKey
        {
            get => "";
            set
            {
                if (_suppressWrite) return;
                Platform.CompanionApiKey.Store(value);
                Raise(nameof(CustomKeySessionOnly));
                Raise(nameof(CustomKeyHint));
                CoreSettings.Save();
            }
        }

        // Only inspect the storage reference. Never retrieve a secret to render this hint.
        public string CustomKeyHint => !CustomKeySessionOnly &&
            CoreSettings.Current?.CompanionPrompt?.OpenAiCompatibleApiKey == Platform.CompanionApiKey.Reference
            ? Loc.Get("deeper_editor_saved_inline") : "";

        public bool CustomKeySessionOnly => Platform.CompanionApiKey.SessionKey is not null;

        public string CustomModel
        {
            get => _customModel;
            set { if (Set(ref _customModel, value ?? "") && !_suppressWrite) Write(p => p.OpenAiCompatibleModel = _customModel.Trim()); }
        }

        public string DailyLimitLabel { get => _dailyLimitLabel; private set => Set(ref _dailyLimitLabel, value); }
        public bool ShowLiveActions => _provider is Mode.LocalOllama or Mode.Custom;
        public IReadOnlyList<string> LiveActions => App.AiLiveActions;
        public string LiveActionsPlaceholder => Loc.Get("companion_engine_live_actions_placeholder");

        public ICommand LoginCommand { get; }
        public ICommand TestConnectionCommand { get; }
        public ICommand SetupLocalCommand { get; }
        public ICommand SamplerSettingsCommand { get; }
        public ICommand DailyLimitCommand { get; }
        public ICommand ClearConversationCommand { get; }
        public string ClearConversationLabel => Loc.Get("companion_engine_clear_conversation");
        public string ClearConversationNote => Loc.Get("companion_engine_clear_conversation_note");

        /// <summary>Re-reads every field from settings. Never writes back (WPF Sync).</summary>
        public void Sync()
        {
            if (_preview) return;
            _suppressWrite = true;
            try
            {
                var s = CoreSettings.Current;
                var p = s?.CompanionPrompt;
                Provider = Providers.ModeFor(s?.AiChatEnabled == true, p?.AiProvider ?? AiProviderType.Cloud);
                OllamaModel = p?.AiModel ?? "";
                OllamaHost = p?.AiOllamaHost ?? "";
                CustomEndpoint = p?.OpenAiCompatibleEndpoint ?? "";
                CustomModel = p?.OpenAiCompatibleModel ?? "";
                int limit = p?.DailyRequestLimit ?? 0;
                DailyLimitLabel = limit > 0
                    ? Loc.GetF("companion_engine_daily_limit_fmt", limit)
                    : Loc.Get("companion_engine_daily_limit_none");
                IsLoggedIn = !string.IsNullOrEmpty(CoreAccount.UnifiedUserId);
                Raise(nameof(ShowLiveActions));
                Raise(nameof(CustomKeySessionOnly));
                Raise(nameof(CustomKeyHint));
                RefreshStatus();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "EngineRoomVm: sync failed"); }
            finally { _suppressWrite = false; }
        }

        public void SetStatus(string text, bool healthy) { StatusLine = text ?? ""; IsHealthy = healthy; }

        private void RefreshStatus() => ApplyStatus(App.Ai?.IsAvailable == true, App.Ai?.DailyRequestsRemaining ?? -1);

        internal void ApplyStatus(bool available, int remaining)
        {
            if (_provider == Mode.Off) { SetStatus(Loc.Get("companion_engine_status_off"), false); return; }
            if (_provider == Mode.Cloud && !IsLoggedIn) { SetStatus(Loc.Get("companion_engine_status_disconnected"), false); return; }
            // WPF MainWindow.Patreon.cs:435-442: an unreachable Custom (OpenAI-compatible) provider says so.
            SetStatus(!available ? Loc.Get(_provider == Mode.Custom ? "label_ai_custom_error" : "label_ai_initializing")
                : remaining >= 0 ? Loc.GetF("companion_engine_status_ready_fmt", remaining)
                : Loc.Get("companion_engine_status_ready"), available);
        }

        /// <summary>WPF EngineRoomRuntimeVm.TestConnection and the three handlers it dispatched to.</summary>
        internal async Task TestConnectionAsync()
        {
            if (_preview) return;
            switch (_provider)
            {
                case Mode.LocalOllama:
                    var host = CoreSettings.Current?.CompanionPrompt?.AiOllamaHost;
                    if (!string.IsNullOrWhiteSpace(host)) SetStatus(Loc.Get("label_status_testing"), false);
                    var probeHost = Services.AIService.LocalAiHost.TryNormalize(host, out var normalized) ? normalized : host;
                    var (t1, h1) = await Providers.TestOllamaAsync(probeHost);
                    SetStatus(t1, h1);
                    break;
                case Mode.Custom:
                    SetStatus(Loc.Get("label_status_testing"), false);
                    var (t2, h2) = await Providers.TestOpenAiCompatibleAsync();
                    SetStatus(t2, h2);
                    break;
                default:
                    bool available = App.Ai?.IsAvailable == true;
                    SetStatus(available ? Loc.Get("label_status_connected") : Loc.Get("label_login_required"), available);
                    break;
            }
        }

        /// <summary>WPF MainWindow.Patreon.cs:1589: picking Local offers setup when Ollama is not ready.</summary>
        private async Task MaybeOfferLocalSetupAsync()
        {
            if (_offeringLocalSetup || TopLevel.GetTopLevel(_host) is not Window { IsVisible: true } owner) return;
            _offeringLocalSetup = true;
            try
            {
                var status = await DetectLocal(CoreSettings.Current?.CompanionPrompt?.AiModel);
                if (status.Status == Services.AIService.OllamaSetupService.InstallStatus.Ready
                    || Provider != Mode.LocalOllama || !owner.IsVisible) return;
                if (await Views.Dialogs.MessageDialog.AskYesNoAsync(owner,
                    Loc.Get("dialog_local_ai_setup_offer_title"), Loc.Get("dialog_local_ai_setup_offer_body"), Views.Dialogs.MessageIcon.Question))
                    await SetupLocalAsync();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Companion room: detect-on-local-toggle failed"); }
            finally { _offeringLocalSetup = false; }
        }

        /// <summary>WPF LaunchLocalAiSetupWizard: the wizard saves model + provider; a ready finish selects Local.</summary>
        private async Task SetupLocalAsync()
        {
            if (TopLevel.GetTopLevel(_host) is not Window { IsVisible: true } owner) return;
            var wizard = new Views.Dialogs.LocalAiSetupWizard();
            if (await wizard.ShowDialogSafe<bool>(owner) && wizard.LocalAiReady) Provider = Mode.LocalOllama;
            Sync();
        }

        /// <summary>WPF EngineRoomRuntimeVm: the label is re-read once the dialog closes.</summary>
        private async Task DailyLimitAsync()
        {
            if (Window is { } w) await w.PromptForDailyRequestLimit();
            Sync();
        }

        private async Task ClearConversationAsync()
        {
            if (Window is { } w) await w.ClearCompanionConversationAsync();
            Sync();
        }

        private void Write(Action<CompanionPromptSettings> write)
        {
            var p = CoreSettings.Current?.CompanionPrompt;
            if (p == null) return;
            write(p);
            CoreSettings.Save();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
