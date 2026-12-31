using System;
using System.Collections.Generic;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;

namespace ConditioningControlPanel.Avalonia.Views.Games;

// WPF ChaosWebViewHost.cs:1787-1807: any host triggers attached-tube stand-down; game hosts suppress companion speech.
internal static class GameActivity
{
    private static readonly HashSet<Window> Open = new();
    private static readonly HashSet<Window> OpenHosts = new();
    internal static event Action? GameActiveChanged;
    internal static event Action? HostActiveChanged;
    internal static bool AnyGameActive => Open.Count != 0;
    internal static bool AnyHostActive => OpenHosts.Count != 0;

    // Install the class handlers before the first Linux game opens, including
    // WebKitGTK sessions where no avatar or external shell touched this type.
    internal static void EnsureInitialized() { }

    static GameActivity()
    {
        if (OperatingSystem.IsLinux())
            GameActiveChanged += () => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetLinuxGame(AnyGameActive);
        foreach (var w in GameWindow.OpenWindowsForTests())
        {
            OpenHosts.Add(w);
            if (Counts(w)) Open.Add(w);
        }
        foreach (var w in IntakeHostWindow.Snapshot())
        {
            OpenHosts.Add(w);
            Open.Add(w);
        }
        if (EmergencyExitWindow.Current is { IsVisible: true } exit) OpenHosts.Add(exit);
        if (OperatingSystem.IsLinux()) global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetLinuxGame(AnyGameActive);
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            if (IsHost(w)) RegisterHost(w);
            if (Counts(w)) Register(w);
        });
        Window.WindowClosedEvent.AddClassHandler<Window>((w, _) =>
        {
            Unregister(w);
        });
    }

    internal static void Register(Window w)
    {
        RegisterHost(w);
        if (Open.Add(w)) GameActiveChanged?.Invoke();
    }

    internal static void RegisterHost(Window w)
    {
        if (OpenHosts.Add(w)) HostActiveChanged?.Invoke();
    }

    internal static void Unregister(Window w)
    {
        bool hostChanged = OpenHosts.Remove(w);
        bool gameChanged = Open.Remove(w);
        if (hostChanged) HostActiveChanged?.Invoke();
        if (gameChanged) GameActiveChanged?.Invoke();
    }

    private static bool IsHost(Window w) =>
        w is IntakeHostWindow || w is GameWindow || w is EmergencyExitWindow || w is EmiCodexWindow;

    private static bool Counts(Window w) => w is IntakeHostWindow ||
        w is GameWindow game && game.Spec.Id != GameWindow.FypId && game.Spec.Id != "loom";
}
