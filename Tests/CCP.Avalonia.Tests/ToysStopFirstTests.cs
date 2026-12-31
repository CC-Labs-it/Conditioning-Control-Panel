using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Row C47: the panic pass, the six-blink stop and the Haptics page's PANIC STOP each reach the toys through the
/// registry's toy rows, where the audio-sync row's own stop can wait up to 1 s on the window's thread before the
/// "haptics" row (and, in the panic pass, about 60 window-thread rows come first). The mixer's immediate stop now
/// runs first on all three paths. The stand-in audio-sync row stands for that wait: it reads the toy-stop count the
/// moment it is entered, before it could return, so a stop that runs after it is seen as late. The registry's toy
/// rows still run afterwards. Recording stand-ins, no toy.
/// </summary>
public sealed class ToysStopFirstTests
{
    private static Task WithStandIns(System.Action<List<string>, System.Func<int>, System.Func<int?>> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var prevAll = PanicSurfaces.All;
            var prevFirst = PanicSurfaces.ToysOffFirst;
            var stopped = new List<string>();
            var toyStops = 0;
            int? toyStopsWhenAudioSyncEntered = null;
            PanicSurfaces.All = prevAll.Select(x => new PanicSurfaces.Surface(x.Id, _ =>
            {
                if (x.Id == "audio-sync") toyStopsWhenAudioSyncEntered = toyStops;
                stopped.Add(x.Id);
            })).ToArray();
            PanicSurfaces.ToysOffFirst = () => toyStops++;
            PanicAftermath.EndQuiet();
            try { body(stopped, () => toyStops, () => toyStopsWhenAudioSyncEntered); }
            finally
            {
                PanicSurfaces.All = prevAll;
                PanicSurfaces.ToysOffFirst = prevFirst;
                PanicAftermath.EndQuiet();
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task The_panic_pass_stops_the_toys_before_its_first_row() => WithStandIns((stopped, toyStops, atAudioSync) =>
    {
        int? beforeFirstRow = null;
        var first = PanicSurfaces.All[0];
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface(first.Id, sh => { beforeFirstRow = toyStops(); first.Stop(sh); }) }
            .Concat(PanicSurfaces.All.Skip(1)).ToArray();

        PanicSurfaces.StopAll("row C47 test", aftermathArmed: true);

        Assert.Equal(1, beforeFirstRow);
        Assert.Equal(1, atAudioSync());
        Assert.Contains("audio-sync", stopped);   // the registry's toy rows still run afterwards
        Assert.Contains("haptics", stopped);
    });

    [Fact]
    public Task The_six_blink_stop_stops_the_toys_before_the_audio_sync_wait() => WithStandIns((stopped, toyStops, atAudioSync) =>
    {
        MainShellWindow.StopAllForRecalibration(null);

        Assert.Equal(1, atAudioSync());
        Assert.Equal(PanicSurfaces.ToyStopIds, stopped.Where(PanicSurfaces.ToyStopIds.Contains));   // the toy rows still run
    });

    [Fact]
    public Task The_Haptics_page_button_stops_the_toys_before_the_audio_sync_wait() => WithStandIns((stopped, toyStops, atAudioSync) =>
    {
        new HapticsTabView().FindControl<Button>("BtnHapticPanic")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(1, atAudioSync());
        Assert.Equal(new[] { "goon-toys", "audio-sync", "haptics", "remote-haptics" }, stopped);
    });
}
