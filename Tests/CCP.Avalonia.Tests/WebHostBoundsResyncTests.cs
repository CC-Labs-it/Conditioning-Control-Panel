using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 18: after a maximise the page kept its old size in the browser card. WebView2 learns its size
/// from the native window, which Avalonia moves later than it asks, so every size change of the web view now sets the
/// WebView2 bounds again once the change has settled.</summary>
public sealed class WebHostBoundsResyncTests
{
    [Fact]
    public Task EverySizeChangeResyncsTheEngineOnceItHasSettled() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        NativeWebView? view = null;
        var host = new WebHost { RetryFailedConstruction = true, NativeViewFactory = () => view = new NativeWebView() };
        var calls = 0;
        host.NativeBoundsResyncForTests = _ => calls++;
        var window = new Window { Width = 400, Height = 300, Content = host };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.Navigate(new Uri("http://127.0.0.1/page")));
            Assert.NotNull(view);
            Dispatcher.UIThread.RunJobs();
            calls = 0;

            // A maximise is one jump in size: the engine is told again after the jump, once.
            window.Width = 1200;
            window.Height = 900;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls);

            // The resync waits for the native move (AfterRender): it is posted, not run inside the layout pass.
            window.Width = 800;
            window.UpdateLayout();
            Assert.Equal(1, calls);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, calls);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>Preview bug 53: the panel sits in a Viewbox, so a maximise only changes its scale and the web view's own size
    /// never changes. The native window is still resized (Avalonia watches every ancestor's bounds), so the engine must be
    /// told again whenever an ancestor moves or resizes, not only when the view's own size changes.</summary>
    [Fact]
    public Task AScaleOnlyChangeInAViewboxResyncsTheEngine() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        NativeWebView? view = null;
        var host = new WebHost { RetryFailedConstruction = true, NativeViewFactory = () => view = new NativeWebView() };
        var calls = 0;
        host.NativeBoundsResyncForTests = _ => calls++;
        var canvas = new Grid { Width = 400, Height = 300, Children = { host } };
        var window = new Window { Width = 400, Height = 300, Content = new Viewbox { Stretch = global::Avalonia.Media.Stretch.Fill, Child = canvas } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.Navigate(new Uri("http://127.0.0.1/page")));
            Assert.NotNull(view);
            Dispatcher.UIThread.RunJobs();
            var localSize = view!.Bounds.Size;
            calls = 0;

            window.Width = 1200;
            window.Height = 900;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(localSize, view.Bounds.Size);   // the view's own size never moved: only the scale did
            Assert.Equal(1, calls);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>Preview bug 53: a window resized while the browser is hidden (another page) shows the view again at a new
    /// scale with no size change of its own; showing it again tells the engine its size.</summary>
    [Fact]
    public Task ShowingTheViewAgainAfterAResizeResyncsTheEngine() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        NativeWebView? view = null;
        var host = new WebHost { RetryFailedConstruction = true, NativeViewFactory = () => view = new NativeWebView() };
        var calls = 0;
        host.NativeBoundsResyncForTests = _ => calls++;
        var page = new Panel { Children = { host } };
        var canvas = new Grid { Width = 400, Height = 300, Children = { page } };
        var window = new Window { Width = 400, Height = 300, Content = new Viewbox { Stretch = global::Avalonia.Media.Stretch.Fill, Child = canvas } };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.Navigate(new Uri("http://127.0.0.1/page")));
            Assert.NotNull(view);
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = false;
            window.Width = 1200;
            window.Height = 900;
            Dispatcher.UIThread.RunJobs();
            calls = 0;

            page.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void TheBoundsAreTheNativeWindowsOwnSize()
    {
        var bounds = WebHost.BoundsFromWindow(new WebHost.NativeRect { Left = 2600, Top = 140, Right = 4980, Bottom = 1380 });
        Assert.Equal(0, bounds.Left);
        Assert.Equal(0, bounds.Top);
        Assert.Equal(2380, bounds.Right);
        Assert.Equal(1240, bounds.Bottom);
        // ICoreWebView2Controller slots, beside WebViewZoom's 7 and 8 for the zoom factor.
        Assert.Equal(5, WebHost.GetBoundsSlot);
        Assert.Equal(6, WebHost.PutBoundsSlot);
        // Bounds WebView2 already has are not set again; any other size is.
        Assert.False(WebHost.NeedsBounds(bounds, bounds));
        Assert.True(WebHost.NeedsBounds(new WebHost.NativeRect { Right = 1290, Bottom = 760 }, bounds));
        Assert.Equal(23, WebHost.NotifyParentMovedSlot);
    }
}
