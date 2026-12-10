using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// GAPS row 11 (lane z30). WPF: an exception thrown while rendering reaches App.xaml.cs DispatcherUnhandledException,
/// which logs it, and the app keeps drawing. Avalonia 12.2.1 does not recover by itself: a control's Render runs
/// inside <c>Compositor.CommitCore</c> (the queued CompositingRenderer update), and a throw there leaves the
/// compositor's <c>_nextCommit</c> set, so <c>RequestCompositionBatchCommitAsync</c> never asks MediaContext for a
/// commit again. Every window shares that compositor: nothing draws for the rest of the process, and the update
/// actions still queued (each holding its window's renderer) keep every closed window alive. Marking the dispatcher
/// fault handled does not undo it. After CrashLog has logged a dispatcher fault, this re-arms the commit request
/// the throw skipped, so the next frame commits, the queued updates drain and drawing goes on. It swallows nothing:
/// the fault was already logged and handled by CrashLog, and a safety path that throws still throws.
/// </summary>
internal static class RenderPassRecovery
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo? NextCommit = typeof(Compositor).GetField("_nextCommit", Private);
    private static readonly FieldInfo? TriggerCommit = typeof(Compositor).GetField("_triggerCommitRequested", Private);
    private static readonly FieldInfo? SerializationQueue = typeof(Compositor).GetField("_objectSerializationQueue", Private);
    private static readonly FieldInfo? SerializationSet = typeof(Compositor).GetField("_objectSerializationHashSet", Private);
    private static int _logged;
    private static int _installed;
    private static readonly object Marker = new();
    // Every compositor a window opened on, held weakly. Compositor.TryGetDefaultCompositor answers null on some
    // platforms (the headless one), and a desktop lifetime does not list every top level.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compositor, object> Seen = new();

    /// <summary>Program start (CrashLog.Install) and tests: remember the compositor of every window that opens.</summary>
    internal static void Install()
    {
        if (Interlocked.Exchange(ref _installed, 1) != 0) return;
        global::Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler(typeof(global::Avalonia.Controls.Window),
            (sender, _) => Remember(sender as global::Avalonia.Visual));
    }

    internal static void Remember(global::Avalonia.Visual? visual)
    {
        var c = visual == null ? null : ElementComposition.GetElementVisual(visual)?.Compositor;
        if (c != null) Seen.AddOrUpdate(c, Marker);
    }

    /// <summary>True when this Avalonia build still has the compositor fields the recovery reads (pinned by test).</summary>
    internal static bool Available => NextCommit != null && TriggerCommit != null
        && SerializationQueue != null && SerializationSet != null;

    /// <summary>On the UI thread after a dispatcher fault: re-arms every compositor a throw left stuck. Returns how
    /// many were re-armed (0 when nothing was stuck).</summary>
    internal static int AfterDispatcherFault(Exception fault)
    {
        if (!Available || !Dispatcher.UIThread.CheckAccess()) return 0;
        var rearmed = 0;
        foreach (var compositor in Compositors())
        {
            try { if (Rearm(compositor)) rearmed++; }
            catch (Exception ex)
            {
                try { Serilog.Log.Warning(ex, "Render pass recovery failed"); } catch { }
            }
        }
        if (rearmed > 0 && Interlocked.Exchange(ref _logged, 1) == 0)
        {
            try
            {
                Serilog.Log.Warning("A render pass threw ({Type}: {Message}); drawing resumes on the next frame",
                    fault.GetType().Name, fault.Message);
            }
            catch { }
        }
        return rearmed;
    }

    /// <summary>A compositor whose commit a throw interrupted: <c>_nextCommit</c> is set, but the request for it was
    /// already taken off MediaContext's list before the throw. Asking again is harmless when one is still pending
    /// (MediaContext keeps one entry per compositor and throttles on the batch in flight).</summary>
    internal static bool Rearm(Compositor compositor)
    {
        if (NextCommit!.GetValue(compositor) == null) return false;
        // A throw inside serialisation (after the update actions) can leave half an object record in the batch
        // stream; committing that batch would hand the render thread a torn stream. Such a compositor is left as it
        // is (drawing stays stopped, as without this guard) and reported. Every throw seen so far comes from the
        // update actions (a control's Render), before the stream is touched, while each object still waiting to
        // serialise is both in the queue and in the "already queued" set.
        var set = SerializationSet!.GetValue(compositor);
        var queue = SerializationQueue!.GetValue(compositor);
        if (set == null || queue == null || CountOf(set) != CountOf(queue))
        {
            try { Serilog.Log.Error("A render pass threw while serialising a batch; drawing cannot resume safely"); } catch { }
            return false;
        }
        DropForeignObjects(set, queue);
        (TriggerCommit!.GetValue(compositor) as Action)?.Invoke();
        return true;
    }

    /// <summary>A mutable brush (or any compositor object) created on another thread registers itself for
    /// serialisation and then throws "a different thread owns it" in the Render that used it (the PromoCardWindow
    /// HardShadow fault, PROGRESS.md 11:26). Left in the queue it would throw again inside serialisation, where the
    /// batch cannot be saved, so it is taken out here, before that commit: its own change is lost (it can never be
    /// read on this thread anyway), everything else serialises as usual. Returns how many were dropped.</summary>
    internal static int DropForeignObjects(object set, object queue)
    {
        var qt = queue.GetType();
        var dequeue = qt.GetMethod("Dequeue", Type.EmptyTypes);
        var enqueue = qt.GetMethod("Enqueue");
        var remove = set.GetType().GetMethod("Remove");
        var count = CountOf(queue);
        if (dequeue == null || enqueue == null || remove == null || count <= 0) return 0;
        var dropped = 0;
        for (var i = 0; i < count; i++)
        {
            var item = dequeue.Invoke(queue, null);
            if (item is global::Avalonia.AvaloniaObject owned && !owned.CheckAccess())
            {
                remove.Invoke(set, new[] { item });
                dropped++;
                continue;
            }
            enqueue.Invoke(queue, new[] { item });
        }
        if (dropped > 0)
        {
            try { Serilog.Log.Warning("Render pass recovery: {Count} object(s) owned by another thread left out of the next frame", dropped); }
            catch { }
        }
        return dropped;
    }

    private static int CountOf(object? collection) =>
        collection?.GetType().GetProperty("Count")?.GetValue(collection) is int n ? n : -1;

    private static IEnumerable<Compositor> Compositors()
    {
        var seen = new HashSet<Compositor>(ReferenceEqualityComparer.Instance);
        var main = Compositor.TryGetDefaultCompositor();
        if (main != null && seen.Add(main)) yield return main;
        foreach (var pair in Seen)
            if (seen.Add(pair.Key)) yield return pair.Key;
        if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var window in desktop.Windows)
            {
                var c = ElementComposition.GetElementVisual(window)?.Compositor;
                if (c != null && seen.Add(c)) yield return c;
            }
        }
    }
}
