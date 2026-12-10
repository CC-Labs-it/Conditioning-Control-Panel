using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// WPF Views/Tabs/VrTabView.xaml.cs (feat/vr-bridge-hook b377ba3db7): the VR page's painting and clicks. It decides
    /// nothing about access: Play and Watch go through <see cref="SendRequested"/> to the shell, which asks App.Vr, which
    /// asks the server. The page only greys its buttons below Prime and during Lockdown, so a locked click never
    /// pretends. Buildable without a shell or App services, so the render test can paint it. Shown and Hidden follow the
    /// page's own visibility (the shell has no per-tab hide hook).
    /// </summary>
    public partial class VrTabView : UserControl
    {
        public event Action<VrIntent>? SendRequested;
        public event Action<string>? PairRequested;
        public event Action? UnpairRequested;
        public event Action? PrimeRequested;
        public event Action? StopRequested;
        /// <summary>The page became visible (true) or hidden (false).</summary>
        public event Action<bool>? ShownChanged;

        /// <summary>The playing card's picture for Drift: the Hypnodrome still the header shows.</summary>
        public const string DriftPicture = "avares://CCP.Avalonia/Resources/features/vr.png";

        private bool _open = true;
        private bool _lockdown;
        private bool _statusProblem;
        private readonly List<VrIndexEntry> _videos = new();
        private string? _markKey;
        private string? _markLabelKey;

        // Immutable: a mutable static brush first touched off the UI thread stops every window drawing (AGENTS.md).
        private static readonly IBrush DotOff = new ImmutableSolidColorBrush(Color.FromRgb(0x6E, 0x6A, 0x80));
        private static readonly IBrush DotReady = new ImmutableSolidColorBrush(Color.FromRgb(0x5F, 0xE3, 0x9A));
        private static readonly IBrush DotProblem = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly IBrush DotWait = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4));
        private static readonly IBrush ResultOk = new ImmutableSolidColorBrush(Color.FromRgb(0x9A, 0xF5, 0xC8));
        private static readonly IBrush ResultBad = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x47));

        public VrTabView()
        {
            InitializeComponent();
            PaintVideos();
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) ShownChanged?.Invoke(IsVisible);
            };
        }

        // ---- painting ----

        /// <summary>Prime opens the page; Lockdown closes the sends. Both keep everything visible.</summary>
        public void Paint(bool prime, bool lockdown)
        {
            _open = prime;
            _lockdown = lockdown;
            PrimeCard.IsVisible = !prime;
            BtnPairGo.IsEnabled = prime;
            SyncPickButtons();
        }

        /// <summary>The status card. Not paired: the code box. Paired: one line and Unpair, its dot green when the headset
        /// page is open, grey when it is off, amber for a problem (Lockdown, no home network); the video dropdown shows
        /// under it. The status card steps aside while the playing card speaks for the headset and nothing is wrong.</summary>
        public void ShowStatus(bool paired, string line, bool headsetOn, bool problem)
        {
            PairBox.IsVisible = !paired;
            StatusRow.IsVisible = paired || problem;
            BtnUnpair.IsVisible = paired;
            PickerCard.IsVisible = paired;
            TxtHeadset.Text = line;
            HeadsetDot.Fill = problem ? DotProblem : headsetOn ? DotReady : DotOff;
            _statusProblem = problem;
            SyncStatusCard();
        }

        private void SyncStatusCard()
        {
            var quiet = PlayingCard.IsVisible && !PairBox.IsVisible && !_statusProblem && !TxtResult.IsVisible;
            StatusCard.IsVisible = !quiet;
        }

        public bool PairBoxShown => PairBox.IsVisible && StatusCard.IsVisible;
        public bool PickerShown => PickerCard.IsVisible;

        public void ShowResult(string text, bool ok)
        {
            TxtResult.Text = text;
            TxtResult.Foreground = ok ? ResultOk : ResultBad;
            TxtResult.IsVisible = !string.IsNullOrEmpty(text);
            SyncStatusCard();
        }

        public void ClearCode() => TxtCode.Text = "";

        // ---- the playing card ----

        /// <summary>Paints the playing card: the picture, the title, the one line of state, Stop. Null hides it, unless the
        /// video's page still shows (the page is never hidden).</summary>
        public void ShowPlaying(string? title, string? line, string? picture, bool playing)
        {
            if (title == null)
            {
                if (!VideoPageShown) PlayingCard.IsVisible = false;
                SyncStatusCard();
                return;
            }
            TxtPlayingTitle.Text = title;
            TxtPlayingLine.Text = line ?? "";
            PlayingDot.Fill = playing ? DotReady : DotWait;
            VrPictures.Paint(PlayingThumb, picture, 320);
            PlayingCard.IsVisible = true;
            SyncStatusCard();
        }

        public bool PlayingShown => PlayingCard.IsVisible;
        public string PlayingTitle => TxtPlayingTitle.Text ?? "";
        public string PlayingLine => TxtPlayingLine.Text ?? "";

        /// <summary>The video's HypnoTube page under the playing card (the shell's VrVideoPageView, or a stand-in in a test).
        /// The card shows with it, so the page is never out of sight on this page.</summary>
        public void ShowVideoPage(Control page)
        {
            if (!ReferenceEquals(VideoPageHost.Child, page)) VideoPageHost.Child = page;
            VideoPageCard.IsVisible = true;
            PlayingCard.IsVisible = true;
            SyncStatusCard();
        }

        public void HideVideoPage()
        {
            VideoPageHost.Child = null;
            VideoPageCard.IsVisible = false;
        }

        public bool VideoPageShown => VideoPageCard.IsVisible && VideoPageHost.Child != null;

        public void BringPlayingIntoView()
        {
            if (PlayingCard.IsVisible) PlayingCard.BringIntoView();
        }

        // ---- the video dropdown ----

        /// <summary>Play or Watch reads <paramref name="labelKey"/> ("Sending", "Sent") while the chosen video's pick
        /// <paramref name="key"/> is on its way; null puts both labels back.</summary>
        public void MarkPick(string? key, string? labelKey)
        {
            _markKey = key;
            _markLabelKey = labelKey;
            ApplyMarks();
        }

        private void ApplyMarks()
        {
            var entry = SelectedVideo;
            Label(TxtBtnPlay, "vr_btn_play", entry == null ? null : VrService.PlayIntentFor(entry));
            Label(TxtBtnWatch, "vr_btn_watch", entry == null ? null : VrService.WatchIntentFor(entry));
        }

        private void Label(TextBlock text, string key, VrIntent? pick)
        {
            var label = key;
            if (pick != null && _markKey != null && _markLabelKey != null && VrSendTracker.KeyOf(pick) == _markKey)
                label = _markLabelKey;
            if (Equals(text.Tag, label)) return;
            text.Tag = label;
            // A live binding, never a plain string: a language switch repaints the label (house rule).
            text.Bind(TextBlock.TextProperty, new Binding($"[{label}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        }

        /// <summary>The catalogue videos that have VR, in the order given. The chosen video stays chosen when it is still
        /// in the list (titles and pictures arrive after the first paint).</summary>
        public void ShowVideos(IEnumerable<VrIndexEntry> videos)
        {
            _videos.Clear();
            _videos.AddRange(videos);
            PaintVideos();
        }

        public VrIndexEntry? SelectedVideo => (VideoPick.SelectedItem as VrVideoChoice)?.Entry;

        public int VideoCount => _videos.Count;

        /// <summary>Chooses the video <paramref name="ht"/> in the dropdown (false when it is not listed).</summary>
        public bool SelectVideo(string ht)
        {
            foreach (var item in VideoPick.Items)
                if (item is VrVideoChoice c && c.Entry.Ht == ht)
                {
                    VideoPick.SelectedItem = item;
                    return true;
                }
            return false;
        }

        private void PaintVideos()
        {
            var keep = SelectedVideo?.Ht;
            var items = new List<VrVideoChoice>(_videos.Count);
            foreach (var v in _videos) items.Add(new VrVideoChoice(v));
            VideoPick.ItemsSource = items;
            if (keep == null || !SelectVideo(keep)) VideoPick.SelectedIndex = items.Count > 0 ? 0 : -1;
            TxtNoVideos.IsVisible = _videos.Count == 0;
            PickerRow.IsVisible = _videos.Count > 0;
            ShowChosen();
        }

        private void VideoPick_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowChosen();

        /// <summary>The chosen video's picture shows larger beside the dropdown, and Play and Watch follow what it has.</summary>
        private void ShowChosen()
        {
            VrPictures.Paint(PickThumb, SelectedVideo?.Thumbnail, 384);
            ApplyMarks();
            SyncPickButtons();
        }

        private void SyncPickButtons()
        {
            var v = SelectedVideo;
            var can = _open && !_lockdown && v != null;
            BtnPlay.IsEnabled = can && v!.Caps.Play;
            BtnWatch.IsEnabled = can && v!.Caps.Session;
            VideoPick.IsEnabled = _videos.Count > 0;
        }

        // ---- clicks ----

        private void BtnPairGo_Click(object? sender, RoutedEventArgs e) => PairRequested?.Invoke(TxtCode.Text ?? "");

        private void TxtCode_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (BtnPairGo.IsEnabled) PairRequested?.Invoke(TxtCode.Text ?? "");
        }

        /// <summary>WPF CharacterCasing="Upper": the code reads as the headset shows it.</summary>
        private void TxtCode_TextChanged(object? sender, TextChangedEventArgs e)
        {
            var text = TxtCode.Text;
            if (text == null) return;
            var upper = text.ToUpperInvariant();
            if (upper == text) return;
            var caret = TxtCode.CaretIndex;
            TxtCode.Text = upper;
            TxtCode.CaretIndex = Math.Min(caret, upper.Length);
        }

        private void BtnUnpair_Click(object? sender, RoutedEventArgs e) => UnpairRequested?.Invoke();

        /// <summary>Play: the chosen video's level at medium.</summary>
        private void BtnPlay_Click(object? sender, RoutedEventArgs e)
        {
            if (SelectedVideo is { } v && VrService.PlayIntentFor(v) is { } intent) SendRequested?.Invoke(intent);
        }

        /// <summary>Watch: the chosen video's session, with the Deeper show when it has one.</summary>
        private void BtnWatch_Click(object? sender, RoutedEventArgs e)
        {
            if (SelectedVideo is { } v && VrService.WatchIntentFor(v) is { } intent) SendRequested?.Invoke(intent);
        }

        private void BtnPrime_Click(object? sender, RoutedEventArgs e) => PrimeRequested?.Invoke();

        private void BtnStop_Click(object? sender, RoutedEventArgs e) => StopRequested?.Invoke();
    }

    /// <summary>One dropdown item: the video, its title as the page names it, and its thumbnail (fetched once and shared by
    /// the list row and the closed box; the placeholder until it arrives).</summary>
    public sealed class VrVideoChoice : INotifyPropertyChanged
    {
        private IBrush _picture = VrPictures.None;

        public VrVideoChoice(VrIndexEntry entry)
        {
            Entry = entry;
            Title = VrPageRules.TitleOf(entry);
            VrPictures.Load(entry.Thumbnail, 192, brush => Picture = brush);
        }

        public VrIndexEntry Entry { get; }
        public string Title { get; }

        public IBrush Picture
        {
            get => _picture;
            private set
            {
                if (ReferenceEquals(_picture, value)) return;
                _picture = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public override string ToString() => Title;
    }
}
