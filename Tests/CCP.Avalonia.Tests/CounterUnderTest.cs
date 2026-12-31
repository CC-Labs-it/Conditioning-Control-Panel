using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using Newtonsoft.Json.Linq;

namespace CCP.Avalonia.Tests;

/// <summary>The open Prize Counter, whichever surface shows it: the counter window (a door with no sheet) or a sheet (a
/// wallet door's, or the one a game door slides down inside its own game window, WPF GameCounterSheet). The game-door tests
/// drive the page's frames through it.</summary>
internal sealed class CounterUnderTest
{
    private readonly GameWindow? _window;
    private readonly CounterSheetView? _view;

    /// <summary>Every host -&gt; page frame since this probe was made.</summary>
    internal List<JObject> Sent { get; } = new();

    private CounterUnderTest(GameWindow? window, CounterSheetView? view)
    {
        (_window, _view) = (window, view);
        if (window != null) window.Posted += json => Sent.Add(JObject.Parse(json));
        if (view != null) view.Posted += json => Sent.Add(JObject.Parse(json));
    }

    /// <summary>The counter open now, or null.</summary>
    internal static CounterUnderTest? Now()
    {
        if (GameWindow.OpenForTests(GameWindow.PrizeCounterId) is { } w) return new(w, null);
        return PrizeSheetHost.OpenView is { } v ? new(null, v) : null;
    }

    /// <summary>The open counter is the sheet inside this game's window (never a separate counter window).</summary>
    internal bool IsSheetOver(object gameWindow) => _view != null && ReferenceEquals(_view.DoorWindow, gameWindow)
        && GameWindow.OpenForTests(GameWindow.PrizeCounterId) == null;

    internal object Surface => (object?)_window ?? _view!;

    internal void Ready() => HandleMessage("{\"type\":\"ready\",\"protocol\":1}");

    internal void HandleMessage(string json)
    {
        if (_window != null) _window.HandleMessage(json);
        else _view!.HandleMessage(json);
    }

    internal void CloseFor(string reason)
    {
        if (_window != null) _window.CloseFor(reason);
        else PrizeSheetHost.CloseFor(reason);
    }
}
