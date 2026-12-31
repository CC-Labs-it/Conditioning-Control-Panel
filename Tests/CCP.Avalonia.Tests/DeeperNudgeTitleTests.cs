using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.DeeperTab.cs:418-449: the mandatory-video enhancement nudge reads, character for character,
/// "✨ Enhanced videos detected" over the intro and the two gap lines. The sparkle is drawn as its Fluent icon
/// (docs/avalonia-decisions.html, fluent-icons 2026-10-10). Still: C:/Projects/ccp-p9-proof/y24/.</summary>
public sealed class DeeperNudgeTitleTests
{
    [Fact]
    public Task NudgeCopyIsWpfsAndTheTitleSparkleIsAnIcon() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var lang = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        try
        {
            Assert.Equal("✨ Enhanced videos detected", Loc.Get("deeper_nudge_title"));
            Assert.Equal("Some videos in your mandatory video folder have enhancements (synced flashes, haptics, overlays and more).", Loc.Get("deeper_nudge_intro"));
            Assert.Equal("• Video enhancement is currently turned OFF, so they won't play.", Loc.Get("deeper_nudge_enhance_off"));
            Assert.Equal("• Some use webcam tracking (gaze / blink), but the webcam engine isn't running.", Loc.Get("deeper_nudge_webcam_off"));

            var body = Loc.Get("deeper_nudge_intro") + "\n\n" + Loc.Get("deeper_nudge_enhance_off") + "\n"
                + Loc.Get("deeper_nudge_webcam_off") + "\n\n" + Loc.Get("deeper_nudge_ask_both");
            var dialog = new MessageDialog(IconText.BareLoc("deeper_nudge_title"), body, showCancel: true,
                okText: Loc.Get("deeper_nudge_yes_both"), cancelText: Loc.Get("companion_ask_not_now"));
            var label = MainShellWindow.UseNudgeTitleIcon(dialog);
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Enhanced videos detected", dialog.Title);
                Assert.False(dialog.FindControl<TextBlock>("TxtTitle")!.IsVisible);
                Assert.Equal("Enhanced videos detected", label.Label.Text);
                var glyph = Assert.Single(label.GetLogicalChildren().OfType<IconGlyph>());
                Assert.Equal(FluentIcons.Common.Symbol.Sparkle, glyph.Kind);

                if (Directory.Exists("C:/Projects"))
                {
                    Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
                    var size = new PixelSize((int)Math.Ceiling(dialog.Bounds.Width), (int)Math.Ceiling(dialog.Bounds.Height));
                    using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                    rtb.Render(dialog);
                    rtb.Save("C:/Projects/ccp-p9-proof/y24/09-deeper-nudge-title.png");
                }
            }
            finally { dialog.Close(); }
        }
        finally { LocalizationManager.Instance.SetLanguage(lang); }
        return Task.CompletedTask;
    });
}
