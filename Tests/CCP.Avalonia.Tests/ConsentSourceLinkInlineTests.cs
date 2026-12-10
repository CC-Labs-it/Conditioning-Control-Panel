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
    private const string Sentence = "Want to verify? The source code for this feature is public. ";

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
            var line = link.FindAncestorOfType<TextBlock>();
            Assert.NotNull(line);
            var inlines = line!.Inlines!;
            Assert.Equal(Sentence, Assert.IsType<Run>(inlines[0]).Text);
            Assert.Same(link, Assert.IsType<InlineUIContainer>(inlines[1]).Child);
            Assert.True(link.IsEffectivelyVisible);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                dialog.FindControl<ScrollViewer>("PanelStep2")!.ScrollToEnd();   // the sentence sits at the step's foot
                for (int i = 0; i < 3; i++) { dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
                Directory.CreateDirectory(dir);
                HeadlessRendering.RenderLiveTree(dialog);
                using var frame = dialog.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, still));
            }
        }
        finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
