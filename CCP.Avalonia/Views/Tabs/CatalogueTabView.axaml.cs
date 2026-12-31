using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

/// <summary>
/// Library &gt; Catalogue. It asks <see cref="CatalogueBrowse"/> for a page at a time and shows cards; adding, opening and
/// the lock rules are the shell's (MainShellWindow.Catalogue.cs), so they are the ones a dropped file meets.
/// </summary>
public partial class CatalogueTabView : UserControl
{
    internal enum Face { Loading, Cards, Empty, Offline, TestProfile, NotYet, Busy, Fault }

    private static readonly TimeSpan Typing = TimeSpan.FromMilliseconds(350), Stale = TimeSpan.FromMinutes(15);
    private readonly DispatcherTimer _typing;
    private readonly List<CatalogueCard> _cards = new();
    private readonly Dictionary<CatalogueKind, string> _sorts = new();
    private IReadOnlyList<string> _topTags = Array.Empty<string>();
    private CancellationTokenSource _pictures = new();
    private CatalogueListPage? _last;
    private DateTime _askedAt;
    private string? _tag, _moreProblem;
    private bool _busy, _filling;
    private int _question;

    internal CatalogueKind Kind { get; private set; } = CatalogueKind.Enhancements;
    internal Face State { get; private set; } = Face.Loading;
    internal IReadOnlyList<CatalogueCard> Cards => _cards;
    internal string? ChosenTag => _tag;
    /// <summary>The question under way, for tests to await.</summary>
    internal Task Asking { get; private set; } = Task.CompletedTask;

    private static CatalogueBrowse Browse => App.CatalogueBrowse;
    private MainShellWindow? Owner => TopLevel.GetTopLevel(this) as MainShellWindow;
    private IEnumerable<(FeatureButton Button, CatalogueKind Kind)> KindButtons =>
        [(KindEnhancements, CatalogueKind.Enhancements), (KindPresets, CatalogueKind.Presets), (KindSessions, CatalogueKind.Sessions), (KindMods, CatalogueKind.Mods)];

    public CatalogueTabView()
    {
        InitializeComponent();
        _typing = new DispatcherTimer { Interval = Typing };
        _typing.Tick += (_, _) => Ask();
        foreach (var (button, kind) in KindButtons) button.Click += (_, _) => Choose(kind);
        TxtSearch.PropertyChanged += (_, e) =>   // TextChanged comes later, after SetSearch has let go of _filling
        {
            if (e.Property != TextBox.TextProperty) return;
            BtnClearSearch.IsVisible = !string.IsNullOrEmpty(TxtSearch.Text);
            if (_filling) return;
            _typing.Stop();
            _typing.Start();
        };
        TxtSearch.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Ask(); } };
        BtnClearSearch.Click += (_, _) => { SetSearch(""); Ask(); TxtSearch.Focus(); };
        CmbSort.SelectionChanged += (_, _) =>
        {
            if (_filling || CmbSort.SelectedIndex < 0) return;
            _sorts[Kind] = CatalogueBrowse.Sorts(Kind)[CmbSort.SelectedIndex];
            Ask();
        };
        BtnMore.Click += (_, _) => More();
        BtnNotice.Click += (_, _) => Ask();
        BtnStateMain.Click += (_, _) =>
        {
            if (State == Face.Empty) { ClearFilters(); Ask(); }
            else if (State == Face.NotYet) Website();
            else Ask();
        };
        BtnStateSecond.Click += (_, _) => Website();
        PageScroll.ScrollChanged += (_, _) => { MoreIfNear(); KeepNearPictures(); };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.F || e.KeyModifiers != KeyModifiers.Control) return;
            e.Handled = true;
            PageScroll.Offset = default;
            TxtSearch.Focus();
            TxtSearch.SelectAll();
        };
        PaintKinds();
        FillSorts();
        Show(Face.Loading);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LocalizationManager.Instance.LanguageChanged += OnLanguage;
        Relabel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LocalizationManager.Instance.LanguageChanged -= OnLanguage;
        _typing.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguage(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Relabel);

    private void Relabel()
    {
        FillSorts();
        foreach (var card in _cards) card.Relabel();
        Show(State);
    }

    // ---- what is asked ------------------------------------------------------------------------------

    /// <summary>The shell shows the page: ask when there is nothing yet, when the last answer was a fault and when it is old.</summary>
    internal void OnTabShown()
    {
        bool settled = State is Face.Cards or Face.Empty;
        if ((!settled && !_busy) || (settled && DateTime.UtcNow - _askedAt > Stale)) Ask();
        else RefreshAdded();
    }

    /// <summary>One of the four kinds. The same one again asks once more only when its last answer was a fault.</summary>
    internal void Choose(CatalogueKind kind)
    {
        bool other = kind != Kind;
        Kind = kind;
        PaintKinds();
        if (!other)
        {
            if (!_busy && State is not (Face.Cards or Face.Empty)) Ask();
            return;
        }
        _topTags = Array.Empty<string>();
        ClearFilters();
        FillSorts();
        Clear();
        Show(Face.Loading);
        Ask();
    }

    private void ClearFilters()
    {
        _tag = null;
        SetSearch("");
        FillTags();
    }

    private void SetSearch(string text)
    {
        _filling = true;
        TxtSearch.Text = text;
        _filling = false;
    }

    internal void Ask()
    {
        _typing.Stop();
        Asking = AskAsync(1);
    }

    private void More()
    {
        if (_busy || _last is not { HasMore: true }) return;
        Asking = AskAsync(_last.Page + 1);
    }

    /// <summary>The next page comes by itself near the end, but never again after a fault: then it waits for a press.</summary>
    private void MoreIfNear()
    {
        if (_moreProblem != null || NoticeBox.IsVisible || State != Face.Cards || PageScroll.Viewport.Height <= 0) return;
        if (PageScroll.Extent.Height - PageScroll.Offset.Y - PageScroll.Viewport.Height < 500) More();
    }

    /// <summary>A long wall does not pile its pictures up: one three screens away is let go, and asked for again on the way back.</summary>
    internal void KeepNearPictures()
    {
        double screen = PageScroll.Viewport.Height;
        if (screen <= 0 || State != Face.Cards) return;
        foreach (var card in _cards)
        {
            if (card.Bounds.Height <= 0 || card.TranslatePoint(default, PageScroll) is not { } at) continue;
            if (at.Y > -3 * screen - card.Bounds.Height && at.Y < 4 * screen) _ = card.LoadPictureAsync(Browse, _pictures.Token);
            else card.Drop();
        }
    }

    private async Task AskAsync(int page)
    {
        int mine = ++_question;
        _busy = true;
        _askedAt = DateTime.UtcNow;
        _moreProblem = null;
        NoticeBox.IsVisible = false;
        if (page > 1) PaintMore();
        else if (_cards.Count > 0) { Wall.Opacity = .45; PaintMore(); }   // the old cards stay, dimmed, until the answer is here
        else Show(Face.Loading);

        BrowseResult? answer;
        try { answer = await Browse.LatestAsync(new CatalogueQuery(Kind, TxtSearch.Text, _tag, _sorts.GetValueOrDefault(Kind), page)); }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Catalogue] The list could not be asked for");
            answer = new BrowseResult.Offline();
        }
        if (answer == null || mine != _question) return;   // a newer question is under way and paints
        _busy = false;
        Wall.Opacity = 1;

        if (answer is not BrowseResult.Page { List: var list })
        {
            bool full = answer is BrowseResult.Busy;
            if (page > 1) { _moreProblem = full ? "catpage_busy_title" : "catpage_offline_title"; PaintMore(); return; }
            if (full && _cards.Count > 0) { NoticeBox.IsVisible = true; PaintMore(); return; }   // what is on the wall stays
            Clear();
            Show(answer switch
            {
                BrowseResult.TestProfile => Face.TestProfile,
                BrowseResult.NotThereYet => Face.NotYet,
                BrowseResult.Busy => Face.Busy,
                BrowseResult.ServerFault => Face.Fault,
                _ => Face.Offline,
            });
            return;
        }

        if (page == 1) { Clear(); PageScroll.Offset = default; }
        _last = list;
        if (page == 1 && (_topTags.Count == 0 || (_tag == null && string.IsNullOrWhiteSpace(TxtSearch.Text)))) { _topTags = list.TopTags; FillTags(); }
        var known = _cards.Select(c => c.Item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var item in list.Items.Where(i => known.Add(i.Id)))
        {
            var card = new CatalogueCard(item, Pressed);
            _cards.Add(card);
            Wall.Children.Add(card);
            _ = card.LoadPictureAsync(Browse, _pictures.Token);
        }
        RefreshAdded();
        Show(_cards.Count > 0 ? Face.Cards : Face.Empty);
    }

    private void Clear()
    {
        _pictures.Cancel();
        _pictures = new CancellationTokenSource();
        Wall.Children.Clear();
        foreach (var card in _cards) card.Drop();
        _cards.Clear();
        _last = null;
        Wall.Opacity = 1;
    }

    // ---- what is shown ------------------------------------------------------------------------------

    private void PaintKinds()
    {
        foreach (var (button, kind) in KindButtons) button.IsChecked = kind == Kind;
    }

    private void FillSorts()
    {
        _filling = true;
        var sorts = CatalogueBrowse.Sorts(Kind);
        CmbSort.ItemsSource = sorts.Select(s => Loc.Get(s switch
        {
            "views" => "catpage_sort_views",
            "downloads" => "catpage_sort_downloads",
            "shortest" => "rack_sort_shortest",
            "longest" => "catpage_sort_longest",
            _ => "catpage_sort_newest",
        })).ToArray();
        CmbSort.SelectedIndex = _sorts.TryGetValue(Kind, out var chosen) ? Math.Max(0, sorts.ToList().IndexOf(chosen)) : 0;
        _filling = false;
    }

    private void FillTags()
    {
        TagRow.Children.Clear();
        PaintTags();
        if (_topTags.Count == 0) return;
        foreach (var tag in _topTags.Take(12).Prepend(null))
        {
            var word = tag ?? Loc.Get("filter_all");
            var chip = new ToggleButton
            {
                Theme = (ControlTheme)Resources["CatTag"]!,
                Tag = tag,
                IsChecked = _tag == tag,
                Content = new TextBlock { Text = word, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            AutomationProperties.SetName(chip, word);
            chip.Click += (_, _) =>
            {
                bool changed = _tag != tag;
                _tag = tag;
                foreach (var other in TagRow.Children.OfType<ToggleButton>()) other.IsChecked = (other.Tag as string) == _tag;
                if (changed) Ask();
            };
            TagRow.Children.Add(chip);
        }
    }

    /// <summary>No tags while there is no list they could narrow.</summary>
    private void PaintTags() => TagRow.IsVisible = _topTags.Count > 0 && State is (Face.Loading or Face.Cards or Face.Empty);

    private void Show(Face face)
    {
        State = face;
        if (TagRow.Children.OfType<ToggleButton>().FirstOrDefault() is { Content: TextBlock all } first)
        {
            all.Text = Loc.Get("filter_all");
            AutomationProperties.SetName(first, all.Text);
        }
        PaintTags();
        Put(TxtKindNote, Kind == CatalogueKind.Mods && face == Face.Cards ? "catpage_mod_note" : null);
        Wall.IsVisible = face == Face.Cards;
        StateBox.IsVisible = face != Face.Cards;
        TxtNotice.Text = Loc.Get("catpage_busy_title") + ". " + Loc.Get("catpage_busy_line");
        PutButton(BtnNotice, "btn_try_again");
        PaintMore();
        if (face == Face.Cards) return;

        bool filtered = _tag != null || !string.IsNullOrWhiteSpace(TxtSearch.Text);
        (string Title, string? Line, string? Main, string? Second) = face switch
        {
            Face.Loading => ("label_loading_2", null, null, null),
            Face.Empty when filtered => ("catpage_none_title", "catpage_none_line", "catpage_none_btn", null),
            Face.Empty => ("catpage_empty_title", null, null, "catpage_website"),
            Face.TestProfile => ("catpage_test_title", "catpage_test_line", null, null),
            Face.NotYet => ("catpage_soon_title", "catpage_soon_line", "catpage_website", null),
            Face.Busy => ("catpage_busy_title", "catpage_busy_line", "btn_try_again", "catpage_website"),
            Face.Fault => ("catpage_fault_title", "catpage_fault_line", "btn_try_again", "catpage_website"),
            _ => ("catpage_offline_title", (string?)"catpage_offline_line", (string?)"btn_try_again", (string?)"catpage_website"),
        };
        Put(TxtStateTitle, Title);
        Put(TxtStateLine, Line);
        PutButton(BtnStateMain, Main);
        PutButton(BtnStateSecond, Second);
        StateSign.Content = new FeatureSign(FeatureScenes.For("cat." + CatalogueBrowse.KeyOf(Kind)).Sign) { Lit = face is Face.Loading or Face.Empty };
    }

    private static void Put(TextBlock block, string? key)
    {
        block.IsVisible = key != null;
        block.Text = key == null ? "" : Loc.Get(key);
    }

    private static void PutButton(Button button, string? key)
    {
        button.IsVisible = key != null;
        button.Content = key == null ? null : new TextBlock { Text = Loc.Get(key) };
        if (key != null) AutomationProperties.SetName(button, Loc.Get(key));
    }

    private void PaintMore()
    {
        bool more = State == Face.Cards && _last?.HasMore == true;
        MoreBox.IsVisible = more;
        if (!more) return;
        Put(TxtMoreProblem, _moreProblem);
        PutButton(BtnMore, _busy ? "label_loading_2" : _moreProblem != null ? "btn_try_again" : "catpage_more");
        BtnMore.IsEnabled = !_busy;
    }

    // ---- the one button -----------------------------------------------------------------------------

    private void RefreshAdded()
    {
        if (Owner is not { } shell) return;
        foreach (var card in _cards.Where(c => !c.Item.External && c.State != CatalogueCard.Look.Working))
        {
            bool added = shell.CataloguePlaceOf(card.Item) != null;
            if (added != (card.State == CatalogueCard.Look.Added)) card.Show(added ? CatalogueCard.Look.Added : CatalogueCard.Look.Offer);
        }
    }

    /// <summary>The press under way, for tests to await.</summary>
    internal Task Pressing { get; private set; } = Task.CompletedTask;

    private void Pressed(CatalogueCard card) => Pressing = PressAsync(card);

    private async Task PressAsync(CatalogueCard card)
    {
        if (Owner is not { } shell || card.State == CatalogueCard.Look.Working) return;
        try
        {
            if (card.Item.External)
            {
                card.Show(CatalogueCard.Look.Offer, await shell.OpenCatalogueLinkAsync(card.Item.DownloadUrl) ?? "catpage_mod_opened");
                return;
            }
            if (card.State == CatalogueCard.Look.Added)
            {
                if (!shell.OpenAddedCatalogueItem(card.Item)) card.Show(CatalogueCard.Look.Offer);   // deleted since: it can be added again
                return;
            }
            card.Show(CatalogueCard.Look.Working);
            var problem = await shell.AddCatalogueItemAsync(card.Item);
            card.Show(problem switch
            {
                null => CatalogueCard.Look.Added,
                MainShellWindow.CatalogueGone => CatalogueCard.Look.Gone,
                _ => CatalogueCard.Look.Offer,
            }, problem);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[Catalogue] {Kind} {Id} could not be added or opened", card.Item.Kind, card.Item.Id);
            card.Show(CatalogueCard.Look.Offer, "catpage_failed_file");
        }
    }

    private void Website() => Pressing = WebsiteAsync();

    private async Task WebsiteAsync()
    {
        try
        {
            if (Owner is { } shell && await shell.OpenCatalogueLinkAsync(Browse.WebsiteUrl(Kind)) is { } problem) Put(TxtStateLine, problem);
        }
        catch (Exception ex) { Log.Warning(ex, "[Catalogue] The website could not be opened"); }
    }
}
