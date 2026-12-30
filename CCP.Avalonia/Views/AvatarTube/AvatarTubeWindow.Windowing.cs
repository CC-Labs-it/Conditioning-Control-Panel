// PORTED from ConditioningControlPanel/AvatarTube/AvatarTubeWindow.Windowing.cs: attach/detach,
// the attached dock beside the shell, the detached drag and the saved placement.
//
// Coordinates: Avalonia's Window.Position is PHYSICAL px (WPF Left/Top were DIPs). Docking works in
// px throughout, as WPF's physical route did (GetWindowRect/SetWindowPos). The saved
// AvatarTubeLeft/Top stay in WPF's DIPs, so a WPF-written file reads unchanged: px = dip * DesktopScaling.
//
// Painted mod-art bounds and right-dock frame mirroring follow WPF Windowing.cs:873-894,1034-1160.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.AvatarTubeLayout;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        private const double DesignHeight = 1020;   // WPF Windowing.cs:42 (the 780x1080 canvas is fitted into it)
        private const double TubeArtLeftPadding = 239;   // WPF Windowing.cs:88
        private const double VerticalOffset = 20;        // WPF Windowing.cs:91
        private const double DockDaylight = 3;           // WPF Windowing.cs:1079

        private double _scaleFactor = 1.0;
        private const double MinScale = 0.5;    // WPF Windowing.cs:106-108
        private const double MaxScale = 1.5;
        private const double ScaleStep = 0.25;
        private double _currentScale = 1.0;
        internal double CurrentScale => _currentScale;
        private bool _restoringPlacement;
        private bool _restorePending = true;
        private bool _dockingReady;
        private int _openGeneration;
        private bool _artLayoutSubscribed;
        internal bool IsDockingReady => _dockingReady;
        internal bool IsArtLayoutSubscribed => _artLayoutSubscribed;
        internal bool HasCachedArtLayout => _lastArtLayout.HasValue;

        private void SetArtLayoutSubscription(bool subscribed)
        {
            if (_artLayoutSubscribed == subscribed) return;
            _artLayoutSubscribed = subscribed;
            if (subscribed) LayoutUpdated += OnTubeArtLayoutUpdated;
            else LayoutUpdated -= OnTubeArtLayoutUpdated;
        }

        private void FlushArtLayout()
        {
            if (_avatarSetsClosed || PlatformImpl == null || !IsVisible) return;
            SetArtLayoutSubscription(false);
            UpdateLayout();
            if (_dockingReady && !_avatarSetsClosed && PlatformImpl != null && IsVisible)
            {
                _lastArtLayout = CaptureArtLayout();
                SetArtLayoutSubscription(true);
            }
        }

        public bool IsDetached => !_isAttached;

        /// <summary>The hero card's Detach chip (WPF MainWindow.Patreon.cs:1276). One sink, owned
        /// by the open tube, same shape as <see cref="OpenChatSink"/>.</summary>
        internal static volatile Action? ToggleDetachedSink;

        private Control[] DragSurfaces() => new Control[]
        {
            // Not the speech bubble: it is its own window now (WPF's bubble window is no drag surface).
            _avatarBorder, this.FindControl<Border>("TitleBox")!, _imgTubeFrame, Tube3dBackImage,
        };

        private void InitWindowing()
        {
            if (this.FindControl<MenuItem>("MenuItemDetach") is { } detach) detach.Click += (_, _) => Detach();
            else Log.Warning("AvatarTubeWindow: MenuItemDetach not found");
            if (this.FindControl<MenuItem>("MenuItemAttach") is { } attach) attach.Click += (_, _) => AttachFromMenu();
            else Log.Warning("AvatarTubeWindow: MenuItemAttach not found");
            foreach (var c in DragSurfaces()) c.PointerPressed += OnDragPointerPressed;
            // The WM owns the drag, so the release may never reach us: the first pointer event
            // after it (release, or the next enter/move) saves where she ended up.
            PointerMoved += OnDetachedDrag;
            PointerCaptureLost += (_, e) =>
            {
                if (e.Pointer == _dragPointer) FinishDetachedDrag();
            };
            PointerReleased += (_, e) =>
            {
                if (e.Pointer == _dragPointer && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    FinishDetachedDrag();
                else if (_dragPointer == null) PersistTubePlacement();
            };
            PointerEntered += (_, _) => { if (_dragPointer == null) PersistTubePlacement(); };
            // A window mapped on a scaled screen first reports DesktopScaling 1 (seen live on KWin);
            // the placement is redone once the real scaling arrives.
            ScalingChanged += (_, _) =>
            {
                FitToScreen();
                FlushArtLayout();
                UpdatePosition();
                RestoreSavedPlacement();
            };
            if (_parentWindow != null)
            {
                _parentWindow.PositionChanged += OnParentPositionChanged;
                _parentWindow.PropertyChanged += OnParentPropertyChanged;
                // A press on main may start a WM move that X11 WMs only report at its end (FollowDrag.cs).
                _parentWindow.AddHandler(PointerPressedEvent, OnParentPointerPressedForFollow, RoutingStrategies.Tunnel, handledEventsToo: true);
            }
            AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                if (_isAttached || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
                e.Handled = true;
                StepScale(e.Delta.Y > 0 ? ScaleStep : -ScaleStep);
            }, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (_isAttached || e.Key is not (Key.Up or Key.Down)) return;
                e.Handled = true;
                StepScale(e.Key == Key.Up ? ScaleStep : -ScaleStep);
            }, RoutingStrategies.Tunnel);
            PropertyChanged += (_, e) =>
            {
                if (e.Property != IsVisibleProperty) return;
                if (IsVisible)
                {
                    // Show() sets IsVisible before it reads Width and Height for the size the window opens at, so a fit
                    // made here is the size she maps with. The fit used to come in OnOpened, after the window was up at
                    // the whole 780x1080 canvas, which left a resize on its way while she docked (see CheckFittedSize).
                    FitToScreen();
                    return;
                }
                FinishDetachedDrag();
                _openGeneration++;
                _sizeCheckGeneration++;
                _dockingReady = false;
                _lastArtLayout = null;
                SetArtLayoutSubscription(false);
                RestoreMadeRoom();
            };
            ApplyModeChrome();
            InitInputShape();
            if (!_isAttached) ApplyX11OverrideRedirectMode();
        }

        private void ReleaseWindowing()
        {
            _openGeneration++;
            _dockingReady = false;
            _lastArtLayout = null;
            SetArtLayoutSubscription(false);
            RestoreMadeRoom();
            ReleaseInputShape();
            if (ToggleDetachedSink == (Action)ToggleDetached) ToggleDetachedSink = null;
            StopFollowPoll();
            if (_parentWindow == null) return;
            _parentWindow.PositionChanged -= OnParentPositionChanged;
            _parentWindow.PropertyChanged -= OnParentPropertyChanged;
            _parentWindow.RemoveHandler(PointerPressedEvent, OnParentPointerPressedForFollow);
        }

        private void OnWindowingOpened()
        {
            var openGen = ++_openGeneration;
            SetArtLayoutSubscription(false);
            _dockingReady = false;
            _lastArtLayout = null;
            _makeRoom.Rearm();
            FitToScreen();
            if (!_isAttached) ApplyX11OverrideRedirectMode();
            // Width/Height settle on layout and RefreshTubeLayout runs later in OnOpened; wait for
            // the fitted layout before measuring art insets and claiming MakeRoom (WPF xaml.cs:606-614).
            Dispatcher.UIThread.Post(() =>
            {
                if (openGen != _openGeneration || _avatarSetsClosed || PlatformImpl == null || !IsVisible) return;
                try
                {
                    UpdateLayout();
                    if (openGen != _openGeneration || _avatarSetsClosed || PlatformImpl == null || !IsVisible) return;
                    _dockingReady = true;
                    _lastArtLayout = null;
                    if (_parentWindow == null || _parentWindow.PlatformImpl != null)
                        OnTubeArtLayoutUpdated(this, EventArgs.Empty);
                    if (openGen == _openGeneration && !_avatarSetsClosed && PlatformImpl != null && IsVisible)
                        SetArtLayoutSubscription(true);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "AvatarTubeWindow: deferred open layout failed");
                }
            }, DispatcherPriority.Loaded);
        }

        private void OnParentPositionChanged(object? s, PixelPointEventArgs e)
        {
            NoteParentPositionReported();
            UpdatePosition();
        }

        private void OnParentPropertyChanged(object? s, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == ClientSizeProperty || e.Property == WindowStateProperty) UpdatePosition();
        }

        /// <summary>The user's own detach / attach (the hero card's chip): with the 3D tube it plays the one-shot.</summary>
        public void ToggleDetached() { if (_isAttached) Detach(); else Attach(); }

        /// <summary>WPF MenuItemAttach_Click (ChatInput.cs:999-1016): bring main back first.</summary>
        internal void AttachFromMenu()
        {
            if (_parentWindow is { } p)
            {
                p.Show();
                p.WindowState = WindowState.Normal;
                p.Activate();
            }
            Attach();
        }

        private bool _chaosRunActive, _reattachAfterChaos, _hiddenForChaos;

        // WPF AvatarTubeWindow.Windowing.cs:1624-1688.
        public void SetChaosRunActive(bool active) => RunOnAvatar(() =>
        {
            if (_chaosRunActive == active) return;
            _chaosRunActive = active;
            try
            {
                if (active)
                {
                    if (Views.Chaos.ChaosHubWindow.IsStoryModeEnabled &&
                        Views.Chaos.ChaosRunHost.ActiveMode == ConditioningControlPanel.Services.Chaos.ChaosPlayMode.Story)
                    {
                        _hiddenForChaos = IsVisible;
                        if (_hiddenForChaos) Hide();
                    }
                    else if (_isAttached)
                    {
                        _reattachAfterChaos = true;
                        SetAttached(false);
                        var screen = Screens.Primary;
                        if (screen != null)
                        {
                            var wa = screen.WorkingArea;
                            var margin = (int)Math.Round(12 * screen.Scaling);
                            Position = new PixelPoint(wa.X + margin, wa.Bottom - (int)Math.Round(Math.Max(120, Bounds.Height) * screen.Scaling) - margin);
                        }
                    }
                }
                else
                {
                    if (_hiddenForChaos) { _hiddenForChaos = false; Show(); }
                    if (_reattachAfterChaos) { _reattachAfterChaos = false; SetAttached(true); }
                }
            }
            catch (Exception ex) { Log.Debug("Chaos companion handoff: {E}", ex.Message); }
        });

        /// <summary>WPF Detach (Windowing.cs:2260-2307): a hand-made detach says so; the automatic ones
        /// (a Chaos run, the bubble egg) call <see cref="SetAttached"/> and stay quiet, as WPF's silent: true.
        /// The user's detach plays the 3D tube's one-shot; code moves call SetAttached directly and cut.</summary>
        public void Detach() => RunOnAvatar(() =>
        {
            if (!_isAttached) return;
            SetAttached(false, user: true);
            Giggle("I'm free! Ctrl+scroll to resize!");
        });

        /// <summary>WPF Attach (Windowing.cs:2321-2386).</summary>
        public void Attach() => RunOnAvatar(() =>
        {
            if (_isAttached) return;
            SetAttached(true, user: true);
            Giggle("Back home~");
        });

        /// <summary>WPF Detach/Attach (Windowing.cs:2182-2319): detach frees her where she is and makes
        /// her topmost; attach drops topmost and snaps back beside main. Both persist the mode.</summary>
        private void SetAttached(bool attached, bool user = false)
        {
            if (_isAttached == attached) return;
            if (!attached) { RestoreMadeRoom(); ApplyTubeArtFlip(false, holdTube3d: user && _t3On); }
            else _makeRoom.Rearm();
            _isAttached = attached;
            if (attached) FinishDetachedDrag();
            _restorePending = false;   // the user's own mode change wins over the saved one
            // WPF Windowing.cs:2352-2359: attach resets her to the base size (not saved).
            if (attached && _currentScale != 1.0) { _currentScale = 1.0; ApplyScale(); }
            _t3UserToggle = user;   // the 3D tube plays its one-shot only for the user's own toggle
            try { RefreshTubeGlass(); }
            finally { _t3UserToggle = false; }
            RefreshTubeLayout();
            ApplyModeChrome();
            if (attached)
            {
                // Flush the attached margins and glass before measuring insets, without firing a
                // duplicate UpdatePosition mid-UpdateLayout (which would see stale parent ClientSize).
                FlushArtLayout();
            }
            UpdatePosition();
            if (!attached) InputRect = null;   // free: no shell under her margin to protect
            ApplyX11OverrideRedirectMode();
            ApplyStacking();                   // owned by main when attached, free and Topmost when not
            ApplyBubbleStacking();             // the bubble rides in the tube's band (WPF DemoteSpeechBubble / ReassertTopmost)
            SyncSpeechPopupOpen();             // attached, it also goes with main
            SyncLegacyGifPause();              // detached keeps animating when parent minimizes (#744)
            RequestInputShape();
            Log.Information("Avatar tube {Mode}", attached ? "attached" : "detached");
            if (_restoringPlacement) return;
            CoreSettings.Current.AvatarTubeDetached = !attached;
            CoreSettings.Save();
        }

        /// <summary>Topmost, drag cursors, frame hit-testing and the menu, per WPF's mode switch and
        /// UpdateContextMenuForState (WPF Windowing.cs:2480-2507): Shrink/Grow/Dismiss only when free.</summary>
        private void ApplyModeChrome()
        {
            Topmost = !_isAttached;
            var cursor = new Cursor(_isAttached ? StandardCursorType.Arrow : StandardCursorType.SizeAll);
            foreach (var c in DragSurfaces()) c.Cursor = cursor;
            _imgTubeFrame.IsHitTestVisible = !_isAttached;
            Tube3dBackImage.IsHitTestVisible = !_isAttached;   // the 3D tube's body is a drag surface when free, as the drawing is
            if (this.FindControl<MenuItem>("MenuItemDetach") is { } d) d.IsVisible = _isAttached;
            if (this.FindControl<MenuItem>("MenuItemAttach") is { } a) a.IsVisible = !_isAttached;
            foreach (var n in new[] { "MenuItemShrink", "MenuItemGrow", "MenuItemDismiss" })
                if (this.FindControl<MenuItem>(n) is { } m) m.IsVisible = !_isAttached;
            if (!_isAttached) UpdateResizeMenuState();
        }

        /// <summary>WPF MenuItemShrink_Click / MenuItemGrow_Click (ChatInput.cs:1019-1052): a free
        /// tube steps 25% between 50% and 150%, then stays at least half on screen.</summary>
        internal void StepScale(double delta)
        {
            if (_isAttached) return;
            var next = Math.Clamp(_currentScale + delta, MinScale, MaxScale);
            if (next == _currentScale) return;
            _currentScale = next;
            ApplyScale();
            UpdateResizeMenuState();
            ClampOnScreen();
        }

        /// <summary>WPF ApplyScale (Windowing.cs:2456-2478): size from the screen fit times her
        /// scale; a free tube's scale is saved (#669), never during a restore.</summary>
        private void ApplyScale()
        {
            ApplyFittedSize();
            if (_isAttached || _restoringPlacement) return;
            if (CoreSettings.Current.AvatarTubeScale == _currentScale) return;
            CoreSettings.Current.AvatarTubeScale = _currentScale;
            CoreSettings.Save();
        }

        /// <summary>WPF UpdateResizeMenuState (Windowing.cs:2512-2530).</summary>
        private void UpdateResizeMenuState()
        {
            if (this.FindControl<MenuItem>("MenuItemShrink") is { } shrink)
            {
                shrink.IsEnabled = _currentScale > MinScale;
                shrink.Header = IconLabel.ForKey(shrink.IsEnabled ? "menu_shrink" : "menu_shrink_min");
                shrink.Foreground = shrink.IsEnabled ? global::Avalonia.Media.Brushes.White : global::Avalonia.Media.Brushes.Gray;
            }
            if (this.FindControl<MenuItem>("MenuItemGrow") is { } grow)
            {
                grow.IsEnabled = _currentScale < MaxScale;
                grow.Header = IconLabel.ForKey(grow.IsEnabled ? "menu_grow" : "menu_grow_max");
                grow.Foreground = grow.IsEnabled ? global::Avalonia.Media.Brushes.White : global::Avalonia.Media.Brushes.Gray;
            }
        }

        private void ApplyX11OverrideRedirectMode()
        {
            if (Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) != Platform.OverlayBackend.X11) return;
            bool wasVisible = IsVisible;
            if (Platform.X11Overlay.SetOverrideRedirectMode(this, !_isAttached, _isAttached ? _parentWindow : null) && wasVisible)
                _appliedShape = null;
        }

        /// <summary>WPF ClampAvatarPosition after a resize: at least half of her on a connected screen.</summary>
        private void ClampOnScreen()
        {
            if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
            var work = ToBox(screen.WorkingArea);
            var size = TubePixelSize;
            var (x, y) = TubeWindowMath.ClampDetached(Position.X, Math.Max(Position.Y, work.Y - size.Height / 2.0),
                size.Width, size.Height, work);
            var next = new PixelPoint(x, y);
            Position = next;
            if (!_isAttached && Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) == Platform.OverlayBackend.X11)
                Platform.X11Overlay.MoveResize(this, new PixelRect(next, size));
        }

        private IPointer? _dragPointer;
        private Point _dragAnchor;
        internal bool DragByPointer { get; set; } = OperatingSystem.IsLinux();
        internal Func<(PixelPoint At, bool Pressed, bool Escape)?>? DragPointerReader { get; set; }

        private (PixelPoint At, bool Pressed, bool Escape)? ReadDragPointer()
        {
            if (DragPointerReader is { } reader) return reader();
            return Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) == Platform.OverlayBackend.X11
                ? Platform.X11Pointer.Read()
                : null;
        }

        private PixelPoint ReadWindowOrigin()
        {
            if (Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) == Platform.OverlayBackend.X11
                && Platform.X11Overlay.TryGetRootOrigin(this, out var rootOrigin))
                return rootOrigin;
            return Position;
        }

        /// <summary>Only painted parts start a drag. On Linux the WM can clamp the transparent
        /// top margin to the desktop edge, leaving the upper third unreachable.</summary>
        private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_isAttached || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            // While she can turn, a drag on HER turns her (AvatarTubeWindow.Turn.cs); the glass and the shell still move the tube.
            if (ReferenceEquals(sender, _avatarBorder) && CanTurn()) return;
            // The V1/V2 pill on TitleBox marks its press handled, so it never reaches here (WPF Windowing.cs:2557).
            _restorePending = false;   // she is being moved by hand now; the saved spot is stale
            if (!DragByPointer) { BeginMoveDrag(e); return; }
            if (_dragPointer != null) return;
            // Pair pointer and origin strictly from the same coordinate source.
            if (ReadDragPointer() is { } ptr)
            {
                var origin = ReadWindowOrigin();
                _dragAnchor = new Point((ptr.At.X - origin.X) / DesktopScaling, (ptr.At.Y - origin.Y) / DesktopScaling);
            }
            else
            {
                var press = this.PointToScreen(e.GetPosition(this));
                _dragAnchor = new Point((press.X - Position.X) / DesktopScaling, (press.Y - Position.Y) / DesktopScaling);
            }
            _dragPointer = e.Pointer;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        private void OnDetachedDrag(object? sender, PointerEventArgs e)
        {
            if (e.Pointer != _dragPointer || _isAttached || !IsVisible || PlatformImpl == null) return;
            var pointer = ReadDragPointer();
            if (pointer is { Pressed: false } || (pointer == null && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
            {
                FinishDetachedDrag();
                return;
            }
            if (ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.RenderQuiesced) return;
            var point = pointer?.At ?? this.PointToScreen(e.GetPosition(this));
            var next = new PixelPoint(point.X - (int)Math.Round(_dragAnchor.X * DesktopScaling),
                point.Y - (int)Math.Round(_dragAnchor.Y * DesktopScaling));
            Position = next;
            if (!_isAttached && Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) == Platform.OverlayBackend.X11)
                Platform.X11Overlay.MoveResize(this, new PixelRect(next, TubePixelSize));
            e.Handled = true;
        }

        private void FinishDetachedDrag()
        {
            if (_dragPointer is not { } pointer) return;
            _dragPointer = null;
            if (ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
            if (_isAttached || !IsVisible || PlatformImpl == null || _avatarSetsClosed) return;
            FitToScreen();
            ClampOnScreen();
            PersistTubePlacement();
        }

        /// <summary>WPF PersistTubePlacement (on mouse-up). DIPs of the screen she is on, so a
        /// WPF-written file and a mixed-DPI desk both read back right.</summary>
        internal void PersistTubePlacement()
        {
            if (_possessionHome != null || _eggHome != null || _isAttached || _restoringPlacement || _restorePending || !IsVisible) return;
            var k = Screens.ScreenFromWindow(this)?.Scaling ?? DesktopScaling;
            var s = CoreSettings.Current;
            double left = Position.X / k, top = Position.Y / k;
            if (Math.Abs(left - s.AvatarTubeLeft) < 0.5 && Math.Abs(top - s.AvatarTubeTop) < 0.5) return;
            s.AvatarTubeLeft = left;
            s.AvatarTubeTop = top;
            CoreSettings.Save();
        }

        /// <summary>The work area (px) and scaling of the monitor a window is on, or null (a seam: tests stand in for a
        /// desk of two monitors).</summary>
        internal Func<Window, (PixelRect Work, double Scaling)?> TubeMonitorOf { get; set; } = static w =>
            (w.Screens.ScreenFromWindow(w) ?? w.Screens.Primary) is { } sc ? (sc.WorkingArea, sc.Scaling) : null;

        /// <summary>The fit for a monitor: WPF CalculateScaleFactor, 85 % of its work area's height and 30 % of its
        /// width in DIPs, 0.4 to 1.</summary>
        internal static double FitScaleFor(PixelRect work, double scaling)
        {
            if (!(scaling > 0)) scaling = 1;
            return TubeWindowMath.FitScale(work.Width / scaling, work.Height / scaling);
        }

        /// <summary>The art scale the canvas is fitted with (tests).</summary>
        internal double FitScaleFactor => _scaleFactor;

        /// <summary>WPF CalculateScaleFactor: size the canvas to the work area of the monitor she is ON (WPF measures the
        /// tube's own monitor at load and again after every DPI change it swallowed). Attached that is main's monitor, as
        /// she docks beside main; detached it is her own (it was main's here, so a detached tube on another monitor than
        /// main changed size on every show).</summary>
        private void FitToScreen()
        {
            var who = _isAttached && _parentWindow?.PlatformImpl != null ? _parentWindow : this;
            if (TubeMonitorOf(who) is not { } monitor) return;
            SetFit(FitScaleFor(monitor.Work, monitor.Scaling));
        }

        private void SetFit(double fit)
        {
            _scaleFactor = fit;
            ApplyFittedSize();
        }

        /// <summary>Gives the window the fitted size. A size already within a pixel's rounding of it is left alone: the
        /// platform rounded what it was given, and writing the figure again would send a second resize for nothing, on
        /// its way while she docks.</summary>
        private void ApplyFittedSize()
        {
            var want = FittedSize;
            if (double.IsNaN(Width) || Math.Abs(Width - want.Width) >= 1) Width = want.Width;
            if (double.IsNaN(Height) || Math.Abs(Height - want.Height) >= 1) Height = want.Height;
            CheckFittedSizeSoon();
        }

        // The size check. On X11 the window manager can put her back at the size her window had before a fit. Avalonia's
        // X11 backend writes the size hints again from the size it last heard back from the server whenever one of them
        // changes (the first Position set is such a change), and for a window that cannot be resized those hints say
        // minimum = maximum, so a resize that is still on its way gets undone. That is how 7.5.0 docked her at the whole
        // 780x1080 canvas on X11: fitted to 410x536 on a 1366x768 screen, stretched back 55 ms later by the first dock,
        // over the rail's Settings and EMI buttons and off the bottom of the screen. She is fitted before the window maps
        // now, so the first dock has no resize under way, and this check is the net under every later fit (main moved to
        // another monitor before her first dock, her own scale steps).
        private const int MaxSizeRepairs = 3;
        private const double SizeTolerance = 2;   // DIPs: the window rounds to whole pixels
        private static readonly TimeSpan SizeCheckDelay = TimeSpan.FromMilliseconds(300);
        private int _sizeCheckGeneration;

        /// <summary>How often she had to ask for her fitted size again (tests, and the log line).</summary>
        internal int SizeRepairs { get; private set; }

        /// <summary>Seam: the size the platform window really has, in DIPs (tests stand in for a window manager).</summary>
        internal Func<AvatarTubeWindow, Size> PlatformSizeOf { get; set; } = static w => w.ClientSize;

        /// <summary>The size the last fit and her scale ask for, in DIPs, on whole pixels the way the layout pass rounds a
        /// window's size up: a window sized before it maps then gets the very pixels one resized after the map got.</summary>
        internal Size FittedSize
        {
            get
            {
                var size = new Size(DesignWidth * _scaleFactor * _currentScale, DesignHeight * _scaleFactor * _currentScale);
                return UseLayoutRounding ? LayoutHelper.RoundLayoutSizeUp(size, LayoutHelper.GetLayoutScale(this)) : size;
            }
        }

        private void CheckFittedSizeSoon(int attempt = 1)
        {
            int gen = ++_sizeCheckGeneration;
            DispatcherTimer.RunOnce(() => { if (gen == _sizeCheckGeneration) CheckFittedSize(attempt); }, SizeCheckDelay);
        }

        /// <summary>Asks for the fitted size again when the window does not have it, at most <see cref="MaxSizeRepairs"/>
        /// times a fit (a tiling window manager decides her size itself and is left alone after that).</summary>
        internal void CheckFittedSize(int attempt = 1)
        {
            if (_avatarSetsClosed || PlatformImpl == null || !IsVisible) return;
            // Minimised (hers, or main's while she is docked to it) the window has no size to compare: the next fit checks.
            if (WindowState == WindowState.Minimized || (_isAttached && _parentWindow?.WindowState == WindowState.Minimized)) return;
            // A display change or an interactive move is still settling: look again once it has (WPF Windowing.cs:297).
            if (ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.RenderQuiesced) { CheckFittedSizeSoon(attempt); return; }
            var want = FittedSize;
            var have = PlatformSizeOf(this);
            if (Math.Abs(have.Width - want.Width) <= SizeTolerance && Math.Abs(have.Height - want.Height) <= SizeTolerance) return;
            if (attempt > MaxSizeRepairs)
            {
                Log.Warning("AvatarTube: the window stays {W:F0}x{H:F0}, the fit asks for {FW:F0}x{FH:F0}; left as the window manager has it",
                    have.Width, have.Height, want.Width, want.Height);
                return;
            }
            SizeRepairs++;
            Log.Warning("AvatarTube: the window is {W:F0}x{H:F0}, the fit asks for {FW:F0}x{FH:F0}; asking again ({N} of {Max})",
                have.Width, have.Height, want.Width, want.Height, attempt, MaxSizeRepairs);
            // Width and Height may still hold the fitted size (the resize never came back) or the size the window manager
            // forced (it did, and the window fed it into them): set both again and lay out, which sends the size once more.
            Width = want.Width;
            Height = want.Height;
            InvalidateMeasure();
            InvalidateArrange();
            CheckFittedSizeSoon(attempt + 1);
        }

        /// <summary>Attached, she docks on main's monitor: when main is on another monitor than the canvas was fitted to,
        /// it is fitted again before she docks. The first fit ran while main still stood on the monitor it opened on
        /// (desk run 1210d: main placed on the 1.25x primary, then moved to the 1x left monitor; she docked there at the
        /// primary's fit, 614x804 px, and took the left monitor's own fit, 504x660 px, only at the next show, after the
        /// launcher, which read as her shrinking). WPF's tube is 504 px wide on that monitor too: its DPI refit after the
        /// move measures the monitor she is on. True when the size changed.</summary>
        private bool RefitToParentMonitor(Window main)
        {
            if (TubeMonitorOf(main) is not { } monitor) return false;
            double fit = FitScaleFor(monitor.Work, monitor.Scaling);
            if (Math.Abs(fit - _scaleFactor) < 0.0005) return false;
            Log.Information("AvatarTube: fitted again for main's monitor: scale {Old:F3} -> {New:F3} (work {W}x{H} px at {S:F2}x)",
                _scaleFactor, fit, monitor.Work.Width, monitor.Work.Height, monitor.Scaling);
            SetFit(fit);
            return true;
        }

        private PixelSize TubePixelSize => PixelSize.FromSize(new Size(Width, Height), DesktopScaling);

        private static Box ToBox(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

        /// <summary>WPF UpdatePosition's physical route: dock beside main per TubeDockPlacement.</summary>
        /// <param name="parentAt">Main's position read live from the X server while a WM moves it
        /// (AvatarTubeWindow.FollowDrag.cs); null = Avalonia's Position. While main is in the WM's hands
        /// make-room is not applied: resizing main mid-move would fight the WM. It runs on the final
        /// PositionChanged as before.</param>
        internal void UpdatePosition(PixelPoint? parentAt = null)
        {
            if (_avatarSetsClosed || !IsVisible || PlatformImpl == null || _possessionHome != null || _eggHome != null
                || _applyingRoom || !_isAttached || _parentWindow is not { } p || p.PlatformImpl == null
                || p.WindowState == WindowState.Minimized) return;
            // Explicit callers (panic redock, possession capture, fullscreen exit) can run after Show()
            // before DispatcherPriority.Loaded settles; flush layout so measured insets match post-Loaded.
            if (!_dockingReady)
            {
                FlushArtLayout();
                if (_avatarSetsClosed || !IsVisible || PlatformImpl == null || _possessionHome != null || _eggHome != null
                    || _applyingRoom || !_isAttached || p.PlatformImpl == null
                    || p.WindowState == WindowState.Minimized) return;
            }
            // Main on another monitor than the canvas was fitted to: fit it again first, so she docks at the size of the
            // monitor she docks on. Not while a WM moves main (parentAt): its final PositionChanged comes here again.
            if (parentAt == null && RefitToParentMonitor(p))
            {
                FlushArtLayout();
                if (_avatarSetsClosed || !IsVisible || PlatformImpl == null || !_isAttached) return;
            }
            var pr = new PixelRect(parentAt ?? p.Position, PixelSize.FromSize(p.ClientSize, p.DesktopScaling));
            if (pr.Width <= 0 || pr.Height <= 0) return;
            var screen = parentAt != null ? p.Screens.ScreenFromBounds(pr) : p.Screens.ScreenFromWindow(p);
            var work = screen?.WorkingArea ?? new PixelRect(-100000, -100000, 200000, 200000);
            double art = _scaleFactor * DesktopScaling, day = DockDaylight * DesktopScaling;
            var size = TubePixelSize;
            int rightInset = (int)Math.Round(Math.Max(0, (TubeArtRightPadding - SeamOverlapOverMain) * art - day));
            int leftInset = (int)Math.Round(Math.Max(0, TubeArtLeftPadding * art - day));
            int? mirroredLeftInset = null;
            if (TryMeasureArtInsetsPx(out var measuredLeft, out var measuredRight, out var axisPx))
            {
                int daylight = (int)Math.Round(day);
                leftInset = Math.Max(0, measuredLeft - daylight);
                rightInset = Math.Max(0, measuredRight - daylight);
                // Docked right the art is mirrored about her centre: its painted left edge is
                // the old right edge reflected, 2c - (tubeW - rightInset) (WPF Windowing.cs:876-889).
                mirroredLeftInset = Math.Max(0, (int)Math.Round(2 * axisPx - (size.Width - measuredRight)) - daylight);
            }
            // The name plate stays on the monitor too (owner, 2026-12-11): it is wider than the 3D chamber and never
            // mirrored, so it counts on the dock's outer side only, and make-room clears its whole width.
            int? plateLeft = null, plateRight = null;
            int roomWidth = size.Width - leftInset - rightInset;
            if (TryMeasurePlateInsetsPx(out var pl, out var prr))
            {
                (plateLeft, plateRight) = (pl, prr);
                roomWidth = size.Width - Math.Min(leftInset, pl) - Math.Min(rightInset, prr);
            }
            var parent = parentAt != null ? ToBox(pr) : MakeRoom(ToBox(pr), work, roomWidth);
            var plan = TubeDockPlacement.Place(parent, size.Width, size.Height, leftInset, rightInset,
                (int)Math.Round(VerticalOffset * art), ToBox(work), mirroredLeftInset, plateLeft, plateRight);
            ApplyTubeArtFlip(plan.Side == DockSide.Right);
            var nextPos = new PixelPoint(plan.Left, plan.Top);
            if (Position != nextPos) Position = nextPos;
            // WPF's transparent margin was click-through (layered window); an X11 window takes
            // clicks on every pixel, so her input is cut down to everything left of the seam or the
            // shell's rail under that margin goes dead. The cut follows the side she docked to: on a
            // right dock her LEFT margin is the one over the shell. It clips the painted-pixel input
            // shape (AvatarTubeWindow.InputShape.cs); detached there is no clip.
            int rightLeft = mirroredLeftInset ?? leftInset;
            InputRect = plan.Side switch
            {
                DockSide.Left => new PixelRect(0, 0, Math.Max(0, size.Width - rightInset), size.Height),
                DockSide.Right => new PixelRect(rightLeft, 0, Math.Max(0, size.Width - rightLeft), size.Height),
                _ => new PixelRect(leftInset, 0, Math.Max(0, size.Width - leftInset - rightInset), size.Height),   // floating over the shell: both margins
            };
            RequestInputShape();
        }

        // WPF Windowing.cs:211-357 (StartFullscreenDetection / FullscreenCheckTimer_Tick), 500 ms poll.
        private DispatcherTimer? _fullscreenCheckTimer;
        private bool _hiddenForFullscreen;
        internal bool HiddenForFullscreen => _hiddenForFullscreen;
        internal bool FullscreenCheckTimerRunning => _fullscreenCheckTimer?.IsEnabled == true;

        /// <summary>Seam: another app's window is the active one and covers its monitor (WPF IsOtherAppFullscreen,
        /// Windowing.cs:367). Routes to the native platform probe.</summary>
        internal static bool ReadOtherAppFullscreen(bool windows, Func<bool> win32, Func<bool> x11) => windows ? win32() : x11();
        internal static Func<bool> OtherAppFullscreen = static () => ReadOtherAppFullscreen(OperatingSystem.IsWindows(),
            Platform.Win32AwarenessForegroundProbe.ReadTubeFullscreen, static () => Platform.X11ActiveWindow.ReadTubeSample() is { IsFullscreen: true } s
                && !IsOwnWindow(s.Handle) && !FakeFullscreen(s.ProcessName));

        private static readonly Func<TopLevel, bool> DefaultRaiseTopmost = Platform.X11Overlay.RaiseManaged;

        /// <summary>Seam: WPF ReassertTopmost's raise (HWND_TOPMOST, no activation).</summary>
        internal static Func<TopLevel, bool> RaiseTopmost = DefaultRaiseTopmost;

        internal static bool ShouldRaiseDetachedOverrideRedirect(bool isAttached, Func<TopLevel, bool> raiseTopmost, Platform.OverlayBackend backend)
            => !isAttached && ReferenceEquals(raiseTopmost, DefaultRaiseTopmost) && backend == Platform.OverlayBackend.X11;

        /// <summary>Seam: WPF ReassertTopmost's PinBelowCompositorHost (Windowing.cs:1939-1953, #776): under the stage and
        /// every window drawn over it (<see cref="StageCovers"/>), moved only when she sits over one of them (the Lights Down
        /// walk, <see cref="Platform.X11Overlay.StackUnder"/>). An order that cannot be read keeps the old rule, directly
        /// under the first of them.</summary>
        internal static Func<Window, IReadOnlyList<Window>, bool> StackUnderStage = static (w, covers) =>
            Platform.X11Overlay.StackUnder(w, covers) != ConditioningControlPanel.SuperCore.LightsDownStack.Unknown
            || Views.Overlays.SharedOverlayHost.StackBelow(w, covers);

        /// <summary>Seam: windows drawn over the stage that WPF draws ON its host, so she belongs under them too: Brain
        /// Drain's capture-excluded hosts (which follow the stage up, BrainDrainOverlay.FollowStage) and an own-window pink
        /// tint. Preview bug 13: she was slotted directly under the stage, so whenever a raise left the drain under the
        /// stage (the Deeper player's 100 ms ReassertEffects raises the stage, not the drain) she stood over the blur, and
        /// the next stage placement put the drain back over her, so she popped over and under it.</summary>
        internal static Func<IEnumerable<Window>> DrawnOverStage = static () =>
            Views.Overlays.BrainDrainOverlay.Active.Concat(Views.Overlays.PinkFilterOverlay.Shown);

        /// <summary>The stage over her centre, then every visible <see cref="DrawnOverStage"/> window on the same screen.</summary>
        internal IReadOnlyList<Window> StageCovers(Window stage)
        {
            var screen = stage.Screens.ScreenFromWindow(stage)?.Bounds;
            var covers = new List<Window> { stage };
            foreach (var w in DrawnOverStage())
                if (w.IsVisible && !ReferenceEquals(w, stage) && w.Screens.ScreenFromWindow(w)?.Bounds == screen) covers.Add(w);
            return covers;
        }

        /// <summary>WPF TryGetCompositorHostAnchor (Windowing.cs:1996-2011): no video playing and a visible stage (the
        /// unified host) covers her centre, so she sits directly under it and the tint covers her steadily.</summary>
        internal Window? StageAnchor()
        {
            if (!CoreSettings.Current.UnifiedOverlayHost || CoreEngine.Video?.IsPlaying == true) return null;
            var k = RenderScaling > 0 ? RenderScaling : 1;
            return Views.Overlays.SharedOverlayHost.VisibleStageAt(new PixelPoint(
                Position.X + (int)(Bounds.Width * k / 2), Position.Y + (int)(Bounds.Height * k / 2)));
        }

        /// <summary>Seam: periodic Windows restack of an attached visible tube directly above main
        /// (WPF Windowing.cs:215, 277-284). Off on X11, where WM_TRANSIENT_FOR holds ownership.</summary>
        internal static Func<bool> PeriodicRestackEnabled = OperatingSystem.IsWindows;

        private static bool IsOwnWindow(IntPtr handle) =>
            (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
                ?.Windows.Any(w => w.TryGetPlatformHandle()?.Handle == handle) == true;

        // WPF Windowing.cs:391-406 skips browsers and players by window class (their fullscreen is not exclusive);
        // X11 has no such class here, so the same apps are matched by process name.
        private static bool FakeFullscreen(string process) =>
            new[] { "chrome", "chromium", "msedge", "brave", "firefox", "vlc", "mpv" }.Any(p => process.StartsWith(p, StringComparison.Ordinal));

        private void StartFullscreenDetection()
        {
            if (_fullscreenCheckTimer != null) return;
            _fullscreenCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _fullscreenCheckTimer.Tick += (_, _) => FullscreenCheckTick();
            _fullscreenCheckTimer.Start();
        }

        private void StopFullscreenDetection()
        {
            _fullscreenCheckTimer?.Stop();
            _fullscreenCheckTimer = null;
        }

        internal void FullscreenCheckTick()
        {
            try
            {
                if (_avatarSetsClosed || PlatformImpl == null) return;
                // WPF Windowing.cs:297: stand down during interactive move or display-change settle.
                if (ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.RenderQuiesced) return;
                // WPF's tick has no Chaos-run exit (Windowing.cs:289-359): the run detaches her and she keeps her 500 ms
                // ReassertTopmost, directly under the host over her, else on top (SetChaosRunActive :1662-1670). Only a
                // Story run's hide leaves nothing to place.
                if (_hiddenForChaos) return;
                // WPF Windowing.cs:305: while a game host owns the screen, sink an attached tube back to
                // main's Z-order on every 500 ms tick instead of running the hide/restore dance.
                if (SuppressSelfRaiseForGameHost) { SinkToMainZOrder(); return; }
                bool enabled = CoreSettings.Current.AvatarEnabled;
                if (_isAttached)
                {
                    bool fullscreen = OtherAppFullscreen();
                    if (fullscreen && !_hiddenForFullscreen)
                    {
                        _hiddenForFullscreen = true;
                        Hide();
                        Log.Information("[AVATAR-BLINK] hidden, fullscreen app detected (attached)");
                    }
                    else if (!fullscreen && _hiddenForFullscreen && enabled
                             && (_parentWindow == null || (_parentWindow.IsVisible && _parentWindow.WindowState != WindowState.Minimized)))
                    {
                        // Clear only once she is shown, so a minimized main during the exit retries next tick.
                        _hiddenForFullscreen = false;
                        Show();
                        UpdatePosition();
                        Log.Information("[AVATAR-BLINK] restored, fullscreen app closed");
                    }
                    // WPF Windowing.cs:215, 277-284: on Windows keep an attached tube directly above main
                    // and shed stray WS_EX_TOPMOST on the 500 ms tick. Win32Overlay.RestackAbove skips
                    // SetWindowPos when already adjacent in the same band.
                    if (PeriodicRestackEnabled() && IsVisible && _possessionHome == null && _eggHome == null
                        && _parentWindow is { IsVisible: true } parent && parent.WindowState != WindowState.Minimized)
                    {
                        if (Topmost) Topmost = false;
                        RestackAboveOwner(parent);
                    }
                    return;
                }
                if (_hiddenForFullscreen && enabled) { _hiddenForFullscreen = false; Show(); }
                // WPF ReassertTopmost (Windowing.cs:1921): not over a quiz or her own open menu; the bubble rides above.
                if (Windows.PopQuizWindow.IsOpen || Windows.QuizWindow.IsOpen || this.FindControl<ContextMenu>("AvatarContextMenu")?.IsOpen == true) return;
                if (StageAnchor() is { } stage)
                {
                    // Stage over her, then the bubble, then the tube (WPF: host > bubble > tube). The bubble is placed
                    // first and the tube goes under it too, since a placement moves only a window that sits too high;
                    // the bubble leads her list, so an unreadable order still slots her directly under the bubble.
                    var covers = StageCovers(stage);
                    if (_bubbleWindow is { IsVisible: true } under)
                    {
                        StackUnderStage(under, covers);
                        covers = covers.Prepend(under).ToArray();
                    }
                    StackUnderStage(this, covers);
                    return;
                }
                if (ShouldRaiseDetachedOverrideRedirect(_isAttached, RaiseTopmost, Platform.X11Overlay.BackendOf(TryGetPlatformHandle())))
                {
                    Platform.X11Overlay.Raise(this);
                    if (_bubbleWindow is { IsVisible: true } x11Bubble) Platform.X11Overlay.Raise(x11Bubble);
                    return;
                }
                RaiseTopmost(this);
                if (_bubbleWindow is { IsVisible: true } bubble) RaiseTopmost(bubble);
            }
            catch (Exception ex) { Log.Warning(ex, "Error checking fullscreen state"); }
        }

        /// <summary>The attached tube's dock-side input clip (window px) as last set by
        /// <see cref="UpdatePosition"/>; null while detached.</summary>
        internal PixelRect? InputRect { get; private set; }

        /// <summary>WPF RestoreSavedPlacement: a detached tube comes back where it was left, with at
        /// least half of it on a connected screen.</summary>
        private void RestoreSavedPlacement(bool force = false)
        {
            var s = CoreSettings.Current;
            var here = Screens.ScreenFromWindow(this);
            if (!_restorePending || (!force && here != null && Math.Abs(here.Scaling - DesktopScaling) > 0.01)) return;
            _restorePending = false;   // once per open: a later monitor change must not yank her back
            if (_isAttached) return;
            _restoringPlacement = true;
            try
            {
                // WPF Windowing.cs:2715-2720: the saved scale first, so the clamp uses her real size.
                if (!double.IsNaN(s.AvatarTubeScale) && s.AvatarTubeScale > 0)
                {
                    _currentScale = Math.Clamp(s.AvatarTubeScale, MinScale, MaxScale);
                    ApplyScale();
                    UpdateResizeMenuState();
                }
                if (double.IsNaN(s.AvatarTubeLeft) || double.IsNaN(s.AvatarTubeTop)) return;
                var screens = Screens.All.Select(sc => (ToBox(sc.Bounds), sc.Scaling, ToBox(sc.WorkingArea))).ToList();
                var size = TubePixelSize;
                var (cx, cy) = TubeWindowMath.RestoreDetached(s.AvatarTubeLeft, s.AvatarTubeTop,
                    size.Width, size.Height, screens, DesktopScaling, _currentScale);
                Position = new PixelPoint(cx, cy);
                FitToScreen();
            }
            finally { _restoringPlacement = false; }
        }
    }
}
