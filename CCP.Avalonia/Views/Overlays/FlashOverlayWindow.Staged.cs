using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Compositor;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// A flash on the screen's shared stage (<see cref="SharedOverlayHost"/>), the twin of WPF's
    /// compositor path: <c>new FlashWindow { UsesLayer = true }</c> (FlashService.cs:1769-1773) is a
    /// state bag that is never shown, and the picture is a <c>FlashLayer</c> item on the one host per
    /// monitor at <see cref="CompositorLayers.Flash"/> (FlashLayer.cs:227). Here the same: this window
    /// keeps the per-flash state (lifetime, fade, motion, deck, gaze, hydra) and is never shown or
    /// mapped, while its picture tree rides a <see cref="StageInputSlot"/> on the stage. So a clickable,
    /// glowing, gazed or moving flash stacks exactly as WPF's: under subliminal cards, bubbles, the
    /// spiral and the pink tint, and with the stage below a playing video (#497) unless a Deeper band
    /// lifts it.
    ///
    /// <para>Clicks: WPF's host is click-through and a global mouse hook hit-tests the layer flashes
    /// (FlashService.cs:2648-2720). Here the stage takes input only over the clickable flashes'
    /// rects (<see cref="SharedOverlayHost.SetInputRects"/>: an X11 input shape, the cursor-polled
    /// click-through toggle on Windows), and a bubble over the flash keeps the click (#1416).</para>
    /// </summary>
    internal sealed partial class FlashOverlayWindow
    {
        private SharedOverlayHost.Lease? _stageLease;
        private StageInputSlot? _slot;
        private Window? _stageWindow;
        private PixelRect _stageBounds;
        private double _stageScaling = 1;
        private PixelPoint _stagePos;
        private bool _stageShown;

        /// <summary>The flash is a compositor item (staged on the unified host): its credit wears the layer look.</summary>
        internal bool OnCompositor { get; private set; }

        /// <summary>The picture rides the shared stage; this window is never shown.</summary>
        internal bool Staged => _slot != null;

        /// <summary>The stage window carrying this flash, or null.</summary>
        internal Window? StageWindow => _stageWindow;

        /// <summary>The stage child holding the picture (tests, stills).</summary>
        internal Control? StageSlot => _slot;

        /// <summary>The monitor the stage covers, in screen px.</summary>
        internal PixelRect StageBounds => _stageBounds;

        /// <summary>Where the pointer lands: the stage slot when staged, else this window.</summary>
        internal InputElement HitTarget => (InputElement?)_slot ?? this;

        /// <summary>The flash takes the mouse now (clickable and not leaving).</summary>
        internal bool TakesClicks { get; private set; }

        /// <summary>Top-left in screen px. Staged, it places the slot on the stage instead of moving a window.</summary>
        internal new PixelPoint Position
        {
            get => _slot != null ? _stagePos : base.Position;
            set
            {
                if (_slot == null) { base.Position = value; return; }
                _stagePos = value;
                PlaceSlot();
            }
        }

        /// <summary>The scaling of the monitor this flash is on (staged: the stage's screen).</summary>
        internal new double DesktopScaling => _slot != null ? _stageScaling : base.DesktopScaling;

        /// <summary>On screen: shown, and for a staged flash its slot is up on a live stage.</summary>
        internal new bool IsVisible => _slot != null ? _stageShown && _stageWindow?.IsVisible == true : base.IsVisible;

        /// <summary>Staged: put the slot up and lift the stage (as <see cref="SharedOverlayHost.Lease.Raise"/>
        /// always does for a hosted item); else the classic window maps.</summary>
        internal new void Show()
        {
            if (_slot == null) { base.Show(); return; }
            _stageShown = true;
            _slot.IsVisible = true;
            // WPF #497: with a video up the stage already sits under it (born seated, ReassertVideoOrder); raising here would bury the clip.
            if (SubliminalOverlay.VideoWindowCount() == 0) _stageLease?.Raise();
        }

        /// <summary>Move this flash's picture onto the stage of <paramref name="screen"/>. Call before
        /// <see cref="MakeClickable"/> and the deck hooks, so their pointer handlers land on the slot.
        /// False when the platform refuses a stage: the caller keeps the classic window.</summary>
        internal bool TryStage(PixelRect screen, double scaling, PixelRect windowRect, bool unified)
        {
            if (_slot != null || _closed) return _slot != null;
            var lease = SharedOverlayHost.Acquire(screen);
            if (lease == null) return false;
            if (TopLevel.GetTopLevel(lease.Canvas) is not Window stage) { lease.Dispose(); return false; }
            var k = stage.IsVisible && stage.DesktopScaling > 0 ? stage.DesktopScaling : (scaling > 0 ? scaling : 1);
            Content = null;
            _slot = new StageInputSlot
            {
                // WPF FlashLayer.ZIndex (CompositorLayers.Flash); legacy solid mode keeps its 1000 under the cards' 1200.
                ZIndex = unified ? CompositorLayers.Flash : 1000,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform(),
                IsHitTestVisible = false,
                IsVisible = false,
                Children = { _root },
            };
            // #2001: Avalonia's compositor pushes a visual's opacity before its own render options.
            // Set the option on the parent so the backing, image and custom Skia Deck frame are
            // composited together, then faded once. Keep the card's internal effects per-paint.
            RenderOptions.SetRequiresFullOpacityHandling(_slot, true);
            RenderOptions.SetRequiresFullOpacityHandling(_card, false);
            _root.Opacity = DisplayedAlpha;   // the flash's alpha fades the picture tree, never the slot (ApplyAlpha)
            (_stageLease, _stageWindow, _stageBounds, _stageScaling) = (lease, stage, screen, k);
            // WPF draws a compositor flash's credit as bare shadowed words (FlashLayer.DrawCredit); the pill is the
            // classic window's (FlashService.cs:2057-2067). Legacy solid mode keeps the pill, as WPF's !useLayer.
            OnCompositor = unified;
            if (unified) CreditMark?.UseLayerLook();
            Width = windowRect.Width / k;
            Height = windowRect.Height / k;
            _stagePos = windowRect.Position;
            PlaceSlot();
            lease.Canvas.Children.Add(_slot);
            // A panic sweep or a display change may close the stage under a live flash: the flash goes with it.
            stage.Closed += OnStageClosed;
            stage.ScalingChanged += OnStageScalingChanged;
            Closed += (_, _) => Unstage();
            return true;
        }

        private SharedOverlayHost.Lease? _warmStage;
        private PixelRect _warmBounds;

        /// <summary>A press on a draggable flash may be the one that pops it: have its monitor's stage up by then.</summary>
        private void WarmLeaveStage()
        {
            if (Staged || !FlashOverlay.DesktopDrags.Contains(this) || FlashOverlay.AnchorAboveFlashes) return;
            if (LeaveScreen() is not { } screen || (_warmStage != null && _warmBounds == screen.Bounds)) return;
            if (_warmStage == null) Closed += (_, _) => DropWarmStage();
            DropWarmStage();
            (_warmStage, _warmBounds) = (SharedOverlayHost.Acquire(screen.Bounds), screen.Bounds);
            FlashOverlay.SeatDrags(new Window[] { this }, _ => { });
        }

        private void DropWarmStage() { _warmStage?.Dispose(); _warmStage = null; }

        /// <summary>The monitor that holds the whole picture, or null while it lies across two.</summary>
        private global::Avalonia.Platform.Screen? LeaveScreen()
        {
            var k = base.DesktopScaling > 0 ? base.DesktopScaling : 1;
            var size = PixelSize.FromSize(ClientSize, k);
            var at = base.Position;
            var pad = GlowPadPx + 1;
            foreach (var s in Features.ScreenList.Enumerate(this))
                if (at.X + pad >= s.Bounds.X && at.Y + pad >= s.Bounds.Y
                    && at.X + size.Width - pad <= s.Bounds.Right && at.Y + size.Height - pad <= s.Bounds.Bottom) return s;
            return null;
        }

        /// <summary>A draggable flash leaves on the stage, like every other flash. Its own window clips at the picture, so the
        /// exit had to move and enlarge that window first, and the picture showed up at the window's old corner until the
        /// next frame (ccp-bugs #2012, #2034). The picture keeps its place; across two monitors it leaves in its window.</summary>
        private void LeaveOnStage()
        {
            if (Staged || _closed || !base.IsVisible || !FlashOverlay.DesktopDrags.Contains(this) || FlashOverlay.AnchorAboveFlashes) return;
            if (LeaveScreen() is not { } screen) return;
            var k = base.DesktopScaling > 0 ? base.DesktopScaling : 1;
            var rect = new PixelRect(base.Position, PixelSize.FromSize(ClientSize, k));
            foreach (var layer in new[] { DeckLookFace, DeckLookSparks }) if (layer != null) layer.Moving = true;
            bool moved;
            try { moved = TryStage(screen.Bounds, screen.Scaling, rect, CoreSettings.Current.UnifiedOverlayHost); }
            finally { foreach (var layer in new[] { DeckLookFace, DeckLookSparks }) if (layer != null) layer.Moving = false; }
            if (!moved) return;
            DropWarmStage();
            FlashOverlay.DesktopDrags.Remove(this);
            _stageShown = true;
            _slot!.IsVisible = true;
            _stageWindow!.UpdateLayout();   // the exits read the picture's place right away
            X11Overlay.SetClickThrough(this, true);
            // The empty window goes once the stage has drawn the picture; hidden now, it would leave a blank frame.
            DispatcherTimer.RunOnce(() => { if (!_closed) base.Hide(); }, TimeSpan.FromMilliseconds(60));
        }

        private void OnStageClosed(object? sender, EventArgs e) => Close();

        private void OnStageScalingChanged(object? sender, EventArgs e)
        {
            if (_slot == null || _stageWindow is not { } stage) return;
            var next = stage.DesktopScaling > 0 ? stage.DesktopScaling : 1;
            if (Math.Abs(next - _stageScaling) < 1e-6) return;
            var prev = _stageScaling;
            _stageScaling = next;
            Width = Width * prev / next;
            Height = Height * prev / next;
            PlaceSlot();
        }

        private void Unstage()
        {
            if (_slot is not { } slot) return;
            _stageShown = false;
            if (_stageWindow is { } stage)
            {
                stage.Closed -= OnStageClosed;
                stage.ScalingChanged -= OnStageScalingChanged;
            }
            if (_stageLease is { } lease)
            {
                lease.Canvas.Children.Remove(slot);
                lease.Dispose();
            }
            _stageLease = null;
            TakesClicks = false;
            FlashOverlay.RefreshStageInput();
        }

        /// <summary>The slot's place and size on the stage, in its DIPs (screen px / scaling).</summary>
        private void PlaceSlot()
        {
            if (_slot is not { } slot) return;
            var k = _stageScaling;
            // The stage is a monitor-sized Grid. Moving by margin would remeasure the
            // entire Grid on each beat. Keep the same physical origin as StageInputRect.
            var offset = (TranslateTransform)slot.RenderTransform!;
            offset.X = (_stagePos.X - _stageBounds.X) / k;
            offset.Y = (_stagePos.Y - _stageBounds.Y) / k;
            if (slot.Width != Width) slot.Width = Width;
            if (slot.Height != Height) slot.Height = Height;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (_slot != null && (change.Property == WidthProperty || change.Property == HeightProperty)) PlaceSlot();
        }

        /// <summary>The flash's own alpha: staged, the picture tree's opacity inside its slot (a pop's sparks ride the
        /// slot beside it at their own alpha, as WPF FlashLayer.cs:826-840 draws them outside the item's faded draw);
        /// classic, the window's compositor alpha.</summary>
        private void ApplyAlpha(double alpha)
        {
            if (_slot != null) _root.Opacity = alpha;
            else X11Overlay.SetOpacity(this, alpha);
        }

        /// <summary>The flash stops taking the mouse (a pop, an exit, a break).</summary>
        private void StopTakingClicks()
        {
            IsHitTestVisible = false;
            TakesClicks = false;
            if (_slot != null)
            {
                _slot.IsHitTestVisible = false;
                FlashOverlay.RefreshStageInput();
            }
            else X11Overlay.SetClickThrough(this, true);
        }

        /// <summary>Raise this card over the other flashes (WPF FlashLayer.BringToFront): staged, last child
        /// of its layer draws on top; classic, the window goes to the front.</summary>
        internal void BringToFront()
        {
            if (_slot is { } slot && _stageLease is { } lease)
            {
                var children = lease.Canvas.Children;
                if (children.Count > 0 && ReferenceEquals(children[children.Count - 1], slot)) return;
                // A detach disposes the card's drawing resources. Only the order changes.
                var index = children.IndexOf(slot);
                if (index >= 0) children.Move(index, children.Count - 1);
                return;
            }
            if (!FlashOverlay.DesktopDrags.Contains(this)) X11Overlay.Raise(this);
            else if (!FlashOverlay.AnchorAboveFlashes)
                FlashOverlay.SeatDrags(new Window[] { this }, w => X11Overlay.Raise(w));   // over the other flashes, under the filter
        }

        private PixelRect? _pictureLocal, _motionLocal;

        /// <summary>Where the flash takes the mouse now, in stage px, or null: a deck card's box, a pendulum's swept box
        /// (<see cref="StageMotionInput"/>), else the picture, all riding the slot as it drifts (WPF FlashLayer hit-tests
        /// the item's live rect).</summary>
        internal PixelRect? StageInputRect(PixelRect pictureRect)
        {
            if (_slot == null || !TakesClicks || !_stageShown) return null;
            var local = DeckInputPx is { Length: > 0 } d ? d[0]
                : _motionLocal ?? (_pictureLocal ??= new PixelRect(pictureRect.X - _stagePos.X, pictureRect.Y - _stagePos.Y, pictureRect.Width, pictureRect.Height));
            return new PixelRect(_stagePos.X - _stageBounds.X + local.X, _stagePos.Y - _stageBounds.Y + local.Y, local.Width, local.Height);
        }

        /// <summary>A staged pendulum's window-relative input box (the classic window sets its own input shape).</summary>
        internal void StageMotionInput(PixelRect local) => _motionLocal = local;

        /// <summary>A press on the stage in desktop px: the stage covers its screen's bounds at its scaling.</summary>
        internal PixelPoint StagePoint(global::Avalonia.Input.PointerEventArgs e)
        {
            var p = e.GetPosition(_stageWindow);
            return new PixelPoint(_stageBounds.X + (int)(p.X * _stageScaling), _stageBounds.Y + (int)(p.Y * _stageScaling));
        }
    }

    /// <summary>A stage child that may take the pointer (a clickable flash). Every other stage child is
    /// made hit-test invisible by <see cref="SharedOverlayHost"/>, so only these and the stage window itself
    /// (the bubbles' handlers) ever see a press.</summary>
    internal sealed class StageInputSlot : Panel { }
}
