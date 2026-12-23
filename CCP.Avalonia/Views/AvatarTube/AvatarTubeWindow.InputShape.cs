// Click-through and stacking for the tube. See TubeInputShape.cs for why the input shape exists.
//
// X11 gets the shape as an XFixes input region. Windows gets the same rects through a WM_NCHITTEST
// hook (Win32Overlay.HookTube): outside them the tube answers HTTRANSPARENT, so a click on
// her clear margin reaches the shell's rail underneath (owner, 2026-12-08), as WPF's layered tube
// let it through. HTTRANSPARENT only reaches this app's own windows, so the tube also gets a real
// window REGION: attached, the dock side and the plate (the margin over the shell is cut); detached,
// every part that can paint (her chamber's art, her frames with their glow and motion reach, the
// plate and the cards), so a click on her clear corners over ANOTHER program reaches that program,
// as WPF's layered tube passed it (desk run 1210b, 2026-12-10). The other native calls below are
// X11-only (they return false off X11); X11's input shape already passes clicks to every client.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    public partial class AvatarTubeWindow
    {
        /// <summary>The input shape (window px) as last computed: only these take the mouse on X11.</summary>
        internal PixelRect[]? InputRects { get; private set; }

        /// <summary>Test seam: observes the region instead of sending it to an X server.</summary>
        internal Action<PixelRect[]>? InputShapeWriter { get; set; }

        internal Action<Window, Window>? RestackAboveForTests { get; set; }
        internal Action<Window, Window>? SinkToMainForTests { get; set; }

        // WPF AvatarTubeWindow.Windowing.cs:227: an attached tube rides at main's Z-level while
        // any host is active and stands down from self-raises; detached tubes stay exempt.
        internal bool SuppressSelfRaiseForGameHost => !IsDetached && GameActivity.AnyHostActive;

        // WPF AvatarTubeWindow.Windowing.cs:2207: native Win32 handle while attached, else zero.
        internal IntPtr AttachedHandleOrZero => _isAttached
            && NativeWindowOwner.HandleOf(this) is { HandleDescriptor: "HWND", Handle: var h } ? h : IntPtr.Zero;

        private PixelRect[]? _appliedShape;
        private bool _shapePending;

        /// <summary>The tube's window region (window px) as last computed; null = the whole window (not laid
        /// out yet, or attached with no dock cut). Attached: <see cref="TubeInputShape.DockRegion"/>; detached:
        /// <see cref="TubeInputShape.FreeRegion"/> over everything that can paint.</summary>
        internal PixelRect[]? DockRegion { get; private set; }

        /// <summary>Test seam: observes the window region instead of handing it to user32.</summary>
        internal Action<PixelRect[]?>? DockRegionWriter { get; set; }

        private PixelRect[]? _appliedRegion;
        private bool _regionApplied;

        private void InitInputShape()
        {
            // Any layout pass is a candidate change: the chat input; a card; a new avatar pose; a
            // refit. Coalesced to one recompute per dispatcher turn and deduped against what the
            // server already has. The speech bubble is its own window with its own region
            // (AvatarTubeWindow.SpeechWindow.cs), so it never appears in this one.
            LayoutUpdated += (_, _) => RequestInputShape();
            Opened += (_, _) => { ApplyStacking(); RequestInputShape(); };
            // An animated layer's clip union only grows a few times a clip (AvatarGlowImage.UnionCellsChanged).
            foreach (var name in new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatarTurn" })
                if (this.FindControl<AvatarGlowImage>(name) is { } layer)
                {
                    AvatarGlowUnderlay.Mount(layer);   // its glow, painted just under it
                    layer.UnionCellsChanged += OnAvatarPaintChanged;
                }
            // The window region follows her painted cells, so a still pose swap (no layout pass) and a layer coming or
            // going (a clip crossfade) recompute it at once, before the new picture is drawn cut.
            foreach (var name in new[] { "ImgAvatar", "ImgAvatarB", "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatarTurn" })
                if (this.FindControl<Image>(name) is { } her)
                {
                    bool still = her is not AvatarGlowImage;   // a clip's frames come through UnionCellsChanged
                    her.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == IsVisibleProperty || (still && e.Property == Image.SourceProperty)) OnAvatarPaintChanged();
                    };
                }
            ScalingChanged += (_, _) => RequestInputShape();   // a DPI change moves every px of the region
            Win32Overlay.HookTube(this, () => IsVisible ? InputRects : null, OnTubeZOrderMoved);   // the tube's only native hook (see HookTube)
            if (_parentWindow != null) _parentWindow.Activated += OnParentActivated;
            GameActivity.HostActiveChanged += OnHostActiveChanged;
            // Before the first map: Avalonia's X11 backend creates the XID in the constructor, and a
            // window manager reads WM_TRANSIENT_FOR when it decides how to manage the window.
            ApplyStacking();
        }

        private void ReleaseInputShape()
        {
            GameActivity.HostActiveChanged -= OnHostActiveChanged;
            if (_parentWindow != null) _parentWindow.Activated -= OnParentActivated;
        }

        private void OnHostActiveChanged()
        {
            if (SuppressSelfRaiseForGameHost) SinkToMainZOrder();
        }

        /// <summary>WPF ApplyNativeOwner (Windowing.cs:621): attached, the tube is OWNED by main,
        /// so the window manager keeps it directly above main and moves both behind other apps
        /// together; detached it is unowned and Topmost (Windowing.cs:2282-2286). X11's ownership
        /// is WM_TRANSIENT_FOR. It is persistent, unlike the one-shot _NET_RESTACK_WINDOW, which
        /// is kept for window managers that ignore transient stacking.</summary>
        internal void ApplyStacking()
        {
            var owner = _isAttached ? _parentWindow : null;
            X11Overlay.SetTransientFor(this, owner);
            if (owner == null || !IsVisible) return;
            if (SuppressSelfRaiseForGameHost) { SinkToMainZOrder(); return; }
            RestackAboveOwner(owner);
            KeepBubbleAboveTube();
        }

        /// <summary>Main came to the front: the attached tube comes with it (WPF's owned window is
        /// raised by Windows with its owner). Restacks the tube only; it never activates.</summary>
        internal void OnParentActivated(object? sender, EventArgs e)
        {
            if (_parentWindow is not { } main || _avatarSetsClosed) return;
            // WPF ParentWindow_Activated (Windowing.cs:1387-1413): no z-order work over a quiz; under a game
            // host the attached tube goes back to main's level; otherwise she is shown and placed, so a tube
            // ShowTube refused while another app was in front (or one hidden for a fullscreen app) comes back
            // with main. A Story run's hide is the run's (WPF would show her over it; kept hidden here).
            if (Windows.PopQuizWindow.IsOpen || Windows.QuizWindow.IsOpen) return;
            if (SuppressSelfRaiseForGameHost) { SinkToMainZOrder(); return; }
            if (main.WindowState == WindowState.Minimized || !main.IsVisible || !CoreSettings.Current.AvatarEnabled) return;
            // A launcher boot builds the panel hidden and never activates it in WPF (ShowHiddenForBoot); an
            // activation then must not bring her up before the launcher has decided.
            if (main is Windows.MainShellWindow { BuildingHiddenForBoot: true }) return;
            if (!IsVisible && !_hiddenForChaos) Show();
            if (!IsVisible) return;
            UpdatePosition();
            if (!_isAttached) return;
            RestackAboveOwner(main);
            KeepBubbleAboveTube();
        }

        private bool _keepAbovePending;

        /// <summary>The tube's own place in the z-order moved. The bubble follows at once; an attached
        /// tube then checks, one dispatcher turn later, that it still sits directly above main.</summary>
        internal void OnTubeZOrderMoved()
        {
            KeepBubbleAboveTube();
            if (!_isAttached || _keepAbovePending) return;
            _keepAbovePending = true;
            Dispatcher.UIThread.Post(() => { _keepAbovePending = false; KeepAboveMain(); }, DispatcherPriority.Background);
        }

        /// <summary>Attached, the tube belongs directly above main and nowhere else. On Windows it is
        /// not an owned window, so a show puts it on top of every program: launched while another
        /// program had the focus, main opened behind that program and the tube stood alone on top of it
        /// (owner desk run 2026-12-09). Called when the tube's z-order moves and on the half-second
        /// tick (main can move without the tube). In place already, it moves nothing.</summary>
        internal void KeepAboveMain()
        {
            try
            {
                if (!_isAttached || !IsVisible || IsActive) return;   // a tube being clicked keeps its place until the click is over
                if (_parentWindow is not { IsVisible: true } main || main.WindowState == WindowState.Minimized) return;
                if (SuppressSelfRaiseForGameHost) { SinkToMainZOrder(); return; }
                RestackAboveOwner(main);
                KeepBubbleAboveTube();
            }
            catch (Exception ex) { Log.Debug(ex, "AvatarTube: keep above main failed"); }
        }

        private void RestackAboveOwner(Window owner)
        {
            if (RestackAboveForTests is { } test) test(this, owner);
            else X11Overlay.RestackAbove(this, owner);
        }

        /// <summary>WPF AvatarTubeWindow.Windowing.cs:260-287: drop an attached visible tube back
        /// to main's Z-order (below any active host) and clear any stray Topmost.</summary>
        internal void SinkToMainZOrder()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { RunOnAvatar(SinkToMainZOrder); return; }
            try
            {
                if (!_isAttached || !IsVisible || _parentWindow is not { } main) return;
                if (Topmost) Topmost = false;
                if (SinkToMainForTests is { } test) { test(this, main); KeepBubbleAboveTube(); return; }
                if (NativeWindowOwner.HandleOf(this) is { HandleDescriptor: "HWND", Handle: var tube } && tube != IntPtr.Zero &&
                    NativeWindowOwner.HandleOf(main) is { HandleDescriptor: "HWND", Handle: var parent } && parent != IntPtr.Zero)
                    Win32Overlay.RestackAbove(tube, parent);
                KeepBubbleAboveTube();
            }
            catch (Exception ex) { Log.Debug(ex, "AvatarTube: sink to main z-order failed"); }
        }

        /// <summary>Her clip's union grew (or a new clip started). On Windows the window region is cut to her painted
        /// pixels and clips her drawing too, so the frame that reached past the region measured so far must not wait a
        /// dispatcher turn to be drawn whole: the region is recomputed at once. X11's input shape never clips the
        /// drawing, so it keeps the coalesced recompute.</summary>
        private void OnAvatarPaintChanged()
        {
            if (OperatingSystem.IsWindows() && IsVisible) ApplyInputShape();
            else RequestInputShape();
        }

        internal void RequestInputShape()
        {
            if (_shapePending) return;
            _shapePending = true;
            Dispatcher.UIThread.Post(ApplyInputShape, DispatcherPriority.Background);
        }

        /// <summary>Recomputes the region now and sends it if it changed.</summary>
        internal void ApplyInputShape()
        {
            _shapePending = false;
            try
            {
                if (!IsVisible) return;
                var backend = X11Overlay.BackendOf(TryGetPlatformHandle());
                var shape = ComputeInputShape();
                InputRects = shape;   // Windows reads it in its hit-test hook; nothing is sent there
                ApplyDockRegion(backend);
                if (backend == OverlayBackend.Win32 && InputShapeWriter is null) return;
                if (TubeInputShape.SameRects(shape, _appliedShape)) return;
                if (InputShapeWriter is { } write) write(shape);
                else if (backend != OverlayBackend.X11 || !X11Overlay.SetInputRects(this, shape, shape.Length)) return;
                _appliedShape = shape;
            }
            catch (Exception ex) { Log.Debug(ex, "AvatarTube: input shape failed"); }
        }

        /// <summary>Windows only: cuts her clear margin over the shell out of the window, so a web view
        /// under it takes its own clicks. Sent only when it changed.</summary>
        private void ApplyDockRegion(OverlayBackend backend)
        {
            if (backend != OverlayBackend.Win32 && DockRegionWriter is null) return;
            var region = DockRegion;
            if (_regionApplied && (region is null ? _appliedRegion is null : _appliedRegion != null && TubeInputShape.SameRects(region, _appliedRegion))) return;
            if (DockRegionWriter is { } write) write(region);
            else if (TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || !Win32Overlay.SetWindowRegion(hwnd, region)) return;
            _appliedRegion = region;
            _regionApplied = true;
        }

        /// <summary>The painted parts of the tube, in window px: the tube art's alpha, then the box of
        /// every visible element drawn over it (chat input, title plate, Takeover bar, candle,
        /// Possession card; not the bubble, which has its own window). Attached it is also cut to the dock-side rect so her
        /// clear margin never sits over the shell (#1847).</summary>
        private PixelRect[] ComputeInputShape()
        {
            double s = RenderScaling > 0 ? RenderScaling : 1;
            var window = new PixelRect(0, 0, (int)Math.Ceiling(ClientSize.Width * s), (int)Math.Ceiling(ClientSize.Height * s));
            var rects = new List<PixelRect>(256);
            // Everything that can PAINT, for the detached tube's window region: a region clips the drawing as
            // well as the mouse, so it is wider than the input shape (her glow and motion reach, the 3D crop
            // while a one-shot moves in it, effect shadows), never narrower.
            var paint = new List<PixelRect>(256);

            if (_imgTubeFrame.IsVisible && WindowBox(_imgTubeFrame, s) is { } slot)
            {
                if (_imgTubeFrame.Source is Bitmap art)
                {
                    var dest = TubeInputShape.UniformFit(new Size(art.PixelSize.Width, art.PixelSize.Height), slot);
                    if (TubeArtMask.For(art) is { } mask)
                    {
                        TubeInputShape.AddArt(rects, mask, dest, _tubeArtFlipped);
                        TubeInputShape.AddArt(paint, mask, dest, _tubeArtFlipped);   // static art: alpha <= Floor is haze WPF scrubs too
                    }
                    else { TubeInputShape.AddBox(rects, dest); TubeInputShape.AddBox(paint, dest); }
                }
            }
            AddTube3dShape(rects, s);   // the 3D tube's pixels in the drawing's place (AvatarTubeWindow.Tube3d.cs)
            AddTube3dPaint(paint, s);

            // The title plate is opaque and can reach past the dock seam: the window region keeps it whole.
            var solid = new List<PixelRect>(1);
            var solidPaint = new List<PixelRect>(1);   // the plate as it paints: its shadow band and sheen reach past its box
            if (this.FindControl<Viewbox>("ContentViewbox")?.Child is Panel canvas)
                foreach (var child in canvas.Children)
                {
                    if (!child.IsVisible || child == _imgTubeFrame || child == _imgTubeFront || IsTube3dLayer(child)) continue;
                    if (child.Name == "TubeMotes")   // decorative, inside the glass: never input, but it paints
                    {
                        if (WindowBox(child, s) is { } motes) TubeInputShape.AddBox(paint, motes);
                        continue;
                    }
                    if (child == _avatarBorder) { AddAvatar(rects, s); AddAvatarPaint(paint, s); continue; }
                    // The title plate (pill, hanger) is opaque: past the dock seam it is drawn over the
                    // shell, so the dock cut must not hand its clicks to the shell (TubeInputShape.Finish).
                    if (WindowBox(child, s) is { } box)
                    {
                        bool plate = child.Name == "TitleBox";
                        TubeInputShape.AddBox(plate ? solid : rects, box);
                        var painted = PaintBox(child, box, s).Inflate(EffectReach(child) * s);
                        TubeInputShape.AddBox(paint, painted);
                        if (plate) TubeInputShape.AddBox(solidPaint, painted);
                    }
                }

            // Attached and detached alike, the window is only what paints (desk run 1210d): attached it is also cut to
            // the dock side of the seam, the plate kept whole.
            DockRegion = _isAttached
                ? TubeInputShape.AttachedRegion(paint, window, InputRect, solidPaint)
                : TubeInputShape.FreeRegion(paint, window);
            return TubeInputShape.Finish(rects, window, _isAttached ? InputRect : null, solid);
        }

        /// <summary>How far her picture can move from where the region was measured, in DIP: the reply's
        /// double bounce (15 up), the idle bob (4 either way) and the click squash (1.5 % of her height),
        /// with room to spare because the region is measured at whatever point of those motions it is.</summary>
        internal const double AvatarMotionReach = 40;

        /// <summary>DIP her picture can move sideways from where the region was measured: the click squash grows her
        /// 1.5 % about her feet (under 4 DIP a side on the widest clip), and a cell of rounding.</summary>
        internal const double AvatarPaintReachX = 6;

        /// <summary>DIP her picture can move up or down from where the region was measured: the reply's double bounce
        /// (15 up), the idle bob (4 either way) and the click squash (1.5 % of her height, about 10), whichever point
        /// of those motions the region was measured at.</summary>
        internal const double AvatarPaintReachY = 36;

        /// <summary>Her layers for the window region (desk run 1210d: the whole frame plus 40 DIP left a band of empty
        /// region beside her that took a click over another program). Each picture's painted cells, her glow above the
        /// floor included, as the input shape reads them: an animated layer gives the union of the clip's frames shown
        /// so far, and a frame that grows it recomputes the region at once (<see cref="OnAvatarPaintChanged"/>); then a
        /// margin for her motion, <see cref="AvatarPaintReachX"/> sideways and <see cref="AvatarPaintReachY"/> up and
        /// down. While the click pulse's wide glow shows (<see cref="AvatarGlow.PulseBlurRadius"/>), in portrait mode
        /// (its pivot and wobble turn the picture) and for a picture with no cells, the whole frame with its glow grid
        /// and <see cref="AvatarMotionReach"/> stays, as before.</summary>
        private void AddAvatarPaint(List<PixelRect> into, double s)
        {
            if (!_avatarBorder.IsVisible || _avatarBorder.Child is not Panel host) return;
            if (host.Name == "ClickBounceHost" && this.FindControl<Panel>("AvatarBounceHost") is { } bounce) host = bounce;
            bool pulse = _avatarGlowLoop != null;
            double pad = (AvatarMotionReach + (pulse ? AvatarGlow.PulseBlurRadius : 0)) * s;
            foreach (var layer in host.Children)
            {
                if (!layer.IsVisible || layer is Image { Source: null } || layer is AvatarGlowUnderlay) continue;   // the underlay paints on its layer's grid
                if (layer is Panel { Children.Count: 0 }) continue;
                Rect? box = null;
                if (layer is Image image && LayerFrame(image) is { } frame)
                {
                    var cells = AvatarLayerCells(image);
                    if (cells != null && !pulse && !IsPortraitMode && WindowRect(image, cells.GridRect(frame), s) is { } grid)
                    {
                        TubeInputShape.AddArt(into, cells.Mask, grid, pad: AvatarPaintReachX * s, padY: AvatarPaintReachY * s);
                        continue;
                    }
                    box = cells != null ? WindowRect(image, cells.GridRect(frame), s)
                        : WindowRect(image, frame.Inflate(EffectReach(image)), s);
                }
                box ??= WindowBox(layer, s) is { } b ? b.Inflate(EffectReach(layer) * s) : null;
                if (box is { } r) TubeInputShape.AddBox(into, r.Inflate(pad));
            }
        }

        /// <summary>DIP the 3D chamber's loops may paint past their still (lights and steam wisps on the glass edge).</summary>
        internal const double Tube3dPaintPad = 4;

        /// <summary>The 3D tube's layers for the window region. Resting: the current state's back still, the glass
        /// and the steam still, each a little wider (<see cref="Tube3dPaintPad"/>), so the empty corners of the
        /// crop (above the detached cap, where the pipes were) leave the window. While a one-shot or its puff
        /// plays, pipes and steam move over the whole crop, so the whole crop stays until they land.</summary>
        private void AddTube3dPaint(List<PixelRect> into, double s)
        {
            if (!_t3On || !Tube3dBackImage.IsVisible || WindowBox(Tube3dBackImage, s) is not { } dest) return;
            if (_t3Shot != null || _t3PuffPlayer != null) { TubeInputShape.AddBox(into, dest); return; }
            bool any = false;
            foreach (var name in new[] { Tube3dStillName(_t3Detached), "glass.png", "still_steam.png", SmokeState != null ? SmokeStill : null })
                if (name != null && Tube3dBitmap(name) is { } art && TubeArtMask.For(art) is { } mask)
                {
                    TubeInputShape.AddArt(into, mask, dest, IsTube3dArtFlipped, Tube3dPaintPad * s);
                    any = true;
                }
            if (!any) TubeInputShape.AddBox(into, dest);
        }

        /// <summary>A control's box widened to every visible descendant's box: a child on a negative margin paints past
        /// its parent's box (the plate's shadow band 9 DIP under its foot, its sheen 7 DIP either side), and a window
        /// region cut to the parent's box clipped it (proof render, lane zfix5).</summary>
        private Rect PaintBox(Control control, Rect box, double s)
        {
            double x0 = box.X, y0 = box.Y, x1 = box.Right, y1 = box.Bottom;
            foreach (var v in global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(control))
            {
                if (v is not Control { IsVisible: true } c || !c.IsEffectivelyVisible || WindowBox(c, s) is not { } b) continue;
                x0 = Math.Min(x0, b.X); y0 = Math.Min(y0, b.Y); x1 = Math.Max(x1, b.Right); y1 = Math.Max(y1, b.Bottom);
            }
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>How far a control's drop shadows (its own or a descendant's) paint past its box, in DIP.</summary>
        internal static double EffectReach(Visual control)
        {
            double reach = 0;
            void Take(Visual v)
            {
                if (v.Effect is global::Avalonia.Media.DropShadowEffect d)
                    reach = Math.Max(reach, d.BlurRadius + Math.Max(Math.Abs(d.OffsetX), Math.Abs(d.OffsetY)));
                else if (v.Effect is global::Avalonia.Media.BlurEffect blur) reach = Math.Max(reach, blur.Radius);
            }
            Take(control);
            foreach (var v in global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(control)) Take(v);
            return reach;
        }

        /// <summary>The avatar Border is margin-sized (most of the canvas), so it is her drawn layers
        /// that count, not the Border. WPF's layered tube takes a click on every painted pixel of her, her
        /// pink glow included, and passes the rest: each picture layer is masked per pixel as the tube art
        /// is (alpha above <see cref="TubeArtMask.Floor"/>), on cells of about 2 DIP (AvatarGlow.Bake). An
        /// animated layer gives the union of the clip's frames so far, so the shape is rebuilt only when
        /// that union grows, never per frame.</summary>
        private void AddAvatar(List<PixelRect> rects, double s)
        {
            if (!_avatarBorder.IsVisible || _avatarBorder.Child is not Panel host) return;
            // The click-squash wrapper holds AvatarBounceHost; her layers (with their own scale) sit inside it.
            if (host.Name == "ClickBounceHost" && this.FindControl<Panel>("AvatarBounceHost") is { } bounce) host = bounce;
            foreach (var layer in host.Children)
            {
                if (!layer.IsVisible || layer is Image { Source: null } || layer is AvatarGlowUnderlay) continue;   // the glow counts in its layer's cells
                if (layer is Panel { Children.Count: 0 }) continue;
                if (layer is Image image && AvatarLayerCells(image) is { } cells && LayerFrame(image) is { } frame
                    && WindowRect(image, cells.GridRect(frame), s) is { } grid)
                {
                    TubeInputShape.AddArt(rects, cells.Mask, grid);
                    continue;
                }
                if (WindowBox(layer, s) is not { } box) continue;
                if (layer.Name == "MistOverlay") TubeInputShape.AddEllipse(rects, box);
                else TubeInputShape.AddBox(rects, box);
            }
        }

        /// <summary>The hit cells of one avatar picture layer, or null (then its whole box counts).</summary>
        private static AvatarGlowCells? AvatarLayerCells(Image image)
        {
            if (image is AvatarGlowImage animated) return animated.UnionCells ?? animated.FrameCells;
            if (image.Source is not Bitmap art || art is WriteableBitmap) return null;
            var ps = art.PixelSize;
            double radius = image.Effect is global::Avalonia.Media.DropShadowEffect shadow ? shadow.BlurRadius : 0;
            return AvatarGlow.ForStill(art, AvatarGlow.LayoutScale(image, ps.Width, ps.Height), radius, AvatarGlow.StaticOpacity);
        }

        /// <summary>Where an Image draws its picture in its own space (Stretch Uniform, centred).</summary>
        private static Rect? LayerFrame(Image image)
        {
            if (image is AvatarGlowImage animated) return animated.FrameRect() is { Width: > 0 } r ? r : null;
            if (image.Source is not { } source || !(image.Bounds.Width > 0) || !(image.Bounds.Height > 0)) return null;
            return TubeInputShape.UniformFit(source.Size, new Rect(image.Bounds.Size));
        }

        /// <summary>A rect in <paramref name="control"/>'s space mapped into window px (axis-aligned bounds).</summary>
        private Rect? WindowRect(Visual control, Rect local, double s)
        {
            if (control.TransformToVisual(this) is not { } m) return null;
            var a = local.TopLeft.Transform(m); var b = local.TopRight.Transform(m);
            var c = local.BottomLeft.Transform(m); var d = local.BottomRight.Transform(m);
            double x0 = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), x1 = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
            double y0 = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)), y1 = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
            return new Rect(x0 * s, y0 * s, (x1 - x0) * s, (y1 - y0) * s);
        }

        /// <summary>A control's laid-out box mapped into the px of <paramref name="root"/> (this tube
        /// by default), including the Viewbox fit and any render transform; null before it has been
        /// laid out.</summary>
        private Rect? WindowBox(Visual control, double s, Visual? root = null)
        {
            var size = control.Bounds.Size;
            if (size.Width <= 0 || size.Height <= 0) return null;
            if (control.TransformToVisual(root ?? this) is not { } m) return null;
            var a = new Point(0, 0).Transform(m);
            var b = new Point(size.Width, 0).Transform(m);
            var c = new Point(0, size.Height).Transform(m);
            var d = new Point(size.Width, size.Height).Transform(m);
            double x0 = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), x1 = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
            double y0 = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)), y1 = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
            return new Rect(x0 * s, y0 * s, (x1 - x0) * s, (y1 - y0) * s);
        }
    }
}
