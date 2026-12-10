using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y46 stills: a host window with the friends drawer's popup laid over it where it sits on screen
/// (headless draws a popup as its own top level). Written only when CCP_TEST_EVIDENCE_DIR is set.</summary>
internal static class FriendsDrawerStills
{
    internal static string? Dir => Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } d ? d : null;

    internal static void Save(TopLevel host, TopLevel? popup, string name)
    {
        if (Dir is not { } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(host);
        if (popup != null) HeadlessRendering.RenderLiveTree(popup);
        Dispatcher.UIThread.RunJobs();
        using var hostFrame = host.CaptureRenderedFrame();
        using var popupFrame = popup?.CaptureRenderedFrame();
        if (hostFrame == null) return;
        // The canvas is the union of both, so a drawer that left the window's frame still shows whole.
        var origin = host.PointToScreen(new Point(0, 0));
        var hostRect = new Rect(origin.X, origin.Y, hostFrame.Size.Width, hostFrame.Size.Height);
        var all = hostRect;
        Rect? popupRect = null;
        if (popup != null && popupFrame != null)
        {
            var at = popup.PointToScreen(new Point(0, 0));
            popupRect = new Rect(at.X, at.Y, popupFrame.Size.Width, popupFrame.Size.Height);
            all = all.Union(popupRect.Value);
        }
        using var target = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(all.Width), (int)Math.Ceiling(all.Height)), hostFrame.Dpi);
        using (var ctx = target.CreateDrawingContext())
        {
            ctx.FillRectangle(global::Avalonia.Media.Brushes.Black, new Rect(all.Size));
            ctx.DrawImage(hostFrame, hostRect.Translate(new Vector(-all.X, -all.Y)));
            if (popupRect is { } pr) ctx.DrawImage(popupFrame!, pr.Translate(new Vector(-all.X, -all.Y)));
        }
        target.Save(Path.Combine(dir, name));
    }
}
