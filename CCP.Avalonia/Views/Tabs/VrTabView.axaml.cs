// PORTED from WPF Views/Tabs/VrTabView.xaml.cs (7.4.7, lane zvr). Same events, same painting calls, same rules: the code
// box until a headset is paired, then one status line with Unpair, one dropdown of every catalogue video with VR with Play
// and Watch, and the playing card. It decides nothing about access: Play and Watch go through SendRequested to the shell,
// which asks App.Vr, which asks the server. The page only greys its buttons below Prime and during Lockdown, so a locked
// click never pretends. Buildable without a shell or App services, so the render proof can paint it.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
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

        /// <summary>The playing card's picture for Drift: the Hypnodrome still the header shows (a ModArt name).</summary>
        public const string DriftPicture = "features/vr.png";

        private bool _open = true;
        private bool _lockdown;
        private bool _statusProblem;
        private readonly List<VrIndexEntry> _videos = new();

        // Immutable brushes: a static mutable brush first touched off the UI thread breaks every later render (AGENTS.md).
        private static readonly IBrush DotOff = new ImmutableSolidColorBrush(Color.FromRgb(0x6E, 0x6A, 0x80));
        private static readonly IBrush DotReady = new ImmutableSolidColorBrush(Color.FromRgb(0x5F, 0xE3, 0x9A));
        private static readonly IBrush DotProblem = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly IBrush DotWait = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4));
        private static readonly IBrush ResultOk = new ImmutableSolidColorBrush(Color.FromRgb(0x9A, 0xF5, 0xC8));
        private static readonly IBrush ResultBad = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly IBrush NoPicture = new ImmutableSolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x2E));

        public VrTabView()
        {
            InitializeComponent();
            if (ModArt.TryLoad(DriftPicture, 1100) is { } header)
                HeaderStill.Background = new ImageBrush(header) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
            VideoPick.ItemTemplate = new FuncDataTemplate<VideoChoice>((c, _) => c == null ? new TextBlock() : VideoRow(c), supportsRecycling: false);
            VideoPick.SelectionChanged += (_, _) => ShowChosen();
            BtnPairGo.Click += (_, _) => PairRequested?.Invoke(TxtCode.Text ?? "");
            TxtCode.KeyDown += TxtCode_KeyDown;
            // WPF CharacterCasing="Upper": the code shows as the headset shows it.
            TxtCode.TextChanged += (_, _) =>
            {
                var t = TxtCode.Text ?? "";
                var up = t.ToUpperInvariant();
                if (up != t) { var caret = TxtCode.CaretIndex; TxtCode.Text = up; TxtCode.CaretIndex = caret; }
            };
            BtnUnpair.Click += (_, _) => UnpairRequested?.Invoke();
            BtnPlay.Click += (_, _) => { if (SelectedVideo is { } v && VrService.PlayIntentFor(v) is { } intent) SendRequested?.Invoke(intent); };
            BtnWatch.Click += (_, _) => { if (SelectedVideo is { } v && VrService.WatchIntentFor(v) is { } intent) SendRequested?.Invoke(intent); };
            BtnPrime.Click += (_, _) => PrimeRequested?.Invoke();
            BtnStop.Click += (_, _) => StopRequested?.Invoke();
            PaintVideos();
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
        /// page is open, grey when the headset is off, amber for a problem (Lockdown, no home network); the video dropdown
        /// shows under it. The status card steps aside while the playing card speaks for the headset and nothing is wrong.</summary>
        public void ShowStatus(bool paired, string line, bool headsetOn, bool problem)
        {
            PairBox.IsVisible = !paired;
            // A problem (Lockdown) is said even before pairing; the ready lines only once a headset is paired.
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

        public bool PrimeCardShown => PrimeCard.IsVisible;

        public string StatusText => TxtHeadset.Text ?? "";

        public void ShowResult(string text, bool ok)
        {
            TxtResult.Text = text;
            TxtResult.Foreground = ok ? ResultOk : ResultBad;
            TxtResult.IsVisible = !string.IsNullOrEmpty(text);
            SyncStatusCard();
        }

        public string ResultText => TxtResult.IsVisible ? TxtResult.Text ?? "" : "";

        public void ClearCode() => TxtCode.Text = "";

        // ---- the playing card ----

        /// <summary>Paints the playing card: the picture (a catalogue thumbnail, or the Drift still), the title, the one line
        /// of state, Stop. Null hides it, unless the video's page still shows (the page is never hidden).</summary>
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
            SetPicture(PlayingThumb, picture, 320);
            PlayingCard.IsVisible = true;
            SyncStatusCard();
        }

        public bool PlayingShown => PlayingCard.IsVisible;

        public string PlayingTitle => TxtPlayingTitle.Text ?? "";

        public string PlayingLine => TxtPlayingLine.Text ?? "";

        /// <summary>The video's HypnoTube page in the playing card (the shell's VrVideoPageView, or a stand-in in a test).
        /// The card shows with it, so the page is never out of sight on this page.</summary>
        public void ShowVideoPage(Control page)
        {
            if (!ReferenceEquals(VideoPageHost.Child, page))
            {
                if (page.Parent is Border old && !ReferenceEquals(old, VideoPageHost)) old.Child = null;
                VideoPageHost.Child = page;
            }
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
            b.Bind(ContentControl.ContentProperty, new Binding($"[{label}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        }

        public string PlayLabel => BtnPlay.Content?.ToString() ?? "";
        public string WatchLabel => BtnWatch.Content?.ToString() ?? "";
        public bool PlayEnabled => BtnPlay.IsEnabled;
        public bool WatchEnabled => BtnWatch.IsEnabled;

        /// <summary>The catalogue videos that have VR, in the order given. The chosen video stays chosen when it is still in
        /// the list (titles and pictures arrive after the first paint).</summary>
        public void ShowVideos(IEnumerable<VrIndexEntry> videos)
        {
            _videos.Clear();
            _videos.AddRange(videos);
            PaintVideos();
        }

        /// <summary>One dropdown item: the video and its title as the page names it.</summary>
        public sealed class VideoChoice
        {
            public VideoChoice(VrIndexEntry entry) { Entry = entry; Title = TitleOf(entry); }
            public VrIndexEntry Entry { get; }
            public string Title { get; }
            public override string ToString() => Title;
        }

        /// <summary>One video in the dropdown, in the list and in the closed box alike: its catalogue thumbnail and its title,
        /// in light text (WPF VrVideoItem).</summary>
        private static Control VideoRow(VideoChoice c)
        {
            var thumb = new Border { Width = 96, Height = 54, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = NoPicture };
            SetPicture(thumb, c.Entry.Thumbnail, 192);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(thumb);
            var title = new TextBlock
            {
                Text = c.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, MaxWidth = 460, Margin = new Thickness(12, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("TextLightBrush"));
            row.Children.Add(title);
            return row;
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
            TxtNoVideos.IsVisible = _videos.Count == 0;
            PickerRow.IsVisible = _videos.Count > 0;
            ShowChosen();
        }

        /// <summary>The video's title as the page names it: the catalogue's, or its HypnoTube number.</summary>
        public static string TitleOf(VrIndexEntry v) => VrPanelRules.TitleOf(v);

        /// <summary>The chosen video's picture shows larger beside the dropdown, and Play and Watch follow what it has.</summary>
        private void ShowChosen()
        {
            var v = SelectedVideo;
            SetPicture(PickThumb, v?.Thumbnail, 384);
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

        // ---- pictures ----

        /// <summary>Tests and the render proof: an https thumbnail's bytes (the catalogue picker's guarded fetch by default).</summary>
        internal static Func<Uri, CancellationToken, Task<byte[]?>> FetchPicture = (u, ct) => Dialogs.CataloguePickerDialog.FetchThumbnail(u, ct);

        private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Remote = new(StringComparer.Ordinal);

        /// <summary>Paints a catalogue thumbnail (https, fetched once per address, or a local file) or the app's own picture
        /// (a ModArt name such as features/vr.png) into <paramref name="slot"/>; nothing usable leaves the dark plate.</summary>
        private static void SetPicture(Border slot, string? source, int decodeWidth)
        {
            slot.Background = NoPicture;
            slot.Tag = source;
            if (string.IsNullOrWhiteSpace(source)) return;
            if (source!.StartsWith("features/", StringComparison.Ordinal))
            {
                if (ModArt.TryLoad(source, decodeWidth) is { } own) slot.Background = new ImageBrush(own) { Stretch = Stretch.UniformToFill };
                return;
            }
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return;
            if (uri.IsFile)
            {
                try
                {
                    using var fs = File.OpenRead(uri.LocalPath);
                    slot.Background = new ImageBrush(Bitmap.DecodeToWidth(fs, decodeWidth)) { Stretch = Stretch.UniformToFill };
                }
                catch (Exception ex) { Serilog.Log.Debug("[VR page] local picture: {E}", ex.Message); }
                return;
            }
            if (uri.Scheme != Uri.UriSchemeHttps) return;
            var load = Remote.GetOrAdd(uri.AbsoluteUri, _ => LoadRemoteAsync(uri));
            _ = PaintWhenLoadedAsync(slot, source, load);
        }

        private static async Task PaintWhenLoadedAsync(Border slot, string source, Task<Bitmap?> load)
        {
            Bitmap? bmp;
            try { bmp = await load.ConfigureAwait(true); } catch { bmp = null; }
            if (bmp == null || !Equals(slot.Tag, source)) return;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => { if (Equals(slot.Tag, source)) slot.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }; });
                return;
            }
            slot.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        }

        private static async Task<Bitmap?> LoadRemoteAsync(Uri uri)
        {
            try
            {
                return await Task.Run(async () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var bytes = await FetchPicture(uri, cts.Token).ConfigureAwait(false);
                    if (bytes == null || bytes.Length == 0) return null;
                    using var s = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(s, 384);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("[VR page] thumbnail from {Host} failed: {E}", uri.Host, ex.Message);
                Remote.TryRemove(uri.AbsoluteUri, out _);   // a failed fetch is asked again next paint
                return null;
            }
        }

        // ---- clicks ----

        private void TxtCode_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (BtnPairGo.IsEnabled) PairRequested?.Invoke(TxtCode.Text ?? "");
        }
    }
}
