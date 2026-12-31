using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The WebKitGTK adapter's wait for the UI thread (upstream issue 117): it must serve what the UI thread is
/// waiting for instead of sleeping on it.</summary>
public class WebKitGlibWaitTests
{
    [Fact]
    public void A_wait_whose_answer_needs_this_thread_ends()
    {
        // The UI thread's side: it answers only after this thread ran its request.
        var served = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = Task.Run(async () => await served.Task);
        WebKitGlibWait.Wait(answer, () => served.TrySetResult());
        Assert.True(answer.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_quick_answer_never_runs_the_loop()
    {
        int pumps = 0;
        WebKitGlibWait.Wait(Task.CompletedTask, () => pumps++);
        Assert.Equal(0, pumps);
    }

    [Fact]
    public void What_the_work_threw_comes_back()
        => Assert.Throws<InvalidOperationException>(() => WebKitGlibWait.Wait(Task.FromException(new InvalidOperationException("x")), () => { }));

    [Fact]
    public void Nested_waits_stop_growing_the_stack()
    {
        int depth = 0, deepest = 0;
        using var over = new CancellationTokenSource();
        void Nest()
        {
            deepest = Math.Max(deepest, ++depth);
            if (depth > WebKitGlibWait.DeepestPump) over.Cancel();   // the innermost only waits: let everything answer
            WebKitGlibWait.Wait(Answer(over.Token), Nest);
            depth--;
        }
        Nest();
        Assert.Equal(WebKitGlibWait.DeepestPump + 1, deepest);

        static async Task Answer(CancellationToken until)
        {
            try { await Task.Delay(Timeout.Infinite, until); } catch (OperationCanceledException) { await Task.Delay(300, CancellationToken.None); }
        }
    }

    [Fact]
    public async Task A_message_cancelled_by_the_app_closing_is_not_an_error()
    {
        await WebKitGlibWait.UnlessClosing(Task.FromCanceled(new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WebKitGlibWait.UnlessClosing(Task.FromException(new InvalidOperationException())));
    }

    /// <summary>The shipped package still has the dispatcher in the shape the subclass needs, and its own static entry
    /// point ends up in ours (on any OS: this only builds and calls it).</summary>
    [Fact]
    public void The_packages_dispatcher_can_be_replaced()
    {
        var type = typeof(NativeWebView).Assembly.GetType("Avalonia.Controls.WebViewDispatcher", true)!;
        var made = WebKitGlibWait.Build(type);
        Assert.True(type.IsInstanceOfType(made));
        Assert.Equal(made.GetType(), made.GetType().GetMethod("InvokeHandler", [typeof(Action)])!.DeclaringType);
        Assert.Equal(made.GetType(), made.GetType().GetMethod("InvokeAsyncHandler", [typeof(Action)])!.DeclaringType);
        Assert.True(type.GetProperty("Current")!.CanWrite);
    }
}
