using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using Serilog;
using SkiaSharp;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// PORTED from WPF <c>Services/Video/DynamicWallpaperService.cs</c> + <c>.Desktop.cs</c> (7.4.5): the moving collage
/// behind the desktop icons on Windows. The 24H2+ "raised desktop" refuses normal window painting under the icons
/// (GDI, WPF and Avalonia windows all show black there); only a DirectComposition visual is composited in that slot.
/// So, per monitor: a WS_CHILD of Progman z-ordered just below SHELLDLL_DefView (classic desktop: a child of the
/// WorkerW), a DComp target, a visual and a composition swapchain, drawn with Direct2D, exactly WPF's calls. WPF hosts
/// the windows in WinForms forms on an STA thread; this head has no WinForms, so the same thread owns plain Win32
/// windows and pumps its own messages.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDynamicWallpaper : DynamicWallpaperBase<ID2D1Bitmap>
{
    private static readonly BitmapProperties1 FrameProps = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.None);

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _d3dCtx;
    private IDXGIFactory2? _dxgiFactory;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Multithread? _d2dLock;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _drawCtx, _loadCtx;
    private IDCompositionDevice? _dcomp;

    private IntPtr _progman, _workerW, _shellDefView;
    private bool _isRaised;
    private readonly List<Surface> _surfaces = new();
    private volatile uint _threadId;
    private volatile bool _exit;

    public WindowsDynamicWallpaper(WallpaperHost host) : base(host) { }

    protected override string Backend => "Windows DirectComposition";

    // ================================================================ device

    protected override bool InitDevice()
    {
        try
        {
            var hr = D3D11.D3D11CreateDevice(null, Vortice.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0 },
                out ID3D11Device? device, out ID3D11DeviceContext? ctx);
            if (hr.Failure || device == null)
            {
                Log.Warning("[DynamicWallpaper] No Direct3D 11 device (hr {Hr})", hr.Code);
                return false;
            }
            _device = device;
            _d3dCtx = ctx;
            _dxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            try
            {
                using var adapter = dxgiDevice.GetAdapter();
                Log.Information("[DynamicWallpaper] GPU: {Gpu}", adapter.Description.Description.Trim());
            }
            catch (Exception ex) { Diag.Swallowed(ex, "dynamic adapter name"); }

            // Multithreaded: the builder uploads frames from its own thread through its own context.
            _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(FactoryType.MultiThreaded, DebugLevel.None);
            _d2dLock = _d2dFactory.QueryInterface<ID2D1Multithread>();
            _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
            _drawCtx = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
            _loadCtx = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
            _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[DynamicWallpaper] GPU init failed");
            return false;
        }
    }

    protected override ID2D1Bitmap UploadFrame(SKSurface surface, int w, int h)
    {
        if (_loadCtx == null) throw new OperationCanceledException();
        using var pixmap = surface.PeekPixels();
        return _loadCtx.CreateBitmap(new SizeI(w, h), pixmap.GetPixels(), (uint)pixmap.RowBytes, FrameProps);
    }

    protected override void ReleaseDevice()
    {
        _loadCtx?.Dispose(); _loadCtx = null;
        _drawCtx?.Dispose(); _drawCtx = null;
        _d2dDevice?.Dispose(); _d2dDevice = null;
        _d2dLock?.Dispose(); _d2dLock = null;
        _d2dFactory?.Dispose(); _d2dFactory = null;
        _dcomp?.Dispose(); _dcomp = null;
        _dxgiFactory?.Dispose(); _dxgiFactory = null;
        _d3dCtx?.Dispose(); _d3dCtx = null;
        _device?.Dispose(); _device = null;
    }

    // ================================================================ the thread's message loop

    protected override void RunLoop()
    {
        _threadId = GetCurrentThreadId();
        _exit = false;
        long nextRender = 0, nextSlow = 0;
        while (!_exit)
        {
            while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (msg.message == WM_QUIT) return;
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
            if (_exit || !Active) return;
            long now = Environment.TickCount64;
            if (now >= nextRender) { RenderTick(); nextRender = now + RenderTickMs; }
            if (now >= nextSlow) { KeepBelowIcons(); UpdateDesktopState(); nextSlow = now + 1000; }
            long wait = Math.Min(nextRender, nextSlow) - Environment.TickCount64;
            if (wait > 0) MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (uint)wait, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        }
    }

    protected override void RequestThreadExit()
    {
        _exit = true;
        var tid = _threadId;
        if (tid != 0) PostThreadMessageW(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    // ================================================================ surfaces (wallpaper thread)

    protected override bool HasSurfaces => _surfaces.Count > 0;

    protected override void MarkAllDirty()
    {
        foreach (var s in _surfaces) s.NeedsDraw = true;
    }

    /// <summary>One window per monitor: shown off-screen without activation, bound to DComp, then put under the icons.
    /// Called on the first collage. False when not a single monitor could be bound.</summary>
    protected override bool CreateSurfaces()
    {
        var monitors = Monitors;
        if (monitors.Count == 0)
        {
            Log.Warning("[DynamicWallpaper] No screens enumerated");
            return false;
        }
        int vx = int.MaxValue, vy = int.MaxValue;
        foreach (var m in monitors) { vx = Math.Min(vx, m.X); vy = Math.Min(vy, m.Y); }
        if (!EnsureWindowClass()) return false;
        int bound = 0;
        foreach (var m in monitors)
        {
            var s = new Surface { X = m.X, Y = m.Y, Width = Math.Max(16, m.W), Height = Math.Max(16, m.H) };
            s.Hwnd = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, ClassName, "CCP wallpaper", WS_POPUP,
                -32000, -32000, s.Width, s.Height, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            _surfaces.Add(s);   // tracked first so the teardown always reaches it
            if (s.Hwnd == IntPtr.Zero)
            {
                Log.Warning("[DynamicWallpaper] CreateWindowEx failed (win32 {Err})", Marshal.GetLastWin32Error());
                continue;
            }
            ShowWindow(s.Hwnd, SW_SHOWNOACTIVATE);
            if (!BindComposition(s)) continue;
            AttachToDesktop(s.Hwnd, s, vx, vy);
            bound++;
        }
        Log.Information("[DynamicWallpaper] Behind the icons on {Count} of {Total} monitor(s) (raised={Raised})",
            bound, _surfaces.Count, _isRaised);
        return bound > 0;
    }

    /// <summary>Composition swapchain, DComp visual, target on the window. A plain HWND swapchain is not composited
    /// once the window sits under the icons; a DComp visual is.</summary>
    private bool BindComposition(Surface s)
    {
        try
        {
            var desc = new SwapChainDescription1
            {
                Width = (uint)s.Width,
                Height = (uint)s.Height,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = Vortice.DXGI.SwapEffect.FlipSequential,
                AlphaMode = Vortice.DXGI.AlphaMode.Ignore,
            };
            s.Swap = _dxgiFactory!.CreateSwapChainForComposition(_device!, desc);
            using (var buffer = s.Swap.GetBuffer<IDXGISurface>(0))
            {
                var targetProps = new BitmapProperties1(
                    new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                    96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw);
                s.Target = _drawCtx!.CreateBitmapFromDxgiSurface(buffer, targetProps);
            }
            _dcomp!.CreateTargetForHwnd(s.Hwnd, true, out IDCompositionTarget dcTarget);
            s.DcTarget = dcTarget;
            s.Visual = _dcomp.CreateVisual();
            s.Visual.SetContent(s.Swap);
            s.DcTarget.SetRoot(s.Visual);
            _dcomp.Commit();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[DynamicWallpaper] Composition setup failed for a monitor");
            s.Visual?.Dispose(); s.Visual = null;
            s.DcTarget?.Dispose(); s.DcTarget = null;
            s.Target?.Dispose(); s.Target = null;
            s.Swap?.Dispose(); s.Swap = null;
            return false;
        }
    }

    protected override bool DrawSurfaces(DynamicCollageSet<ID2D1Bitmap> c, DynamicCollageSet<ID2D1Bitmap>? outgoing, float fade, bool dirty)
    {
        var ctx = _drawCtx;
        if (ctx == null) return true;
        foreach (var s in _surfaces)
        {
            if (s.Swap == null || s.Target == null) continue;
            // Each monitor has its own collage at its own size, so this is 1:1. Only between a display change and
            // its rebuild can a collage meet another size: cover, never stretch (#1544).
            var mine = c.For(s.X, s.Y, s.Width, s.Height);
            if (mine == null) continue;
            if (fade < 1f || mine.Dirty) s.NeedsDraw = true;
            if (!s.NeedsDraw || s.Covered) continue;   // nothing new, or nobody can see it
            try
            {
                ctx.Target = s.Target;
                ctx.BeginDraw();
                ctx.Clear(new Color4(0f, 0f, 0f, 1f));
                var old = outgoing?.For(s.X, s.Y, s.Width, s.Height);
                if (old != null) DrawCollage(ctx, old, FitTo(s, old), 1f, 1f);
                DrawCollage(ctx, mine, FitTo(s, mine), old != null ? fade : 1f, fade);
                ctx.Transform = Matrix3x2.Identity;
                var drawn = ctx.EndDraw();

                // Present uses the D3D device the builder's uploads also use: take Direct2D's lock.
                _d2dLock?.Enter();
                SharpGen.Runtime.Result shown;
                try { shown = s.Swap.Present(1, PresentFlags.None); }
                finally { _d2dLock?.Leave(); }

                if (drawn.Failure || shown.Failure)
                {
                    Log.Warning("[DynamicWallpaper] GPU device lost (draw {Draw}, present {Present})", drawn.Code, shown.Code);
                    return false;
                }
                s.NeedsDraw = false;
            }
            catch (Exception ex) { Diag.Swallowed(ex, "dynamic render frame"); }
        }
        return true;
    }

    private static Matrix3x2 FitTo(Surface s, DynamicCollage<ID2D1Bitmap> c)
    {
        var (k, ox, oy) = DynamicFrameBudget.CoverFit(s.Width, s.Height, c.RefW, c.RefH);
        return Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(ox, oy);
    }

    private static void DrawCollage(ID2D1DeviceContext ctx, DynamicCollage<ID2D1Bitmap> c, Matrix3x2 monitor, float baseOpacity, float layerOpacity)
    {
        ctx.Transform = monitor;
        if (c.Base != null) ctx.DrawBitmap(c.Base, baseOpacity, InterpolationMode.Linear);
        foreach (var t in c.Tiles)
        {
            if (t.Frames.Count == 0) continue;
            ctx.Transform =
                Matrix3x2.CreateTranslation(-t.BakeW / 2f, -t.BakeH / 2f) *
                Matrix3x2.CreateScale(t.ScaleX, t.ScaleY) *
                Matrix3x2.CreateRotation(t.AngleRad) *
                Matrix3x2.CreateTranslation(t.Cx, t.Cy) *
                monitor;
            ctx.DrawBitmap(t.Frames[t.Cur], layerOpacity, InterpolationMode.Linear);
        }
        ctx.Transform = monitor;
        if (c.Overlay != null) ctx.DrawBitmap(c.Overlay, layerOpacity, InterpolationMode.Linear);
    }

    protected override void DestroySurfaces()
    {
        foreach (var s in _surfaces)
        {
            try { if (s.Hwnd != IntPtr.Zero) SetParent(s.Hwnd, IntPtr.Zero); }
            catch (Exception ex) { Diag.Swallowed(ex, "dynamic detach"); }
            s.Visual?.Dispose();
            s.DcTarget?.Dispose();
            s.Target?.Dispose();
            s.Swap?.Dispose();
            try { if (s.Hwnd != IntPtr.Zero) DestroyWindow(s.Hwnd); }
            catch (Exception ex) { Diag.Swallowed(ex, "dynamic window close"); }
        }
        _surfaces.Clear();
        _threadId = 0;
    }

    // ================================================================ desktop layer (WPF .Desktop.cs)

    /// <summary>Resolve the desktop wallpaper layer. Detects the Win11 "raised desktop" (Progman has
    /// WS_EX_NOREDIRECTIONBITMAP), spawns the WorkerW with 0x052C(0xD,0x1), then finds the WorkerW and the
    /// SHELLDLL_DefView (the icons) to z-order against.</summary>
    protected override bool PrepareDesktop()
    {
        _progman = FindWindowW("Progman", null);
        _workerW = _shellDefView = IntPtr.Zero;
        if (_progman == IntPtr.Zero) { Log.Warning("[DynamicWallpaper] Progman window not found"); return false; }

        _isRaised = (GetWindowLongW(_progman, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
        SendMessageTimeoutW(_progman, WM_SPAWN_WORKERW, new IntPtr(0xD), new IntPtr(0x1), SMTO_NORMAL, 1000, out _);

        // Classic layout: the WorkerW is the sibling AFTER the top-level window hosting DefView.
        IntPtr classicWorkerW = IntPtr.Zero, defView = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            var p = FindWindowExW(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (p != IntPtr.Zero)
            {
                defView = p;
                var w = FindWindowExW(IntPtr.Zero, hwnd, "WorkerW", null);
                if (w != IntPtr.Zero) classicWorkerW = w;
            }
            return true;
        }, IntPtr.Zero);

        // Raised desktop: DefView + the wallpaper WorkerW are both children of Progman.
        IntPtr defViewUnderProgman = FindWindowExW(_progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr workerChildOfProgman = FindWindowExW(_progman, IntPtr.Zero, "WorkerW", null);
        if (_isRaised)
        {
            _workerW = workerChildOfProgman;
            _shellDefView = defViewUnderProgman != IntPtr.Zero ? defViewUnderProgman : defView;
        }
        else
        {
            _workerW = classicWorkerW != IntPtr.Zero ? classicWorkerW : workerChildOfProgman;
            _shellDefView = defView != IntPtr.Zero ? defView : defViewUnderProgman;
        }
        Log.Information("[DynamicWallpaper] Desktop layer: raised={Raised}, workerW={W}, icons={D}",
            _isRaised, _workerW != IntPtr.Zero, _shellDefView != IntPtr.Zero);
        return (_isRaised ? _progman : _workerW) != IntPtr.Zero;
    }

    /// <summary>Raised desktop: WS_CHILD of Progman (NOT layered: DComp owns the pixels), placed on its monitor,
    /// z-ordered directly below the icons. Classic desktop: child of the WorkerW. Coordinates are relative to the
    /// parent, i.e. virtual-desktop origin removed.</summary>
    private void AttachToDesktop(IntPtr hwnd, Surface s, int vx, int vy)
    {
        try
        {
            if (_isRaised)
            {
                int style = GetWindowLongW(hwnd, GWL_STYLE);
                SetWindowLongW(hwnd, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);
                if (SetParent(hwnd, _progman) == IntPtr.Zero)
                    Log.Warning("[DynamicWallpaper] SetParent(Progman) failed (win32 {Err})", Marshal.GetLastWin32Error());
                SetWindowPos(hwnd, IntPtr.Zero, s.X - vx, s.Y - vy, s.Width, s.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                SetWindowPos(hwnd, _shellDefView, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            else
            {
                if (SetParent(hwnd, _workerW) == IntPtr.Zero)
                    Log.Warning("[DynamicWallpaper] SetParent(WorkerW) failed (win32 {Err})", Marshal.GetLastWin32Error());
                SetWindowPos(hwnd, IntPtr.Zero, s.X - vx, s.Y - vy, s.Width, s.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }
        catch (Exception ex) { Diag.Swallowed(ex, "dynamic attach to desktop"); }
    }

    /// <summary>Explorer reshuffles its children now and then; keep each window directly under the icons. A dead
    /// Progman means Explorer restarted and took our windows with it.</summary>
    private void KeepBelowIcons()
    {
        if (_surfaces.Count > 0 && _progman != IntPtr.Zero && !IsWindow(_progman))
        {
            RequestRestart("Explorer restarted", countsAsFailure: false);
            return;
        }
        if (!_isRaised || _shellDefView == IntPtr.Zero) return;
        foreach (var s in _surfaces)
        {
            try
            {
                if (s.Swap != null && s.Hwnd != IntPtr.Zero)   // attached monitors only
                    SetWindowPos(s.Hwnd, _shellDefView, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch (Exception ex) { Diag.Swallowed(ex, "dynamic keep below icons"); }
        }
    }

    /// <summary>Once a second: which monitors can anyone actually see, and is this PC on battery? A game or a maximised
    /// window in front means that monitor draws nothing at all, so the wallpaper never takes frames from it.</summary>
    protected override void UpdateDesktopState()
    {
        try
        {
            HoldStill = GetSystemPowerStatus(out var power) && power.ACLineStatus == 0;

            var fg = GetForegroundWindow();
            RECT r = default;
            bool anyWindow = fg != IntPtr.Zero && !IsIconic(fg) && !IsShellWindow(fg) && GetWindowRect(fg, out r);
            bool zoomed = anyWindow && IsZoomed(fg);
            var fgMonitor = anyWindow ? MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;

            foreach (var s in _surfaces)
            {
                var centre = new POINT { X = s.X + s.Width / 2, Y = s.Y + s.Height / 2 };
                bool sameMonitor = anyWindow && MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST) == fgMonitor;
                bool covered = anyWindow && DynamicFrameBudget.Covers(
                    r.Left, r.Top, r.Right, r.Bottom, zoomed && sameMonitor, s.X, s.Y, s.Width, s.Height);
                if (s.Covered && !covered) s.NeedsDraw = true;   // uncovered: show the current frame at once
                s.Covered = covered;
            }
        }
        catch (Exception ex) { Diag.Swallowed(ex, "dynamic desktop state"); }
    }

    /// <summary>The desktop and the taskbar are not "a window in front": Progman spans every monitor.</summary>
    private static bool IsShellWindow(IntPtr hwnd)
    {
        var name = new StringBuilder(32);
        GetClassNameW(hwnd, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    /// <summary>WPF RepaintDesktop: make every monitor repaint from the user's own wallpaper. Picture / solid colour:
    /// re-apply what is already set, through the write queue. Slideshow / Spotlight / unknown: never re-set anything
    /// (that would freeze the rotation), only ask the shell to redraw.</summary>
    protected override void AfterStopped()
    {
        // A Static or Takeover wallpaper took over meanwhile: its own write repaints every monitor.
        if (Host.IsActive) return;
        int type = -1;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers"))
            if (key?.GetValue("BackgroundType") is int bt) type = bt;
        string? path;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
            path = key?.GetValue("WallPaper") as string;
        var cache = new Win32Desktop().TranscodedCachePath;
        var target = RepaintTarget(type, path, File.Exists, p => WindowsWallpaperPlatform.IsTranscodedCache(p, cache));
        if (target != null) { Host.QueueDesktopRepaint(target); return; }
        int redrawn = RedrawDesktopWindows();
        Log.Information("[DynamicWallpaper] Desktop redraw only (BackgroundType {Type}): {N} window(s)", type, redrawn);
    }

    /// <summary>WPF RepaintTarget, pure: "" clears to the solid colour, a path re-sets that picture, null only redraws.
    /// Never Windows' own TranscodedWallpaper (#1584).</summary>
    internal static string? RepaintTarget(int backgroundType, string? registryPath, Func<string, bool> exists, Func<string?, bool> isTranscodedCache)
    {
        if (backgroundType == 1) return "";
        if (backgroundType == 0 && !string.IsNullOrEmpty(registryPath) && !isTranscodedCache(registryPath) && exists(registryPath))
            return registryPath;
        return null;
    }

    /// <summary>Redraw Progman and every top-level WorkerW (a classic desktop's WorkerW is its own top-level window).</summary>
    private static int RedrawDesktopWindows()
    {
        const uint flags = RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW;
        int n = 0;
        var progman = FindWindowW("Progman", null);
        if (progman != IntPtr.Zero && RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, flags)) n++;
        EnumWindows((hwnd, _) =>
        {
            var name = new StringBuilder(16);
            GetClassNameW(hwnd, name, name.Capacity);
            if (name.ToString() == "WorkerW" && RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, flags)) n++;
            return true;
        }, IntPtr.Zero);
        return n;
    }

    private sealed class Surface
    {
        public IntPtr Hwnd;
        public int X, Y, Width, Height;
        public IDXGISwapChain1? Swap;
        public ID2D1Bitmap1? Target;
        public IDCompositionTarget? DcTarget;
        public IDCompositionVisual? Visual;
        public bool NeedsDraw, Covered;
    }

    // ================================================================ Win32

    private const string ClassName = "CCP.DynamicWallpaper";
    private static WndProc? _wndProc;   // kept alive for as long as the class is registered
    private static bool _classRegistered;

    private static bool EnsureWindowClass()
    {
        if (_classRegistered) return true;
        _wndProc = DefWindowProcW;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = ClassName,
        };
        if (RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != ERROR_CLASS_ALREADY_EXISTS)
        {
            Log.Warning("[DynamicWallpaper] RegisterClassEx failed (win32 {Err})", Marshal.GetLastWin32Error());
            return false;
        }
        _classRegistered = true;
        return true;
    }

    private const uint WM_SPAWN_WORKERW = 0x052C, SMTO_NORMAL = 0x0000, WM_QUIT = 0x0012, PM_REMOVE = 0x0001;
    private const uint QS_ALLINPUT = 0x04FF, MWMO_INPUTAVAILABLE = 0x0004;
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20, ERROR_CLASS_ALREADY_EXISTS = 1410, SW_SHOWNOACTIVATE = 4;
    private const int WS_CHILD = 0x40000000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private static readonly int WS_POPUP = unchecked((int)0x80000000);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    private const uint RDW_INVALIDATE = 0x0001, RDW_ERASE = 0x0004, RDW_ALLCHILDREN = 0x0080, RDW_UPDATENOW = 0x0100;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint ms, uint wakeMask, uint flags);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? cls, string? name);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLongW(IntPtr hWnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowLongW(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr rgn, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
}
