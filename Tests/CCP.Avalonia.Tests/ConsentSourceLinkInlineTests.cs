using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF WebcamConsentDialog.xaml:177-182 and MicConsentDialog.xaml:172-177: on the "how it works" step the
/// "View on GitHub" link finishes the sentence "Want to verify? The source code for this feature is public." inline,
/// in the same TextBlock. This head had the link as its own row under the sentence. Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public class ConsentSourceLinkInlineTests
{
    private const string Sentence = "Want to verify? The source code for this feature is public.";

    [Fact]
    public Task WebcamConsentLinkFinishesTheSentence() => Check(() => new WebcamConsentDialog(), "y34-webcam-consent-step2.png");

    [Fact]
    public Task MicConsentLinkFinishesTheSentence() => Check(() => new MicConsentDialog(), "y34-mic-consent-step2.png");

    private static Task Check(Func<Window> make, string still) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dialog = make();
        try
        {
            dialog.Show();
            dialog.FindControl<Control>("PanelStep1")!.IsVisible = false;
            dialog.FindControl<Control>("PanelStep2")!.IsVisible = true;
            for (int i = 0; i < 3; i++) { dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var link = dialog.FindControl<SafeHyperlinkButton>("LnkSource")!;
            Assert.NotNull(link.NavigateUri);
            if (dialog is WebcamConsentDialog) Assert.EndsWith("/CCP.Core/Services/Webcam", link.NavigateUri!.AbsolutePath);   // the code that really runs
            var sentence = dialog.FindControl<TextBlock>("TxtSourceSentence")!;
            Assert.Equal(Sentence, sentence.Text);
            Assert.True(link.IsEffectivelyVisible);
            // On the sentence's own line, straight after it: same top, starting where the sentence ends.
            var at = link.TranslatePoint(new Point(0, 0), dialog)!.Value;
            var end = sentence.TranslatePoint(new Point(sentence.Bounds.Width, 0), dialog)!.Value;
            Assert.Equal(end.Y, at.Y, 1);
            Assert.InRange(at.X - end.X, 0, 12);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                var scroller = dialog.FindControl<ScrollViewer>("PanelStep2")!;   // the sentence sits at the step's foot
                for (int i = 0; i < 3; i++) { scroller.ScrollToEnd(); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                Directory.CreateDirectory(dir);
                HeadlessRendering.RenderLiveTree(dialog);
                using var frame = dialog.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, still));
                for (int step = 3; dialog is WebcamConsentDialog && step <= 4; step++)
                {
                    for (int i = 1; i <= 4; i++) dialog.FindControl<Control>("PanelStep" + i)!.IsVisible = i == step;
                    for (int i = 0; i < 3; i++) { dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                    HeadlessRendering.RenderLiveTree(dialog);
                    using var page = dialog.CaptureRenderedFrame();
                    page?.Save(Path.Combine(dir, still.Replace("step2", "step" + step)));
                }
            }
        }
        finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
