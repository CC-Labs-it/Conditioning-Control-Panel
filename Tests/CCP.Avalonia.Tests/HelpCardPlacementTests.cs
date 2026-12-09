using System.Linq;
using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF HelpPopover: Popup Placement=Right, HorizontalOffset=10. The card sits right of its "?" with the top
/// edges aligned, flips to the left when the right has no room, and never covers the button. On this head the card
/// lives in the window's overlay layer, and the stock positioner slid it over the "?" when neither side fit
/// (lane F2, InlineLoopVideoTests note); it now narrows on the roomier side instead.</summary>
public sealed class HelpCardPlacementTests
{
    [Theory]
    [InlineData(500, 500, 404, false, false)]   // fits right
    [InlineData(100, 500, 404, true, false)]    // flips left
    [InlineData(230, 220, 404, false, true)]    // neither: roomier right, narrowed
    [InlineData(150, 300, 404, true, true)]     // neither: roomier left, narrowed
    public void TheSideRuleNeverSlidesOverTheButton(double right, double left, double width, bool wantLeft, bool wantNarrow)
        => Assert.Equal((wantLeft, wantNarrow), HelpPopover.ChooseSide(right, left, width));

    [Theory]
    [InlineData(1100, HorizontalAlignment.Left, "right")]
    [InlineData(1100, HorizontalAlignment.Right, "left")]
    [InlineData(520, HorizontalAlignment.Center, "narrow")]
    public void TheCardNeverCoversItsOwnButton(double windowWidth, HorizontalAlignment where, string expect) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var button = new Button { Content = "?", Width = 32, Height = 32, HorizontalAlignment = where, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 60, 24, 0) };
        var host = new Window { Width = windowWidth, Height = 760, Content = new Panel { Children = { button } } };
        try
        {
            HelpPopover.Attach(button, HelpContentService.GetContent("Scheduler"));
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var at = button.TranslatePoint(new Point(16, 16), host)!.Value;
            host.MouseMove(at, RawInputModifiers.None);
            host.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            host.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
            Dispatcher.UIThread.RunJobs();
            Assert.True(HelpPopover.IsOpen(button));

            var card = HelpPopover.PopupContent(button)!;
            var cardRect = new Rect(card.TranslatePoint(new Point(0, 0), host)!.Value, card.Bounds.Size);
            var buttonRect = new Rect(button.TranslatePoint(new Point(0, 0), host)!.Value, button.Bounds.Size);
            var chain = string.Join(" < ", global::Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(card).Select(v => v.GetType().Name + v.Bounds));
            Assert.False(cardRect.Intersects(buttonRect), $"card {cardRect} covers its button {buttonRect}; {chain}");
            Assert.True(cardRect.X >= 0 && cardRect.Right <= windowWidth + 0.5, $"card {cardRect} stays in the window");
            switch (expect)
            {
                case "right":
                    Assert.Equal(buttonRect.Right + HelpPopover.CardGap, cardRect.X, 1);
                    Assert.Equal(buttonRect.Y, cardRect.Y, 1);   // WPF Right: top edges aligned
                    break;
                case "left":
                    Assert.Equal(buttonRect.X - HelpPopover.CardGap, cardRect.Right, 1);
                    Assert.Equal(buttonRect.Y, cardRect.Y, 1);
                    break;
                default:
                    Assert.True(cardRect.X >= buttonRect.Right || cardRect.Right <= buttonRect.X);
                    break;
            }
            if (Environment.GetEnvironmentVariable("CCP_H8_PROOF_DIR") is { Length: > 0 } dir)
                host.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"HelpCard-{expect}-{(int)windowWidth}.png"));
        }
        finally
        {
            HelpPopover.CloseActive();
            HelpPopover.Clear(button);
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
