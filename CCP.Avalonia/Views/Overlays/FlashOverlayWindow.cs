using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services.Flash;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// One flash image on the desktop: the Avalonia twin of WPF's per-flash <c>FlashWindow</c>
    /// (ConditioningControlPanel/Services/Flash/FlashService.cs, SpawnFlashWindow). Exactly the
    /// image's size, fades in to the Opacity slider, holds for its lifetime, fades out, closes.
    /// <see cref="FlashOverlay"/> places it and makes it an override-redirect click-through window.
    ///
    /// <para><b>No geometry in the constructor, on purpose.</b> Width/Height/Position set before
    /// <c>X11Overlay.SetOverrideRedirect</c> are replayed by the WM later and can land after the
    /// real size (see that method's notes); the host sets geometry through it.</para>
    ///
    /// <para><b>The fade is the compositor's, not ours</b> (<see cref="X11Overlay.SetOpacity"/>):
    /// animating the Image's Opacity re-renders the window every frame, and on the default GLX
    /// renderer under XWayland that stalled the UI dispatcher ~1.7 s per burst (staggers and
    /// timers late). With the property the app renders each flash exactly once.</para>
    /// </summary>
    internal sealed partial class FlashOverlayWindow : Window
    {
        internal System.Threading.CancellationTokenSource? FlashOwner { get; set; }
        private readonly Image _image;
        internal IImageBrushSource? GazePreview => _image.Source as IImageBrushSource;
        private bool _closed;
        private DispatcherTimer? _gifTimer;
        private System.Collections.Generic.List<Bitmap>? _gifFrames;
        private bool _ownsGifFrames = true;
        internal int GifFrameIndex { get; private set; }
        internal TimeSpan? GifFrameDelay { get; private set; }

        /// <summary>WPF FlashService heartbeat (:3328-3340): an animated flash shows frame
        /// elapsed / FrameDelay, looping. <paramref name="frames"/>[0] is the picture this window was
        /// built with; the window owns the rest and disposes them on close, unless <paramref name="ownsFrames"/>
        /// is false (a Jackpot Remix's copies share one decode, released by its last copy).</summary>
        internal void Animate(System.Collections.Generic.List<Bitmap> frames, TimeSpan frameDelay, bool ownsFrames = true)
        {
            if (_closed || frames.Count < 2 || frameDelay <= TimeSpan.Zero) return;
            _gifFrames = frames;
            _ownsGifFrames = ownsFrames;
            GifFrameDelay = frameDelay;
            var start = FlashOverlay.Clock.GetTimestamp();
            _gifTimer = new DispatcherTimer(frameDelay, DispatcherPriority.Render, (_, _) =>
            {
                if (_closed || _gifFrames is not { } f) return;
                var i = (int)(FlashOverlay.Clock.GetElapsedTime(start).TotalMilliseconds / frameDelay.TotalMilliseconds % f.Count);
                if (i == GifFrameIndex) return;
                GifFrameIndex = i;
                _image.Source = f[i];
            });
            _gifTimer.Start();
        }

        private readonly RotateTransform _motionRotate = new();
        private readonly ScaleTransform _dwellScale = new();

        internal void ApplyCorners(bool rounded, bool owned, bool glow, double width, double height)
        {
            var r = FlashCorners.Resolve(rounded, owned, glow, Math.Min(width, height), 1);
            _glow.CornerRadius = new CornerRadius(r);
            if (r > 0) _image.Clip = new RectangleGeometry(new Rect(0, 0, width, height), r, r);
        }

        internal void ApplyMotion(FlashMotionState m)
        {
            var k = DesktopScaling > 0 ? DesktopScaling : 1;
            (_card.Width, _card.Height) = DeckShapedMedia(m.MediaW / k, m.MediaH / k);   // a Deck card eases into a new shape
            _motionRotate.Angle = m.AngleRad * 180 / Math.PI;
            Width = m.W / k + 2 * GlowPadPx / k;
            Height = m.H / k + 2 * GlowPadPx / k;
            Position = new PixelPoint((int)Math.Round(m.X) - GlowPadPx, (int)Math.Round(m.Y) - GlowPadPx);
            if (DeckInputPx is not { } input) return;
            // A swinging card's window is the swing box: the clickable part follows it (WPF hit-tests the live item rect).
            var glow = GlowPadPx - DeckPadPx;
            var r = new PixelRect(DeckPadPx, DeckPadPx, (int)Math.Ceiling(m.W) + 2 * glow, (int)Math.Ceiling(m.H) + 2 * glow);
            if (r == input[0]) return;
            input[0] = r;
            if (!Staged) X11Overlay.SetInputRect(this, r); else StageMotionInput(r);   // Windows: the deck tick polls DeckInputPx; staged: the stage's input
        }
        // The picture, its glow card and the TvOff whiten move together on an exit; the sparks do not.
        private readonly Panel _card, _picture, _root;
        private readonly Border _glow, _whiten;
        internal ScrolllerCreditBadge? CreditMark { get; private set; }
        private Canvas? _sparks;
        private Panel? _slices;
        private Image? _redGhost, _cyanGhost;
        private Panel? _shards;
        internal FlashShatterState? Shatter { get; private set; }
        private const double FadeAlphaEpsilon = 1.0 / 32.0;
        private double _alpha = 1;
        private double _fadeAlpha = 1;
        internal double DisplayedAlpha { get; private set; } = 1;
        private void SetDisplayedAlpha(double alpha)
        {
            DisplayedAlpha = alpha;
            ApplyAlpha(alpha);
        }
        private DispatcherTimer? _lifetimeTimer;
        private DispatcherTimer? _fadeTimer;
        private long _lastFadeTick, _lastFadeWall;
        private int _opacityAtRun = -1, _fadeDurationAtRun = -1;
        private TimeSpan _fade;
        private long _expiresAt, _gazeExpiresAt;
        internal long ExpiresAt => _expiresAt;
        internal bool IsFadingOut { get; private set; }
        internal double DwellScale => _dwellScale.ScaleX;
        internal void SetGazeDwellProgress(double progress)
        {
            if (IsFadingOut || Exit != null) return;
            _dwellScale.ScaleX = _dwellScale.ScaleY = 1 + Math.Clamp(progress, 0, 1) * 0.10;
        }
        internal void BoostLifetime(int extraMs)
        {
            if (extraMs <= 0 || IsFadingOut || NatashaDodged || Exit != null || _lifetimeTimer == null) return;
            var deadline = FlashOverlay.Clock.GetTimestamp() + (long)(extraMs / 1000.0 * FlashOverlay.Clock.TimestampFrequency);
            _gazeExpiresAt = Math.Max(_gazeExpiresAt, deadline);
            if (deadline <= _expiresAt) return; // WPF: never shorten a stay-until-popped lifetime
            _expiresAt = deadline;
            ScheduleExpiry();
        }
        internal void SetVoiceLifetime(TimeSpan lifetime)
        {
            if (IsFadingOut || NatashaDodged || Exit != null || _lifetimeTimer == null) return;
            Lifetime = lifetime;
            _expiresAt = Math.Max(_gazeExpiresAt, SpawnedAt + (long)(lifetime.TotalSeconds * FlashOverlay.Clock.TimestampFrequency));
            ScheduleExpiry();
        }
        internal void ExpireAfter(int ms)
        {
            if (_closed || IsFadingOut || Exit != null || Shatter != null || DeckShatter != null) return;
            _expiresAt = FlashOverlay.Clock.GetTimestamp() + (long)(ms / 1000.0 * FlashOverlay.Clock.TimestampFrequency);
            ScheduleExpiry();
        }
        private void ScheduleExpiry()
        {
            if (_closed || IsFadingOut) return;
            _lifetimeTimer?.Stop();
            var remaining = FlashOverlay.Clock.GetElapsedTime(FlashOverlay.Clock.GetTimestamp(), _expiresAt);
            _lifetimeTimer = new DispatcherTimer(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1), DispatcherPriority.Normal, (_, _) => Expire());
            _lifetimeTimer.Start();
        }
        internal void Expire()
        {
            if (_closed || Exit != null || Shatter != null || DeckShatter != null) return;
            _lifetimeTimer?.Stop(); _lifetimeTimer = null;
            if (IsFadingOut) return;
            IsFadingOut = true;
            if (_fadeTimer == null) StartFadeClock();
        }
        private DispatcherTimer? _exitTimer;
        private long _lastExitTick;
        private ScaleTransform? _exitScale;
        private RotateTransform? _exitRotate;
        private TranslateTransform? _exitShift;

        /// <summary>The leave animation running after a pop, or null.</summary>
        internal FlashExitState? Exit { get; private set; }

        internal bool CanDrag => PreviewV2 || (CoreSettings.Current.FlashDraggable && FlashOverlay.OwnsMotion);

        internal PixelPoint SampleDrag(FlashDragState drag, PixelPoint pointer, double now)
        {
            // Always count physical travel. A long drag starting at the edge must never count as a tap.
            FlashDrag.Sample(drag, pointer.X, pointer.Y, now);
            if (!Staged) return pointer;
            var visible = new PixelPoint(Math.Clamp(pointer.X, StageBounds.X, StageBounds.Right - 1),
                Math.Clamp(pointer.Y, StageBounds.Y, StageBounds.Bottom - 1));
            // An overflow or anchored card stays on its stage. At the same timestamp FlashDrag replaces
            // just the last position, retaining the travel maximum and the previous velocity sample.
            if (visible != pointer) FlashDrag.Sample(drag, visible.X, visible.Y, now);
            return visible;
        }

        private void SizeDraggedPicture(FlashMotionState m, double k)
        {
            // A Deck face must still be free to reshape on the next flip (#1936), even after a grab.
            _card.Width = Deck == null ? m.MediaW / k : double.NaN;
            _card.Height = Deck == null ? m.MediaH / k : double.NaN;
            if (Deck == null && _image.Clip is RectangleGeometry clip)
                clip.Rect = new Rect(0, 0, _card.Width, _card.Height);
        }

        /// <summary>WPF FlashService.cs:1765 IsClickable: this flash takes the mouse, and a press
        /// pops it (<paramref name="onPop"/>). Without this call the window stays hit-test invisible.</summary>
        internal void MakeClickable(Action onPop, Action? onTap = null)
        {
            onTap ??= onPop;   // a left press or a tap; a Flicker Deck card flips here (WPF FlashService.cs:2700-2701)
            IsHitTestVisible = true;
            TakesClicks = true;
            var target = HitTarget;
            if (_slot != null) { _slot.IsHitTestVisible = true; FlashOverlay.RefreshStageInput(); }
            double NowMs() => FlashOverlay.Clock.GetElapsedTime(0).TotalMilliseconds;
            FlashMotionState? dragged = null;
            // Windows applies its proposed size after ScalingChanged. Refit once the move returns,
            // using the latest drag position in case another pointer sample arrived during the move.
            var refitPending = false;
            if (!Staged) ScalingChanged += (_, _) =>
            {
                if (dragged == null || refitPending) return;
                refitPending = true;
                Dispatcher.UIThread.Post(RefitAfterMove, DispatcherPriority.Normal);
            };
            void RefitAfterMove()
            {
                refitPending = false;
                if (dragged == null || _closed || !IsVisible || IsFadingOut || Exit != null || Shatter != null || DeckShatter != null) return;
                if (Services.UI.DisplayChangeCoordinator.RenderQuiesced)
                {
                    refitPending = true;
                    DispatcherTimer.RunOnce(RefitAfterMove, TimeSpan.FromMilliseconds(150));
                    return;
                }
                var k = DeckScaling;
                var pad = GlowPadPx;
                var px = new PixelRect((int)Math.Round(dragged.X) - pad, (int)Math.Round(dragged.Y) - pad,
                    (int)Math.Ceiling(dragged.W) + 2 * pad, (int)Math.Ceiling(dragged.H) + 2 * pad);
                Width = px.Width / k;
                Height = px.Height / k;
                _card.Margin = _deckRest = new Thickness(pad / k);
                SizeDraggedPicture(dragged, k);
                if (DeckShapeFrom != null) ShapeCard();
                if (OperatingSystem.IsWindows()) Win32Overlay.FitVideoScreen(this, px, k);
                else X11Overlay.TrackPhysicalBounds(this, px);
            }
            target.PointerPressed += (_, e) =>
            {
                // WPF FlashService.cs:5401-5408 routes only left and right mouse presses to the flash.
                var properties = e.GetCurrentPoint(target).Properties;
                var kind = properties.PointerUpdateKind;
                var mouse = e.Pointer.Type == PointerType.Mouse;
                if (mouse && kind is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)) return;
                // WPF FlashService.cs:2685-2688 (#1416): bubbles draw above flashes, so a press where a bubble
                // covers the flash is the bubble's. Unhandled, it bubbles on to the stage's bubble handler.
                if (_slot != null && BubbleOverlay.BubbleAt(StagePoint(e))) return;

                var pop = mouse ? kind == PointerUpdateKind.RightButtonPressed : !properties.IsLeftButtonPressed;
                e.Handled = pop || !mouse;
                if (pop) { onPop(); return; }
                // WPF FlashService.cs:2700: a left press grabs when dragging is on and owned, and always on a Back Room preview.
                if (!CanDrag) { onTap(); return; }
                WarmLeaveStage();
                var m = dragged = FlashOverlay.MotionForDrag(this);
                var p = target.PointToScreen(e.GetPosition(target));
                FlashDrag.Begin(m, p.X, p.Y, NowMs());
                MotionStyle = FlashMotionStyle.DriftBounce;
                _motionRotate.Angle = 0;
                SizeDraggedPicture(m, DeckScaling);
                e.Pointer.Capture(target);
            };
            target.PointerMoved += (_, e) =>
            {
                if (FlashOverlay.Drifting.Find(x => x.Window == this).Motion?.Drag is not { Held: true } d) return;
                SampleDrag(d, target.PointToScreen(e.GetPosition(target)), NowMs());
            };
            target.PointerReleased += (_, e) =>
            {
                var m = FlashOverlay.Drifting.Find(x => x.Window == this).Motion;
                if (m?.Drag is not { Held: true } drag) return;
                // WPF FlashService.cs:2768-2773,2876: final sample and destination work area, in pixels.
                var now = NowMs();
                var p = SampleDrag(drag, target.PointToScreen(e.GetPosition(target)), now);
                // PixelRect.Contains includes the far edge. At a shared edge only the next display owns the pixel.
                var destination = ScreenList.Enumerate(target).FirstOrDefault(s =>
                    p.X >= s.Bounds.X && p.X < s.Bounds.Right && p.Y >= s.Bounds.Y && p.Y < s.Bounds.Bottom)
                    ?? Screens.ScreenFromPoint(p);
                if (destination?.WorkingArea is { Width: > 0, Height: > 0 } wa)
                    (m.BoundsX, m.BoundsY, m.BoundsW, m.BoundsH) = (wa.X, wa.Y, wa.Width, wa.Height);
                // WPF FlashService.cs:3135: MotionFx.Level, the setting capped by the OS and Gentle visuals.
                var level = DeckLevel;
                var outcome = FlashDrag.Release(m, now, level);
                if (outcome != FlashDragOutcome.Tap)
                {
                    if (destination != null)
                    {
                        SpawnScreen = destination;
                        if (Deck != null) DeckBounds = destination.Bounds;
                    }
                    // Release can beat the next drift tick. Apply that last sample before a placement
                    // parks or a fling starts, retaining the original grab offset in desktop pixels.
                    var x = p.X + drag.GrabDx;
                    var y = p.Y + drag.GrabDy;
                    if (m.X != x || m.Y != y)
                    {
                        (m.X, m.Y) = (x, y);
                        FlashOverlay.PositionMotion(this, m);
                    }
                }
                e.Pointer.Capture(null);
                e.Handled = true;
                if (PreviewV2)
                {
                    if (IsFadingOut) return;
                    // WPF FlashService.cs:3136-3151: a Back Room preview pops on release with motion Off or on a 1-in-3
                    // roll, else it is flung off screen (walls opened three screens wide). Nothing is saved.
                    if (level == MotionLevel.Off || FlashOverlay.Rng.Next(3) == 0) { onPop(); return; }
                    if (outcome != FlashDragOutcome.Fling)
                    {
                        m.Vx = (p.X < m.BoundsX + m.BoundsW / 2 ? -1 : 1) * 1100;
                        m.Vy = (FlashOverlay.Rng.NextDouble() - .5) * 500;
                    }
                    m.Drag = drag;
                    drag.Flinging = true;
                    m.BoundsX -= m.BoundsW; m.BoundsY -= m.BoundsH;
                    m.BoundsW *= 3; m.BoundsH *= 3;
                    return;
                }
                if (outcome == FlashDragOutcome.Tap) onTap();   // WPF FlashService.cs:3152-3157
                else if (outcome == FlashDragOutcome.Fling && IsNatasha && !NatashaDodged && !IsFadingOut)
                {
                    // WPF FlashService.cs:3158-3167: flung away in time, walls open and fades in 700 ms; nothing books.
                    NatashaDodged = true;
                    HideDodgeRing();
                    m.BoundsX -= m.BoundsW; m.BoundsY -= m.BoundsH;
                    m.BoundsW *= 3; m.BoundsH *= 3;
                    ExpireAfter(700);
                }
            };
            target.PointerCaptureLost += (_, _) =>
            {
                var m = FlashOverlay.Drifting.Find(x => x.Window == this).Motion;
                if (m?.Drag is { Held: true }) FlashDrag.Release(m, NowMs(), MotionLevel.Off);
            };
        }

        /// <summary>Play <paramref name="exit"/> (WPF FlashLayer draws FlashExit.Sample the same way)
        /// and close when it is done. The flash no longer takes clicks while it leaves.</summary>
        internal void BeginExit(FlashExitState exit, bool fromDisplayedAlpha = false)
        {
            if (_closed || Exit != null || Shatter != null || DeckShatter != null) return;
            LeaveOnStage();
            if (fromDisplayedAlpha) _alpha = DisplayedAlpha;
            else SyncLiveSettings();
            Exit = exit;
            if (CreditMark != null) CreditMark.IsVisible = false; // WPF FlashLayer.cs:484: no credit during an exit.
            HideDodgeRing(); // WPF FlashLayer.cs:759: no dodge ring during an exit.
            _lifetimeTimer?.Stop(); _lifetimeTimer = null;
            StopFadeClock();
            StopTakingClicks();
            // Only a native window clips at its edge. A stage slot already paints onto the full
            // monitor. Moving it before the card's new margin is arranged jumps one frame up-left.
            if (!Staged) GrowForExit();
            _exitScale = new ScaleTransform();
            _exitRotate = new RotateTransform();
            _exitShift = new TranslateTransform();
            // Start at the pose actually on screen. Replacing it dropped the dwell zoom and
            // Whirlpool scale on the first frame. The deck's existing pose still eases out below.
            var pose = (TransformGroup)_card.RenderTransform!;
            _card.RenderTransform = new TransformGroup { Children = { pose, _exitScale, _exitRotate, _exitShift } };
            BuildExitLayers(exit);
            Apply(FlashExit.Sample(exit));
            StartExitClock();
        }

        private PixelRect _shatterBounds;
        private bool _shatterScalingHooked;

        /// <summary>WPF BuildShatter/DrawShards: hard-edged pieces of the letterboxed image,
        /// no glow halo, stepping the shared pixel-space physics on the monitor it is on now.</summary>
        internal bool TryBeginShatter(MotionLevel motion, Random rng, bool ninePieces = false)
        {
            if (_closed || Exit != null || Shatter != null || DeckShatter != null || _image.Source is not { } source) return false;
            if (motion != MotionLevel.Off) LeaveOnStage();
            var (x, y, fit, winScale, bounds) = PictureOnScreen(source);
            if (fit.Width <= 0 || fit.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return false;
            var state = FlashShatter.Create(x, y, fit.Width * winScale, fit.Height * winScale,
                bounds.X, bounds.Y, bounds.Width, bounds.Height, motion, rng, ninePieces);
            if (state.Shards.Length == 0) return false; // Motion Off falls through to FlashExit, like WPF.
            // WPF FlashLayer.cs:103,181-188 holds the current frame for the entire shatter.
            // A video sink reuses and eventually disposes its writable bitmap on eviction.
            if (source is WriteableBitmap videoFrame)
            {
                var snapshot = new WriteableBitmap(videoFrame.PixelSize, videoFrame.Dpi,
                    videoFrame.Format!.Value, videoFrame.AlphaFormat ?? AlphaFormat.Premul);
                try { using var target = snapshot.Lock(); videoFrame.CopyPixels(target); }
                catch { snapshot.Dispose(); return false; }
                source = snapshot;
                Closed += (_, _) => snapshot.Dispose();
            }
            // WPF FlashLayer.cs:194-196: break the hanging media at its frozen tilt.
            if (FlashOverlay.Drifting.Find(e => e.Window == this).Motion is { Style: FlashMotionStyle.Pendulum } pend)
                FlashShatter.TakeOverHangingRect(state, pend.PivotX, pend.PivotY, pend.Rope, pend.AngleRad, pend.MediaW, pend.MediaH);
            Shatter = state;
            _shatterBounds = bounds;
            _lifetimeTimer?.Stop(); _lifetimeTimer = null;
            StopFadeClock();
            SyncLiveSettings();
            StopTakingClicks();
            // WPF draws across its full-screen compositor. Give this short-lived break the same room.
            Position = bounds.Position;
            _card.IsVisible = false;
            _shards = new Panel
            {
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
            };
            foreach (var _ in state.Shards)
            {
                _shards.Children.Add(new Border
                {
                    Name = "FlashShard",
                    Background = _look.HasGlow ? null : Brushes.Black,
                    Child = new Image { Source = source, Stretch = Stretch.Fill },
                    RenderTransform = new TransformGroup { Children = { new RotateTransform(), new TranslateTransform() } },
                });
            }
            LayoutShatter(winScale);
            if (!Staged && X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11)
            {
                X11Overlay.TrackPhysicalBounds(this, bounds);
                X11Overlay.MoveResize(this, bounds);
            }
            if (!_shatterScalingHooked && !Staged)
            {
                _shatterScalingHooked = true;
                ScalingChanged += (_, _) =>
                {
                    if (_closed || Staged || Shatter == null || _shards == null) return;
                    LayoutShatter(DesktopScaling > 0 ? DesktopScaling : 1);
                };
            }
            if (Staged) RenderOptions.SetRequiresFullOpacityHandling(_shards, false); // no extra layer per shard
            _root.Children.Add(_shards);
            StartExitClock();
            return true;
        }

        private void LayoutShatter(double winScale)
        {
            if (Shatter is not { } state || _shards is not { } shards) return;
            var fitW = state.RectW / winScale;
            var fitH = state.RectH / winScale;
            var pivot = new Point((state.PivotX - state.RectX) / winScale, (state.PivotY - state.RectY) / winScale);
            var center = new Point(fitW / 2 - pivot.X, fitH / 2 - pivot.Y);
            Width = _shatterBounds.Width / winScale;
            Height = _shatterBounds.Height / winScale;
            shards.Width = fitW;
            shards.Height = fitH;
            shards.Margin = new Thickness((state.RectX - _shatterBounds.X) / winScale, (state.RectY - _shatterBounds.Y) / winScale, 0, 0);
            shards.RenderTransformOrigin = new RelativePoint(pivot, RelativeUnit.Absolute);
            shards.RenderTransform = new TransformGroup
            {
                Children =
                {
                    new TranslateTransform(-center.X, -center.Y),
                    new ScaleTransform(DwellScale, DwellScale),
                    new TranslateTransform(center.X, center.Y),
                    new RotateTransform(state.FrozenAngleRad * 180 / Math.PI),
                },
            };
            for (var i = 0; i < state.Shards.Length && i < shards.Children.Count; i++)
            {
                var shard = state.Shards[i];
                var cut = new Rect(shard.U0 * fitW, shard.V0 * fitH,
                    (shard.U1 - shard.U0) * fitW, (shard.V1 - shard.V0) * fitH);
                var child = shards.Children[i];
                child.Clip = new RectangleGeometry(cut);
                child.RenderTransformOrigin = new RelativePoint(cut.Center, RelativeUnit.Absolute);
            }
        }

        /// <summary>The letterboxed picture's top-left in screen px, its size in DIPs, the scaling and its monitor.</summary>
        private (double X, double Y, Size Fit, double Scale, PixelRect Bounds) PictureOnScreen(IImage source)
        {
            UpdateLayout();
            var fit = Deck != null ? _image.Bounds.Size : Stretch.Uniform.CalculateSize(_image.Bounds.Size, source.Size);
            var scale = DesktopScaling > 0 ? DesktopScaling : 1;
            var imageOrigin = (_image.TranslatePoint(default, _card) ?? default) + new Vector(_card.Bounds.X, _card.Bounds.Y);
            var local = imageOrigin + new Point((_image.Bounds.Width - fit.Width) / 2, (_image.Bounds.Height - fit.Height) / 2);
            var x = Position.X + local.X * scale;
            var y = Position.Y + local.Y * scale;
            var center = new PixelPoint((int)(x + fit.Width * scale / 2), (int)(y + fit.Height * scale / 2));
            var monitor = ScreenList.Enumerate(this).FirstOrDefault(s =>
                    center.X >= s.Bounds.X && center.X < s.Bounds.Right && center.Y >= s.Bounds.Y && center.Y < s.Bounds.Bottom)
                ?? Screens.ScreenFromPoint(center)
                ?? SpawnScreen;
            return (x, y, fit, scale, monitor?.Bounds ?? new PixelRect(Position, PixelSize.FromSize(Bounds.Size, scale)));
        }

        private void StartExitClock()
        {
            _lastExitTick = FlashOverlay.Clock.GetTimestamp();
            _exitTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => ExitFrame());
            _exitTimer.Start();
            Closed += (_, _) => { _exitTimer?.Stop(); _exitTimer = null; };
        }

        /// <summary>The window is exactly the picture, so Pop's swell, Spiral's corners and Melt's drop
        /// would clip at its edge (WPF draws exits on a full-screen layer). Grow the window around the
        /// picture, which stays the same size at the same screen spot: half its longer side on every
        /// edge, plus 1.1x its height below for the melt.</summary>
        internal void GrowForExit()
        {
            if (_closed || Staged) return;
            var pic = _card.Bounds;
            double w = Bounds.Width, h = Bounds.Height;
            if (pic.Width <= 0 || pic.Height <= 0 || w <= 0 || h <= 0)
            {
                UpdateLayout();
                pic = _card.Bounds;
                w = Bounds.Width;
                h = Bounds.Height;
            }
            if (pic.Width <= 0 || pic.Height <= 0 || w <= 0 || h <= 0) return;
            var k = DesktopScaling > 0 ? DesktopScaling : 1;
            var side = Math.Max(pic.Width, pic.Height) / 2;
            _card.Width = pic.Width;
            _card.Height = pic.Height;
            _card.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            _card.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
            _card.Margin = new Thickness(side + pic.X, side + pic.Y, 0, 0);
            var shift = (int)Math.Round(side * k);
            var nextPos = new PixelPoint(Position.X - shift, Position.Y - shift);
            var nextW = w + 2 * side;
            var nextH = h + 2 * side + pic.Height * 1.1;
            var nextBounds = new PixelRect(nextPos, PixelSize.FromSize(new Size(nextW, nextH), k));
            Position = nextPos;
            Width = nextW;
            Height = nextH;
            if (!Staged && X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11)
            {
                X11Overlay.TrackPhysicalBounds(this, nextBounds);
                X11Overlay.MoveResize(this, nextBounds);
            }
        }

        /// <summary>One exit frame on real elapsed time (P40); closes the window when it is done.</summary>
        internal void ExitFrame()
        {
            if (DeckShatterFrame()) return;
            if (Shatter is { } shatter && _shards is { } shards)
            {
                var stamp = FlashOverlay.Clock.GetTimestamp();
                FlashShatter.Step(shatter, FlashOverlay.Clock.GetElapsedTime(_lastExitTick, stamp).TotalSeconds);
                _lastExitTick = stamp;
                var scale = DesktopScaling > 0 ? DesktopScaling : 1;
                for (var i = 0; i < shards.Children.Count; i++)
                {
                    var piece = shatter.Shards[i];
                    var image = shards.Children[i];
                    var transform = (TransformGroup)image.RenderTransform!;
                    ((RotateTransform)transform.Children[0]).Angle = piece.AngleRad * 180 / Math.PI;
                    var shift = (TranslateTransform)transform.Children[1];
                    shift.X = piece.Dx / scale;
                    shift.Y = piece.Dy / scale;
                    image.Opacity = Math.Clamp(piece.Alpha, 0, 1);
                }
                SetDisplayedAlpha(_alpha);
                if (shatter.Done) { _exitTimer?.Stop(); _exitTimer = null; Close(); }
                return;
            }
            if (Exit is not { } exit) return;
            var now = FlashOverlay.Clock.GetTimestamp();
            FlashExit.Step(exit, FlashOverlay.Clock.GetElapsedTime(_lastExitTick, now).TotalSeconds);
            _lastExitTick = now;
            Apply(FlashExit.Sample(exit));
            if (exit.Done) { _exitTimer?.Stop(); _exitTimer = null; Close(); }
        }

        /// <summary>WPF FlashLayer.DrawGlitch draws the picture as 7 horizontal slices knocked sideways;
        /// here 7 clipped copies of the same bitmap. Pop gets its spark layer (FlashLayer.DrawSparks).</summary>
        private void BuildExitLayers(FlashExitState exit)
        {
            if (exit.Style == FlashExitStyle.Glitch && _image.Source is { } src)
            {
                // WPF FlashLayer.cs:204-212 retains the exit frame after its window closes.
                if (src is WriteableBitmap videoFrame)
                {
                    var snapshot = new WriteableBitmap(videoFrame.PixelSize, videoFrame.Dpi,
                        videoFrame.Format!.Value, videoFrame.AlphaFormat ?? AlphaFormat.Premul);
                    try { using var target = snapshot.Lock(); videoFrame.CopyPixels(target); }
                    catch { snapshot.Dispose(); return; }
                    src = snapshot;
                    Closed += (_, _) => snapshot.Dispose();
                }
                const int n = 7;
                double w = _card.Bounds.Width, h = _card.Bounds.Height;
                _slices = new Panel();
                var pixels = CopyPixels(src as Bitmap);
                _redGhost = BuildGhost("FlashGlitchRed", src, pixels, Color.FromRgb(255, 40, 90));
                _cyanGhost = BuildGhost("FlashGlitchCyan", src, pixels, Color.FromRgb(40, 230, 255));
                var index = _picture.Children.IndexOf(_image) + 1;
                _picture.Children.Insert(index, _redGhost);
                _picture.Children.Insert(index + 1, _cyanGhost);
                for (var k = 0; k < n; k++)
                    _slices.Children.Add(new Image
                    {
                        Source = src, Stretch = Stretch.Uniform, RenderTransform = new TranslateTransform(),
                        Clip = new RectangleGeometry(new Rect(0, h * k / n, w, h / n)),
                    });
                _image.IsVisible = false;
                _picture.Children.Insert(_picture.Children.IndexOf(_cyanGhost) + 1, _slices);
            }
            if (FlashExit.SparkCount(exit) > 0)
            {
                _sparks = new Canvas { IsHitTestVisible = false };
                if (Staged) RenderOptions.SetRequiresFullOpacityHandling(_sparks, false); // each dot keeps its own alpha
                for (var i = 0; i < FlashExit.SparkCount(exit); i++)
                    _sparks.Children.Add(new global::Avalonia.Controls.Shapes.Ellipse { Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4)) });
                // WPF FlashLayer.cs:564, 785, 826-840 draws each spark at its own alpha, after and outside the item's
                // faded draw. Staged, the sparks ride the slot beside the faded picture tree (ApplyAlpha fades _root);
                // a classic window can only fade as a whole, so Apply divides the window's alpha back out.
                (_slot is { } slot ? slot.Children : _root.Children).Add(_sparks);
            }
        }

        // WPF FlashLayer.DrawGlitch modulates the source pixels, not a solid colored rectangle.
        // ponytail: cache two tinted frames only for this 280 ms exit; no Effect or animated filter.
        // One CopyPixels per exit, then a byte-wise modulate per ghost: no encode/decode on the UI thread.
        private static (byte[] Data, Bitmap Source)? CopyPixels(Bitmap? bmp)
        {
            if (bmp?.Format is not { } fmt || (fmt != PixelFormat.Bgra8888 && fmt != PixelFormat.Rgba8888)) return null;
            var size = bmp.PixelSize;
            var data = new byte[size.Width * 4 * size.Height];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bmp.CopyPixels(new PixelRect(size), pin.AddrOfPinnedObject(), data.Length, size.Width * 4); }
            finally { pin.Free(); }
            return (data, bmp);
        }

        private Image BuildGhost(string name, IImage source, (byte[] Data, Bitmap Source)? pixels, Color tint)
        {
            var ghost = source;
            if (pixels is var (data, bmp))
            {
                var bgra = bmp.Format == PixelFormat.Bgra8888;
                byte c0 = bgra ? tint.B : tint.R, c2 = bgra ? tint.R : tint.B;
                var tinted = new byte[data.Length];
                // Modulate (Skia SKBlendMode.Modulate): channel * tint / 255; alpha unchanged, so premul stays valid.
                for (var i = 0; i < data.Length; i += 4)
                {
                    tinted[i] = (byte)(data[i] * c0 / 255);
                    tinted[i + 1] = (byte)(data[i + 1] * tint.G / 255);
                    tinted[i + 2] = (byte)(data[i + 2] * c2 / 255);
                    tinted[i + 3] = data[i + 3];
                }
                var wb = new WriteableBitmap(bmp.PixelSize, bmp.Dpi, bmp.Format!.Value, bmp.AlphaFormat ?? AlphaFormat.Premul);
                using (var fb = wb.Lock())
                {
                    var stride = bmp.PixelSize.Width * 4;
                    for (var y = 0; y < bmp.PixelSize.Height; y++)
                        System.Runtime.InteropServices.Marshal.Copy(tinted, y * stride, fb.Address + y * fb.RowBytes, stride);
                }
                Closed += (_, _) => wb.Dispose();
                ghost = wb;
            }
            return new Image
            {
                Name = name, Source = ghost, Stretch = Stretch.Uniform,
                RenderTransform = new TranslateTransform(), IsHitTestVisible = false, Opacity = 0,
            };
        }

        private void Apply(FlashExitSample s)
        {
            _exitScale!.ScaleX = s.ScaleX;
            _exitScale.ScaleY = s.ScaleY;
            _exitRotate!.Angle = s.RotationDeg;
            // Melt stretches down from the top. Offset just that stretch so the hanging
            // picture's existing tilt and zoom keep their centre pivot.
            _exitShift!.Y = (s.OffsetY + (0.5 - s.PivotY) * (s.ScaleY - 1)) * _card.Bounds.Height;
            // TV off: the picture burns white as it collapses (FlashLayer: white at Whiten x alpha).
            _whiten.Opacity = Math.Clamp(s.Whiten, 0, 1);
            if (_redGhost != null && _cyanGhost != null)
            {
                var fit = Stretch.Uniform.CalculateSize(_card.Bounds.Size, _image.Source!.Size);
                var split = s.Glitch * 0.04 * fit.Width;
                ((TranslateTransform)_redGhost.RenderTransform!).X = -split;
                ((TranslateTransform)_cyanGhost.RenderTransform!).X = split;
                // WPF applies alpha both in the modulation filter and in the image paint.
                _redGhost.Opacity = _cyanGhost.Opacity = split > 0.5 ? Math.Clamp(_alpha * s.Alpha / 2, 0, 1) : 0;
            }
            if (_slices != null && Exit is { } exit)
                for (var k = 0; k < _slices.Children.Count; k++)
                    ((TranslateTransform)_slices.Children[k].RenderTransform!).X = FlashExit.SliceOffset(exit, k) * _card.Bounds.Width;
            if (_sparks != null && Exit is { } pop)
            {
                // World space around the flash's box: centre + direction x distance x half its longer side.
                var b = _card.Bounds;
                double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2, half = Math.Max(b.Width, b.Height) / 2;
                for (var i = 0; i < _sparks.Children.Count; i++)
                {
                    var sp = FlashExit.Spark(pop, i);
                    var dot = _sparks.Children[i];
                    var r = sp.RadiusPx;
                    dot.IsVisible = sp.Alpha > 0 && r > 0.2;
                    dot.Width = dot.Height = 2 * r;
                    dot.Opacity = SparkOpacity(sp.Alpha, _slot != null, _alpha * Math.Clamp(s.Alpha, 0, 1));
                    Canvas.SetLeft(dot, cx + sp.Dx * sp.Distance * half - r);
                    Canvas.SetTop(dot, cy + sp.Dy * sp.Distance * half - r);
                }
            }
            if (Deck is { } deck && Exit is { } leaving)
                ApplyDeckPose(FlickerDeck.Settle(FlickerDeck.Sample(deck, DeckLevel), leaving.ElapsedSec));
            SetDisplayedAlpha(_alpha * Math.Clamp(s.Alpha, 0, 1));
        }

        /// <summary>A pop spark's own opacity, as WPF draws it (FlashLayer.cs:838, the spark's alpha alone). Staged, the
        /// sparks sit outside the faded tree, so that is the spark's alpha. A classic window fades as a whole at
        /// <paramref name="windowAlpha"/>, so the spark is drawn at its alpha over the window's: exact while the window
        /// is at least as opaque as the spark (always at the default 100 % flash opacity), capped at the window's own
        /// alpha below that.</summary>
        internal static double SparkOpacity(double sparkAlpha, bool staged, double windowAlpha)
        {
            var a = Math.Clamp(sparkAlpha, 0, 1);
            if (staged) return a;
            return windowAlpha <= 0 ? 0 : Math.Min(1, a / windowAlpha);
        }

        /// <summary>WPF SpawnFlashWindow glow (FlashService.cs:1881-1967; values from FlashFxRules): a
        /// halo round the picture, drawn as a BoxShadow on a sibling Border (P82: no Effect). The window
        /// grows by half the blur on every edge, as WPF pads the glow card; returns that pad in px.</summary>
        internal int ApplyGlow(FlashGlowLook look, double scaling)
        {
            if (!look.HasGlow) return 0;
            _look = look;
            SetGlow(look.BlurRadius, look.Opacity);
            _glow.Background = Brushes.Black;
            var pad = look.BlurRadius / 2;
            _card.Margin = new Thickness(pad);
            return GlowPadPx = (int)Math.Round(pad * (scaling > 0 ? scaling : 1));
        }

        /// <summary>Pixels the glow added on each edge of the picture (0 without a glow).</summary>
        internal int GlowPadPx { get; private set; }

        private FlashGlowLook _look;
        private ConditioningControlPanel.Avalonia.Helpers.BeatLoop? _pulse;

        private void SetGlow(double blur, double opacity)
        {
            var c = Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), (byte)(_look.Rgb >> 16), (byte)(_look.Rgb >> 8), (byte)_look.Rgb);
            _glow.BoxShadow = new BoxShadows(new BoxShadow { Blur = blur, Color = c });
        }

        private Panel? _dodgeRing;
        private global::Avalonia.Controls.Shapes.Arc? _dodgeArc;
        internal bool IsNatasha { get; set; }
        /// <summary>WPF FlashWindow.PreviewV2: an authored Back Room burst (always clickable, a slow drift in its
        /// peripheral lane, a nine-piece break, never Natasha's).</summary>
        internal bool PreviewV2 { get; set; }
        /// <summary>FlashOverlay.Clock timestamp when the 4 s dodge ring empties.</summary>
        internal long NatashaDodgeUntil { get; private set; }
        /// <summary>WPF FlashService.cs:6016: a fling threw the red flash away before its ring emptied.</summary>
        internal bool NatashaDodged { get; private set; }
        internal Panel? NatashaDodgeRing => _dodgeRing;

        /// <summary>WPF FlashService.cs:1887, 2042-2047, 3205-3234: top-right 34 DIP red dial draining over DodgeMs.</summary>
        internal void AttachNatashaRing()
        {
            if (_dodgeRing != null) return;
            const double d = 34, t = 4;
            NatashaDodgeUntil = FlashOverlay.Clock.GetTimestamp()
                + (long)(NatashasFavourite.DodgeMs / 1000.0 * FlashOverlay.Clock.TimestampFrequency);
            _dodgeArc = new() { Width = d, Height = d, StartAngle = -90, SweepAngle = 360,
                Stroke = new SolidColorBrush(Color.FromRgb(NatashasFavourite.R, NatashasFavourite.G, NatashasFavourite.B)), StrokeThickness = t };
            _dodgeRing = new Panel
            {
                Width = d, Height = d, Margin = new Thickness(10), IsHitTestVisible = false,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
                Children = { new global::Avalonia.Controls.Shapes.Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0x06, 0x0C)) }, _dodgeArc },
            };
            _card.Children.Add(_dodgeRing);
            if (OnCompositor)
            {
                // WPF FlashLayer.DrawDodgeRing (FlashLayer.cs:809-823) on a compositor flash: the dial is sized by the
                // picture, round-capped, its dark disc 3 px past the ring. Sized again as the picture lays out.
                _dodgeArc.StrokeLineCap = PenLineCap.Round;
                _dodgeArc.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center;
                _dodgeArc.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
                _image.PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) SizeLayerDodgeRing(); };
                SizeLayerDodgeRing();
            }
        }

        /// <summary>WPF FlashLayer.cs:815, 820, in device px: radius 6 % of the picture's short side, held to 12-22, stroke
        /// 0.24 of it, at least 3.</summary>
        internal static (double Radius, double Stroke) LayerDialSize(double fitW, double fitH)
        {
            var r = Math.Clamp(Math.Min(fitW, fitH) * 0.06, 12, 22);
            return (r, Math.Max(3, r * 0.24));
        }

        /// <summary>The layer dial for the picture's fit, in DIPs (WPF draws in px at the same numbers, dpi 1 = DIP).</summary>
        private void SizeLayerDodgeRing()
        {
            if (_dodgeRing is not { } ring || _dodgeArc is not { } arc) return;
            var fit = _image.Source is { } src && _image.Bounds.Width > 0 && _image.Bounds.Height > 0
                ? Stretch.Uniform.CalculateSize(_image.Bounds.Size, src.Size) : _image.Bounds.Size;
            // WPF's layer works in device pixels: size there, then back to this card's DIPs.
            var k = LookScale;
            var (r, stroke) = LayerDialSize(fit.Width * k, fit.Height * k);
            (r, stroke) = (r / k, stroke / k);
            arc.StrokeThickness = stroke;
            arc.Width = arc.Height = 2 * r + stroke;   // the arc's stroke is centred on radius r
            ring.Width = ring.Height = 2 * (r + 3 / k);
            ring.Margin = new Thickness(7 / k);          // centre r + 10 px in from the corner, as cx = fit.Right - r - 10
        }

        internal void HideDodgeRing() { if (_dodgeRing != null) _dodgeRing.IsVisible = false; }

        /// <summary>WPF FlashService.cs:725-744, 1989, 2006-2021, 3205-3234: lucky gold pulse,
        /// Natasha's two-pulse red halo blink, and the 4 s draining dodge ring on the shared BeatLoop.</summary>
        internal void StartLuckyPulse()
        {
            // WPF FlashLayer.cs:765-775: a compositor flash's Natasha cue is a red wash blinking ACROSS the picture for
            // its whole life (with or without a halo), and the halo holds still; the classic window blinks the halo.
            var wash = OnCompositor && IsNatasha;
            if ((!_look.LuckyPulse && !_look.NatashaBlink && _dodgeArc == null && !wash) || _pulse != null) return;
            if (wash && _natashaWash == null)
            {
                _natashaWash = new Border { Background = NatashaWashBrush, Opacity = 0, IsHitTestVisible = false };
                _picture.Children.Insert(_picture.Children.IndexOf(_whiten) + 1, _natashaWash);
            }
            _pulse = new ConditioningControlPanel.Avalonia.Helpers.BeatLoop(_glow, t =>
            {
                if (_natashaWash != null)
                    // Gentle Visuals: two 90 ms pulses are a flicker, so the wash stays dark (the halo and dial still show her).
                    _natashaWash.Opacity = Exit != null || global::ConditioningControlPanel.Services.Safety.GentleVisuals.On
                        ? 0 : NatashasFavourite.WashAlphaAt(t);
                if (_look.LuckyPulse) { var (blur, opacity) = FlashFxRules.LuckyPulseAt(_look.BlurRadius, t); SetGlow(blur, opacity); }
                else if (_look.NatashaBlink && !wash)
                {
                    var rest = _look.Opacity;
                    var peak = Math.Min(1.0, rest + 2.0 * NatashasFavourite.WashPeak);
                    SetGlow(_look.BlurRadius, rest + (peak - rest) * NatashasFavourite.BlinkAt(t));
                }
                if (_dodgeArc != null)
                {
                    if (_dodgeRing is { IsVisible: true })
                    {
                        var left = NatashasFavourite.DodgeLeft(t * 1000);
                        _dodgeArc.SweepAngle = 360 * left;
                        if (left <= 0) _dodgeRing.IsVisible = false;
                    }
                    if (_dodgeRing is not { IsVisible: true } && !_look.LuckyPulse && !_look.NatashaBlink && !wash) _pulse?.Stop();
                }
            });
            _pulse.Start();   // the shared 30 fps beat; it stops itself when the window closes
        }

        internal bool Pulsing => _pulse?.IsRunning == true;

        private Border? _natashaWash;
        /// <summary>The compositor flash's red wash (tests).</summary>
        internal Border? NatashaWash => _natashaWash;
        private static readonly IBrush NatashaWashBrush = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(
            Color.FromRgb(NatashasFavourite.R, NatashasFavourite.G, NatashasFavourite.B));

        /// <summary>The corner radius (DIPs) from Core <see cref="FlashCorners"/>: WPF rounds the glow card
        /// and clips the picture to it (FlashService.cs:1956-1966, 2020-2040, ApplyCornerClip :2411).</summary>
        internal double CornerRadiusDip { get; private set; }

        internal void ApplyCorners(double radius)
        {
            CornerRadiusDip = radius;
            _glow.CornerRadius = new CornerRadius(radius);
            ClipCorners();
        }

        /// <summary>WPF FlashLayer.cs:441-470 clips the picture, Glitch and TV whiten together,
        /// after drawing the glow. The clip follows the letterboxed picture, not the outer card.</summary>
        private void ClipCorners()
        {
            // Deck reshapes on every flip. Only the outer picture clip follows the new face.
            if (Deck != null && _image.Clip != null) _image.Clip = null;
            if (EntranceProgress < 1) { ClipEntrance(); return; }   // flying out of its bubble (FlashOverlayWindow.DeckEntrance.cs)
            if (CornerRadiusDip <= 0 || _image.Source is not { } src || _image.Bounds.Width <= 0 || _image.Bounds.Height <= 0)
            {
                _picture.Clip = null;
                return;
            }
            var box = _image.Bounds.Size;
            var fit = Deck != null ? box : Stretch.Uniform.CalculateSize(box, src.Size);   // a Deck card's face fills it
            var r = Math.Min(CornerRadiusDip, Math.Min(fit.Width, fit.Height) / 2);
            _picture.Clip = new RectangleGeometry(new Rect((box.Width - fit.Width) / 2, (box.Height - fit.Height) / 2, fit.Width, fit.Height), r, r);
        }

        /// <summary>Test seams: the picture's current transform (null before an exit), the glow, the
        /// whiten, the glitch slices and the sparks.</summary>
        internal Transform? PictureTransform => _card.RenderTransform as Transform;
        internal BoxShadows GlowShadow => _glow.BoxShadow;
        internal Geometry? PictureClip => _picture.Clip;
        internal double WhitenOpacity => _whiten.Opacity;
        internal Panel? Slices => _slices;
        internal Canvas? Sparks => _sparks;

        // Hydra bookkeeping (WPF FlashWindow.HydraGeneration / OriginalLifetimeMs / ExpiresAt / Monitor).
        internal int HydraGeneration { get; set; }
        internal bool Ambient { get; set; }
        internal TimeSpan Lifetime { get; set; }
        internal long SpawnedAt { get; set; }
        internal Screen? SpawnScreen { get; set; }
        /// <summary>The motion a hydra parent passes down (WPF inheritMotion), and the one this flash resolved.</summary>
        internal FlashMotionStyle? InheritMotion { get; set; }
        internal FlashMotionStyle MotionStyle { get; set; }
        /// <summary>Non-null while this lead picture still flies out of its bubble (FlashOverlay.StepDelivery).</summary>
        internal FlashOverlay.Delivered? Delivery { get; set; }

        /// <summary>--render-all only: the flash card art as a sample picture.</summary>
        internal FlashOverlayWindow()
            : this(new Bitmap(Helpers.ShippedAsset.Open("features/flash.png")))
        {
            Width = 400;
            Height = 300;
        }

        internal bool IsRemix { get; set; }
        internal void SetPicture(Bitmap picture)
        {
            _image.Source = picture;
            _image.InvalidateVisual(); // video frames reuse the same bitmap
        }
        internal object? Picture => _image.Source;

        public FlashOverlayWindow(Bitmap picture, string? path = null, bool ownsPicture = true, bool scrolller = false)
        {
            SourcePath = path;
            WindowDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Focusable = false;
            IsHitTestVisible = false;
            _image = new Image { Source = picture, Stretch = Stretch.Uniform };
            _image.SizeChanged += (_, _) => ClipCorners();
            _glow = new Border { Background = Brushes.Black, IsHitTestVisible = false };
            _whiten = new Border { Background = Brushes.White, Opacity = 0, IsHitTestVisible = false };
            _picture = new Panel { Children = { _image, _whiten } };
            // Centred, so the card is the letterboxed picture, not the window (as the bare Image was).
            _card = new Panel
            {
                Children = { _glow, _picture },
                RenderTransform = new TransformGroup { Children = { _dwellScale, _motionRotate } },
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            };
            // WPF FlashService.cs:2045-2059: mark the picture, sharing its motion and fade.
            if (scrolller || ScrolllerCreditRules.IsScrolllerMedia(path))
            {
                CreditMark = new ScrolllerCreditBadge { Margin = new Thickness(0, 0, 6, 4) };
                _card.Children.Add(CreditMark);
                CreditMark.SetShown(true);
            }
            _root = new Panel { Children = { _card } };
            Content = _root;
            Closed += (_, _) =>
            {
                _lifetimeTimer?.Stop(); _lifetimeTimer = null; StopFadeClock(); _closed = true; _image.Source = null;
                _pulse?.Stop();
                _gifTimer?.Stop(); _gifTimer = null;
                if (_gifFrames is { } frames && _ownsGifFrames) for (var i = 1; i < frames.Count; i++) frames[i].Dispose();
                _gifFrames = null;
                if (ownsPicture) picture.Dispose();
                DropDeckPictures();
            };
        }

        /// <summary>
        /// Fade in to <paramref name="alpha"/> over <paramref name="fade"/>, hold until
        /// <paramref name="lifetime"/> after spawn, fade out over <paramref name="fade"/>, close.
        /// Same envelope as WPF's heartbeat: ExpiresAt = spawn + lifetime, ramps inside it.
        /// <paramref name="fadeIn"/> overrides the way in only (a bubble's delivered picture).
        /// </summary>
        public void Run(double alpha, TimeSpan fade, TimeSpan lifetime, TimeSpan? fadeIn = null)
        {
            if (_closed || Exit != null || Shatter != null || DeckShatter != null) return;
            var s = CoreSettings.Current;
            _alpha = Math.Clamp(alpha, 0, 1);
            _fade = fade;
            _fadeIn = fadeIn;
            _opacityAtRun = s.FlashOpacity;
            _fadeDurationAtRun = s.FadeDuration;
            _fadeAlpha = 0;
            IsFadingOut = false;
            SetDisplayedAlpha(0);
            _expiresAt = FlashOverlay.Clock.GetTimestamp() + (long)(lifetime.TotalSeconds * FlashOverlay.Clock.TimestampFrequency);
            StartFadeClock();
            ScheduleExpiry();
        }

        private TimeSpan? _fadeIn;

        private void StartFadeClock()
        {
            _fadeTimer?.Stop();
            _lastFadeTick = FlashOverlay.Clock.GetTimestamp();
            _lastFadeWall = System.Diagnostics.Stopwatch.GetTimestamp();
            _fadeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => FadeFrame(fromTimer: true));
            _fadeTimer.Start();
        }

        internal void StopFadeClock() { _fadeTimer?.Stop(); _fadeTimer = null; }

        private void SyncLiveSettings()
        {
            if (_opacityAtRun < 0) return;
            var s = CoreSettings.Current;
            if (s.FlashOpacity != _opacityAtRun) { _opacityAtRun = s.FlashOpacity; _alpha = Math.Clamp(s.FlashOpacity / 100.0, 0, 1); }
            if (s.FadeDuration != _fadeDurationAtRun) { _fadeDurationAtRun = s.FadeDuration; _fade = TimeSpan.FromSeconds(s.FadeDuration * FlashPlacement.FadeSecondsPerPercent); }
        }

        /// <summary>WPF FlashService.cs:3496-3502: skip sub-epsilon opacity writes, always land exact target and 0.</summary>
        internal static bool ShouldWriteAlpha(double last, double next, double target, double epsilon = FadeAlphaEpsilon) =>
            !double.IsNaN(next) && (next <= 0.0 || Math.Abs(next - target) <= 1e-9 || Math.Abs(next - last) >= epsilon);

        /// <summary>WPF FlashService.cs:3555-3647: one live fade step on real elapsed time, quantised to 1/32 steps.</summary>
        internal void FadeFrame() => FadeFrame(fromTimer: false);

        private void FadeFrame(bool fromTimer)
        {
            if (_closed || Exit != null || Shatter != null || DeckShatter != null) { StopFadeClock(); return; }
            var now = FlashOverlay.Clock.GetTimestamp();
            var wallNow = System.Diagnostics.Stopwatch.GetTimestamp();
            var dt = FlashOverlay.Clock.GetElapsedTime(_lastFadeTick, now).TotalSeconds;
            _lastFadeTick = now;
            if (fromTimer && dt <= 0) dt = System.Diagnostics.Stopwatch.GetElapsedTime(_lastFadeWall, wallNow).TotalSeconds;
            _lastFadeWall = wallNow;
            // WPF Heartbeat_Render (FlashService.cs:3546): clamp after a stall so the ramp cannot jump.
            dt = Math.Clamp(dt, 0, 0.1);

            SyncLiveSettings();
            if (!IsFadingOut && _expiresAt > 0 && now >= _expiresAt) { _lifetimeTimer?.Stop(); _lifetimeTimer = null; IsFadingOut = true; }

            var target = IsFadingOut ? 0.0 : _alpha;
            var fadeSeconds = ConditioningControlPanel.Services.Safety.GentleVisuals.Fade((!IsFadingOut && _fadeIn is { } fadeIn ? fadeIn : _fade).TotalSeconds);
            var step = fadeSeconds > 0 ? dt / fadeSeconds : 1.0;
            var next = target > _fadeAlpha ? Math.Min(target, _fadeAlpha + step)
                : target < _fadeAlpha ? Math.Max(target, _fadeAlpha - step) : _fadeAlpha;
            if (next != _fadeAlpha)
            {
                _fadeAlpha = next;
                if (ShouldWriteAlpha(DisplayedAlpha, _fadeAlpha, target)) SetDisplayedAlpha(_fadeAlpha);
            }

            if (IsFadingOut && _fadeAlpha <= 0)
            {
                if (DisplayedAlpha > 0) SetDisplayedAlpha(0);
                StopFadeClock();
                Close();
            }
        }
    }
}
