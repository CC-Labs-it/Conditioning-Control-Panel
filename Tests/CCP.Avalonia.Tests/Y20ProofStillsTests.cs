using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y20 proof stills (audit-c23 items 1-6, 9, 11 and the MessageDialog sweep): headless frames written to
/// C:/Projects/ccp-p9-proof/y20/after/ when C:/Projects exists. They assert only that a frame was drawn.</summary>
public sealed class Y20ProofStillsTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/y20/after";
    /// <summary>One reviewed SFW still from the local Scrolller capture kit (list.json, 2026-11-26); local file only.</summary>
    private const string KitPicture = "C:/tc-ad/pics/2026-11-26/stills/bikinis_60135667.jpg";

    internal static void Save(Control c, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var w = Math.Max(1, (int)Math.Ceiling(c.Bounds.Width));
        var h = Math.Max(1, (int)Math.Ceiling(c.Bounds.Height));
        // The app's dark ground under the control, so white-on-glass text reads as it does in the panel.
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.FillRectangle(new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#0D0D1A")), new Rect(0, 0, w, h));
            ctx.FillRectangle(new global::Avalonia.Media.VisualBrush(c) { Stretch = global::Avalonia.Media.Stretch.None,
                AlignmentX = global::Avalonia.Media.AlignmentX.Left, AlignmentY = global::Avalonia.Media.AlignmentY.Top }, new Rect(0, 0, w, h));
        }
        rtb.Save(Path.Combine(ProofDir, name));
    }

    private static void SaveFrame(Window w, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(ProofDir, name));
    }

    private static Task Run(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        OnlineMeterTestPlatform.EnsureApplication();
        LocalizationManager.Instance.SetLanguage("en");
        await body();
    });

    [Theory]
    [InlineData("warning-yesno", MessageIcon.Warning, true)]
    [InlineData("question-yesno", MessageIcon.Question, true)]
    [InlineData("information-ok", MessageIcon.Information, false)]
    [InlineData("error-ok", MessageIcon.Error, false)]
    public Task MessageDialogStills(string name, MessageIcon icon, bool yesNo) => Run(async () =>
    {
        var owner = new Window { Width = 600, Height = 400 };
        owner.Show();
        try
        {
            var dlg = yesNo
                ? new MessageDialog("Confirm Uninstall", "Uninstall 'Sample mod'? Its files are removed from this PC.", showCancel: true,
                    okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"), icon: icon)
                : new MessageDialog("Preset Saved", "Preset 'Evening' saved!\n\n12 images, 3 videos enabled.\n0 assets disabled.",
                    showCancel: false, icon: icon);
            var shown = dlg.ShowDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            SaveFrame(dlg, $"MessageDialog-{name}.png");
            dlg.Close(false);
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task AssetPresetNameDialogStill() => Run(async () =>
    {
        var owner = new Window { Width = 600, Height = 400 };
        owner.Show();
        try
        {
            var dlg = new AssetPresetNameDialog(Loc.Get("title_save_asset_preset"), Loc.GetF("label_asset_preset_default_0", 2));
            var shown = dlg.ShowDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            SaveFrame(dlg, "AssetPresetNameDialog.png");
            dlg.Close(false);
            await shown;
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task CreditChipAndOnlineBlockStills() => Run(async () =>
    {
        // The chip stands over whatever the show puts on screen, so the still puts it on a real Scrolller picture from the
        // reviewed local kit (owner capture rule); nothing is fetched here, and without the kit the dark ground stays.
        var badge = new ScrolllerCreditBadge { Margin = new Thickness(0, 0, 8, 8) };
        var stage = new Panel { Width = 360, Height = 240, Background = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#0D0D1A")) };
        Bitmap? picture = null;
        if (File.Exists(KitPicture))
        {
            picture = new Bitmap(KitPicture);
            stage.Children.Add(new Image { Source = picture, Stretch = global::Avalonia.Media.Stretch.UniformToFill });
        }
        stage.Children.Add(badge);
        var host = new Window { Width = 360, Height = 240, Content = stage };
        host.Show();
        badge.SetShown(true);
        await Task.Delay(ScrolllerCreditBadge.FadeMs * 3);   // past the fade-in
        Dispatcher.UIThread.RunJobs();
        // The headless clock may not have run the transition: the still shows the badge at rest, as after its fade-in.
        badge.Transitions = null;
        badge.Opacity = ScrolllerCreditBadge.ShownOpacity;
        Assert.True(badge.IsVisible);
        host.UpdateLayout();
        Save(stage, "ScrolllerCreditBadge.png");
        host.Close();
        picture?.Dispose();

        var tab = new AssetsTabView();
        var win = new Window { Width = 900, Height = 1100, Content = new ScrollViewer { Content = tab } };
        win.Show();
        tab.FindControl<Control>("OnlineOfficialNote")!.IsVisible = true;
        tab.FindControl<Control>("RemoteMediaDetails")!.IsVisible = true;
        tab.OnlineMeterCard.IsVisible = true;
        // A live day share, as the meter shows with online media in play (42 % used, official, Free plan).
        tab.PaintOnlineMeter(ConditioningControlPanel.Services.Fyp.Online.OnlineMeterRules.For("mixed", true, true, 42, false, ConditioningControlPanel.Services.Fyp.Online.ScrolllerPlan.Free, true, false),
            DateTime.Now, DateTime.Now.AddHours(5));
        Dispatcher.UIThread.RunJobs();
        tab.FindControl<Control>("OnlineOfficialNote")!.IsVisible = true;
        tab.FindControl<Control>("RemoteMediaDetails")!.IsVisible = true;
        tab.OnlineMeterCard.IsVisible = true;   // the meter paint may fold it again with no live state; this still is about its place
        Dispatcher.UIThread.RunJobs();
        win.UpdateLayout();
        Save(tab.FindControl<Control>("OnlineOfficialNote")!, "OnlineOfficialNote-stamp.png");
        Save(tab.FindControl<Control>("RemoteMediaDetails")!, "RemoteMediaDetails-meter-first.png");
        win.Close();
    });
}
