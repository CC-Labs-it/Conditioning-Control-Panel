using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>User report: the tube never moved on Detach and never sat on main's left edge.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>WPF's left dock: tube's measured right art edge (less 3 px daylight) on main's left edge.</summary>
    private static PixelPoint Docked(Window main, AvatarTubeWindow tube)
    {
        double s = tube.Width / 780;   // art px scale (headless DesktopScaling is 1)
        int w = (int)Math.Round(tube.Width), h = (int)Math.Round(tube.Height);
        int mainH = (int)Math.Round(main.ClientSize.Height);
        return new PixelPoint(main.Position.X - w + Math.Max(0, StockInsets(tube).Right - 3),
                              (int)Math.Round(main.Position.Y + (mainH - h) / 2.0) + (int)Math.Round(20 * s));
    }

    // Golden alpha columns of Assets/tube.png at alpha > 12: [636, 1129) of 2048.
    // Independently project the shipped art and avatar without calling TryMeasureArtInsetsPx.
    private static (int Left, int Right) StockInsets(AvatarTubeWindow tube)
    {
        var frame = tube.FindControl<Image>("ImgTubeFrame")!;
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        double sc = Math.Min(frame.Bounds.Width / 2048, frame.Bounds.Height / 2048);
        double off = (frame.Bounds.Width - 2048 * sc) / 2;
        var a = frame.TranslatePoint(new Point(off + 636 * sc, 0), tube)!.Value;
        var b = frame.TranslatePoint(new Point(off + 1129 * sc, 0), tube)!.Value;
        var al = avatar.TranslatePoint(default, tube)!.Value;
        var ar = avatar.TranslatePoint(new Point(avatar.Bounds.Width, 0), tube)!.Value;
        return ((int)Math.Floor(Math.Min(a.X, al.X)), (int)Math.Floor(tube.Width - Math.Max(b.X, ar.X)));
    }

    [Fact]
    public Task AttachedDocksLeftFollowsAndToggles() => Run(detached: false, (main, tube) =>
    {
        Assert.False(tube.Topmost);
        Assert.Equal(Docked(main, tube), tube.Position);

        main.Position = new PixelPoint(2100, 300);   // follow a shell move
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Docked(main, tube), tube.Position);

        tube.FindControl<MenuItem>("MenuItemDetach")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(tube.IsDetached);
        Assert.True(tube.Topmost);
        Assert.True(CoreSettings.Current.AvatarTubeDetached);
        Assert.True(tube.FindControl<MenuItem>("MenuItemAttach")!.IsVisible);

        tube.Position = new PixelPoint(50, 60);      // what the WM drag ends in
        Dispatcher.UIThread.RunJobs();
        Assert.True(double.IsNaN(CoreSettings.Current.AvatarTubeLeft) || CoreSettings.Current.AvatarTubeLeft == 123);   // not on every move
        tube.PersistTubePlacement();                 // the pointer release after it
        Assert.Equal(50, CoreSettings.Current.AvatarTubeLeft, 3);
        Assert.Equal(60, CoreSettings.Current.AvatarTubeTop, 3);

        new CompanionHeroCardViewModel().DetachCommand.Execute(null);   // hero chip re-attaches
        Assert.False(tube.IsDetached);
        Assert.False(tube.Topmost);
        Assert.False(CoreSettings.Current.AvatarTubeDetached);
        Assert.Equal(Docked(main, tube), tube.Position);
    });

    /// <summary>audit #1847: the input cut follows the dock side, so her clear margin never sits over
    /// (and steals clicks from) the shell, docked left or right.</summary>
    [Fact]
    public Task InputRectNeverCoversTheShellOnEitherDockSide() => Run(detached: false, (main, tube) =>
    {
        void AssertClear()
        {
            var r = tube.InputRect!.Value;
            var shell = new PixelRect(main.Position, PixelSize.FromSize(main.ClientSize, 1));
            Assert.False(r.Translate(new PixelVector(tube.Position.X, tube.Position.Y)).Intersects(shell));
            Assert.True(r.Width > tube.Width / 4);   // her art still takes clicks
        }
        AssertClear();
        Assert.True(tube.Position.X < main.Position.X);           // left dock
        main.Position = new PixelPoint(0, 200);                    // no room on the left: right dock
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.Position.X > main.Position.X);
        AssertClear();

        // Float (no room either side, she hangs over the shell): both clear margins are cut, her art keeps input.
        main.WindowState = WindowState.Maximized; // WPF never makes room by resizing a maximized shell
        main.Width = 4000;
        Dispatcher.UIThread.RunJobs();
        var f = tube.InputRect!.Value;
        Assert.True(f.X > 0 && f.Right < (int)Math.Round(tube.Width), $"float rect {f}");
        var insets = StockInsets(tube);
        Assert.Equal((int)Math.Round(tube.Width) - Math.Max(0, insets.Left - 3) - Math.Max(0, insets.Right - 3), f.Width);
    });

    /// <summary>The painted-pixel shape never reaches over the shell either, on either dock side.</summary>
    [Fact]
    public Task InputShapeStaysInsideTheDockCut() => Run(detached: false, (main, tube) =>
    {
        void AssertClear()
        {
            tube.ApplyInputShape();
            var clip = tube.InputRect!.Value;
            var shell = new PixelRect(main.Position, PixelSize.FromSize(main.ClientSize, 1));
            Assert.NotEmpty(tube.InputRects!);
            foreach (var r in tube.InputRects!)
            {
                Assert.Equal(r, clip.Intersect(r));
                Assert.False(r.Translate(new PixelVector(tube.Position.X, tube.Position.Y)).Intersects(shell), $"{r} over the shell");
            }
        }
        AssertClear();
        main.Position = new PixelPoint(0, 200);   // right dock
        Dispatcher.UIThread.RunJobs();
        AssertClear();
    });

    /// <summary>Owner, Linux beta: the transparent 780x1080 box swallowed clicks meant for the desktop.
    /// WPF's layered window only takes the mouse on painted pixels (TubeArtAlpha.cs:8-18); the X11
    /// input shape is the art's alpha plus the visible elements over it. The speech bubble is its own
    /// window now (WPF Speech.cs:1060), so a line going up leaves the tube's region alone.</summary>
    [Fact]
    public Task InputShapeIsThePaintedPartsAndTheBubbleLeavesIt() => Run(detached: false, (main, tube) =>
    {
        // Hold the idle bob: it moves her on the real clock between the reads, which is not what this
        // test is about (it flaked on CI at c1a1ef199f, linux shard 0). WPF bobs on every renderer, so the
        // hold is the Rain pause, the one thing that stops it.
        tube.PauseFloatingForRain();
        try
        {
            Assert.False(tube.IsFloating);
            PixelRect[]? sent = null;
            int writes = 0;
            tube.InputShapeWriter = r => { sent = r; writes++; };
            tube.ApplyInputShape();
            var rects = tube.InputRects!;
            Assert.Same(rects, sent);
            int w = (int)Math.Round(tube.Width), h = (int)Math.Round(tube.Height);
            // The canvas corners and the clear band above the glass are empty: clicks fall through.
            Assert.False(TubeInputShape.Hits(rects, 2, 2));
            Assert.False(TubeInputShape.Hits(rects, w - 3, h - 3));
            Assert.False(TubeInputShape.Hits(rects, w / 2, 40));
            // ...while her, her plate and the glass take them.
            Assert.True(TubeInputShape.Hits(rects, Center(tube, "ImgAvatar").X, Center(tube, "ImgAvatar").Y));
            Assert.True(TubeInputShape.Hits(rects, Center(tube, "TitleBox").X, Center(tube, "TitleBox").Y));
            long area = 0;
            foreach (var r in rects) area += (long)r.Width * r.Height;
            Assert.True(area < (long)w * h / 2, $"{area} of {w * h} px take input");

            tube.ApplyInputShape();
            Assert.Equal(1, writes);   // unchanged: the server is not asked again

            tube.GigglePriority("I'm right here, sweetie. Just say the word.", playSound: false, aiGenerated: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.BubbleWindow!.IsVisible);
            tube.ApplyInputShape();
            Assert.True(TubeInputShape.SameRects(rects, tube.InputRects));   // not a pixel more over the desktop
            Assert.Equal(1, writes);
        }
        finally { tube.ResumeFloatingAfterRain(); }
    });

    /// <summary>Owner decision 11-06: WPF's bubble window (Speech.cs:1060-1140) on Linux too - its own
    /// non-topmost window owned by the tube, placed beside her and off main, real size.</summary>
    [Fact]
    public Task BubbleIsItsOwnWindowBesideHerAndOffTheShell() => Run(detached: false, (main, tube) =>
    {
        var bubble = tube.FindControl<Border>("SpeechBubble")!;
        Assert.NotNull(tube.BubbleWindow);
        Assert.False(tube.BubbleWindow!.IsVisible);   // created on open, hidden until she speaks

        tube.GigglePriority("I'm right here, sweetie. Just say the word.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        var w = tube.BubbleWindow!;
        Assert.True(w.IsVisible);
        Assert.False(w.Topmost);                                    // attached: behind other apps with the tube
        Assert.False(w.ShowActivated);
        Assert.False(w.ShowInTaskbar);
        Assert.Same(w, TopLevel.GetTopLevel(bubble));               // drawn by its own window...
        Assert.Same(tube, TopLevel.GetTopLevel(tube.FindControl<Border>("InputPanel")!));   // ...the chat input stays in the tube
        Assert.Equal(15, tube.FindControl<TextBlock>("TxtSpeech")!.FontSize);

        // Placed by Core's SpeechBubblePlacement in physical px: off main (she is docked left of it),
        // the window at the bubble less its 16 DIP margin.
        var plan = tube.LastBubblePlan!.Value;
        Assert.True(plan.Bubble.Right <= main.Position.X - ConditioningControlPanel.AvatarTubeLayout.SpeechBubblePlacement.Gap + 0.5,
            $"bubble {plan.Bubble} reaches main at {main.Position.X}");
        Assert.True(plan.Bubble.W <= AvatarTubeWindow.SpeechBubbleMaxWidth + 0.5);
        Assert.Equal(new PixelPoint((int)Math.Round(plan.Bubble.X - 16), (int)Math.Round(plan.Bubble.Y - 16)), w.Position);

        tube.EndSpeechBubble();
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
    });

    [Fact]
    public Task ChatInputOpeningAndClosingMovesTheVisibleBubble() => Run(detached: true, (main, tube) =>
    {
        tube.Position = new PixelPoint(500, 100);
        tube.GigglePriority("A short line.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        var bubble = tube.BubbleWindow!;
        var input = tube.FindControl<Border>("InputPanel")!;
        Assert.True(bubble.IsVisible);
        Assert.False(input.IsVisible);
        var closed = tube.LastBubblePlan!.Value.Bubble;

        tube.OpenChatInput();
        Dispatcher.UIThread.RunJobs();
        Assert.True(input.IsVisible);
        var open = tube.LastBubblePlan!.Value.Bubble;
        var top = input.PointToScreen(new Point(0, 0)).Y;
        Assert.True(open.Bottom <= top, $"bubble {open}, input top {top}");
        Assert.NotEqual(closed, open);

        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        avatar.RaiseEvent(new PointerPressedEventArgs(avatar, pointer, tube, default, 0,
            new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed), KeyModifiers.None));
        Dispatcher.UIThread.RunJobs();
        Assert.False(input.IsVisible);
        Assert.True(bubble.IsVisible);
        Assert.Equal(closed, tube.LastBubblePlan!.Value.Bubble);
    });

    /// <summary>Its own input shape: only the bubble (and its tail) takes the mouse; the margin
    /// around it, room for the shadow, is click-through like WPF's per-pixel layered window.</summary>
    [Fact]
    public Task BubbleWindowTakesInputOnlyOnTheBubble() => Run(detached: false, (main, tube) =>
    {
        PixelRect[]? sent = null;
        tube.BubbleShapeWriter = r => sent = r;
        tube.GigglePriority("Could you tell me what you want to see next?", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        tube.ApplyBubbleShape();
        var w = tube.BubbleWindow!;
        var bubble = tube.FindControl<Border>("SpeechBubble")!;
        var c = bubble.TranslatePoint(new Point(bubble.Bounds.Width / 2, bubble.Bounds.Height / 2), w)!.Value;
        Assert.NotNull(sent);
        Assert.True(TubeInputShape.Hits(sent!, (int)c.X, (int)c.Y));
        Assert.False(TubeInputShape.Hits(sent!, 2, 2));                                         // the margin
        Assert.False(TubeInputShape.Hits(sent!, (int)w.ClientSize.Width - 3, 2));
        Assert.InRange(sent!.Length, 1, 2);                                                     // the bubble, the tail
    });

    /// <summary>WPF ReassertTopmost / DemoteSpeechBubble (Windowing.cs:1928-1975) and
    /// SpeechBubbleVisibility: the bubble rides in the tube's band and goes with the tube (and,
    /// attached, with main).</summary>
    [Fact]
    public Task BubbleWindowFollowsTheTubesBandAndVisibility() => Run(detached: false, (main, tube) =>
    {
        tube.GigglePriority("Still with you.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        var w = tube.BubbleWindow!;
        Assert.True(w.IsVisible);

        tube.Detach();
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Topmost);           // a free tube is topmost; its bubble sits in that band above it
        Assert.True(w.IsVisible);
        tube.Attach();
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.Topmost);

        main.WindowState = WindowState.Minimized;   // attached: the bubble goes with main
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
        main.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsVisible);

        tube.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
        tube.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsVisible);         // the line is still up: it comes back with her
    });

    /// <summary>The buttons riding the bubble still take real clicks in its window: the chat log's
    /// close button, hit-tested by a pointer press and release at its centre.</summary>
    [Fact]
    public Task ButtonsInTheBubbleWindowStillClick() => Run(detached: false, (main, tube) =>
    {
        tube.ShowChatHistory();
        Dispatcher.UIThread.RunJobs();
        var w = tube.BubbleWindow!;
        Assert.True(w.IsVisible);
        Assert.Equal(AvatarTubeWindow.SpeechBubbleHistoryWidth, tube.FindControl<Border>("SpeechBubble")!.MaxWidth);
        var close = tube.FindControl<Button>("BtnCloseChatHistory")!;
        Assert.Same(w, TopLevel.GetTopLevel(close));
        var p = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        Assert.False(w.IsVisible);
    });

    /// <summary>CB review: the click-bounce wrapper must not hide the per-image scale (mod avatar,
    /// Rain clip) from the input shape, or an enlarged avatar lets clicks through.</summary>
    [Fact]
    public Task InputShapeFollowsAScaledAvatarImage() => Run(detached: true, (main, tube) =>
    {
        tube.InputShapeWriter = _ => { };
        var host = tube.FindControl<Grid>("AvatarBounceHost")!;
        var img = host.Children.OfType<Image>().First(i => i.IsVisible && i.Source != null);
        img.RenderTransform = new global::Avalonia.Media.ScaleTransform(1, 1.6);
        Dispatcher.UIThread.RunJobs();
        tube.ApplyInputShape();
        var hostTop = host.TranslatePoint(new Point(0, 0), tube)!.Value.Y;
        var top = img.TranslatePoint(new Point(img.Bounds.Width / 2, 2), tube)!.Value;
        Assert.True(top.Y < hostTop - 2, $"scaled top {top.Y} not above host top {hostTop}");
        // Her pixels take input, her clear air does not (audit c3 item 7), so look for any input in the band the
        // scale lifted above the host: an unscaled shape ends at the host top.
        var left = img.TranslatePoint(new Point(0, 0), tube)!.Value.X;
        var right = img.TranslatePoint(new Point(img.Bounds.Width, 0), tube)!.Value.X;
        bool lifted = false;
        for (int y = (int)Math.Ceiling(top.Y); y < (int)hostTop - 2 && !lifted; y++)
            for (int x = (int)left; x < (int)right && !lifted; x++)
                lifted = TubeInputShape.Hits(tube.InputRects!, x, y);
        Assert.True(lifted, $"no input between {top.Y} and {hostTop - 2}");
    });

    [Fact]
    public Task EscapeClosesChatHistoryBeforeTheTubeInputCanHandleIt() => Run(detached: false, (main, tube) =>
    {
        tube.OpenChatInput();
        tube.ShowChatHistory();
        Dispatcher.UIThread.RunJobs();
        var input = tube.FindControl<TextBox>("TxtUserInput")!;
        var bubble = tube.BubbleWindow!;
        Assert.Same(tube, TopLevel.GetTopLevel(input));
        Assert.True(bubble.IsVisible);

        var childEscapes = 0;
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            childEscapes++;
            e.Handled = true;
        };

        var shellEscape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        main.RaiseEvent(shellEscape);
        Assert.False(shellEscape.Handled);
        Assert.True(bubble.IsVisible);

        var tubeEscape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        input.RaiseEvent(tubeEscape);
        Assert.False(bubble.IsVisible);
        Assert.True(tubeEscape.Handled);
        Assert.Equal(0, childEscapes);

        // With the log closed, the box's own Escape closes the box (WPF ChatInput.cs:735-739, audit c3 item 4).
        var panel = tube.FindControl<Border>("InputPanel")!;
        Assert.True(panel.IsVisible);
        var boxEscape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        input.RaiseEvent(boxEscape);
        Assert.True(boxEscape.Handled);
        Assert.False(panel.IsVisible);
        Assert.Equal(0, childEscapes);
    });

    [Fact]
    public Task DetachedShapeHasNoDockCutButStillPassesTheClearAir() => Run(detached: true, (main, tube) =>
    {
        tube.InputShapeWriter = _ => { };
        tube.ApplyInputShape();
        Assert.Null(tube.InputRect);
        Assert.NotEmpty(tube.InputRects!);
        Assert.False(TubeInputShape.Hits(tube.InputRects!, 2, 2));
        Assert.True(TubeInputShape.Hits(tube.InputRects!, Center(tube, "ImgAvatar").X, Center(tube, "ImgAvatar").Y));
    });

    [Fact]
    public void ArtMaskMergesRowsAndDropsTheHaze()
    {
        var px = new byte[4 * 3 * 4];
        void A(int x, int y, byte a) => px[(y * 4 + x) * 4 + 3] = a;
        A(1, 0, 255); A(2, 0, 255);
        A(1, 1, 200); A(2, 1, 9);
        A(0, 2, 8); A(3, 2, 9);   // 8 is TubeArtAlpha's haze floor: gone; 9 is art
        var mask = TubeArtMask.FromPixels(px, 4, 3, 16);
        Assert.Equal(new[] { new MaskRun(1, 0, 3, 2), new MaskRun(3, 2, 4, 3) },
            mask.Runs.OrderBy(r => r.Y0).ToArray());

        var into = new System.Collections.Generic.List<PixelRect>();
        TubeInputShape.AddArt(into, mask, new Rect(10, 20, 8, 6));   // 2x scale, offset
        Assert.Contains(new PixelRect(12, 20, 4, 4), into);
        Assert.Contains(new PixelRect(16, 24, 2, 2), into);
    }

    /// <summary>The owner's WSLg desk in X coordinates (xdpyinfo XINERAMA): the 1680x1050 monitor at
    /// 0,235 and the 2048x1152@125% primary as 2560x1440 at 1680,0. Docking only ever looks at MAIN's
    /// monitor, as WPF's DockWorkAreaPx does: no room left of main on its own monitor means a right
    /// dock, even with another monitor on that side. Tube 768x1005, insets 232/345 as UpdatePosition
    /// computes them for that size.</summary>
    [Theory]
    [InlineData(1998, 229, ConditioningControlPanel.AvatarTubeLayout.DockSide.Left, 1575)]   // live state 11-06: X has the tube at +1575
    [InlineData(1700, 229, ConditioningControlPanel.AvatarTubeLayout.DockSide.Right, 3129)]  // main near the primary's left edge
    public void OwnersTwoMonitorDeskDocksLikeWpf(int mainX, int mainY, ConditioningControlPanel.AvatarTubeLayout.DockSide side, int left)
    {
        var primary = new ConditioningControlPanel.AvatarTubeLayout.Box(1680, 0, 2560, 1440);
        var plan = ConditioningControlPanel.AvatarTubeLayout.TubeDockPlacement.Place(
            new ConditioningControlPanel.AvatarTubeLayout.Box(mainX, mainY, 1661, 1002), 768, 1005, 232, 345, 20, primary);
        Assert.Equal(side, plan.Side);
        Assert.Equal(left, plan.Left);
    }

    private static PixelPoint Center(AvatarTubeWindow tube, string name)
    {
        var c = tube.FindControl<Control>(name)!;
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), tube)!.Value;
        return new PixelPoint((int)p.X, (int)p.Y);
    }

    [Fact]
    public Task AttachFromMenu_RestoresTheShellFirst() => Run(detached: true, (main, tube) =>
    {
        main.WindowState = WindowState.Minimized;
        tube.FindControl<MenuItem>("MenuItemAttach")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(WindowState.Normal, main.WindowState);
        Assert.False(tube.IsDetached);
        Assert.Equal(Docked(main, tube), tube.Position);
    });

    [Fact]
    public Task DetachedRestoresSavedPlacement() => Run(detached: true, (main, tube) =>
    {
        Assert.True(tube.IsDetached);
        Assert.True(tube.Topmost);
        Assert.Equal(new PixelPoint(123, 45), tube.Position);
    });

    [Fact]
    public Task DetachedPointerDragCanMoveClearMarginAboveTheScreen() => Run(detached: true, (main, tube) =>
    {
        tube.DragByPointer = true;
        var title = tube.FindControl<Border>("TitleBox")!;
        var start = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), tube)!.Value;
        var before = tube.Position;
        tube.MouseDown(start, MouseButton.Left);
        tube.MouseMove(new Point(start.X + 20, start.Y - 100), RawInputModifiers.LeftMouseButton);
        tube.MouseUp(start, MouseButton.Left);
        Assert.Equal(new PixelPoint(before.X + 20, before.Y - 100), tube.Position);
        Assert.Equal((double)tube.Position.Y, CoreSettings.Current.AvatarTubeTop);
        var dropped = tube.Position;
        tube.MouseMove(default, RawInputModifiers.LeftMouseButton);
        Assert.Equal(dropped, tube.Position);
    });

    [Fact]
    public Task DetachedDragUsesRootPointerSeamAndAllowsUpperThirdNegativeY() => Run(detached: true, (main, tube) =>
    {
        tube.DragByPointer = true;
        var work = (tube.Screens.ScreenFromWindow(tube) ?? tube.Screens.Primary)!.WorkingArea;
        tube.Position = new PixelPoint(123, work.Y + 40);
        var title = tube.FindControl<Border>("TitleBox")!;
        var start = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), tube)!.Value;

        (PixelPoint At, bool Pressed, bool Escape)? pointer = (new PixelPoint(400, 300), true, false);
        tube.DragPointerReader = () => pointer;

        tube.MouseDown(start, MouseButton.Left);
        // Move root pointer up by 300 px while keeping local mouse coords unchanged to prove root seam wins over PointToScreen.
        pointer = (new PixelPoint(440, 0), true, false);
        tube.MouseMove(start, RawInputModifiers.LeftMouseButton);

        Assert.Equal(new PixelPoint(163, work.Y - 260), tube.Position);
        Assert.True(tube.Position.Y < work.Y);

        // Pressed == false from DragPointerReader finishes the drag and ClampOnScreen preserves negative Y.
        pointer = (new PixelPoint(440, 0), false, false);
        tube.MouseMove(start, RawInputModifiers.LeftMouseButton);

        Assert.Equal(new PixelPoint(163, work.Y - 260), tube.Position);
        Assert.Equal((double)(work.Y - 260), CoreSettings.Current.AvatarTubeTop);

        // Drag is finished; further moves do not shift the window.
        pointer = (new PixelPoint(600, 200), true, false);
        tube.MouseMove(start, RawInputModifiers.LeftMouseButton);
        Assert.Equal(new PixelPoint(163, work.Y - 260), tube.Position);
    });

    [Fact]
    public void DetachedX11RaiseUsesOverrideRedirectPathOnlyWithDefaultRaiseTopmost()
    {
        Assert.True(AvatarTubeWindow.ShouldRaiseDetachedOverrideRedirect(
            isAttached: false, AvatarTubeWindow.RaiseTopmost, OverlayBackend.X11));
        Assert.False(AvatarTubeWindow.ShouldRaiseDetachedOverrideRedirect(
            isAttached: true, AvatarTubeWindow.RaiseTopmost, OverlayBackend.X11));
        Assert.False(AvatarTubeWindow.ShouldRaiseDetachedOverrideRedirect(
            isAttached: false, AvatarTubeWindow.RaiseTopmost, OverlayBackend.Win32));
        Assert.False(AvatarTubeWindow.ShouldRaiseDetachedOverrideRedirect(
            isAttached: false, AvatarTubeWindow.RaiseTopmost, OverlayBackend.None));
        Assert.False(AvatarTubeWindow.ShouldRaiseDetachedOverrideRedirect(
            isAttached: false, _ => true, OverlayBackend.X11));
    }

    /// <summary>WPF RestoreSavedPlacement (Windowing.cs:2715-2720): a free tube comes back at its saved size.</summary>
    [Fact]
    public Task DetachedRestoresSavedScale() => Run(detached: true, (main, tube) =>
    {
        Assert.Equal(0.75, tube.CurrentScale);
        Assert.Equal(0.75, CoreSettings.Current.AvatarTubeScale);
    }, scale: 0.75);

    [Fact]
    public Task Chaos_detaches_once_and_restores_only_its_own_detach() => Run(detached: false, (main, tube) =>
    {
        tube.SetChaosRunActive(true);
        Assert.True(tube.IsDetached);
        var parked = tube.Position;
        tube.SetChaosRunActive(true);
        Assert.Equal(parked, tube.Position);
        tube.SetChaosRunActive(false);
        Assert.False(tube.IsDetached);
    });

    [Fact]
    public Task Chaos_parks_the_attached_tube_at_the_bottom_left_of_the_primary_work_area() => Run(detached: false, (main, tube) =>
    {
        tube.SetChaosRunActive(true);
        var screen = tube.Screens.Primary!;
        var work = screen.WorkingArea;
        var margin = (int)Math.Round(12 * screen.Scaling);
        Assert.Equal(new PixelPoint(work.X + margin,
            work.Bottom - (int)Math.Round(Math.Max(120, tube.Bounds.Height) * screen.Scaling) - margin), tube.Position);
        tube.SetChaosRunActive(false);
    });

    // WPF FullscreenCheckTimer_Tick (Windowing.cs:289-359) has no Chaos-run exit: the run detaches her and her 500 ms
    // ReassertTopmost keeps running, so she stays slotted against the host and the run's windows as outside a run.
    [Fact]
    public Task Chaos_keeps_the_detached_tubes_topmost_tick() => Run(detached: false, (main, tube) =>
    {
        var saved = AvatarTubeWindow.RaiseTopmost;
        int raised = 0;
        AvatarTubeWindow.RaiseTopmost = _ => { raised++; return true; };
        try
        {
            tube.SetChaosRunActive(true);
            Assert.True(tube.IsDetached);
            raised = 0;
            tube.FullscreenCheckTick();
            Assert.True(raised >= 1);
        }
        finally
        {
            tube.SetChaosRunActive(false);
            AvatarTubeWindow.RaiseTopmost = saved;
        }
    });

    [Fact]
    public Task Chaos_leaves_a_previously_detached_tube_alone() => Run(detached: true, (main, tube) =>
    {
        var original = tube.Position;
        tube.SetChaosRunActive(true);
        Assert.Equal(original, tube.Position);
        tube.SetChaosRunActive(false);
        Assert.True(tube.IsDetached);
        Assert.Equal(original, tube.Position);
    });

    // Base types bubble lines through a typewriter: finish the line before reading it (as ServiceReactions FinishLine).
    private static string NoteLine(AvatarTubeWindow tube)
    {
        while (tube.TypewriterFrame is { } tick) tick();
        return tube.FindControl<TextBlock>("TxtSpeech")!.Text ?? "";
    }

    private static Task RunNoteClip(Action<Window, AvatarTubeWindow, string, Func<(int Started, int Stopped, string? Path, string? Tag, float Vol, Action? Finish)>> body) =>
        Run(detached: false, (main, tube) =>
        {
            var (oldStop, oldOne) = (CoreAudio.PlayStoppableProvider, CoreAudio.PlayOneShotProvider);
            var s = CoreSettings.Current;
            var saved = (s.MasterVolume, s.CompanionVoiceLevel, s.AvatarEnabled, s.NewYearNoteReactionSeen);
            var clip = Path.GetTempFileName();
            int started = 0, stopped = 0;
            string? path = null, tag = null;
            float vol = -1f;
            Action? finish = null;
            CoreAudio.PlayStoppableProvider = (p, v, t, _, d) => { started++; path = p; vol = v; tag = t; finish = d; return () => stopped++; };
            CoreAudio.PlayOneShotProvider = (p, v, t, _, d) => { started++; path = p; vol = v; tag = t; finish = d; };
            s.AvatarEnabled = true; s.MasterVolume = 80; s.CompanionVoiceLevel = CompanionVoiceGain.DefaultLevel; s.NewYearNoteReactionSeen = false;
            try { body(main, tube, clip, () => (started, stopped, path, tag, vol, finish)); }
            finally
            {
                (CoreAudio.PlayStoppableProvider, CoreAudio.PlayOneShotProvider) = (oldStop, oldOne);
                (s.MasterVolume, s.CompanionVoiceLevel, s.AvatarEnabled, s.NewYearNoteReactionSeen) = saved;
                File.Delete(clip);
            }
        });

    [Fact]
    public Task PlayNoteClip_MissingFileNoOpsAndDoesNotShowBubble() => RunNoteClip((_, tube, _, state) =>
    {
        Assert.False(tube.PlayNoteClip(""));
        Assert.False(tube.PlayNoteClip(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav")));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, state().Started);
        Assert.False(tube.HasBubbleUp);
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
    });

    [Fact]
    public Task PlayNoteClip_PlaysUninterruptiblyWithNoteGainAndCleansUpOnFinish() => RunNoteClip((_, tube, clip, state) =>
    {
        Assert.True(tube.PlayNoteClip(clip));
        Dispatcher.UIThread.RunJobs();
        var st = state();
        Assert.Equal(clip, st.Path);
        Assert.Equal("note-clip", st.Tag);
        Assert.Equal(CompanionVoiceGain.Current(CompanionVoiceGain.NoteTrim), st.Vol, 4);
        Assert.True(tube.HasBubbleUp);
        Assert.Equal("\u2661", NoteLine(tube));
        Assert.False(tube.FindControl<Border>("AiBadge")!.IsVisible);
        Assert.Empty(tube.ChatHistory);

        int spokenCallbacks = 0;
        tube.Giggle("blocked preset");
        tube.GigglePriority("blocked priority", playSound: false, aiGenerated: false, onSpoken: () => spokenCallbacks++);
        tube.ShowListeningBubble("blocked listening");
        tube.ShowFlashVoice("blocked flash");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, spokenCallbacks);
        Assert.Equal(0, tube.QueuedSpeechCount);
        Assert.Equal("\u2661", NoteLine(tube));

        Assert.NotNull(st.Finish);
        st.Finish!();
        Dispatcher.UIThread.RunJobs();
        tube.GigglePriority("after note", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("after note", NoteLine(tube));
    });

    [Fact]
    public Task ShowEasterEgg_PlaysNoteClipOnceAndLatchesOnlyWhenPlayed() => RunNoteClip((main, tube, clip, state) =>
    {
        var (oldReaders, oldPath, oldLive) = (SettingsTabView.EasterEggReaders, SettingsTabView.NoteClipPath, AvatarTubeWindow.TestLive);
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        SettingsTabView.EasterEggReaders = () => Task.FromResult(7);
        AvatarTubeWindow.TestLive = tube;
        var settings = new SettingsTabView();
        main.Content = settings;
        Dispatcher.UIThread.RunJobs();
        void OpenAndCloseNote()
        {
            _ = settings.ShowEasterEgg();
            Dispatcher.UIThread.RunJobs();
            foreach (var owned in main.OwnedWindows.OfType<EasterEggWindow>().ToArray()) owned.Close();
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            SettingsTabView.NoteClipPath = () => missing;
            OpenAndCloseNote();
            Assert.Equal(0, state().Started);
            Assert.False(CoreSettings.Current.NewYearNoteReactionSeen);

            SettingsTabView.NoteClipPath = () => clip;
            OpenAndCloseNote();
            Assert.Equal(1, state().Started);
            Assert.True(CoreSettings.Current.NewYearNoteReactionSeen);

            state().Finish?.Invoke();
            Dispatcher.UIThread.RunJobs();
            OpenAndCloseNote();
            Assert.Equal(1, state().Started);
        }
        finally
        {
            foreach (var owned in main.OwnedWindows.OfType<EasterEggWindow>().ToArray()) owned.Close();
            main.Content = null;
            (SettingsTabView.EasterEggReaders, SettingsTabView.NoteClipPath, AvatarTubeWindow.TestLive) = (oldReaders, oldPath, oldLive);
        }
    });

    [Fact]
    public Task PlayNoteClip_BlocksLinesPostedBehindItAndAfterItsBubbleEnds() => RunNoteClip((_, tube, clip, state) =>
    {
        int spoken = 0;
        // Both posted off the UI thread: the priority line passes the caller-side check and meets the latch on the UI thread.
        Task.Run(() =>
        {
            Assert.True(tube.PlayNoteClip(clip));
            tube.GigglePriority("posted behind", playSound: false, aiGenerated: false, onSpoken: () => spoken++);
        }).GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, spoken);
        Assert.Equal("\u2661", NoteLine(tube));

        // The caption bubble can end before the clip does; the clip still owns the bubble slot.
        tube.EndSpeechBubble();
        tube.ShowEmoteFeedback("hello", isPending: true);
        tube.ShowFlashVoice("flash line");
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        Assert.Equal("\u2661", NoteLine(tube));

        state().Finish!();
        Dispatcher.UIThread.RunJobs();
        tube.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.PlayNoteClip(clip));
        Assert.Equal(1, state().Started);
    });

    private sealed class SteppedClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public Task PlayNoteClip_TriggerAfterCaptionEndsShowsAndReleasesSpeech() => RunNoteClip((_, tube, clip, state) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.TriggerModeEnabled, s.CustomTriggers, s.AvatarMuted);
        var delays = new System.Collections.Generic.List<Action>();
        var loops = new System.Collections.Generic.List<Action>();
        var clock = new SteppedClock();
        tube.SpeechClock = clock;
        tube.SpeechDelayScheduler = (_, fire) => { delays.Add(fire); return () => { }; };
        tube.TriggerLoopScheduler = (_, tick) => { loops.Add(tick); return () => { }; };
        try
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            s.AvatarMuted = false;
            s.CustomTriggers = new() { "good girl" };
            s.TriggerModeEnabled = true;
            Assert.True(tube.PlayNoteClip(clip));
            Dispatcher.UIThread.RunJobs();

            // WPF ShowTriggerBubbleImmediate ignores the clip lock: once the caption ends, a trigger shows over the clip.
            tube.EndSpeechBubble();
            clock.Now += TimeSpan.FromSeconds(30);
            Assert.True(tube.IsSpeechReady());
            tube.OnTriggerTick();
            delays[^1]();
            for (var i = 0; i < "good girl".Length; i++) loops[^1]();
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
            Assert.Equal("good girl", NoteLine(tube));
            Assert.Equal(0, state().Stopped);   // the trigger line does not cut the note clip

            tube.EndSpeechBubble();
            clock.Now += TimeSpan.FromSeconds(30);
            Assert.True(tube.IsSpeechReady());   // _isGiggling cleared, so preset lines are not stalled
        }
        finally
        {
            state().Finish?.Invoke();
            Dispatcher.UIThread.RunJobs();
            (s.TriggerModeEnabled, s.CustomTriggers, s.AvatarMuted) = saved;
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
        }
    });

    [Fact]
    public Task PlayNoteClip_PanicStopsInProgressAndQueuedNoteClip() => RunNoteClip((_, tube, clip, state) =>
    {
        Assert.True(tube.PlayNoteClip(clip));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, state().Started);
        Assert.True(tube.HasBubbleUp);
        var firstFinish = state().Finish;

        tube.PanicSilence();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, state().Stopped);
        Assert.False(tube.HasBubbleUp);
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);

        tube.GigglePriority("post panic", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("post panic", NoteLine(tube));

        // Stale onFinished from the panicked clip must not unlock a newer clip.
        Assert.True(tube.PlayNoteClip(clip));
        Dispatcher.UIThread.RunJobs();
        var secondFinish = state().Finish;
        firstFinish!();
        Dispatcher.UIThread.RunJobs();
        tube.GigglePriority("blocked by second clip", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("\u2661", NoteLine(tube));
        secondFinish!();
        Dispatcher.UIThread.RunJobs();

        // Queued off-thread start: panic posted before the UI dispatcher drains must win.
        Assert.True(Task.Run(() => tube.PlayNoteClip(clip)).GetAwaiter().GetResult());
        tube.PanicSilence();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, state().Started);
        Assert.False(tube.HasBubbleUp);
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
    });

    /// <summary>WPF Windowing.cs:215, 277-305: on Windows the 500 ms tick restacks an attached visible
    /// tube above main, sheds stray Topmost, respects quiescence and minimized parent, sinks to main
    /// while a game host is active, and stops cleanly on close.</summary>
    [Fact]
    public Task AttachedTubePeriodicTickRestacksShedsStrayTopmostSinksForGameHostAndStopsOnClose() => Run(detached: false, (main, tube) =>
    {
        var prevPeriodic = AvatarTubeWindow.PeriodicRestackEnabled;
        var prevFullscreen = AvatarTubeWindow.OtherAppFullscreen;
        ConditioningControlPanel.Avalonia.Views.Games.GameWindow? host = null;
        try
        {
            AvatarTubeWindow.PeriodicRestackEnabled = () => true;
            AvatarTubeWindow.OtherAppFullscreen = () => false;
            int restacks = 0, sinks = 0;
            tube.RestackAboveForTests = (_, _) => restacks++;
            tube.SinkToMainForTests = (_, _) => sinks++;

            Assert.True(tube.FullscreenCheckTimerRunning);

            // Periodic tick restacks attached tube above main and clears stray Topmost.
            tube.Topmost = true;
            tube.FullscreenCheckTick();
            Assert.False(tube.Topmost);
            Assert.Equal(1, restacks);
            Assert.Equal(0, sinks);

            // Display/move quiescence suppresses periodic restack cleanly.
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.BeginInteractiveMove();
            tube.FullscreenCheckTick();
            Assert.Equal(1, restacks);
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.EndInteractiveMove();
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.ResetForTests();

            // Minimized parent suppresses periodic restack.
            main.WindowState = WindowState.Minimized;
            tube.FullscreenCheckTick();
            Assert.Equal(1, restacks);
            main.WindowState = WindowState.Normal;

            // Active game host switches the 500 ms tick to SinkToMainZOrder instead of RestackAboveOwner.
            host = new ConditioningControlPanel.Avalonia.Views.Games.GameWindow(
                ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Games["fyp"]);
            host.Show();
            int sinksAfterOpen = sinks;
            tube.Topmost = true;
            tube.FullscreenCheckTick();
            Assert.False(tube.Topmost);
            Assert.Equal(1, restacks);
            Assert.Equal(sinksAfterOpen + 1, sinks);
            host.Close();
            host = null;

            // After the host closes, normal periodic restacking resumes.
            tube.FullscreenCheckTick();
            Assert.Equal(2, restacks);

            // Closing the tube stops the 500 ms timer and makes late ticks a safe no-op.
            tube.Close();
            Assert.False(tube.FullscreenCheckTimerRunning);
            tube.FullscreenCheckTick();
            Assert.Equal(2, restacks);
            Assert.Equal(sinksAfterOpen + 1, sinks);
        }
        finally
        {
            host?.Close();
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.EndInteractiveMove();
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.ResetForTests();
            AvatarTubeWindow.PeriodicRestackEnabled = prevPeriodic;
            AvatarTubeWindow.OtherAppFullscreen = prevFullscreen;
        }
    });

    private static Task Run(bool detached, Action<Window, AvatarTubeWindow> body, double scale = 1.0) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settingsDir = Path.Combine(Path.GetTempPath(), "ccp-tube-windowing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var service = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AvatarTubeDetached = detached;
        CoreSettings.Current.AvatarTubeLeft = 123;
        CoreSettings.Current.AvatarTubeTop = 45;
        CoreSettings.Current.AvatarTubeScale = scale;
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            body(main, tube);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
