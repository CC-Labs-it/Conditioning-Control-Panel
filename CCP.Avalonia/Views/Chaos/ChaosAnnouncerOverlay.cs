using System;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Chaos;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Chaos/ChaosAnnouncerOverlay.cs: a full-screen, click-through
    /// overlay that flashes a bordered "subtitle" line just under the effect-banner strip to announce a
    /// Chaos beat. Announcements queue (<see cref="ChaosAnnounceQueue"/>, Core) so back-to-back beats play
    /// in sequence; the envelope is <see cref="ChaosAnnounceTiming"/> (Core). Master-gated on
    /// <c>ChaosAnnouncerEnabled</c>. ONE window is created on first use and kept alive (hidden while idle),
    /// as WPF does; <see cref="CloseActive"/> drops the queue and closes it (run teardown and panic).
    /// </summary>
    internal sealed class ChaosAnnouncerOverlay : Window
    {
        private const double FontSizeDip = 60;
        private const double StrokeDip = 3.2;
        private const double TopOffsetDip = 92;   // right under the effect-banner strip (wa.Top+6, 80 tall)

        private static readonly ChaosAnnounceQueue Queue = new();
        private static ChaosAnnouncerOverlay? _active;
        private static bool _showing;
        private static long _closeGen;

        /// <summary>Test seam (P08): elapsed time of the envelope.</summary>
        internal static TimeProvider Clock { get; set; } = TimeProvider.System;

        internal static ChaosAnnouncerOverlay? Active => _active;
        internal static bool IsShowing => _showing;
        internal static int QueuedCount => Queue.Count;

        private readonly Grid _host = new() { IsHitTestVisible = false };
        private readonly BeatLoop? _frame;   // the shared 30 fps beat (no per-view frame timer)
        private ChaosAnnouncement? _current;
        private long _startTs;
        private ScaleTransform? _scale;

        /// <summary>The line on screen now (null while idle).</summary>
        internal ChaosAnnouncement? Current => _current;
        internal double ContentOpacity => _host.Opacity;
        internal double ContentScale => _scale?.ScaleX ?? 1;

        /// <summary>WPF Announce: queue a bordered fading line. No-op unless the announcer is enabled.</summary>
        public static void Announce(string text, ChaosAnnounceKind kind,
                                    string? artKey = null, string? subText = null, int? holdMs = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                if (CoreSettings.Current?.ChaosAnnouncerEnabled != true) return;
                long gen = Volatile.Read(ref _closeGen);
                if (!Dispatcher.UIThread.CheckAccess())
                {
                    Dispatcher.UIThread.Post(() => { if (gen == Volatile.Read(ref _closeGen)) Announce(text, kind, artKey, subText, holdMs); });
                    return;
                }
                Queue.Add(new ChaosAnnouncement(text, kind, artKey, subText, holdMs ?? ChaosAnnounceTiming.HoldMs, 0));
                if (!_showing) ShowNext();
            }
            catch (Exception ex) { Log.Debug("ChaosAnnouncer.Announce: {E}", ex.Message); }
        }

        /// <summary>WPF ChaosAnnouncerOverlay.cs:89-106: queue a Madam narrator line gated on NarrativeActive.</summary>
        public static void AnnounceNarrator(string text, int bandPriority, bool interrupt, int holdMs)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text) || !ChaosRunHost.NarrativeActive) return;
                long gen = Volatile.Read(ref _closeGen);
                if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => { if (gen == Volatile.Read(ref _closeGen)) AnnounceNarrator(text, bandPriority, interrupt, holdMs); }); return; }
                Queue.Add(new ChaosAnnouncement(text, ChaosAnnounceKind.Narrator, null, null, holdMs, ChaosAnnounceQueue.NarratorPriority(bandPriority)));
                if (!_showing) ShowNext(); else if (interrupt) _active?.CutShort();
            }
            catch (Exception ex) { Log.Debug("ChaosAnnouncer.AnnounceNarrator: {E}", ex.Message); }
        }

        /// <summary>Drop any queued/visible announcement and tear the window down (run teardown, panic).
        /// Safe when idle.</summary>
        public static void CloseActive()
        {
            Interlocked.Increment(ref _closeGen);
            Queue.Clear();
            _showing = false;
            var w = _active;
            _active = null;
            try { w?.CloseNow(); } catch (Exception ex) { Log.Debug("ChaosAnnouncer.CloseActive: {E}", ex.Message); }
        }

        private static void ShowNext()
        {
            if (!Queue.TryDequeue(out var next)) { _showing = false; return; }
            _showing = true;
            try
            {
                if (_active == null) { _active = new ChaosAnnouncerOverlay(live: true); _active.Show(); }
                else if (!_active.IsVisible) _active.Show();   // idles hidden between announcements
                _active.Display(next);
            }
            catch (Exception ex)
            {
                Log.Debug("ChaosAnnouncer.ShowNext: {E}", ex.Message);
                _showing = false;
            }
        }

        /// <summary>--render-all only: one line at full opacity, never queued, never timed.</summary>
        internal ChaosAnnouncerOverlay() : this(live: false)
        {
            Width = 1280;
            Height = 720;
            Build(new ChaosAnnouncement("the hole is closing…", ChaosAnnounceKind.Depth, "ending_soon", "ten seconds",
                ChaosAnnounceTiming.HoldMs, 0), (0, 0, double.NaN));
            _host.Opacity = 1;
            _scale!.ScaleX = _scale.ScaleY = 1;
        }

        private ChaosAnnouncerOverlay(bool live)
        {
            WindowDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = CoreSettings.Current?.ChaosPinOnTop ?? true;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Focusable = false;
            IsHitTestVisible = false;
            Title = "CCP Chaos announcer";
            _host.Opacity = 0;
            Content = _host;
            if (!live) return;

            Opened += (_, _) =>
            {
                SizeToPrimaryScreen();
                X11Overlay.SetClickThrough(this, true);   // WS_EX_TRANSPARENT twin; false (no-op) headless
            };
            _frame = new BeatLoop(_host, _ => Step());
            Closed += (_, _) =>
            {
                _frame.Stop();
                if (ReferenceEquals(_active, this)) { _active = null; Queue.Clear(); _showing = false; }
            };
        }

        /// <summary>WPF DisplayCore: swap the label, restart the envelope.</summary>
        private void Display(ChaosAnnouncement a)
        {
            Build(a, WorkAreaAnchor());
            _current = a;
            _startTs = Clock.GetTimestamp();
            Step();
            _frame?.Start();
        }

        /// <summary>One frame of the envelope; the timer calls it, tests call it after stepping <see cref="Clock"/>.
        /// At the end WPF's fade.Completed runs: clear content, hide when nothing is queued, show the next.</summary>
        internal void Step()
        {
            if (_current is not { } a) return;
            var ms = Clock.GetElapsedTime(_startTs).TotalMilliseconds;
            _host.Opacity = ChaosAnnounceTiming.Opacity(ms, a.HoldMs);
            if (_scale != null) _scale.ScaleX = _scale.ScaleY = ChaosAnnounceTiming.Scale(ms);
            if (!ChaosAnnounceTiming.IsDone(ms, a.HoldMs)) return;

            _frame?.Stop();
            _current = null;
            _host.Children.Clear();   // window stays - only content goes
            if (Queue.Count == 0) { try { Hide(); } catch (Exception ex) { Log.Debug("ChaosAnnouncer hide: {E}", ex.Message); } }
            ShowNext();
        }

        /// <summary>WPF ChaosAnnouncerOverlay.cs:271-275: end the current hold so a STORY line lands after fade-out.</summary>
        internal void CutShort()
        {
            if (_current is not { } a) return;
            int lifeMs = ChaosAnnounceTiming.LifeMs(a.HoldMs);
            if (Clock.GetElapsedTime(_startTs).TotalMilliseconds >= lifeMs) return;
            _startTs = Clock.GetTimestamp() - (long)Math.Round(lifeMs * (Clock.TimestampFrequency / 1000.0));
            Step();
        }

        private void Build(ChaosAnnouncement a, (double left, double top, double width) wa)
        {
            var (fill, stroke) = Palette(a.Kind);
            // WPF ChaosAnnouncerOverlay.cs:177-232: image, optional suffix, text fallback and shared pop.
            var art = a.ArtKey != null ? ChaosEffectBannerOverlay.ResolveArt(a.ArtKey) : null;
            Control content;
            if (art != null)
            {
                var panel = new StackPanel();
                panel.Children.Add(new Image
                {
                    Source = art,
                    Height = 120,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                if (!string.IsNullOrWhiteSpace(a.SubText))
                {
                    var sub = new OutlinedTextBlock
                    {
                        Text = a.SubText.ToUpperInvariant(),
                        FontSize = 26,
                        Fill = fill,
                        Stroke = stroke,
                        StrokeThickness = 2.2,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 2, 0, 0),
                    };
                    sub.Build();
                    panel.Children.Add(sub);
                }
                content = panel;
            }
            else
            {
                var label = new OutlinedTextBlock
                {
                    Text = a.Text.ToUpperInvariant(),
                    FontSize = FontSizeDip,
                    Fill = fill,
                    Stroke = stroke,
                    StrokeThickness = StrokeDip,
                };
                // WPF ChaosModeService.cs:434 prefixes a mantra with a diamond (#3528): the mark sits
                // in the head as a Fluent icon, outside the outlined text, like the Chaperone heart.
                var chaperone = a.Text.StartsWith(IconMap.Chaperone, StringComparison.Ordinal);
                // WPF ChaosModeService.cs:1571 prefixes an accepted sin with a skull: the curse icon here.
                var sin = a.Kind == ChaosAnnounceKind.Temptation && a.ArtKey != null && ChaosBoonPool.All.Any(b => b.Id == a.ArtKey && b.IsCurse);
                if (chaperone || sin || a.Kind == ChaosAnnounceKind.Mantra)
                {
                    if (chaperone) label.Text = IconText.Bare(a.Text).ToUpperInvariant();
                    label.Build();
                    var panel = new StackPanel { Orientation = Orientation.Horizontal };
                    panel.Children.Add(new IconGlyph { Kind = chaperone ? IconKind.Heart : sin ? ChaosOverlayWindow.CurseIcon : IconKind.Diamond, Variant = IconVariant.Filled,
                        Foreground = fill, Size = FontSizeDip, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0) });
                    panel.Children.Add(label);
                    content = panel;
                }
                else { label.Build(); content = label; }
            }
            content.HorizontalAlignment = HorizontalAlignment.Center;
            content.VerticalAlignment = VerticalAlignment.Top;
            _scale = new ScaleTransform(ChaosAnnounceTiming.PopFrom, ChaosAnnounceTiming.PopFrom);
            content.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            content.RenderTransform = _scale;

            // Anchored just under the effect-banner strip, centred over the primary work area.
            var anchor = new Grid
            {
                HorizontalAlignment = double.IsNaN(wa.width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(wa.left, wa.top + TopOffsetDip, 0, 0),
                IsHitTestVisible = false,
            };
            if (!double.IsNaN(wa.width)) anchor.Width = wa.width;
            anchor.Children.Add(content);
            _host.Children.Clear();
            _host.Children.Add(anchor);
        }

        /// <summary>WPF read SystemParameters.WorkArea; the twin is Screens.Primary (physical pixels, hence
        /// the scaling). This window covers the primary screen, so the anchor is relative to its bounds.</summary>
        private (double left, double top, double width) WorkAreaAnchor()
        {
            try
            {
                var screen = Screens?.Primary ?? Screens?.All?.FirstOrDefault();
                if (screen is null) return (0, 0, double.NaN);
                return WorkAreaAnchor(screen.Bounds, screen.WorkingArea, screen.Scaling);
            }
            catch { return (0, 0, double.NaN); }
        }

        /// <summary>WPF adds wa.Left too (ChaosAnnouncerOverlay.cs:244), so a left-docked panel keeps
        /// the line centred on the work area, not the screen.</summary>
        internal static (double left, double top, double width) WorkAreaAnchor(PixelRect bounds, PixelRect workingArea, double scaling)
            => (Math.Max(0, (workingArea.X - bounds.X) / scaling),
                Math.Max(0, (workingArea.Y - bounds.Y) / scaling),
                workingArea.Width / scaling);

        private void SizeToPrimaryScreen()
        {
            try
            {
                var screen = Screens?.Primary ?? Screens?.All?.FirstOrDefault();
                if (screen is null) return;
                Position = screen.Bounds.Position;
                Width = screen.Bounds.Width / screen.Scaling;
                Height = screen.Bounds.Height / screen.Scaling;
            }
            catch (Exception ex) { Log.Debug("ChaosAnnouncer: no screen to size to ({E})", ex.Message); }
        }

        private void CloseNow()
        {
            _frame?.Stop();
            _current = null;
            _host.Children.Clear();
            Close();
        }

        /// <summary>WPF Palette: accent fill per kind, near-black stroke for contrast.</summary>
        internal static (IBrush fill, IBrush stroke) Palette(ChaosAnnounceKind kind)
        {
            Color c = kind switch
            {
                ChaosAnnounceKind.Mantra     => Color.FromRgb(0xFF, 0xD2, 0x7A), // warm gold
                ChaosAnnounceKind.Temptation => Color.FromRgb(0xFF, 0x6B, 0x6B), // risky red
                ChaosAnnounceKind.Willpower  => Color.FromRgb(0x7A, 0xE0, 0xFF), // cyan
                ChaosAnnounceKind.Depth      => Color.FromRgb(0xFF, 0xFF, 0xFF), // white
                ChaosAnnounceKind.Streak     => Color.FromRgb(0xFF, 0xC8, 0x3C), // bright gold
                ChaosAnnounceKind.Item       => Color.FromRgb(0x7A, 0xFF, 0xD2), // mint
                ChaosAnnounceKind.PowerUp    => Color.FromRgb(0x9C, 0xE8, 0xA0), // green
                ChaosAnnounceKind.Narrator   => Color.FromRgb(0xE6, 0x9A, 0xFF), // the Madam - soft violet
                _                            => Colors.White,
            };
            return (new SolidColorBrush(c), new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x12)));
        }
    }
}
