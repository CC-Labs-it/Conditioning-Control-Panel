using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row Y34-R: the webcam and microphone consent promises read as WPF's (WebcamConsentDialog.xaml:163-167,
/// MicConsentDialog.xaml:158-162). The bold run is followed straight by ", ..." with no space: Avalonia turns the
/// line break between two Runs into a space, which put "active , controlled" on screen.</summary>
public sealed class ConsentPromiseSentenceTests
{
    [Fact]
    public Task WebcamPromiseReadsAsWpfs() => Check(() => new WebcamConsentDialog(), "on whenever this feature is active",
        "• The webcam light is on whenever this feature is active, controlled by Windows itself — we cannot hide it.");

    [Fact]
    public Task MicPromiseReadsAsWpfs() => Check(() => new MicConsentDialog(), "only during a prompt",
        "• By default the mic opens only during a prompt, for a few seconds — not continuously.");

    private static Task Check(Func<Window> make, string bold, string expected) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dialog = make();
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var block = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(dialog).OfType<TextBlock>()
                .Single(t => t.Inlines?.OfType<Run>().Any(r => r.Text == bold) == true);
            var text = string.Concat(block.Inlines!.Select(i => i is Run r ? r.Text : i is LineBreak ? "\n" : ""));
            Assert.Equal(expected, text);
        }
        finally { dialog.Close(); }
        return Task.CompletedTask;
    });
}
