using System;
using Avalonia;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform;
using CCP.Avalonia.Testing;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row h3: the game's still under the counter sheet (WPF GameCounterSheet CaptureAsync) and the cut of the game's
/// native view. The engine captures need a live engine; these pin what does not: the page-canvas fallback's answer, the
/// WebKitGTK cairo copy, and the cut refusing a handle it cannot shape.</summary>
public sealed class GameStillTests
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    [Fact]
    public void ThePagesCanvasAnswerReadsOnEveryEngine() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        // WebView2 quotes a string result, WebKitGTK hands it back raw.
        Assert.Equal("data:x", WebViewStill.Unquote("\"data:x\""));
        Assert.Equal("data:x", WebViewStill.Unquote("data:x"));
        Assert.Null(WebViewStill.Unquote("null"));
        Assert.Null(WebViewStill.Unquote(""));
        using var bmp = WebViewStill.DecodeDataUrl("data:image/png;base64," + OnePixelPng);
        Assert.NotNull(bmp);
        Assert.Equal(new PixelSize(1, 1), bmp!.PixelSize);
        Assert.Null(WebViewStill.DecodeDataUrl("-"));   // the page found no canvas
        // The ask runs inside an animation frame (the WebGL frame is still in its buffer there) and reads the largest canvas.
        Assert.Contains("requestAnimationFrame", WebViewStill.PageFrameAsk);
        Assert.Contains("toDataURL", WebViewStill.PageFrameAsk);
    });

    [Fact]
    public void ACairoImageBecomesTheStill() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        // Two pixels, stride padded to 12 bytes; RGB24 leaves its fourth byte undefined, so it is made opaque.
        var pixels = new byte[] { 10, 20, 30, 0, 40, 50, 60, 7, 0, 0, 0, 0, 1, 2, 3, 0, 4, 5, 6, 0, 0, 0, 0, 0 };
        using var bmp = WebViewStill.ToBitmap(pixels, 2, 2, 12, opaque: true);
        Assert.Equal(new PixelSize(2, 2), bmp.PixelSize);
        Assert.Equal(255, pixels[3]);
        Assert.Equal(255, pixels[7]);
        Assert.Equal(0, pixels[8]);   // the stride's padding is left alone
    });

    private sealed class FakeHandle(string descriptor) : IPlatformHandle
    {
        public IntPtr Handle => new(1);
        public string? HandleDescriptor => descriptor;
    }

    [Fact]
    public void TheCutRefusesAHandleItCannotShape()
    {
        Assert.False(NativeViewCut.Apply(null, cut: true));
        Assert.False(NativeViewCut.Apply(new FakeHandle("NSView"), cut: true));
        if (OperatingSystem.IsWindows()) Assert.False(NativeViewCut.Apply(new FakeHandle("XID"), cut: true));
    }
}
