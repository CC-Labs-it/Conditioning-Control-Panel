using System;
using System.Threading.Tasks;
using System.Windows.Input;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Views.Controls.Companion;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion;

internal static class CompanionLinkLauncher
{
    // Small host seam: tests capture navigation without creating a native browser or real desktop.
    internal static Func<string, Task<bool?>> Navigate = url =>
        MainShellWindow.Current?.NavigateCompanionUrlAsync(url) ?? Task.FromResult<bool?>(false);

    internal static ICommand CommandFor(string url) => new OpenCommand(url);

    internal static async Task OpenAsync(string? url)
    {
        try
        {
            if (RemoteControlTabView.Relay.IsValueCreated && RemoteControlTabView.Relay.Value.ControllerConnected)
                return;
            if (!CompanionLinkNavigation.TryBrowserUri(url, out var uri)) return;
            // The shell claims the browser interaction and requests video autoplay after the page loads.
            if (await Navigate(url!) != false) return;
            // WPF MainWindow/MainWindow.Browser.cs:661-666 blocks embedded navigation in offline mode
            // (showing the offline toast and returning false), and Views/Controls/Companion/Runtime/
            // CompanionLinkLauncher.cs:49-65 falls through to the external HTTPS opener on false.
            if (CompanionLinkNavigation.CanOpenExternally(uri!))
                await AppUpdater.OpenUrl(MainShellWindow.Current, url!);
        }
        catch (Exception ex) { Log.Warning(ex, "Companion watch chip failed to open its link"); }
    }

    private sealed class OpenCommand(string url) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public async void Execute(object? parameter) => await OpenAsync(url);
    }
}
