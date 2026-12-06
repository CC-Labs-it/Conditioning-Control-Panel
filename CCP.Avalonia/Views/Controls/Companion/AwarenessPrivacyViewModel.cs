using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Text.Json;
using ConditioningControlPanel.Services.AIService;
using System.Windows.Input;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Awareness;
using Serilog;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion
{
    /// <summary>
    /// Z5 — What she can see, over the real settings. Port of WPF
    /// <c>Runtime/AwarenessPrivacyRuntimeVm.cs</c>: the dial maps Off / Broad strokes / Everything to
    /// awareness off / on with an empty title allow list / on with at least one listed app, and every
    /// ON edge goes through <see cref="MainShellWindow.SetAwarenessEnabled"/> (entitlement, then the
    /// consent dialog). Nothing widens because a segment was pressed.
    ///
    /// Follows <see cref="AwarenessObserver.IsEnabled"/> for the legacy-pipeline warning and wire state.
    /// </summary>
    public sealed class AwarenessPrivacyViewModel : INotifyPropertyChanged
    {
        private const int MaxAppChips = 8;   // WPF MaxAppChips

        private readonly Func<MainShellWindow?> _window;
        private readonly Action? _revealFineTuning;
        private readonly ObservableCollection<AwarenessChip> _deny = new();
        private readonly ObservableCollection<AwarenessChip> _allow = new();
        private readonly ObservableCollection<AwarenessChip> _seen = new();
        private readonly ObservableCollection<AwarenessChip> _known = new();
        private readonly List<string> _denyKeys = new(), _allowKeys = new(), _seenKeys = new(), _knownKeys = new();

        private AwarenessIntensity _intensity = AwarenessIntensity.Off;
        private bool _isJsonExpanded, _isPaused, _isLegacyPipeline, _isWireLive;
        private string _wireLine = string.Empty;
        private int _retentionDays = 30;
        private bool _preview, _previewDormant, _previewWireLive, _previewEverything = true, _previewAllowTitles;
        private string _previewJson = string.Empty;

        /// <summary>
        /// WPF MockAwarenessPrivacyVm's Live / Dormant / EyesClosed exhibits for the preview harness:
        /// sample wire, JSON and chip rows; the dial, page-titles switch, retention and JSON toggle
        /// change only this exhibit, and add/allow/pause/wipe/consent do nothing (WPF NoOp). Fine-tuning
        /// still reaches the Workshop through <paramref name="revealFineTuning"/>.
        /// </summary>
        internal static AwarenessPrivacyViewModel CreatePreview(Action? revealFineTuning, string exhibit)
        {
            var vm = new AwarenessPrivacyViewModel(() => null, revealFineTuning) { _preview = true };
            vm._isLegacyPipeline = vm._isPaused = false;
            vm._retentionDays = 30;
            vm._intensity = AwarenessIntensity.BroadStrokes;
            vm._previewWireLive = true;
            vm.WireLine = "[ fun · Chrome · 22m ]";
            vm._previewJson = "{\n  \"v\": 1,\n  \"cluster\": \"site_video\",\n  \"app\": \"YouTube\",\n" +
                "  \"visits_today\": 4,\n  \"minutes_today\": 45,\n  \"dwell\": \"15-30m\"\n}";
            var none = new RelayCommand(() => { });
            void Fill(ObservableCollection<AwarenessChip> row, string tipKey, params string[] labels)
            {
                row.Clear();
                foreach (var label in labels) row.Add(new AwarenessChip(label, none, tipKey.Length > 0 ? Loc.Get(tipKey) : ""));
            }
            Fill(vm._deny, "", Loc.Get("companion_awareness_deny_passwords"), Loc.Get("companion_awareness_deny_banking"), Loc.Get("companion_awareness_deny_email"));
            Fill(vm._allow, "");
            Fill(vm._seen, "companion_awareness_seen_tip", "Chrome", "Discord", "Steam");
            Fill(vm._known, "companion_awareness_forget_tip", "YouTube", "Discord");
            switch (exhibit)
            {
                case "Dormant":
                    vm._previewEverything = vm._previewWireLive = false;
                    vm._previewDormant = true;
                    vm.WireLine = "[ her eyes are closed ]";
                    vm._previewJson = string.Empty;
                    break;
                case "EyesClosed":
                    vm._previewWireLive = false;
                    vm.WireLine = Loc.Get("companion_awareness_wire_closed");
                    vm._previewJson = string.Empty;
                    vm._intensity = AwarenessIntensity.Off;
                    break;
            }
            return vm;
        }

        public AwarenessPrivacyViewModel(Func<MainShellWindow?> window, Action? revealFineTuning = null)
        {
            _window = window;
            _revealFineTuning = revealFineTuning;
            ReviewConsentCommand = new RelayCommand(() => { if (!_preview) Pending = ReviewV2ConsentAsync(); });
            AddDenyCommand = new RelayCommand(() => { if (!_preview) _ = EditDenyListAsync(); });
            AllowPerAppCommand = new RelayCommand(() => { if (!_preview) _ = EditTitleAllowListAsync(); });
            ToggleJsonCommand = new RelayCommand(() => IsJsonExpanded = !IsJsonExpanded);
            PauseCommand = new RelayCommand(() => { if (!_preview) TogglePause(); });
            WipeCommand = new RelayCommand(() => { if (!_preview) Wipe(); });
            FineTuningCommand = new RelayCommand(() => _revealFineTuning?.Invoke());
            Sync();
        }

        /// <summary>The last dial/picker/consent flow started from this card, for tests to await.</summary>
        internal Task Pending { get; private set; } = Task.CompletedTask;

        // ------------------------------- the dial -------------------------------

        public AwarenessIntensity Intensity
        {
            get => _intensity;
            set
            {
                if (_intensity == value) return;
                if (_preview) { _intensity = value; Raise(); Raise(nameof(DialHint)); return; }
                // Take the pressed stop first, so the Sync() after a declined consent is a real change
                // (Off != pressed) and every TwoWay segment re-reads; re-raising an unchanged Off left the
                // clicked RadioButton checked and dead (live S23). WPF AwarenessPrivacyRuntimeVm.cs:116-117.
                _intensity = value;
                Raise();
                Pending = ApplyIntensityAsync(value);
            }
        }

        private async Task ApplyIntensityAsync(AwarenessIntensity value)
        {
            try
            {
                var w = _window();
                if (w != null)
                {
                    if (value == AwarenessIntensity.Off) await w.SetAwarenessEnabled(false);
                    // Broad strokes promises no page title travels, so it empties the allow list.
                    else if (await w.SetAwarenessEnabled(true))
                    {
                        if (value == AwarenessIntensity.BroadStrokes) ClearTitleAllowList();
                        else await EditTitleAllowListAsync();   // Everything: enable, then ASK
                    }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Awareness dial failed"); }
            Sync();   // snaps the dial to what is actually true
        }

        public bool IsEverythingAvailable => _previewEverything;
        public string? EverythingLockedTip => null;
        public string DialHint => _intensity switch
        {
            AwarenessIntensity.Off => Loc.Get("companion_awareness_dial_hint_off"),
            AwarenessIntensity.BroadStrokes => Loc.Get("companion_awareness_dial_hint_broad"),
            _ => Loc.Get("companion_awareness_dial_hint_everything")
        };
        public bool IsDormant => _previewDormant;
        public string DormantCopy => Loc.Get("companion_awareness_dormant_copy");

        public bool IsLegacyPipeline => _isLegacyPipeline;
        public string IncognitoCopy => Loc.Get(_isLegacyPipeline
            ? "companion_awareness_incognito_legacy" : "companion_awareness_incognito");
        public string LegacyHead => Loc.Get("companion_awareness_legacy_head");
        public string LegacyBody => Loc.Get("companion_awareness_legacy_body");
        public string LegacyAction => Loc.Get("companion_awareness_legacy_action");
        // WPF AwarenessPrivacyView.xaml:189 shows it with the band; it needs an observer to switch on.
        public bool CanReviewConsent => !_preview && AvApp.AwarenessObserverHost != null;

        // ------------------------------- the wire -------------------------------

        public string WireLine { get => _wireLine; private set => Set(ref _wireLine, value); }
        /// <summary>The legacy pipeline writes no frame.</summary>
        public bool IsWireLive => _preview ? _previewWireLive : _isWireLive;
        public string WireCaption => Loc.Get(_isLegacyPipeline
            ? "companion_awareness_wire_caption_legacy" : "companion_awareness_wire_caption");
        /// <summary>The last frame projected for the cloud.</summary>
        public string WireJson => _previewJson;
        public bool HasWireJson => !string.IsNullOrWhiteSpace(_previewJson);
        public string WireJsonEmptyCopy => Loc.Get("companion_awareness_wire_json_empty");

        public bool IsJsonExpanded
        {
            get => _isJsonExpanded;
            set { if (Set(ref _isJsonExpanded, value)) Raise(nameof(JsonToggleLabel)); }
        }
        public string JsonToggleLabel => Loc.Get(IsJsonExpanded
            ? "companion_awareness_wire_json_hide" : "companion_awareness_wire_json_show");

        // ------------------------------- lists -------------------------------

        public IReadOnlyList<AwarenessChip> DenyList => _deny;
        public string AddDenyLabel => Loc.Get("companion_awareness_add_deny");
        public IReadOnlyList<AwarenessChip> TitleAllowList => _allow;
        public bool HasTitleAllowList => _allow.Count > 0;
        public string TitleAllowLabel => Loc.Get("companion_awareness_allow_label");
        public IReadOnlyList<AwarenessChip> SeenApps => _seen;
        public bool HasSeenApps => _seen.Count > 0;
        public string SeenAppsLabel => Loc.Get("companion_awareness_seen_label");
        /// <summary>WPF: retained ledger ids plus unaccrued transitions, most recent first.</summary>
        public IReadOnlyList<AwarenessChip> KnownApps => _known;
        public bool HasKnownApps => _known.Count > 0;
        public string KnownAppsLabel => Loc.Get("companion_awareness_known_label");

        /// <summary>True when an app is title-allow-listed; on asks which app, off empties the list.</summary>
        public bool AllowPageTitles
        {
            get => _preview ? _previewAllowTitles : (CoreSettings.Current.AwarenessTitleAllowList?.Count ?? 0) > 0;
            set
            {
                if (value == AllowPageTitles) return;
                if (_preview) { _previewAllowTitles = value; Raise(); return; }
                if (value) { Pending = EditTitleAllowListAsync(); return; }
                ClearTitleAllowList();
                Sync();
            }
        }

        public string PageTitlesLabel
        {
            get
            {
                int count = _preview ? 0 : CoreSettings.Current.AwarenessTitleAllowList?.Count ?? 0;
                return count == 0
                    ? Loc.Get("companion_awareness_page_titles_hidden")
                    : Loc.GetF("companion_awareness_page_titles_allowed_fmt", count);
            }
        }

        // ------------------------------- ledger controls -------------------------------

        public int RetentionDays
        {
            get => _retentionDays;
            set
            {
                if (_retentionDays == value) return;
                if (_preview) { _retentionDays = value; Raise(); Raise(nameof(RetentionLabel)); return; }
                CoreSettings.Current.AwarenessRetentionDays = value;   // setter clamps to 7..90
                CoreSettings.Save();
                AwarenessLive.Ledger?.PruneRetention(DateTime.Now);
                AwarenessLive.Ledger?.PruneOnDisk();
                Log.Information("Awareness: retention set to {Days}d", CoreSettings.Current.AwarenessRetentionDays);
                Sync();
            }
        }
        public string RetentionLabel => Loc.GetF("companion_awareness_retention_fmt", RetentionDays);

        public bool IsPaused => _isPaused;
        public string PauseLabel => !_isPaused
            ? Loc.Get("companion_awareness_pause")
            : Loc.GetF("companion_awareness_paused_fmt",
                Math.Max((int)Math.Ceiling(AwarenessPause.Remaining().TotalMinutes), 1));
        public string WipeLabel => Loc.Get("companion_awareness_wipe");

        public ICommand AddDenyCommand { get; }
        public ICommand AllowPerAppCommand { get; }
        public ICommand ReviewConsentCommand { get; }
        public ICommand FineTuningCommand { get; }
        public ICommand ToggleJsonCommand { get; }
        public ICommand PauseCommand { get; }
        public ICommand WipeCommand { get; }

        // ------------------------------- sync -------------------------------

        /// <summary>Re-reads everything the card shows (room show + the view's 1.5 s visible-only tick).</summary>
        public void Sync()
        {
            if (_preview) return;
            try
            {
                var s = CoreSettings.Current;
                bool on = s.AwarenessModeEnabled && s.AwarenessConsentGiven;
                _isPaused = AwarenessPause.IsPaused();
                // WPF RuntimeVm.cs:323, plus the Avalonia-only panic stop: an installed observer that is not running is not live.
                _isLegacyPipeline = on && (!AwarenessObserver.IsEnabled
                    || (AvApp.AwarenessObserverHost != null && !AwarenessLive.ObserverEnabled));
                _retentionDays = s.AwarenessRetentionDays;
                _intensity = !on ? AwarenessIntensity.Off
                    : (s.AwarenessTitleAllowList?.Count ?? 0) > 0 ? AwarenessIntensity.Everything
                    : AwarenessIntensity.BroadStrokes;
                _isWireLive = on && !_isPaused && !_isLegacyPipeline;
                var frame = AwarenessLive.LastFrame;
                WireLine = !on ? Loc.Get("companion_awareness_wire_closed")
                    : _isPaused ? Loc.Get("companion_awareness_wire_paused")
                    : _isLegacyPipeline ? Loc.Get("companion_awareness_wire_legacy")
                    : frame == null ? Loc.Get("companion_awareness_wire_idle") : FormatFrame(frame);
                _previewJson = string.Empty;
                if (on && !_isLegacyPipeline && frame != null)
                {
                    var json = AwarenessProjection.BuildCloudProjection(frame);
                    if (!string.IsNullOrWhiteSpace(json) && json != "{}")
                    {
                        try { using var doc = JsonDocument.Parse(json); _previewJson = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }); }
                        catch (JsonException) { _previewJson = json; }
                    }
                }

                RebuildChips(s);
                foreach (var n in new[] { nameof(IsPaused), nameof(PauseLabel), nameof(IsLegacyPipeline),
                             nameof(IncognitoCopy), nameof(WireCaption), nameof(RetentionDays), nameof(RetentionLabel),
                             nameof(Intensity), nameof(DialHint), nameof(AllowPageTitles), nameof(PageTitlesLabel),
                             nameof(HasTitleAllowList), nameof(HasSeenApps), nameof(HasKnownApps), nameof(CanReviewConsent), nameof(IsWireLive), nameof(WireJson), nameof(HasWireJson) })
                    Raise(n);
            }
            catch (Exception ex) { Log.Debug("Awareness panel sync failed: {E}", ex.Message); }
        }

        private static string FormatFrame(ContextFrame frame)
        {
            var app = frame.IsAdultCluster ? AwarenessText.SanitizeId(frame.AppCluster)
                : string.IsNullOrWhiteSpace(frame.ServiceName) ? AwarenessText.SanitizeId(frame.AppId)
                : AwarenessText.SanitizeDisplayName(frame.ServiceName);
            var title = frame.IsAdultCluster || string.IsNullOrWhiteSpace(frame.PageTitleSanitized)
                ? null : AwarenessProjection.ScrubTitle(frame.PageTitleSanitized);
            var parts = new List<string> { frame.Category.ToString().ToLowerInvariant() };
            if (!string.IsNullOrWhiteSpace(app)) parts.Add(app);
            if (!string.IsNullOrWhiteSpace(title) && !string.Equals(title, app, StringComparison.OrdinalIgnoreCase)) parts.Add(title);
            parts.Add(FrameFormatter.Duration(TimeSpan.FromSeconds(Math.Max(0, frame.DwellSeconds))));
            return "[ " + string.Join(" · ", parts) + " ]";
        }

        private void RebuildChips(Models.AppSettings s)
        {
            var deny = AwarenessPrivacyRules.EffectiveDenyList(s);
            var next = new List<(string, Func<AwarenessChip>)>();
            foreach (var raw in deny)
            {
                var key = AwarenessPrivacyRules.ChipLabelKey(raw);
                var label = key.Length > 0 ? Loc.Get(key) : raw;
                next.Add((raw + "\u0001" + label, () => new AwarenessChip(label, new RelayCommand(() => RemoveFromDeny(raw)))));
            }
            RefillIfChanged(_deny, _denyKeys, next);

            next = new();
            foreach (var raw in s.AwarenessTitleAllowList ?? new List<string>())
                next.Add((raw, () => new AwarenessChip(raw, new RelayCommand(() => RemoveFromAllow(raw)))));
            RefillIfChanged(_allow, _allowKeys, next);

            next = new();
            var seen = new List<string> { AvApp.WindowAwareness.CurrentServiceName };
            try { seen.AddRange(Platform.KeywordTriggerHead.Engine.GetRecentForegroundApps()); }
            catch (Exception ex) { Log.Debug("Awareness seen apps unavailable: {E}", ex.Message); }
            foreach (var current in seen.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (next.Count >= MaxAppChips) break;
                if (string.IsNullOrWhiteSpace(current) || AwarenessText.SanitizeRuleEntry(current) is not { } clean
                    || deny.Any(d => string.Equals(d, clean, StringComparison.OrdinalIgnoreCase))) continue;
                var tip = Loc.Get("companion_awareness_seen_tip");
                next.Add((current + "\u0001" + clean + "\u0001" + tip, () => new AwarenessChip(current, new RelayCommand(() => AddToDeny(clean)), tip)));
            }
            RefillIfChanged(_seen, _seenKeys, next);

            next = new();
            if (AwarenessLive.Ledger is { } ledger)
                foreach (var id in ledger.KnownAppIds.Concat(ledger.RecentTransitions.Select(t => t.AppId))
                    .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAppChips))
                {
                    var appId = id;
                    var tip = Loc.Get("companion_awareness_forget_tip");
                    next.Add((appId + "\u0001" + tip, () => new AwarenessChip(appId,
                        new RelayCommand(() => { AwarenessLive.Forget(appId); Sync(); }), tip)));
                }
            RefillIfChanged(_known, _knownKeys, next);
        }

        /// <summary>Refills a row only when its keys changed (WPF #1323: refilling every tick stalled the UI).</summary>
        internal static bool RefillIfChanged<T>(ObservableCollection<T> target, List<string> lastKeys,
            List<(string Key, Func<T> Make)> next)
        {
            if (lastKeys.Count == next.Count && target.Count == next.Count
                && lastKeys.SequenceEqual(next.Select(n => n.Key), StringComparer.Ordinal)) return false;
            lastKeys.Clear();
            target.Clear();
            foreach (var (key, make) in next) { lastKeys.Add(key); target.Add(make()); }
            return true;
        }

        // ------------------------------- list editing -------------------------------

        private void SaveDeny(List<string> list, string what, string entry)
        {
            var s = CoreSettings.Current;
            s.AwarenessDenyList = list;      // setter sanitises and de-duplicates
            s.AwarenessDenySeeded = true;    // the list is the user's from here on
            CoreSettings.Save();
            Log.Information("Awareness: {What} '{App}' ({Count} deny entries)", what, entry, s.AwarenessDenyList.Count);
            Sync();
        }

        // EFFECTIVE, not raw (WPF AddToDeny): building from the raw list before the seed ran would
        // silently drop the shipped password-manager / banking / email groups.
        private void AddToDeny(string entry)
        {
            var list = new List<string>(AwarenessPrivacyRules.EffectiveDenyList(CoreSettings.Current));
            if (!list.Contains(entry, StringComparer.OrdinalIgnoreCase)) list.Add(entry);
            SaveDeny(list, "hiding", entry);
        }

        private void RemoveFromDeny(string entry)
        {
            var list = new List<string>(AwarenessPrivacyRules.EffectiveDenyList(CoreSettings.Current));
            list.RemoveAll(e => string.Equals(e, entry, StringComparison.OrdinalIgnoreCase));
            SaveDeny(list, "stopped hiding", entry);
        }

        private void RemoveFromAllow(string entry)
        {
            var s = CoreSettings.Current;
            var list = new List<string>(s.AwarenessTitleAllowList ?? new List<string>());
            list.RemoveAll(e => string.Equals(e, entry, StringComparison.OrdinalIgnoreCase));
            s.AwarenessTitleAllowList = list;
            CoreSettings.Save();
            Log.Information("Awareness: page titles no longer allowed for '{App}'", entry);
            Sync();
        }

        private static void ClearTitleAllowList()
        {
            var s = CoreSettings.Current;
            if ((s.AwarenessTitleAllowList?.Count ?? 0) == 0) return;
            s.AwarenessTitleAllowList = new List<string>();
            CoreSettings.Save();
            Log.Information("Awareness: page titles hidden again for every app");
        }

        // WPF Services/Awareness/AwarenessAppCandidates.cs:38-88.
        internal static IReadOnlyList<string> Candidates(IEnumerable<string> listed)
        {
            var ordered = new List<string>();
            void Add(Func<IEnumerable<string>> source)
            {
                try { ordered.AddRange(source()); }
                catch (Exception ex) { Log.Debug("Awareness candidates: source unavailable ({E})", ex.Message); }
            }
            Add(() => new[] { AvApp.WindowAwareness.CurrentServiceName });
            Add(() => AwarenessLive.Ledger?.RecentTransitions.Select(t => t.AppId) ?? Enumerable.Empty<string>());
            Add(() => AwarenessLive.Ledger?.KnownAppIds ?? Enumerable.Empty<string>());
            Add(() => Platform.KeywordTriggerHead.Engine.GetRecentForegroundApps());

            var skip = new HashSet<string>(listed.Select(AwarenessText.SanitizeRuleEntry)
                .OfType<string>(), StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return ordered.Select(AwarenessText.SanitizeRuleEntry).OfType<string>()
                .Where(clean => !skip.Contains(clean) && seen.Add(clean)).Take(40).ToArray();
        }

        private async Task<List<string>?> PickAsync(AwarenessListKind kind, IReadOnlyList<string> listed)
        {
            if (_window() is not { } owner) return null;
            var dialog = new AwarenessAppPickerDialog(kind, listed, Candidates(listed));
            await dialog.ShowDialogSafe(owner);
            return dialog.Result;
        }

        private async Task EditDenyListAsync()
        {
            var picked = await PickAsync(AwarenessListKind.Deny, AwarenessPrivacyRules.EffectiveDenyList(CoreSettings.Current));
            if (picked == null) return;
            SaveDeny(picked, "deny list edited", picked.Count.ToString());
        }

        private async Task EditTitleAllowListAsync()
        {
            var s = CoreSettings.Current;
            var picked = await PickAsync(AwarenessListKind.TitleAllow, s.AwarenessTitleAllowList ?? new List<string>());
            if (picked != null)
            {
                s.AwarenessTitleAllowList = picked;
                CoreSettings.Save();
                Log.Information("Awareness: page titles allowed for {Count} app(s)", s.AwarenessTitleAllowList.Count);
            }
            Sync();
        }

        /// <summary>WPF ReviewV2Consent: asks directly (not the once-per-session upgrader prompt), and on
        /// yes bounces the on/off call site. The kill switch is never flipped here.</summary>
        private async Task ReviewV2ConsentAsync()
        {
            if (_window() is not { } owner) return;
            if (!await AwarenessConsentDialog.EnsureConsentAsync(owner, CoreSettings.Current, force: true))
                Log.Information("Awareness: v2 consent declined again from the privacy card");
            else
            {
                try { AvApp.WindowAwareness.Stop(); AvApp.WindowAwareness.Start(); }
                catch (Exception ex) { Log.Warning(ex, "Awareness: restart after v2 consent failed"); }
            }
            Sync();
        }

        /// <summary>A CHECK, never a shutdown: the poll tests the pause every tick, so the hour simply ends.</summary>
        private void TogglePause()
        {
            if (AwarenessPause.IsPaused()) AwarenessPause.Resume();
            else AwarenessPause.Pause(AwarenessPause.DefaultDuration);
            Sync();
        }

        /// <summary>WPF's full erasure pipeline, after the existing two-step confirmation.</summary>
        private void Wipe()
        {
            AwarenessLive.WipeEverything();
            Sync();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Raise([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }
}
