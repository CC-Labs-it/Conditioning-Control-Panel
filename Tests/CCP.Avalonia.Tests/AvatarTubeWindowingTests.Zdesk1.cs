using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Desk run 1210 still 01-max-secondary.png (lane zdesk1): the tube's bubble read "I'm free! Ctrl+scroll to".
/// That is the slow typewriter mid-line (WPF Speech.cs:559 types every preset bubble, 75 ms a character for this
/// 32-character line, about 2.4 s), with the bubble window sized to the text typed so far, as WPF's SizeToContent
/// window is. Typed out, the whole line sits on one row inside the bubble on both heads.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private const string FreeLine = "I'm free! Ctrl+scroll to resize!";

    [Fact]
    public Task TheDetachLineTypesOutWholeOnOneRow() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.SpeechDelayScheduler = (_, fire) => { fire(); return () => { }; };
        tube.Detach();
        Dispatcher.UIThread.RunJobs();
        var text = tube.FindControl<TextBlock>("TxtSpeech")!;
        var bubble = tube.FindControl<Border>("SpeechBubble")!;

        // Mid-typing: the desk still's text, and a bubble only as wide as that text (the window is SizeToContent).
        while (text.Text != "I'm free! Ctrl+scroll to" && tube.TypewriterFrame is { } step) step();
        Assert.Equal("I'm free! Ctrl+scroll to", text.Text);
        Assert.NotNull(tube.TypewriterFrame);   // still typing
        Settle(tube);
        double partialW = bubble.Bounds.Width;
        Assert.Equal("I'm free! Ctrl+scroll to", text.Text);
        SaveBubble(tube, "C:/Projects/ccp-p9-proof/zdesk1/01-bubble-mid-typing.png");

        while (tube.TypewriterFrame is { } step) step();
        Assert.Equal(FreeLine, text.Text);
        Settle(tube);
        var plan = tube.LastBubblePlan!.Value;
        // One row of 21 DIP leading (WPF xaml:140-149 LineHeight 21), wider than the partial bubble, under the 340 cap.
        Assert.True(text.Bounds.Height <= 21.5, $"text {text.Bounds.Height} DIP tall: wrapped");
        Assert.True(bubble.Bounds.Width > partialW, $"full {bubble.Bounds.Width} vs partial {partialW}");
        Assert.True(bubble.Bounds.Width <= AvatarTubeWindow.SpeechBubbleMaxWidth);
        Assert.True(text.Bounds.Width <= plan.ContentMaxWidth + 0.5);
        SaveBubble(tube, "C:/Projects/ccp-p9-proof/zdesk1/01-bubble-typed-out.png");
    });

    // The headless platform resizes a window on a posted job (it emulates X11), so layout and jobs run in turn.
    private static void Settle(AvatarTubeWindow tube)
    {
        for (int i = 0; i < 4; i++) { tube.BubbleWindow!.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void SaveBubble(AvatarTubeWindow tube, string path)
    {
        if (!Directory.Exists("C:/Projects") || tube.BubbleWindow is not { IsVisible: true } w || w.Content is not Control root) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (root.Transitions != null) { root.Transitions = null; root.Opacity = 1; }   // headless runs no fade clock
        double k = w.RenderScaling > 0 ? w.RenderScaling : 1;
        using var rtb = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(root.Bounds.Width * k), (int)Math.Ceiling(root.Bounds.Height * k)), new Vector(96 * k, 96 * k));
        rtb.Render(root);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        using var bmp = SKBitmap.Decode(ms.ToArray());
        using var bg = new SKBitmap(bmp.Width + 40, bmp.Height + 40, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bg))
        {
            canvas.Clear(new SKColor(20, 18, 28));
            canvas.DrawBitmap(bmp, 20, 20);
        }
        using var png = bg.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
    }
}
