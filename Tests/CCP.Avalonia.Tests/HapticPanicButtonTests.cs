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
/// Review Y4 (row B24): the Haptics page's PANIC STOP called only the mixer's stop, which mutes for 0.4 s, so
/// audio sync, a script or a remote loop drove the toy again. It now runs the panic pass's toy rows, and only
/// those: a toy stop, not a panic (no video, session or engine stop, no Chaster hold, no quiet aftermath).
/// Recording stand-in rows, no toy.
/// </summary>
public sealed class HapticPanicButtonTests
{
    [Fact]
    public Task The_button_runs_the_toy_rows_and_nothing_else() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var prev = PanicSurfaces.All;
        var stopped = new List<string>();
        PanicSurfaces.All = prev.Select(x => new PanicSurfaces.Surface(x.Id, _ => stopped.Add(x.Id))).ToArray();
        PanicAftermath.EndQuiet();
        try
        {
            new HapticsTabView().FindControl<Button>("BtnHapticPanic")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(new[] { "goon-toys", "audio-sync", "haptics", "remote-haptics" }, stopped);   // registry order
            foreach (var kept in new[] { "engine", "mandatory-video", "browser-media", "program-session", "chaster-hold", "lock-cards" })
                Assert.DoesNotContain(kept, stopped);
            Assert.False(PanicAftermath.TriggersSilenced());   // no panic aftermath armed
        }
        finally
        {
            PanicSurfaces.All = prev;
            PanicAftermath.EndQuiet();
        }
        return Task.CompletedTask;
    });
}
