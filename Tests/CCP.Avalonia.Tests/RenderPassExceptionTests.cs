using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>GAPS row 11 (lane z30): one exception inside a render pass must not stop drawing for the rest of the
/// process. WPF: the throw reaches App.xaml.cs DispatcherUnhandledException, which logs it and the app keeps drawing.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class RenderPassExceptionTests
{
    private const string ThrowText = "z30 render-pass throw";

    private sealed class Paint : Control
    {
        internal IBrush Fill = Brushes.Lime;
        internal int Renders;
        internal bool ThrowOnce;
        internal int Throws;

        public override void Render(DrawingContext context)
        {
            Renders++;
            if (ThrowOnce)
            {
                ThrowOnce = false;
                Throws++;
                throw new InvalidOperationException(ThrowText);
            }
            context.FillRectangle(Fill, new Rect(Bounds.Size));
        }
    }

    private static (Window Window, Paint Paint) Open(IBrush fill)
    {
        var paint = new Paint { Fill = fill };
        var window = new Window { Width = 120, Height = 90, Content = paint };
        window.Show();
        return (window, paint);
    }

    /// <summary>The green byte of the frame's centre pixel (index 1 in both Bgra8888 and Rgba8888).</summary>
    private static int CentreGreen(Window window)
    {
        using var frame = window.CaptureRenderedFrame();
        if (frame == null) return -1;
        using var fb = frame.Lock();
        var x = fb.Size.Width / 2;
        var y = fb.Size.Height / 2;
        return Marshal.ReadByte(fb.Address, y * fb.RowBytes + x * 4 + 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenDrawCloseAsync()
    {
        var (window, paint) = Open(Brushes.Lime);
        await LifecycleTestPump.UntilAsync(() => paint.Renders > 0, "a fresh window drew after the throw");
        var weak = new WeakReference(window);
        window.Close();
        Dispatcher.UIThread.RunJobs();
        return weak;
    }

    private static (CrashLog Log, string Dir, DispatcherUnhandledExceptionEventHandler Handler, bool WasAttached)
        AttachAppHandler(Action<Exception> shown, Action exit)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-z30-crash-" + Guid.NewGuid().ToString("N"));
        var log = new CrashLog(dir, "z30", shown, exit);
        var was = CrashLog.DetachDispatcher();
        DispatcherUnhandledExceptionEventHandler handler = (s, e) => log.DispatcherFault(s, e);
        Dispatcher.UIThread.UnhandledException += handler;
        return (log, dir, handler, was);
    }

    private static void DetachAppHandler(DispatcherUnhandledExceptionEventHandler handler, bool wasAttached)
    {
        Dispatcher.UIThread.UnhandledException -= handler;
        if (wasAttached) CrashLog.RegisterDispatcherLast();
    }

    /// <summary>The real app's path: Program.cs attaches CrashLog's dispatcher handler, which marks the fault handled
    /// and logs it. One throw from a control's Render: every other window keeps drawing, the window that threw draws
    /// again on its next pass, a window opened and closed afterwards is collected, and the fault is logged once.</summary>
    [Fact]
    public Task OneRenderThrowIsLoggedAndEveryWindowKeepsDrawing() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        RenderPassRecovery.Install();
        var shown = 0;
        var exits = 0;
        var (_, dir, handler, was) = AttachAppHandler(_ => shown++, () => exits++);
        var (a, thrower) = Open(Brushes.Lime);
        var (b, other) = Open(Brushes.Lime);
        try
        {
            await LifecycleTestPump.UntilAsync(() => thrower.Renders > 0 && other.Renders > 0, "both windows drew first");
            Assert.Equal(255, CentreGreen(b));

            // One pass: the first window's control throws while the second window has fresh paint queued too.
            thrower.ThrowOnce = true;
            thrower.InvalidateVisual();
            other.Fill = Brushes.Magenta;
            other.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => thrower.Throws == 1, "the render pass threw");

            // The second window's new paint reaches the screen.
            await LifecycleTestPump.UntilAsync(() => CentreGreen(b) == 0, "the other window drew its new paint after the throw");
            // The window that threw draws again too.
            thrower.Fill = Brushes.Magenta;
            thrower.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => CentreGreen(a) == 0, "the window that threw drew again");
            // Later paint still lands: drawing did not stop after one good frame.
            other.Fill = Brushes.Lime;
            other.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => CentreGreen(b) == 255, "a later frame still drew");

            // A window opened and closed after the throw is not kept alive by it.
            var weak = await OpenDrawCloseAsync();
            await LifecycleTestPump.UntilAsync(() => !weak.IsAlive, "a closed window was collected after the throw", collect: true);

            // Logged once as a DISPATCHER fault, one error dialog, no exit (it is no GPU render failure).
            var crash = File.ReadAllText(Path.Combine(dir, "crash.log"));
            Assert.Contains("Source: DISPATCHER", crash);
            Assert.Contains(ThrowText, crash);
            Assert.Equal(1, shown);
            Assert.Equal(0, exits);
        }
        finally
        {
            a.Close();
            b.Close();
            DetachAppHandler(handler, was);
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    /// <summary>Why the guard exists, pinned against Avalonia itself: a handler that only marks the fault handled
    /// (CrashLog before lane z30) leaves the compositor stuck, so the other window never shows its new paint; one
    /// re-arm and the same paint lands. If an Avalonia update ever recovers by itself, the first assert fails and
    /// RenderPassRecovery can be removed.</summary>
    [Fact]
    public Task HandlingTheFaultAloneLeavesDrawingStoppedUntilTheCommitIsRearmed() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        RenderPassRecovery.Install();
        Assert.True(RenderPassRecovery.Available, "Avalonia's compositor fields moved: re-read Compositor.CommitCore");
        var was = CrashLog.DetachDispatcher();
        var faults = 0;
        DispatcherUnhandledExceptionEventHandler handledOnly = (_, e) => { faults++; e.Handled = true; };
        Dispatcher.UIThread.UnhandledException += handledOnly;
        var (a, thrower) = Open(Brushes.Lime);
        var (b, other) = Open(Brushes.Lime);
        try
        {
            await LifecycleTestPump.UntilAsync(() => thrower.Renders > 0 && other.Renders > 0, "both windows drew first");
            Assert.Equal(255, CentreGreen(b));
            thrower.ThrowOnce = true;
            thrower.InvalidateVisual();
            other.Fill = Brushes.Magenta;
            other.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => thrower.Throws == 1 && faults == 1, "the render pass threw into the dispatcher handler");

            for (var i = 0; i < 30; i++)
            {
                Assert.Equal(255, CentreGreen(b));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }

            Assert.Equal(1, RenderPassRecovery.AfterDispatcherFault(new InvalidOperationException(ThrowText)));
            await LifecycleTestPump.UntilAsync(() => CentreGreen(b) == 0, "the other window drew once the commit was re-armed");
            Assert.Equal(0, RenderPassRecovery.AfterDispatcherFault(new InvalidOperationException(ThrowText)));
        }
        finally
        {
            a.Close();
            b.Close();
            Dispatcher.UIThread.UnhandledException -= handledOnly;
            RenderPassRecovery.AfterDispatcherFault(new InvalidOperationException(ThrowText));
            if (was) CrashLog.RegisterDispatcherLast();
        }
    });

    /// <summary>The fault F2 found in the test host (PROGRESS.md 11:26): a mutable brush built off the UI thread
    /// throws "a different thread owns it" when the compositor first takes it. In the app, with CrashLog's handler,
    /// the fault is logged and once the brush is gone every window draws again.</summary>
    [Fact]
    public Task ABrushOwnedByAnotherThreadIsLoggedAndDrawingGoesOn() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        RenderPassRecovery.Install();
        var shown = 0;
        var faults = 0;
        DispatcherUnhandledExceptionEventHandler count = (_, _) => faults++;
        Dispatcher.UIThread.UnhandledException += count;
        var (_, dir, handler, was) = AttachAppHandler(_ => shown++, () => { });
        var (a, poisoned) = Open(Brushes.Lime);
        var (b, other) = Open(Brushes.Lime);
        try
        {
            await LifecycleTestPump.UntilAsync(() => poisoned.Renders > 0 && other.Renders > 0, "both windows drew first");
            SolidColorBrush? foreign = null;
            var t = new Thread(() => foreign = new SolidColorBrush(Colors.Magenta));
            t.Start();
            t.Join();
            poisoned.Fill = foreign!;
            poisoned.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => faults > 0, "the foreign brush faulted the pass");

            poisoned.Fill = Brushes.Magenta;
            poisoned.InvalidateVisual();
            other.Fill = Brushes.Magenta;
            other.InvalidateVisual();
            await LifecycleTestPump.UntilAsync(() => CentreGreen(b) == 0, "the other window drew after the foreign brush fault");
            await LifecycleTestPump.UntilAsync(() => CentreGreen(a) == 0, "the faulted window drew once the brush was gone");

            var weak = await OpenDrawCloseAsync();
            await LifecycleTestPump.UntilAsync(() => !weak.IsAlive, "a closed window was collected after the fault", collect: true);
            Assert.Contains("Source: DISPATCHER", File.ReadAllText(Path.Combine(dir, "crash.log")));
        }
        finally
        {
            a.Close();
            b.Close();
            Dispatcher.UIThread.UnhandledException -= count;
            DetachAppHandler(handler, was);
            try { Directory.Delete(dir, true); } catch { }
        }
    });
}
