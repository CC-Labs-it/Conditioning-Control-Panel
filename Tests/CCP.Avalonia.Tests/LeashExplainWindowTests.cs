using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LeashExplainer.cs:193-196: the explainer closes on Escape in PreviewKeyDown, before the
/// focused control inside it can take the key.</summary>
public sealed class LeashExplainWindowTests
{
    [Fact]
    public Task EscapeClosesTheExplainerBeforeTheFocusedControlCanHandleIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var w = Assert.IsType<LeashExplainWindow>(LeashExplainWindow.Open(null));
        try
        {
            var ok = w.GetLogicalDescendants().OfType<Button>().Single(b => (b.Tag as string) == "leash-explain-got-it");
            var childKeys = new List<Key>();
            ok.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                childKeys.Add(e.Key);
                if (e.Key == Key.Escape) e.Handled = true;
            }, RoutingStrategies.Tunnel);

            ok.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F9 });
            Assert.True(w.IsVisible);

            var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            ok.RaiseEvent(escape);
            Assert.False(w.IsVisible);
            Assert.True(escape.Handled);
            Assert.Equal(new[] { Key.F9 }, childKeys);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });
}
