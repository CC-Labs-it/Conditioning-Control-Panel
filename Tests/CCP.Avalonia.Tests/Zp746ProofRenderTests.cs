using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane zp746 proof stills (WPF 7.4.7 rows 746-5, 746-6, 746-7), written to C:/Projects/ccp-p9-proof/zp746/
/// on the desk PC only; elsewhere the renders still run and assert the surfaces are laid out.</summary>
public sealed class Zp746ProofRenderTests
{
    private const string Dir = "C:/Projects/ccp-p9-proof/zp746";

    private static void Save(Window window, Control from, Control to, string name, double pad = 12)
    {
        Dispatcher.UIThread.RunJobs();
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        Assert.True(size.Width > 0 && size.Height > 0);
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(window);
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(Dir);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var full = SkiaSharp.SKBitmap.Decode(ms);
        var a = from.TranslatePoint(new Point(0, 0), window)!.Value;
        var b = to.TranslatePoint(new Point(to.Bounds.Width, to.Bounds.Height), window)!.Value;
        var r = new SkiaSharp.SKRectI(0, (int)Math.Max(0, a.Y - pad), full.Width, (int)Math.Min(full.Height, b.Y + pad));
        using var crop = new SkiaSharp.SKBitmap();
        full.ExtractSubset(crop, r);
        using var img = SkiaSharp.SKImage.FromBitmap(crop);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Dir, name), png.ToArray());
    }

    private static void WithSettings(Action body)
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var old = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown) = (true, true, 1);
        s.MotionLevel = MotionLevel.Off;
        try { body(); }
        finally
        {
            CoreSettings.ServiceProvider = old;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    }

    [Fact]
    public void Video_loop_and_fill_rows_full_screen_and_floating() => AvaloniaTestDispatcher.Run(() => WithSettings(() =>
    {
        var s = CoreSettings.Current;
        s.MandatoryVideoFloating = false;
        var page = new VideoFeatureControl();
        var window = new Window { Content = new ScrollViewer { Content = page }, Width = 1100, Height = 2600 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var loop = page.FindControl<Grid>("RowVideoLoopShort")!;
            var fillNote = page.FindControl<TextBlock>("TxtVideoFillShortNote")!;
            Assert.True(loop.IsEffectivelyVisible);
            Save(window, loop, fillNote, "746-5-video-loop-fill-fullscreen.png");
            page.FindControl<ComboBox>("CmbAppearance")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.False(loop.IsEnabled);
            Save(window, loop, fillNote, "746-5-video-loop-fill-floating.png");
        }
        finally { window.Close(); s.MandatoryVideoFloating = false; }
    }));

    [Fact]
    public void Startup_video_missing_line_and_inbox_card() => AvaloniaTestDispatcher.Run(() => WithSettings(() =>
    {
        CoreSettings.Current.StartupVideoPath = Path.Combine(Path.GetTempPath(), "my-trance-intro-zp746.mp4");
        var section = new GeneralSettingsSection();
        var window = new Window { Content = new ScrollViewer { Content = section }, Width = 1100, Height = 1400 };
        window.Show();
        InboxNoticeCard? card = null;
        try
        {
            Dispatcher.UIThread.RunJobs();
            section.OnSectionShown();
            var txt = section.FindControl<TextBlock>("TxtStartupVideo")!;
            Assert.Equal(Loc.GetF("startup_video_missing", "my-trance-intro-zp746.mp4"), txt.Text);
            var row = txt.GetLogicalAncestors().OfType<Grid>().First();
            Save(window, row, row, "746-6-settings-startup-video-not-found.png", 40);

            card = InboxNoticeCard.Present(null, Loc.Get("startup_video_missing_title"),
                Loc.GetF("startup_video_missing_body", "my-trance-intro-zp746.mp4"), Loc.Get("startup_video_missing_action"), () => { });
            Dispatcher.UIThread.RunJobs();
            var content = (Control)card.Content!;
            Save(card, content, content, "746-6-inbox-notice-card.png", 0);
        }
        finally { card?.Close(); window.Close(); CoreSettings.Current.StartupVideoPath = null; }
    }));

    [Fact]
    public void Companion_glass_rows_and_the_classic_tube_in_neon() => AvaloniaTestDispatcher.Run(() => WithSettings(() =>
    {
        var s = CoreSettings.Current;
        s.AvatarEnabled = true;
        s.TubeNeonGlass = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show(); shell.ShowTab("companion");
            Dispatcher.UIThread.RunJobs();
            shell.RevealCompanionWorkshopCell(CompanionRoomAnchors.WorkshopBehaviorCell);
            Dispatcher.UIThread.RunJobs();
            var cell = shell.Named<AiPage>("CompanionAiTab")!.GetLogicalDescendants().OfType<WorkshopBehaviorCell>().Single();
            cell.SyncFromSettings();
            var neon = cell.FindControl<CheckBox>("ChkTubeNeonGlass")!;
            var midnight = cell.FindControl<CheckBox>("ChkTubeMidnightGlass")!;
            Assert.True(neon.IsChecked);
            // The cell as the Companion tab lays it, in a window of its own (the shell's copy sits in another root).
            var lone = new WorkshopBehaviorCell();
            var cellHost = new Window { Content = new ScrollViewer { Content = lone }, Width = 760, Height = 1600 };
            cellHost.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                lone.SyncFromSettings();
                Save(cellHost, lone.FindControl<CheckBox>("ChkTubeMidnightGlass")!.GetLogicalAncestors().OfType<Grid>().First(),
                    lone.FindControl<CheckBox>("ChkTubeNeonGlass")!.GetLogicalAncestors().OfType<Grid>().First(),
                    "746-7-companion-glass-rows-neon-on.png", 24);
            }
            finally { cellHost.Close(); }

            var tube = shell.Tube!;
            tube.SetTubeStyle(false);
            Dispatcher.UIThread.RunJobs();
            var frame = tube.FindControl<Image>("ImgTubeFrame");
            if (frame != null && Directory.Exists("C:/Projects") && tube.Bounds.Width > 0)
            {
                Directory.CreateDirectory(Dir);
                var size = new PixelSize((int)Math.Ceiling(tube.Bounds.Width), (int)Math.Ceiling(tube.Bounds.Height));
                using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(tube);
                rtb.Save(Path.Combine(Dir, "746-7-classic-tube-neon-attached.png"));
                tube.Detach();   // the real detach: the window moves her into the detached chamber and asks for tube2
                Dispatcher.UIThread.RunJobs();
                size = new PixelSize((int)Math.Ceiling(tube.Bounds.Width), (int)Math.Ceiling(tube.Bounds.Height));
                using var rtb2 = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb2.Render(tube);
                rtb2.Save(Path.Combine(Dir, "746-7-classic-tube-neon-detached.png"));

                // The reference beside it: the same detached tube with the pick off (the standard pane).
                s.TubeNeonGlass = false;
                tube.RefreshTubeGlass();
                Dispatcher.UIThread.RunJobs();
                using var rtb3 = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb3.Render(tube);
                rtb3.Save(Path.Combine(Dir, "746-7-classic-tube-standard-detached-reference.png"));
            }
        }
        finally
        {
            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            s.TubeNeonGlass = false;
        }
    }));
}
