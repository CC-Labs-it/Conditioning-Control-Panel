using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c3 (handoff-1209/linux-parity/audit-c3.md): the tube findings ported to WPF's behaviour.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>Items 1 and 2: WPF Windowing.cs:2307 and :2386 speak when the user detaches or re-attaches her.</summary>
    [Fact]
    public Task DetachSpeaksWpfsLine() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.Detach();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("I'm free! Ctrl+scroll to resize!", NoteLine(tube));
    });

    [Fact]
    public Task AttachSpeaksWpfsLine() => Run(detached: true, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.Attach();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Back home~", NoteLine(tube));
    });

    /// <summary>Item 4: WPF ChatInput.cs:736-739, Escape in the chat box closes the box. The panic key never
    /// passes through here (its listener is global and keeps the key), so the box is no EscapeClaim surface.</summary>
    [Fact]
    public Task EscapeInTheChatBoxClosesIt() => Run(detached: false, (main, tube) =>
    {
        var panel = tube.FindControl<Border>("InputPanel")!;
        var box = tube.FindControl<TextBox>("TxtUserInput")!;
        panel.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        box.Focus();
        Dispatcher.UIThread.RunJobs();
        tube.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible);
        Assert.False(ConditioningControlPanel.Avalonia.Platform.EscapeClaim.InASurface(box));
    });

    /// <summary>Item 5: WPF ChatInput.cs:858-859, with no AI the reply takes the preset path and stays out of the log.</summary>
    [Fact]
    public Task NoAiReplyStaysOutOfTheChatLog() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AiChatEnabled = false;
        tube.FindControl<TextBox>("TxtUserInput")!.Text = "hello?";
        tube.SendChatAsync().GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        var log = Assert.Single(tube.ChatHistory);
        Assert.True(log.IsUser);
        Assert.Equal("hello?", log.Text);
    });

    /// <summary>Item 10: WPF Avatar.cs:542-560 and :944-975, CCP Default with one emote set titles the tube with
    /// the companion's name and shows no level.</summary>
    [Fact]
    public Task CcpDefaultTitlesTheTubeWithTheCompanionsName() => Run(detached: false, (main, tube) =>
    {
        var oldService = CoreMods.Service;
        var snapshot = new CoreModsSnapshot();
        try
        {
            var mods = new ModService();
            CoreMods.Attach(mods);
            mods.ActivateMod(BuiltInMods.CCPDefaultId);
            var name = mods.GetCompanionName();
            Assert.False(string.IsNullOrWhiteSpace(name));
            Assert.Equal(name, AvatarTubeWindow.AvatarSetTitle(1));
            tube.RefreshTitleDisplay();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(name.ToUpperInvariant(), tube.FindControl<TextBlock>("TxtAvatarTitle")!.Text);
            Assert.False(tube.FindControl<TextBlock>("TxtAvatarLevel")!.IsVisible);
        }
        finally
        {
            snapshot.Dispose();
            typeof(CoreMods).GetProperty(nameof(CoreMods.Service))!.SetValue(null, oldService);
        }
    });

    /// <summary>Item 17: WPF Windowing.cs:1450-1465, an attached tube does not show itself over another app.</summary>
    [Fact]
    public Task AttachedShowTubeWaitsWhileAnotherAppIsInFront() => Run(detached: false, (main, tube) =>
    {
        var seam = AvatarTubeWindow.ForegroundProcessId;
        try
        {
            tube.Hide();
            AvatarTubeWindow.ForegroundProcessId = _ => (uint)Environment.ProcessId + 1;
            tube.ShowTube();
            Dispatcher.UIThread.RunJobs();
            Assert.False(tube.IsVisible);
            AvatarTubeWindow.ForegroundProcessId = _ => 0;   // unknown (headless, Wayland): show
            tube.ShowTube();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.IsVisible);
            tube.Hide();
            AvatarTubeWindow.ForegroundProcessId = _ => (uint)Environment.ProcessId;
            tube.ShowTube();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.IsVisible);
        }
        finally { AvatarTubeWindow.ForegroundProcessId = seam; }
    });

    /// <summary>Item 18: WPF Windowing.cs:1387-1413, activating the shell brings a hidden attached tube back.</summary>
    [Fact]
    public Task ActivatingTheShellShowsAHiddenTube() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.Hide();
        tube.OnParentActivated(main, EventArgs.Empty);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.IsVisible);
        tube.Hide();
        CoreSettings.Current.AvatarEnabled = false;
        tube.OnParentActivated(main, EventArgs.Empty);
        Assert.False(tube.IsVisible);   // the companion switched off stays off
    });

    /// <summary>Item 7: WPF's layered tube takes a click on her painted pixels only. Her picture's clear parts
    /// fall through like the tube art's (TubeArtMask floor 8), her glow and body take it.</summary>
    [Fact]
    public Task HerClearPixelsFallThroughAndHerBodyTakesTheClick() => Run(detached: false, (main, tube) =>
    {
        // 40x60 picture, opaque only in a centre column 8 px wide.
        using var sk = new SKBitmap(40, 60, SKColorType.Bgra8888, SKAlphaType.Premul);
        sk.Erase(SKColors.Transparent);
        using (var canvas = new SKCanvas(sk)) canvas.DrawRect(new SKRect(16, 0, 24, 60), new SKPaint { Color = SKColors.Red });
        using var png = sk.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new MemoryStream(png.ToArray());
        var art = new Bitmap(stream);
        var avatar = tube.FindControl<Image>("ImgAvatar")!;
        tube.FindControl<Image>("ImgTubeFrame")!.IsVisible = false;
        tube.PauseFloatingForRain();
        try
        {
            avatar.Source = art;
            Dispatcher.UIThread.RunJobs();
            tube.InputShapeWriter = _ => { };
            tube.ApplyInputShape();
            var rects = tube.InputRects!;
            var frame = TubeInputShape.UniformFit(art.Size, new Rect(avatar.Bounds.Size));
            Point At(double fx, double fy) => avatar.TranslatePoint(new Point(frame.X + frame.Width * fx, frame.Y + frame.Height * fy), tube)!.Value;
            var body = At(0.5, 0.5); var clear = At(0.05, 0.5);
            Assert.True(TubeInputShape.Hits(rects, (int)body.X, (int)body.Y));
            Assert.False(TubeInputShape.Hits(rects, (int)clear.X, (int)clear.Y));
        }
        finally { tube.ResumeFloatingAfterRain(); }
    });

    /// <summary>Items 7 and 8: the baked glow hugs her outline (not an oval), reaches past the frame by its
    /// blur, and the hit cells are her alpha or that glow above the floor.</summary>
    [Fact]
    public void BakedGlowHugsTheOutline()
    {
        const int w = 40, h = 60, stride = w * 4;
        var px = new byte[stride * h];
        void Fill(int x0, int y0, int x1, int y1) { for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) px[y * stride + x * 4 + 3] = 255; }
        Fill(0, 0, 8, 8);       // top-left blob, touching the frame edge
        Fill(32, 52, 40, 60);   // bottom-right blob
        var cells = AvatarGlow.Bake(px, w, h, stride, dipPerPixel: 1, blurRadiusDip: 10, opacity: 0.6);
        Assert.Equal(2, cells.Cell);
        Assert.True(cells.Pad > 0);
        Assert.Equal(w / 2 + 2 * cells.Pad, cells.Cols);
        byte Glow(int fx, int fy) => cells.Glow![(fy / cells.Cell + cells.Pad) * cells.Cols + fx / cells.Cell + cells.Pad];
        bool Hit(int fx, int fy) => cells.Hit[(fy / cells.Cell + cells.Pad) * cells.Cols + fx / cells.Cell + cells.Pad] != 0;
        Assert.True(Hit(4, 4));
        Assert.True(Glow(11, 4) > TubeArtMask.Floor);     // 3 px past the blob's edge: glow
        Assert.True(Hit(11, 4));
        Assert.True(cells.Glow![(0 + cells.Pad) * cells.Cols + cells.Pad - 1] > 0);   // spills past the frame edge
        Assert.False(Hit(20, 30));                        // the middle between blobs: no oval
        Assert.Equal(0, Glow(20, 30));
        Assert.True(Glow(4, 4) <= (int)Math.Round(255 * 0.6) + 1);
        var noGlow = AvatarGlow.Bake(px, w, h, stride, dipPerPixel: 1, blurRadiusDip: 0, opacity: 0.6);
        Assert.Null(noGlow.Glow);
        Assert.Equal(0, noGlow.Pad);
    }
    /// <summary>WPF EmoteLayers.cs:94-95: the animated layers downscale their 2x frames with a filtered
    /// (HighQuality) pass; they carry the baked glow image, not a live Effect.</summary>
    [Fact]
    public Task AnimatedLayersFilterTheirDownscaleAndCarryNoEffect() => Run(detached: false, (main, tube) =>
    {
        foreach (var name in new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB" })
        {
            var layer = tube.FindControl<AvatarGlowImage>(name)!;
            Assert.Equal(global::Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality,
                global::Avalonia.Media.RenderOptions.GetBitmapInterpolationMode(layer));
            Assert.Null(layer.Effect);
        }
        Assert.Null(tube.FindControl<Control>("AnimatedAvatarGlow"));   // the oval is gone
    });
    /// <summary>WPF Speech.cs:736-750 (read whole for this lane): the voice prompt drops the thinking dots, and a
    /// tube that is not on screen keeps it off the bubble.</summary>
    [Fact]
    public Task ListeningBubbleReplacesThinkingAndStaysOffWhileHidden() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        tube.StartThinkingAnimation();
        Assert.NotNull(tube.ThinkingFrame);
        tube.ShowListeningBubble("listening");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(tube.ThinkingFrame);
        Assert.True(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        tube.HideListeningBubble();
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        main.WindowState = WindowState.Minimized;   // attached: off screen with main
        Dispatcher.UIThread.RunJobs();
        tube.ShowListeningBubble("listening");
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
    });

    /// <summary>WPF AdjustBubbleSize (Speech.cs:869-899), read whole for this lane: every new line starts
    /// scrolled to the top, its font is 14 only past 250 characters of text (link syntax not counted), and
    /// nothing of the last line's inlines (a link, the muted indicator's grey run) shows while it types.</summary>
    [Fact]
    public Task NewLineStartsAtTheTopInItsOwnFontWithNoOldRuns() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarMuted = false;
        var text = tube.FindControl<TextBlock>("TxtSpeech")!;
        var scroller = tube.FindControl<ScrollViewer>("SpeechScroller")!;
        var longLine = string.Join(" ", Enumerable.Repeat("a long line that keeps going", 40));
        tube.GigglePriority(longLine, playSound: false, aiGenerated: false);
        NoteLine(tube);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(14, text.FontSize);
        scroller.Offset = new Vector(0, 60);
        Dispatcher.UIThread.RunJobs();
        Assert.True(scroller.Offset.Y > 0, "the long line scrolls");

        // 240 characters of text, over 250 only with its link syntax: still 15.
        var linked = new string('x', 230) + " [clip](https://example.com/v)";
        text.Inlines ??= new global::Avalonia.Controls.Documents.InlineCollection();
        text.Inlines.Add(new global::Avalonia.Controls.Documents.Run("MUTED"));
        tube.GigglePriority(linked, playSound: false, aiGenerated: false);
        Assert.Equal(0, scroller.Offset.Y);
        Assert.Equal(15, text.FontSize);
        Assert.True(text.Inlines is null || text.Inlines.Count == 0, "the old run is gone while the line types");
        // The thinking frame (WPF RenderSpeechBubbleRaw) draws on a clean bubble too.
        text.Inlines ??= new global::Avalonia.Controls.Documents.InlineCollection();
        text.Inlines.Add(new global::Avalonia.Controls.Documents.Run("MUTED"));
        tube.StartThinkingAnimation();
        Assert.True(text.Inlines is null || text.Inlines.Count == 0, "the thinking phrase draws, not the old run");
        Assert.False(string.IsNullOrEmpty(text.Text));
        tube.StopThinkingAnimation();
        Assert.Equal(15, AvatarTubeWindow.SpeechFontSize(new string('x', 250)));
        Assert.Equal(14, AvatarTubeWindow.SpeechFontSize(new string('x', 251)));
    });
}
