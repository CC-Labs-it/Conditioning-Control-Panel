using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;

namespace ConditioningControlPanel.Avalonia.Platform;

// https://docs.avaloniaui.net/docs/services/activatable-lifetime
// The temporary URL scheme can only ask for a surface. It cannot issue commands,
// authorize a session, import a path, choose a game or carry account information.
internal sealed class MacOpenDocuments : IDisposable
{
    private IActivatableLifetime? _lifetime;
    private Uri? _pending;
    private bool _ready;
    private bool _importing;
    private bool _disposed;

    private MacOpenDocuments() { }

    internal static MacOpenDocuments? Create() =>
        OperatingSystem.IsMacOSVersionAtLeast(15) && !SandboxNet.Active &&
        Environment.GetEnvironmentVariable("CI") is null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null &&
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null
            ? new() : null;

    internal void Attach()
    {
        if (_disposed || _lifetime != null) return;
        _lifetime = Application.Current?.TryGetFeature<IActivatableLifetime>();
        if (_lifetime != null) _lifetime.Activated += Activate;
    }

    internal static string? Surface(Uri? uri) => uri?.OriginalString switch
    {
        "ccp-mac-preview:panel" => LauncherHandoff.PanelKind,
        "ccp-mac-preview:launcher" => LauncherHandoff.LauncherKind,
        _ => null
    };

    internal static string? ModPath(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !uri.IsFile || uri.Host.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.IsUnc) return null;
        var path = uri.LocalPath;
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
            !path.EndsWith(".ccpmod", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget != null) return null;
            return DropRules.Detect([path]) == DropType.Mod ? path : null;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void Activate(object? sender, ActivatedEventArgs args)
    {
        if (_disposed || SandboxNet.Active) return;
        if (args is ProtocolActivatedEventArgs protocol && Surface(protocol.Uri) != null)
            Schedule(protocol.Uri, false);
        else if (args is FileActivatedEventArgs files && files.Files.Count == 1 &&
                 files.Files[0] is IStorageFile file && file.Path is { IsAbsoluteUri: true } uri && uri.IsFile)
            Schedule(uri, true);
    }

    private void Schedule(Uri uri, bool document) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        // A protocol event cannot enter the document path or the other way round.
        if (document ? !uri.IsFile : Surface(uri) == null) return;
        if (_ready) Open(uri);
        else _pending ??= uri;
    });

    internal static bool Eligible(bool ready, bool enabled, bool welcomed, bool ageAccepted,
        bool locked, bool busy) => ready && enabled && welcomed && ageAccepted && !locked && !busy;

    internal static bool Free(bool game, bool launcherEnabled, int dialogs, bool importing) =>
        !game && launcherEnabled && dialogs == 0 && !importing;

    private bool CanOpen(MainShellWindow panel) => !_disposed && !SandboxNet.Active &&
        ReferenceEquals(MainShellWindow.Current, panel) &&
        Free(Views.Games.GameWindow.IsAnyOpen(), LauncherWindow.Instance?.IsEnabled ?? true,
            LauncherWindow.Instance?.OwnedWindows.Count ?? 0, panel._dropImport.Busy) &&
        Eligible(_ready, panel.IsEnabled && panel.OwnedWindows.Count == 0,
            CoreSettings.Current.Welcomed, CoreSettings.Current.HasAcceptedAgeVerification,
            MainShellWindow.LockdownActive, CoreEngine.RunningOrStopIncomplete || CoreSession.IsSessionRunning);

    internal void Ready() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _ready = true;
        var uri = _pending;
        _pending = null;
        if (uri != null) Open(uri);
    }, DispatcherPriority.ApplicationIdle);

    private void Open(Uri uri)
    {
        // Recheck on the UI thread after startup, before even asking the launcher
        // to navigate. An external activation must not generate a close attempt.
        if (_importing || MainShellWindow.Current is not { } current || !CanOpen(current)) return;
        if (Surface(uri) is { } kind)
        {
            LauncherWindow.RouteHandoff(current, kind);
            return;
        }
        // Never install from the activation event. The normal drop flow reads the
        // manifest and requires the same name-and-author confirmation as a user drop.
        if (ModPath(uri) is not { } path) return;
        if (LauncherWindow.Instance is { IsVisible: true } launcher)
            launcher.OpenPanel(panel => _ = Confirm(panel));
        else
        {
            if (!current.IsVisible) current.ShowFromTray();
            _ = Confirm(current);
        }

        async Task Confirm(MainShellWindow target)
        {
            if (_importing || !CanOpen(target) || !target.IsVisible || ModPath(uri) != path) return;
            _importing = true;
            try
            {
                await StageAsync(path, () => CanOpen(target) && target.IsVisible,
                    (copy, eligible) => target.ImportFilesCoreAsync([copy], eligible));
            }
            catch (Exception ex) { Serilog.Log.Debug("Mac mod handoff failed ({Type})", ex.GetType().Name); }
            finally { _importing = false; }
        }
    }

    // Finder may replace a file while the confirmation is open. Peek and install
    // the same private copy. The importer is still the ordinary drop handler.
    internal static async Task StageAsync(string path, Func<bool> eligible, Func<string, Func<bool>, Task> deliver)
    {
        if (!OperatingSystem.IsMacOS() || !eligible()) return;
        var folder = Directory.CreateTempSubdirectory("ccp-finder-");
        string copy = Path.Combine(folder.FullName, "document.ccpmod");
        const UnixFileMode directoryMode = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        try
        {
            await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (!input.CanSeek || input.Length == 0) return;
                await input.CopyToAsync(output);
            }
            File.SetUnixFileMode(copy, UnixFileMode.UserRead);
            File.SetUnixFileMode(folder.FullName, directoryMode);
            if (eligible()) await deliver(copy, eligible);
        }
        finally
        {
            File.SetUnixFileMode(folder.FullName, directoryMode | UnixFileMode.UserWrite);
            File.Delete(copy);
            folder.Delete(recursive: false);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_lifetime != null) _lifetime.Activated -= Activate;
        _lifetime = null;
        _pending = null;
    }
}
