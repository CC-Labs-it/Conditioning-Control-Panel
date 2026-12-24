using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// Phrase Manager: every companion speech-bubble line, voice line, bark and phrase of your own.
    ///
    /// <para>Rebuilt for 7.5.2 (owner, 2026-12-24: "super hard to use and to look at"); no longer a copy of WPF's
    /// CompanionPhraseEditorDialog.xaml. Left, a rail of categories (<see cref="PhraseShelf"/>); right, the open
    /// category with one switch for all of it and its phrases as speech bubbles (<see cref="PhraseRow"/>). A search
    /// runs over everything. Ticks exist only in Select mode.</para>
    ///
    /// <para>What is stored has not changed: <c>DisabledPhraseIds</c> and <c>RemovedPhraseIds</c> for everything
    /// built in, <c>CustomCompanionPhrases</c> for your own, <c>PhraseAudioOverrides</c> for a sound put on a
    /// built-in phrase, and one save for a change to many rows (issue #892).</para>
    ///
    /// <para>Both lists are plain ListBoxes over flat lists, so only the rows on screen have controls: a mod with
    /// its barks brings well over a thousand phrases.</para>
    /// </summary>
    public partial class CompanionPhraseEditorDialog : Window
    {
        internal const string BarkCategory = "Bark";
        internal const string AllKey = "*all", OwnKey = "*own", PacksKey = "*packs";

        private readonly List<PhraseRow> _rows = new();
        private readonly List<PhraseShelf> _shelves = new();          // every shelf, the folded kinds of bark included
        private readonly List<PhraseShelf> _barkRail = new();         // what Barks opens to: small headings and triggers
        private readonly ObservableCollection<PhraseShelf> _rail = new();
        private ObservableCollection<PhraseEntry> _shown = new();
        private PhraseShelf _all = null!, _own = null!, _open = null!;
        private PhraseShelf? _barks;

        private string _search = "";
        private bool _picking;
        private bool _barksWerePressed;
        // Set while code moves the rail's selection or the category picker, so their handlers stand aside.
        private bool _syncing;
        // Set while a bulk op mutates many rows so per-row persistence defers to a single Save() at the end.
        private bool _bulkUpdating;

        private bool _whenTouched;
        private string? _newSound;

        private PhraseRow? _playing;
        private Action? _stopClip;
        private int _playToken;

        /// <summary>Categories carrying a mod-supplied phrase pool - CompanionPhraseService's
        /// own <c>_categoryNames</c>, which is what <see cref="LoadPhrases"/> iterates.</summary>
        private static readonly string[] _modCategoryNames =
        {
            "Greeting", "StartupGreeting", "Idle", "RandomFloating", "Generic",
            "Gaming", "Browsing", "Shopping", "Social", "Discord",
            "TrainingSite", "HypnoContent", "Working", "Media", "Learning",
            "WindowAwarenessIdle", "EngineStop", "FlashPre", "SubliminalAck",
            "RandomBubble", "BubbleCountMercy", "BubblePop", "GameFailed",
            "BubbleMissed", "FlashClicked", "LevelUp", "MindWipe", "BrainDrain"
        };

        // ponytail: what Services.CompanionPhraseService.GetCategoryNames() returns - the mod pool
        // categories plus its VoiceLineCategory. Collapses into that call when the service moves to
        // Core. Shared with AwarenessPresetDetailDialog's fallback-pool dropdown.
        internal static readonly string[] CategoryNames =
            _modCategoryNames.Append(VoiceLineCategory).ToArray();

        private const string VoiceLineCategory = "VoiceLine";

        /// <summary>Where a new phrase goes when nobody chose: said now and then in a speech bubble, or, once it has a
        /// sound, played with the voice lines. Voice lines without a sound are never heard.</summary>
        private const string ChatterCategory = "RandomFloating";

        public CompanionPhraseEditorDialog()
        {
            InitializeComponent();

            RailList.ItemsSource = _rail;
            CmbWhen.ItemsSource = AuthorableCategories()
                .Select(cat => new ComboBoxItem { Content = CategoryName(cat), Tag = cat }).ToList();
            SetNewSound(null);

            // With no head attached (headless render, tests) CoreSettings hands out one shared default instance and
            // CoreMods answers nothing, so the pool would be empty; the sample set draws the window instead.
            Load(CoreSettings.HasProvider ? LoadPhrases() : SamplePhrases());

            RailList.SelectionChanged += RailList_SelectionChanged;
            RailList.AddHandler(InputElement.PointerPressedEvent,
                (_, _) => _barksWerePressed = _barks is not null && RailList.SelectedItem == _barks, RoutingStrategies.Tunnel);
            RailList.AddHandler(InputElement.TappedEvent, RailList_Tapped);
            RailList.AddHandler(InputElement.KeyDownEvent, RailList_KeyDown, RoutingStrategies.Tunnel);

            TxtSearch.TextChanged += (_, _) => Search(TxtSearch.Text ?? "");
            TxtSearch.KeyDown += (_, e) => { if (e.Key == Key.Escape && _search.Length > 0) { TxtSearch.Text = ""; e.Handled = true; } };
            BtnClearSearch.Click += (_, _) => { TxtSearch.Text = ""; TxtSearch.Focus(); };

            ChkWhole.Click += (_, _) => FlipWhole();
            BtnSelect.Click += (_, _) => SetPicking(true);
            BtnPickDone.Click += (_, _) => SetPicking(false);
            BtnSelectAll.Click += (_, _) => PickShown(true);
            BtnDeselectAll.Click += (_, _) => PickShown(false);
            BtnEnableSelected.Click += (_, _) => SetSelectedEnabled(true);
            BtnDisableSelected.Click += (_, _) => SetSelectedEnabled(false);
            BtnRemoveSelected.Click += async (_, _) => await RemoveSelected();

            BtnAddPhrase.Click += (_, _) => StartAdding();
            BtnAdd.Click += (_, _) => AddOwn();
            TxtNewPhrase.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddOwn(); e.Handled = true; } };
            CmbWhen.SelectionChanged += (_, _) => { if (!_syncing) _whenTouched = true; };
            BtnNewSound.Click += async (_, _) => { if (await PickAudioFile() is { } path) SetNewSound(path); };
            BtnNewSoundClear.Click += (_, _) => SetNewSound(null);
            BtnClose.Click += (_, _) => Close();

            // One handler on the list for every button of every row: template content has no name scope to
            // FindControl through, and the rows are recycled.
            PhraseList.AddHandler(Button.ClickEvent, PhraseList_ButtonClick);
            PhraseList.AddHandler(InputElement.TappedEvent, PhraseList_Tapped);
            PhraseList.AddHandler(InputElement.DoubleTappedEvent, PhraseList_DoubleTapped);
            PhraseList.AddHandler(InputElement.LostFocusEvent, PhraseList_LostFocus);
            PhraseList.AddHandler(InputElement.KeyDownEvent, PhraseList_KeyDown, RoutingStrategies.Tunnel);

            // A notch moves three rows, a name above a run counting as one, as in every list ported from WPF.
            WpfItemWheel.ThreeRows(PhraseList);
            WpfItemWheel.ThreeRows(RailList);
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            FitToScreen();
        }

        protected override void OnClosed(EventArgs e)
        {
            foreach (var row in _rows.Where(r => r.IsEditing).ToList()) CommitEdit(row);
            StopPlaying();
            base.OnClosed(e);
        }

        /// <summary>The window is larger than it was: on a small screen it takes the work area, not more.</summary>
        private void FitToScreen()
        {
            try
            {
                if ((Screens?.ScreenFromWindow(this) ?? Screens?.Primary) is not { } screen) return;
                var area = screen.WorkingArea;
                var room = new Size(area.Width / screen.Scaling, area.Height / screen.Scaling - 32);   // the title bar
                if (Width <= room.Width && Height <= room.Height) return;
                MinWidth = Math.Min(MinWidth, room.Width);
                MinHeight = Math.Min(MinHeight, room.Height);
                Width = Math.Min(Width, room.Width);
                Height = Math.Min(Height, room.Height);
                Position = new PixelPoint(area.X + (int)((area.Width - Width * screen.Scaling) / 2), area.Y);
            }
            catch (Exception ex) { Log.Debug(ex, "Phrase manager kept its size"); }   // no work area: a headless render
        }

        // ============================================================
        // Shelves
        // ============================================================

        private void Load(List<CompanionPhrase> phrases)
        {
            foreach (var old in _rows) old.Phrase.PropertyChanged -= Phrase_PropertyChanged;
            _rows.Clear();
            foreach (var p in phrases)
            {
                p.PropertyChanged += Phrase_PropertyChanged;
                _rows.Add(new PhraseRow(p));
            }
            BuildShelves(AllKey);
        }

        private IBrush HueBrush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.HotPink;

        /// <summary>Sorts the rows onto their shelves and opens <paramref name="openKey"/> (All when it has gone).</summary>
        private void BuildShelves(string openKey)
        {
            var barksWereOpen = _barks?.IsOpen == true;
            _shelves.Clear();
            _barkRail.Clear();
            _barks = null;

            // Your newest phrase first: that is the one you want to see after adding it.
            var own = _rows.Where(r => r.IsOwn && !r.IsPack).Reverse().ToList();
            var packs = _rows.Where(r => r.IsPack).ToList();
            var byCategory = _rows.Where(r => !r.Phrase.IsBark).ToLookup(r => r.Phrase.Category);
            var rail = new List<PhraseShelf>();

            _own = new PhraseShelf(OwnKey, Loc.Get("phr_own"), IconKind.PersonEdit, HueBrush("SectionHueStartupBrush"), own);
            _shelves.Add(_own);
            rail.Add(_own);
            if (packs.Count > 0)
                AddShelf(rail, new PhraseShelf(PacksKey, Loc.Get("phr_packs"), IconKind.PuzzlePiece, HueBrush("SectionHueDevicesBrush"), packs));

            foreach (var (heading, hueKey, categories) in Groups)
            {
                var hue = HueBrush(hueKey);
                var shelves = categories.Select(c => CategoryShelf(c.Key, c.Icon, hue)).Where(s => s.Rows.Count > 0).ToList();
                if (shelves.Count == 0) continue;
                rail.Add(new PhraseHeading(Loc.Get(heading), hue));
                foreach (var shelf in shelves) AddShelf(rail, shelf);
            }

            var voiceHue = HueBrush("SectionHueAudioBrush");
            var voice = CategoryShelf(VoiceLineCategory, IconKind.HeadphonesSoundWave, voiceHue);
            var barks = _rows.Where(r => r.Phrase.IsBark).ToList();
            if (voice.Rows.Count > 0 || barks.Count > 0) rail.Add(new PhraseHeading(Loc.Get("phr_head_voice"), voiceHue));
            if (voice.Rows.Count > 0) AddShelf(rail, voice);
            if (barks.Count > 0)
            {
                BuildBarkRail(barks, voiceHue);
                _barks = new PhraseShelf(BarkCategory, CategoryName(BarkCategory), IconKind.Megaphone, voiceHue,
                    _barkRail.SelectMany(s => s.Rows), Array.Empty<PhraseRow>()) { Folds = true, IsOpen = barksWereOpen };
                rail.Add(_barks);
                if (barksWereOpen) rail.AddRange(_barkRail);
                _shelves.AddRange(_barkRail.OfType<PhraseTrigger>());
            }

            // All lists every phrase once: yours under Your own, the rest on its own shelf.
            _all = new PhraseShelf(AllKey, Loc.Get("filter_all"), IconKind.Library, HueBrush("SectionHueDataBrush"),
                _shelves.SelectMany(s => s.Home));
            rail.Insert(0, _all);

            _syncing = true;
            _rail.Clear();
            foreach (var shelf in rail) _rail.Add(shelf);
            _syncing = false;

            _open = Find(openKey) ?? _all;
            Fill();

            PhraseShelf CategoryShelf(string category, IconKind icon, IBrush hue)
            {
                var rows = byCategory[category].ToList();
                return new PhraseShelf(category, CategoryName(category), icon, hue, rows, rows.Where(r => !r.IsOwn));
            }
        }

        private void AddShelf(List<PhraseShelf> rail, PhraseShelf shelf) { _shelves.Add(shelf); rail.Add(shelf); }

        private void BuildBarkRail(List<PhraseRow> barks, IBrush hue)
        {
            var kinds = barks.GroupBy(r => TriggerOf(r.Phrase))
                .Select(g => new PhraseTrigger(g.Key, BarkName(g.Key), hue, g)).ToLookup(t => BarkGroupOf(t.Trigger));
            var byName = StringComparer.Create(Loc.Culture, ignoreCase: true);
            foreach (var heading in BarkGroups.Select(g => g.Heading).Append(MoreBarks))
            {
                var triggers = kinds[heading].OrderBy(t => t.Name, byName).ToList();
                if (triggers.Count == 0) continue;
                _barkRail.Add(new PhraseHeading(Loc.Get(heading), hue, small: true));
                _barkRail.AddRange(triggers);
            }
        }

        private PhraseShelf? Find(string key) => key switch
        {
            AllKey => _all,
            BarkCategory => _barks,
            _ => _shelves.FirstOrDefault(s => s.Key == key),
        };

        /// <summary>Opens a shelf from the rail, from a name in the list or from the Add button; a search ends here.</summary>
        internal void Open(string key)
        {
            if (Find(key) is not { } shelf) return;
            _open = shelf;
            if (shelf == _barks || shelf is PhraseTrigger) FoldBarks(open: true);
            if (_search.Length > 0) { _search = ""; TxtSearch.Text = ""; }
            Fill();
        }

        private void FoldBarks(bool open)
        {
            if (_barks is null || _barks.IsOpen == open) return;
            _syncing = true;
            _barks.IsOpen = open;
            foreach (var entry in _barkRail)
                if (open) _rail.Add(entry); else _rail.Remove(entry);
            _syncing = false;
            if (!open && _open is PhraseTrigger) { _open = _barks; Fill(); }
            if (open) RailList.ScrollIntoView(Math.Min(_rail.IndexOf(_barks) + 5, _rail.Count - 1));
        }

        private void RailList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_syncing || RailList.SelectedItem is not PhraseShelf { IsHeading: false } shelf) return;
            Open(shelf.Key);
        }

        /// <summary>A second press on Barks folds it away again.</summary>
        private void RailList_Tapped(object? sender, TappedEventArgs e)
        {
            if (_barks is null || (e.Source as StyledElement)?.DataContext != _barks) return;
            if (!_barksWerePressed) return;   // this press opened it
            FoldBarks(!_barks.IsOpen);
            Mark(_open);
        }

        private void RailList_KeyDown(object? sender, KeyEventArgs e)
        {
            if (_barks is null || e.Key is not (Key.Left or Key.Right)) return;
            if (RailList.SelectedItem != _barks && RailList.SelectedItem is not PhraseTrigger) return;
            if (e.Key == Key.Left && RailList.SelectedItem is PhraseTrigger) Open(BarkCategory);
            else FoldBarks(e.Key == Key.Right);
            Mark(_open);
            if (RailList.SelectedItem is { } item) RailList.ContainerFromItem(item)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }

        /// <summary>Moves the rail's selection without opening anything.</summary>
        private void Mark(PhraseShelf? shelf)
        {
            _syncing = true;
            RailList.SelectedItem = shelf;
            _syncing = false;
        }

        // ============================================================
        // The right pane
        // ============================================================

        private bool Searching => !string.IsNullOrWhiteSpace(_search);

        private void Search(string text)
        {
            if (text == _search) return;
            _search = text;
            Fill();
        }

        /// <summary>Rebuilds the list for the open shelf or the search. Switching, ticking, playing and editing change
        /// the bound rows in place and never come here.</summary>
        private void Fill()
        {
            var list = new List<PhraseEntry>();
            if (Searching)
            {
                var term = _search.Trim();
                foreach (var shelf in _shelves)
                    AddRun(list, shelf, shelf.Home.Where(r => r.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList(), found: true);
            }
            else if (_open == _all)
                foreach (var shelf in _shelves) AddRun(list, shelf, shelf.Home, found: false);
            else if (_open == _barks)
                foreach (var kind in _barkRail.OfType<PhraseTrigger>()) AddRun(list, kind, kind.Rows, found: false);
            else
                list.AddRange(_open.Rows);

            var ownView = Searching || _open == _all || _open == _own || _open.Key == PacksKey;
            foreach (var row in _rows)
                if (row.IsOwn) Label(row, ownView);

            _shown = new ObservableCollection<PhraseEntry>(list);
            PhraseList.ItemsSource = _shown;
            // The first row is the list's tab stop until the arrows move it.
            PhraseList.SelectedItem = list.FirstOrDefault(x => x.IsRow);
            if (PhraseList.Scroll is ScrollViewer scroll) scroll.Offset = default;

            Mark(Searching ? null : _open);
            Notice("");
            UpdateHeader();
            UpdatePicked();
        }

        private void AddRun(List<PhraseEntry> list, PhraseShelf shelf, List<PhraseRow> rows, bool found)
        {
            if (rows.Count == 0) return;
            // Barks in a mixed list say so: "Barks: Video starts".
            var name = shelf is PhraseTrigger && _barks is not null && (found || _open != _barks) ? $"{_barks.Name}: {shelf.Name}" : shelf.Name;
            list.Add(new PhraseHead(shelf, name, rows, found));
            list.AddRange(rows);
        }

        /// <summary>The small line under a phrase of your own: when it is said, or that it is yours.</summary>
        private void Label(PhraseRow row, bool ownView)
        {
            var caption = ownView ? CategoryName(row.Phrase.Category) : Loc.Get(row.IsPack ? "phr_packs" : "phr_own");
            if (row.Phrase.IsVoiceLine && !row.HasSound) caption += " · " + Loc.Get("phr_sound_needed");
            row.Caption = caption;
        }

        private IEnumerable<PhraseRow> ShownRows => _shown.OfType<PhraseRow>();

        private void UpdateHeader()
        {
            if (Searching)
            {
                TxtShelfTitle.Text = Loc.GetF("phr_found", ShownRows.Count());
                TxtShelfCount.Text = Loc.GetF("phr_found_in", _search.Trim());
                TxtShelfTitle.Foreground = _all.Hue;
            }
            else
            {
                TxtShelfTitle.Text = _open.Name;
                TxtShelfCount.Text = _open is PhraseTrigger && _barks is not null ? $"{_barks.Name} · {_open.CountText}" : _open.CountText;
                TxtShelfTitle.Foreground = _open.Hue;
            }

            // One press on All would silence everything the companion says: that one goes through Select.
            ChkWhole.IsVisible = !Searching && !_picking && _open != _all && _open.Total > 0;
            ChkWhole.IsChecked = _open.On == _open.Total ? true : _open.On == 0 ? false : null;
            AddCard.IsVisible = !Searching && !_picking && _open == _own;
            BtnSelect.IsVisible = !_picking && ShownRows.Any();

            var empty = _shown.Count > 0 ? null : Searching ? Loc.GetF("phr_none_found", _search.Trim()) : Loc.Get("phr_own_empty");
            TxtEmpty.Text = empty;
            EmptyState.IsVisible = empty != null;
        }

        private void Notice(string text) => TxtNotice.Text = text;

        private void Recount()
        {
            _all.Recount();
            _barks?.Recount();
            foreach (var shelf in _shelves) shelf.Recount();
            foreach (var head in _shown.OfType<PhraseHead>()) head.Recount();
            UpdateHeader();
        }

        // ============================================================
        // On and off
        // ============================================================

        /// <summary>Fires when a bound row's switch flips (persists it) or its tick changes.</summary>
        private void Phrase_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not CompanionPhrase p) return;
            if (e.PropertyName == nameof(CompanionPhrase.IsEnabled)) PersistEnabled(p);
            else if (e.PropertyName == nameof(CompanionPhrase.IsSelected) && !_bulkUpdating) UpdatePicked();
        }

        /// <summary>
        /// The mod-pool and custom halves of <c>CompanionPhraseService.GetAllPhrases()</c>, resolved
        /// against the user's bookkeeping: <c>RemovedPhraseIds</c> hides a row for good,
        /// <c>DisabledPhraseIds</c> mutes it, <c>PhraseAudioOverrides</c> re-points its audio. That
        /// order is what keeps a mod top-up from resurrecting a phrase the user deleted (#892).
        ///
        /// The bark rows come through <see cref="CoreBark.AllLines"/>, which is the seam over
        /// <c>BarkService.GetAllBarkLines()</c> - the engine itself cannot move (it subscribes to
        /// some fifty head services), so only the enumeration crosses. Unseeded it answers an
        /// empty list. The desktop startup seeds this seam from its existing BarkHead engine.
        ///
        /// Voice-line folder resolution, enumeration and stable-ID migration are shared with WPF
        /// through CompanionVoiceLines, including the install/content-pack union.
        /// </summary>
        // WPF CompanionPhraseService.cs:378-381: count the same enabled rows the editor uses.
        internal static int ActivePhraseCount() => LoadPhrases().Count(p => p.IsEnabled);

        internal static List<CompanionPhrase> LoadPhrases()
        {
            var settings = CoreSettings.Current;
            var disabled = settings.DisabledPhraseIds;
            var removed = settings.RemovedPhraseIds;
            var overrides = settings.PhraseAudioOverrides;
            var result = new List<CompanionPhrase>();

            foreach (var category in _modCategoryNames)
            {
                var phrases = CoreMods.GetPhrases(category) ?? Array.Empty<string>();
                for (int i = 0; i < phrases.Length; i++)
                {
                    var id = $"{category}:{i}";
                    if (removed.Contains(id)) continue;

                    result.Add(new CompanionPhrase
                    {
                        Id = id,
                        Text = phrases[i],
                        Category = category,
                        IsBuiltIn = true,
                        IsEnabled = !disabled.Contains(id),
                        AudioFileName = overrides.TryGetValue(id, out var audio) ? audio : null,
                    });
                }
            }

            result.AddRange(CompanionVoiceLines.GetRows(settings));

            foreach (var custom in settings.CustomCompanionPhrases)
            {
                result.Add(new CompanionPhrase
                {
                    Id = custom.Id,
                    Text = custom.Text,
                    Category = custom.Category,
                    IsBuiltIn = false,
                    IsEnabled = custom.Enabled,
                    AudioFileName = custom.AudioFileName,
                });
            }

            // Reactive "bark" voicelines for the active mod. Treated as built-in: the "Bark:" id
            // prefix shares DisabledPhraseIds / RemovedPhraseIds, so toggling or hiding one routes
            // through the same path the mod rows use and BarkService drops disabled lines at speak
            // time. Mirrors CompanionPhraseService.GetAllPhrases (:276).
            foreach (var b in CoreBark.AllLines)
            {
                if (removed.Contains(b.LineId)) continue;
                result.Add(new CompanionPhrase
                {
                    Id = b.LineId,
                    Text = b.Text,
                    Category = "Bark",
                    IsBark = true,
                    GroupLabel = "Bark · " + b.Trigger,
                    IsBuiltIn = true,
                    IsEnabled = !disabled.Contains(b.LineId),
                    AudioFileName = b.AudioFileName,
                    AudioFolder = b.AudioFolder,
                });
            }

            return result;
        }

        /// <summary>
        /// Persist a row's enabled state. Built-in phrases, voice lines and bark lines all share
        /// AppSettings.DisabledPhraseIds (the "Bark:" id prefix keeps them distinct); custom phrases
        /// store it on their own model.
        /// </summary>
        private void PersistEnabled(CompanionPhrase p)
        {
            var settings = CoreSettings.Current;

            if (p.IsBuiltIn)
            {
                if (p.IsEnabled) settings.DisabledPhraseIds.Remove(p.Id);
                else settings.DisabledPhraseIds.Add(p.Id);
            }
            else
            {
                var custom = settings.CustomCompanionPhrases.FirstOrDefault(c => c.Id == p.Id);
                if (custom != null) custom.Enabled = p.IsEnabled;
            }

            if (!_bulkUpdating)
            {
                CoreSettings.Save();
                Recount();
            }
        }

        /// <summary>The one switch of the open category: everything on, unless it all is already.</summary>
        private void FlipWhole() => SetEnabled(_open.Rows, _open.On < _open.Total);

        private void SetEnabled(IEnumerable<PhraseRow> rows, bool enabled)
        {
            _bulkUpdating = true;
            foreach (var row in rows)
                if (row.Phrase.IsEnabled != enabled) row.Phrase.IsEnabled = enabled; // PropertyChanged → PersistEnabled (Save deferred)
            _bulkUpdating = false;
            CoreSettings.Save();
            Recount();
        }

        // ============================================================
        // Select mode
        // ============================================================

        private void SetPicking(bool on)
        {
            if (_picking == on) return;
            _picking = on;
            foreach (var row in _rows.Where(r => r.IsEditing).ToList()) CommitEdit(row);
            PhraseList.Classes.Set("picking", on);
            PickBar.IsVisible = on;
            FootBar.IsVisible = !on;
            if (!on) Pick(_rows, false);
            UpdateHeader();
            UpdatePicked();
            (on ? BtnSelectAll : BtnSelect).Focus();
        }

        /// <summary>Only what the list shows now, so "select all" follows the category and the search; ticks made in
        /// another category stay.</summary>
        private void PickShown(bool on) => Pick(ShownRows, on);

        private void Pick(IEnumerable<PhraseRow> rows, bool on)
        {
            _bulkUpdating = true;
            foreach (var row in rows)
                if (row.Phrase.IsSelected != on) row.Phrase.IsSelected = on;
            _bulkUpdating = false;
            UpdatePicked();
        }

        private List<PhraseRow> Picked => _rows.Where(r => r.Phrase.IsSelected).ToList();

        private void UpdatePicked()
        {
            if (!_picking) return;
            var count = _rows.Count(r => r.Phrase.IsSelected);
            TxtPicked.Text = count == 0 ? Loc.Get("msg_no_phrases") : Loc.GetF("phr_selected", count);
            BtnEnableSelected.IsEnabled = BtnDisableSelected.IsEnabled = BtnRemoveSelected.IsEnabled = count > 0;
            var allShown = ShownRows.Any() && ShownRows.All(r => r.Phrase.IsSelected);
            BtnSelectAll.IsVisible = !allShown;
            BtnDeselectAll.IsVisible = allShown;
        }

        private void SetSelectedEnabled(bool enabled)
        {
            if (Picked is { Count: > 0 } picked) SetEnabled(picked, enabled);
        }

        private async Task RemoveSelected()
        {
            if (Picked is not { Count: > 0 } picked) return;
            if (!await AskRemove(picked, Loc.GetF("phr_remove_many", picked.Count))) return;
            Forget(picked);
            BuildShelves(_open.Key);
        }

        // ============================================================
        // Removing
        // ============================================================

        /// <summary>Says what will happen to what was picked: a built-in phrase is hidden and this window has no way
        /// to bring it back; one of your own is deleted.</summary>
        private Task<bool> AskRemove(IReadOnlyCollection<PhraseRow> rows, string question)
        {
            var parts = new List<string> { question };
            if (rows.Count == 1) parts.Add("\u201C" + rows.First().Text + "\u201D");
            if (rows.Any(r => !r.IsOwn)) parts.Add(Loc.Get("phr_remove_builtin"));
            if (rows.Any(r => r.IsOwn)) parts.Add(Loc.Get("phr_remove_own"));
            return MessageDialog.AskConsentAsync(this, Loc.Get("mod_barks_remove"), string.Join("\n\n", parts), MessageIcon.Warning);
        }

        private void Forget(IReadOnlyCollection<PhraseRow> rows)
        {
            var settings = CoreSettings.Current;
            var own = new HashSet<string>();
            foreach (var row in rows)
            {
                if (row == _playing) StopPlaying();
                if (row.Phrase.IsBuiltIn) settings.RemovedPhraseIds.Add(row.Phrase.Id);   // bark + built-in: hide (also silences barks)
                else own.Add(row.Phrase.Id);
                row.Phrase.PropertyChanged -= Phrase_PropertyChanged;
            }
            if (own.Count > 0) settings.CustomCompanionPhrases.RemoveAll(c => own.Contains(c.Id));
            var gone = rows as ISet<PhraseRow> ?? new HashSet<PhraseRow>(rows);
            _rows.RemoveAll(gone.Contains);
            CoreSettings.Save();
        }

        /// <summary>One phrase leaves in place, so the list does not jump back to its top.</summary>
        private async Task RemoveOne(PhraseRow row)
        {
            if (!await AskRemove(new[] { row }, Loc.Get("phr_remove_one"))) return;
            Forget(new[] { row });

            foreach (var shelf in _shelves.Append(_all).Concat(_barks is null ? Array.Empty<PhraseShelf>() : new[] { _barks }))
            {
                shelf.Rows.Remove(row);
                if (!ReferenceEquals(shelf.Rows, shelf.Home)) shelf.Home.Remove(row);
            }
            if (_open.Rows.Count == 0 && _open != _own && !Searching) { BuildShelves(AllKey); return; }

            var at = _shown.IndexOf(row);
            if (at >= 0)
            {
                _shown.RemoveAt(at);
                foreach (var head in _shown.OfType<PhraseHead>().ToList())
                {
                    if (!ReferenceEquals(head.Rows, head.Shelf.Rows) && !ReferenceEquals(head.Rows, head.Shelf.Home)) head.Rows.Remove(row);
                    if (head.Rows.Count == 0) { _shown.Remove(head); at--; }
                }
                var next = _shown.Skip(Math.Max(0, at)).FirstOrDefault(x => x.IsRow) ?? _shown.LastOrDefault(x => x.IsRow);
                PhraseList.SelectedItem = next;
                if (next != null) PhraseList.ContainerFromItem(next)?.Focus();
            }
            DropEmptyShelves();
            Recount();
        }

        private void DropEmptyShelves()
        {
            _syncing = true;
            foreach (var gone in _rail.Where(s => !s.IsHeading && s.Rows.Count == 0 && s != _own && s != _all).ToList())
            {
                _rail.Remove(gone);
                _shelves.Remove(gone);
                _barkRail.Remove(gone);
                if (ReferenceEquals(_open, gone)) _open = _all;   // emptied from a search: clearing it must not land on nothing
            }
            for (var i = _rail.Count - 1; i >= 0; i--)
                if (_rail[i].IsHeading && (i == _rail.Count - 1 || _rail[i + 1].IsHeading)) { _barkRail.Remove(_rail[i]); _rail.RemoveAt(i); }
            _syncing = false;
            Mark(Searching ? null : _open);
        }

        // ============================================================
        // A row's own buttons and keys
        // ============================================================

        private static T? EntryOf<T>(object? source) where T : PhraseEntry => (source as StyledElement)?.DataContext as T;

        private static bool InsideControl(object? source) =>
            (source as Visual)?.GetSelfAndVisualAncestors().TakeWhile(v => v is not ListBoxItem).Any(v => v is Button or TextBox) == true;

        private void PhraseList_ButtonClick(object? sender, RoutedEventArgs e)
        {
            if (e.Source is not Button button) return;
            if (EntryOf<PhraseHead>(button) is { } head) { Open(head.Shelf.Key); return; }
            if (EntryOf<PhraseRow>(button) is not { } row) return;
            switch (button.Name)
            {
                case "PlayBtn": TogglePlay(row); break;
                case "BrowseBtn": _ = BrowseAndSetAudio(row); break;
                case "ClearAudioBtn": ClearAudio(row); break;
                case "EditBtn": StartEdit(row); break;
                case "RemoveBtn": _ = RemoveOne(row); break;
            }
        }

        /// <summary>In Select mode the whole bubble is the tick.</summary>
        private void PhraseList_Tapped(object? sender, TappedEventArgs e)
        {
            if (!_picking || InsideControl(e.Source) || EntryOf<PhraseRow>(e.Source) is not { } row) return;
            row.Phrase.IsSelected = !row.Phrase.IsSelected;
        }

        private void PhraseList_DoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_picking || InsideControl(e.Source) || EntryOf<PhraseRow>(e.Source) is not { IsOwn: true } row) return;
            StartEdit(row);
        }

        /// <summary>Keys for the row the arrows are on: Space switches (or ticks), Enter or F2 edits your own,
        /// Delete removes. Inside the edit box Enter keeps the words and Escape drops them.</summary>
        private void PhraseList_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Source is TextBox && EntryOf<PhraseRow>(e.Source) is { IsEditing: true } edited)
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                if (e.Key == Key.Enter) CommitEdit(edited); else edited.IsEditing = false;
                PhraseList.ContainerFromItem(edited)?.Focus(NavigationMethod.Tab);
                e.Handled = true;
                return;
            }
            if (e.Source is not ListBoxItem || EntryOf<PhraseRow>(e.Source) is not { } row || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Space when _picking: row.Phrase.IsSelected = !row.Phrase.IsSelected; break;
                case Key.Space: row.Phrase.IsEnabled = !row.Phrase.IsEnabled; break;
                case Key.Enter or Key.F2 when row.IsOwn && !_picking: StartEdit(row); break;
                case Key.Delete when !_picking: _ = RemoveOne(row); break;
                default: return;
            }
            e.Handled = true;
        }

        private void PhraseList_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (e.Source is TextBox && EntryOf<PhraseRow>(e.Source) is { IsEditing: true } row) CommitEdit(row);
        }

        private void StartEdit(PhraseRow row)
        {
            row.Draft = row.Text;
            row.IsEditing = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (PhraseList.ContainerFromItem(row)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is not { } box) return;
                box.Focus();
                box.SelectAll();
            }, DispatcherPriority.Loaded);
        }

        /// <summary>Copies the edit onto the stored phrase so it survives a reload. An emptied box keeps the old words:
        /// a phrase without any is a blank bubble, and Remove is right beside it.</summary>
        private void CommitEdit(PhraseRow row)
        {
            row.IsEditing = false;
            var text = row.Draft.Trim();
            var custom = CoreSettings.Current.CustomCompanionPhrases.FirstOrDefault(c => c.Id == row.Phrase.Id);
            if (custom is null || text.Length == 0 || custom.Text == text) return;
            custom.Text = text;
            row.Phrase.Text = text;
            row.TextChanged();
            CoreSettings.Save();
        }

        // ============================================================
        // Sounds
        // ============================================================

        /// <summary>The companion's own mute, wherever it stands: the live tube first, else the saved switch.</summary>
        private static bool CompanionIsMuted =>
            AvatarTube.AvatarTubeWindow.Live?.IsMuted ?? CoreSettings.Current.AvatarMuted;

        /// <summary>WPF CompanionPhraseService.PlayAudioFile: the clip at the companion's volume with the preview trim.
        /// One at a time; the same button stops it. It takes the app's one clip slot, so panic stops it too.</summary>
        private void TogglePlay(PhraseRow row)
        {
            var again = row == _playing;
            StopPlaying();
            if (again) return;
            Notice("");
            if (row.Phrase.AudioFilePath is not { } path) { row.SoundChanged(); return; }
            var gain = CompanionVoiceGain.Current(CompanionVoiceGain.PreviewTrim);
            if (gain <= 0 || CompanionIsMuted || CoreSettings.Current.CompanionVoiceLinesMuted) { Notice(Loc.Get("phr_muted")); return; }

            var token = ++_playToken;
            _playing = row;
            row.IsPlaying = true;
            void Ended() => Dispatcher.UIThread.Post(() => { if (token == _playToken) StopPlaying(); });
            var stop = CoreAudio.PlayStoppable(path, gain, "phrase-audio", onFinished: Ended);
            _stopClip = () => { stop(); Ended(); };
            CompanionEffects.TakeSoundSlot(_stopClip);
        }

        private void StopPlaying()
        {
            _playToken++;
            if (_playing is { } row) row.IsPlaying = false;
            _playing = null;
            if (_stopClip is not { } stop) return;
            _stopClip = null;
            CompanionEffects.LeaveSoundSlot(stop);
            stop();
        }

        private void ClearAudio(PhraseRow row)
        {
            if (row == _playing) StopPlaying();
            SetAudio(row, null);
        }

        private async Task BrowseAndSetAudio(PhraseRow row)
        {
            if (await PickAudioFile() is { } picked) UseSound(row, picked);
        }

        internal void UseSound(PhraseRow row, string picked)
        {
            if (CopyAudioToFolder(picked, row.Text) is not { } fileName) { Notice(Loc.Get("phr_sound_failed")); return; }
            if (row == _playing) StopPlaying();
            Notice("");
            SetAudio(row, fileName);
        }

        private void SetAudio(PhraseRow row, string? fileName)
        {
            var settings = CoreSettings.Current;
            if (row.Phrase.IsBuiltIn)
            {
                if (fileName is null) settings.PhraseAudioOverrides.Remove(row.Phrase.Id);
                else settings.PhraseAudioOverrides[row.Phrase.Id] = fileName;
            }
            else if (settings.CustomCompanionPhrases.FirstOrDefault(c => c.Id == row.Phrase.Id) is { } custom)
                custom.AudioFileName = fileName;

            CoreSettings.Save();
            row.Phrase.AudioFileName = fileName;
            row.SoundChanged();
            if (row.IsOwn) Label(row, Searching || _open == _all || _open == _own || _open.Key == PacksKey);
        }

        /// <summary>The system's own file picker.</summary>
        private async Task<string?> PickAudioFile()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("phr_sound_pick"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(Loc.Get("audio_player_picker_filter")) { Patterns = new[] { "*.mp3", "*.wav", "*.ogg", "*.flac" } },
                    new FilePickerFileType(Loc.Get("phr_all_files")) { Patterns = new[] { "*" } },
                },
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }

        /// <summary>
        /// CompanionPhraseService.CopyAudioToFolder: copy a user-picked clip into the folder the
        /// rows read audio back from (<see cref="CompanionPhrase.DefaultAudioFolder"/>, which is
        /// that service's CompanionAudioFolder) and hand back the bare filename that gets stored in
        /// settings. A name collision gets a _1, _2 suffix rather than overwriting someone else's
        /// clip.
        /// </summary>
        private static string? CopyAudioToFolder(string sourcePath, string phraseText)
        {
            try
            {
                var folder = CompanionPhrase.DefaultAudioFolder;
                Directory.CreateDirectory(folder);
                var ext = Path.GetExtension(sourcePath);
                var sanitized = SanitizeFileName(phraseText);
                var fileName = $"{sanitized}{ext}";
                var destPath = Path.Combine(folder, fileName);

                int counter = 1;
                while (File.Exists(destPath))
                {
                    fileName = $"{sanitized}_{counter}{ext}";
                    destPath = Path.Combine(folder, fileName);
                    counter++;
                }

                File.Copy(sourcePath, destPath);
                return fileName;
            }
            catch (Exception ex)
            {
                Log.Warning("Failed to copy audio file: {Error}", ex.Message);
                return null;
            }
        }

        private static string SanitizeFileName(string text)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sanitized = new string(text.Where(c => !invalid.Contains(c)).ToArray());
            sanitized = sanitized.Replace(' ', '_');
            if (sanitized.Length > 50) sanitized = sanitized[..50];
            if (string.IsNullOrWhiteSpace(sanitized)) sanitized = "phrase";
            return sanitized;
        }

        // ============================================================
        // Adding your own
        // ============================================================

        /// <summary>The categories a phrase of your own can go to: every mod pool and the voice lines, in the rail's
        /// order. Barks answer to the app, so nothing can be added there.</summary>
        private static IEnumerable<string> AuthorableCategories() =>
            Groups.SelectMany(g => g.Categories.Select(c => c.Key)).Append(VoiceLineCategory);

        private void PickWhen(string category)
        {
            _syncing = true;
            CmbWhen.SelectedItem = CmbWhen.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, category));
            _syncing = false;
        }

        /// <summary>The Add button, from anywhere: Your own opens with the cursor in its line. From a category that can
        /// take a phrase, that category is already chosen.</summary>
        private void StartAdding()
        {
            if (AuthorableCategories().Contains(_open.Key) && !Searching)
            {
                PickWhen(_open.Key);
                _whenTouched = true;
            }
            if (_open != _own || Searching) Open(OwnKey);
            TxtNewPhrase.Focus();
        }

        internal void SetNewSound(string? path)
        {
            _newSound = path;
            BtnNewSoundClear.IsVisible = path != null;
            TxtNewSound.Text = path is null ? Loc.Get("phr_sound_add") : Path.GetFileName(path);
            ToolTip.SetTip(BtnNewSound, path is null ? null : Loc.Get("phr_sound_change"));
            if (!_whenTouched) PickWhen(path is null ? ChatterCategory : VoiceLineCategory);
        }

        private void AddOwn()
        {
            var text = TxtNewPhrase.Text?.Trim();
            if (string.IsNullOrEmpty(text)) { TxtNewPhrase.Focus(); return; }

            string? sound = null;
            if (_newSound != null && (sound = CopyAudioToFolder(_newSound, text)) is null)
            {
                Notice(Loc.Get("phr_sound_failed"));   // the line stays as typed, to try again
                return;
            }

            var custom = new CustomCompanionPhrase
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Text = text,
                Category = (CmbWhen.SelectedItem as ComboBoxItem)?.Tag as string ?? ChatterCategory,
                Enabled = true,
                AudioFileName = sound,
            };
            CoreSettings.Current.CustomCompanionPhrases.Add(custom);
            CoreSettings.Save();

            var phrase = new CompanionPhrase
            {
                Id = custom.Id, Text = custom.Text, Category = custom.Category, IsBuiltIn = false, IsEnabled = true, AudioFileName = sound,
            };
            phrase.PropertyChanged += Phrase_PropertyChanged;
            _rows.Add(new PhraseRow(phrase));
            TxtNewPhrase.Text = "";
            _whenTouched = false;
            SetNewSound(null);
            BuildShelves(OwnKey);
            TxtNewPhrase.Focus();
        }

        // ============================================================
        // Sample data
        // ============================================================

        /// <summary>
        /// Stands in for the real phrases in a headless <c>--render-view</c>: every state a row can take. HasAudio is
        /// computed from File.Exists, so the rows with a sound point at a file that is always there: this assembly.
        /// </summary>
        private static List<CompanionPhrase> SamplePhrases()
        {
            var audioFolder = AppContext.BaseDirectory;
            var audioFile = Path.GetFileName(typeof(CompanionPhraseEditorDialog).Assembly.Location);

            return new List<CompanionPhrase>
            {
                new() { Id = "Greeting:0", Text = "Hi there, welcome back~", Category = "Greeting", IsBuiltIn = true },
                new() { Id = "Greeting:1", Text = "Someone missed me, didn't they?", Category = "Greeting", IsBuiltIn = true },
                new() { Id = "Greeting:2", Text = "A disabled greeting nobody hears", Category = "Greeting", IsBuiltIn = true, IsEnabled = false },
                new() { Id = "VoiceLine:0", Text = "good_girl", Category = "VoiceLine", IsBuiltIn = true,
                        AudioFolder = audioFolder, AudioFileName = audioFile },
                new() { Id = "a1b2c3d4", Text = "My own custom phrase, with audio", Category = "VoiceLine", IsBuiltIn = false,
                        AudioFolder = audioFolder, AudioFileName = audioFile },
                new() { Id = "Bark:Startup:0", Text = "Oh! You're up early.", Category = BarkCategory, IsBuiltIn = true,
                        IsBark = true, GroupLabel = "Bark · AppOpened" },
            };
        }
    }
}
