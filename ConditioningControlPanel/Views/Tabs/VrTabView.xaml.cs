using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel.Views.Tabs
{
    /// <summary>
    /// The VR page's painting and clicks, the simple page (owner 2026-12-10, BRIEF-SIMPLE): the code box until a headset
    /// is paired, then one status line with Unpair, one dropdown of every catalogue video with VR with Play and Watch, and
    /// the playing card. It decides nothing about access: Play and Watch go through <see cref="SendRequested"/> to
    /// MainWindow, which asks App.Vr, which asks the server. The page only greys its buttons below Prime and during
    /// Lockdown, so a locked click never pretends. Buildable without a MainWindow or App services, so the render test can
    /// paint it.
    /// </summary>
    public partial class VrTabView : UserControl
    {
        /// <summary>Play or Watch on the chosen video: queue this for the headset.</summary>
        public event Action<VrIntent>? SendRequested;
        /// <summary>The Pair button (or Enter in the code box), with the code as typed.</summary>
        public event Action<string>? PairRequested;
        /// <summary>The Unpair button: this account's headset is signed out.</summary>
        public event Action? UnpairRequested;
        /// <summary>The Prime card's button.</summary>
        public event Action? PrimeRequested;
        /// <summary>The playing card's Stop.</summary>
        public event Action? StopRequested;

        /// <summary>The playing card's picture for Drift: the Hypnodrome still the header shows.</summary>
        public const string DriftPicture = "pack://application:,,,/Resources/features/vr.png";

        private bool _open = true;
        private bool _lockdown;
        private readonly List<VrIndexEntry> _videos = new();

        private static readonly Brush DotOff = Frozen(Color.FromRgb(0x6E, 0x6A, 0x80));
        private static readonly Brush DotReady = Frozen(Color.FromRgb(0x5F, 0xE3, 0x9A));
        private static readonly Brush DotProblem = Frozen(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly Brush DotWait = Frozen(Color.FromRgb(0xFF, 0x69, 0xB4));
        private static readonly Brush ResultOk = Frozen(Color.FromRgb(0x9A, 0xF5, 0xC8));
        private static readonly Brush ResultBad = Frozen(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly Brush NoPicture = Frozen(Color.FromRgb(0x1A, 0x1A, 0x2E));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public VrTabView()
        {
            InitializeComponent();
            PaintVideos();
        }

        // ---- painting ----

        /// <summary>Prime opens the page; Lockdown closes the sends. Both keep everything visible.</summary>
        public void Paint(bool prime, bool lockdown)
        {
            _open = prime;
            _lockdown = lockdown;
            PrimeCard.Visibility = prime ? Visibility.Collapsed : Visibility.Visible;
            BtnPairGo.IsEnabled = prime;
            SyncPickButtons();
        }

        /// <summary>The status card. Not paired: the code box. Paired: one line (<paramref name="line"/>) and Unpair, its
        /// dot green when the headset page is open, grey when the headset is off, amber for a <paramref name="problem"/>
        /// (Lockdown, no home network); the video dropdown shows under it. The status card steps aside while the playing
        /// card speaks for the headset and nothing is wrong.</summary>
        public void ShowStatus(bool paired, string line, bool headsetOn, bool problem)
        {
            PairBox.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
            // A problem (Lockdown) is said even before pairing; the ready lines only once a headset is paired.
            StatusRow.Visibility = paired || problem ? Visibility.Visible : Visibility.Collapsed;
            BtnUnpair.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
            PickerCard.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
            TxtHeadset.Text = line;
            HeadsetDot.Fill = problem ? DotProblem : headsetOn ? DotReady : DotOff;
            _statusProblem = problem;
            SyncStatusCard();
        }

        private bool _statusProblem;

        private void SyncStatusCard()
        {
            var quiet = PlayingCard.Visibility == Visibility.Visible && PairBox.Visibility != Visibility.Visible
                        && !_statusProblem && TxtResult.Visibility != Visibility.Visible;
            StatusCard.Visibility = quiet ? Visibility.Collapsed : Visibility.Visible;
        }

        public bool PairBoxShown => PairBox.Visibility == Visibility.Visible && StatusCard.Visibility == Visibility.Visible;

        public bool PickerShown => PickerCard.Visibility == Visibility.Visible;

        public void ShowResult(string text, bool ok)
        {
            TxtResult.Text = text;
            TxtResult.Foreground = ok ? ResultOk : ResultBad;
            TxtResult.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            SyncStatusCard();
        }

        public void ClearCode() => TxtCode.Text = "";

        // ---- the playing card ----

        /// <summary>Paints the playing card: the picture (a catalogue thumbnail, or the Drift still), the title, the one
        /// line of state, Stop. Null hides it, unless the video's page still shows (the page is never hidden).</summary>
        public void ShowPlaying(string? title, string? line, string? picture, bool playing)
        {
            if (title == null)
            {
                if (!VideoPageShown) PlayingCard.Visibility = Visibility.Collapsed;
                SyncStatusCard();
                return;
            }
            TxtPlayingTitle.Text = title;
            TxtPlayingLine.Text = line ?? "";
            PlayingDot.Fill = playing ? DotReady : DotWait;
            PlayingThumb.Background = Picture(picture, 320) ?? NoPicture;
            PlayingCard.Visibility = Visibility.Visible;
            SyncStatusCard();
        }

        public bool PlayingShown => PlayingCard.Visibility == Visibility.Visible;

        public string PlayingTitle => TxtPlayingTitle.Text;

        public string PlayingLine => TxtPlayingLine.Text;

        /// <summary>The video's HypnoTube page in the playing card (MainWindow's VrVideoPageView, or a stand-in in a
        /// test). The card shows with it, so the page is never out of sight on this page.</summary>
        public void ShowVideoPage(UIElement page)
        {
            if (!ReferenceEquals(VideoPageHost.Child, page)) VideoPageHost.Child = page;
            VideoPageCard.Visibility = Visibility.Visible;
            PlayingCard.Visibility = Visibility.Visible;
            SyncStatusCard();
        }

        public void HideVideoPage()
        {
            VideoPageHost.Child = null;
            VideoPageCard.Visibility = Visibility.Collapsed;
        }

        public bool VideoPageShown => VideoPageCard.Visibility == Visibility.Visible && VideoPageHost.Child != null;

        public void BringPlayingIntoView()
        {
            if (PlayingCard.Visibility == Visibility.Visible) PlayingCard.BringIntoView();
        }

        // ---- the video dropdown ----

        private string? _markKey;
        private string? _markLabelKey;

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
            Label(BtnPlay, "vr_btn_play", entry == null ? null : VrService.PlayIntentFor(entry));
            Label(BtnWatch, "vr_btn_watch", entry == null ? null : VrService.WatchIntentFor(entry));
        }

        private void Label(Button b, string key, VrIntent? pick)
        {
            var label = key;
            if (pick != null && _markKey != null && _markLabelKey != null && VrSendTracker.KeyOf(pick) == _markKey)
                label = _markLabelKey;
            // A live binding, never a plain string: a language switch repaints the label (house rule).
            b.SetBinding(ContentControl.ContentProperty,
                new System.Windows.Data.Binding($"[{label}]") { Source = LocalizationManager.Instance });
        }

        /// <summary>The catalogue videos that have VR, in the order given. The chosen video stays chosen when it is
        /// still in the list (titles and pictures arrive after the first paint).</summary>
        public void ShowVideos(IEnumerable<VrIndexEntry> videos)
        {
            _videos.Clear();
            _videos.AddRange(videos);
            PaintVideos();
        }

        /// <summary>One dropdown item: the video, its title as the page names it, and its thumbnail (built once, shared by
        /// the list row and the closed box).</summary>
        public sealed class VideoChoice
        {
            public VideoChoice(VrIndexEntry entry)
            {
                Entry = entry;
                Title = TitleOf(entry);
                Picture = VrTabView.Picture(entry.Thumbnail, 192) ?? NoPicture;
            }

            public VrIndexEntry Entry { get; }
            public string Title { get; }
            public Brush Picture { get; }
            public override string ToString() => Title;
        }

        /// <summary>The video the dropdown shows, or null with none loaded.</summary>
        public VrIndexEntry? SelectedVideo => (VideoPick.SelectedItem as VideoChoice)?.Entry;

        /// <summary>Chooses the video <paramref name="ht"/> in the dropdown (false when it is not listed).</summary>
        public bool SelectVideo(string ht)
        {
            foreach (var item in VideoPick.Items)
                if (item is VideoChoice c && c.Entry.Ht == ht)
                {
                    VideoPick.SelectedItem = item;
                    return true;
                }
            return false;
        }

        private void PaintVideos()
        {
            var keep = SelectedVideo?.Ht;
            VideoPick.Items.Clear();
            foreach (var v in _videos) VideoPick.Items.Add(new VideoChoice(v));
            if (keep == null || !SelectVideo(keep)) VideoPick.SelectedIndex = VideoPick.Items.Count > 0 ? 0 : -1;
            TxtNoVideos.Visibility = _videos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PickerRow.Visibility = _videos.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowChosen();
        }

        /// <summary>The video's title as the page names it: the catalogue's, or its HypnoTube number.</summary>
        public static string TitleOf(VrIndexEntry v) => string.IsNullOrWhiteSpace(v.Title) ? "HypnoTube " + v.Ht : v.Title!;

        private void VideoPick_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowChosen();

        /// <summary>The chosen video's picture shows larger beside the dropdown, and Play and Watch follow what it has.</summary>
        private void ShowChosen()
        {
            var v = SelectedVideo;
            PickThumb.Background = v == null ? NoPicture : Picture(v.Thumbnail, 384) ?? NoPicture;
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

        /// <summary>A catalogue thumbnail (https or a local file) or the app's own pack picture, or null.</summary>
        private static Brush? Picture(string? source, int decodeWidth)
        {
            if (string.IsNullOrWhiteSpace(source) || !Uri.TryCreate(source, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsFile && uri.Scheme != "pack") return null;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = uri;
                img.DecodePixelWidth = decodeWidth;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                return new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            }
            catch { return null; }
        }

        // ---- clicks ----

        private void BtnPairGo_Click(object sender, RoutedEventArgs e) => PairRequested?.Invoke(TxtCode.Text ?? "");

        private void TxtCode_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (BtnPairGo.IsEnabled) PairRequested?.Invoke(TxtCode.Text ?? "");
        }

        private void BtnUnpair_Click(object sender, RoutedEventArgs e) => UnpairRequested?.Invoke();

        /// <summary>Play: the chosen video's level at medium.</summary>
        private void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedVideo is { } v && VrService.PlayIntentFor(v) is { } intent) SendRequested?.Invoke(intent);
        }

        /// <summary>Watch: the chosen video's session, with the Deeper show when it has one.</summary>
        private void BtnWatch_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedVideo is { } v && VrService.WatchIntentFor(v) is { } intent) SendRequested?.Invoke(intent);
        }

        private void BtnPrime_Click(object sender, RoutedEventArgs e) => PrimeRequested?.Invoke();

        private void BtnStop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke();
    }
}
