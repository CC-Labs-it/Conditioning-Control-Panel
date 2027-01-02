using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

internal sealed record MacPicture(string Path, int? Scale, bool? Clip);
internal sealed record MacScreen(string Id, MacPicture Picture);
internal interface IMacWallpaperDesktop
{
    string? SpaceVersion => null;
    MacScreen[] Read();
    bool Set(string display, MacPicture picture);
}

// Studio's existing opt-in owns this adapter. A journal records the previous and
// proposed pictures before each write, including a partial multi-screen update.
// Only an opaque handle reaches settings and the host's stale-restore log.
internal sealed class MacWallpaperPlatform : IWallpaperPlatform
{
    private sealed record Journal(string Handle, MacScreen[] Original, MacScreen[]? Active, MacScreen[]? Pending, string? SpaceVersion);
    private readonly IMacWallpaperDesktop _desktop;
    private readonly Func<string?> _load;
    private readonly Action<string?> _save;
    private readonly Func<string, bool> _exists;
    private Journal? _session;
    private string? _retry;

    internal static bool Allowed => OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("CI") is null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null;

    internal static MacWallpaperPlatform? Create()
    {
        if (!Allowed || global::Avalonia.Application.Current?.ApplicationLifetime is not
            IClassicDesktopStyleApplicationLifetime lifetime) return null;

        var file = Path.Combine(CorePaths.UserData, "mac-wallpaper.json");
        var platform = new MacWallpaperPlatform(new MacWallpaperDesktop(),
            () => Load(file), data => Save(file, data), File.Exists);

        // Desktop shutdown waits for the host's worker on the UI thread. Complete
        // a timed-out restore here on that thread, before the dispatcher exits.
        lifetime.ShutdownRequested += (_, e) => { if (!e.Cancel) platform.Retry(); };
        // Leave the single desktop Exit handler in charge of the teardown order.
        Dispatcher.UIThread.ShutdownStarted += (_, _) => platform.Retry();
        return platform;
    }

    private static string? Load(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException();
            return File.ReadAllText(path);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static void Save(string path, string? data)
    {
        if (!OperatingSystem.IsMacOS() || !Allowed) throw new InvalidOperationException();
        if (data == null) { File.Delete(path); return; }
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(data));
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal MacWallpaperPlatform(IMacWallpaperDesktop desktop, Func<string?> load, Action<string?> save,
        Func<string, bool> exists) => (_desktop, _load, _save, _exists) = (desktop, load, save, exists);

    // Takeover uses these two methods, including its automatic and remote pools.
    // They carry no indication of a local Studio choice. Refuse before any pool scan.
    public string? Capture() => null;
    public bool Apply(string path) => false;

    public string? WhyNotWritable() => Run<string?>(() =>
        Valid(_desktop.Read(), requireFiles: true) ? null : "macOS", "macOS");

    public string? CaptureForCollage() => Run<string?>(() =>
    {
        if (_session != null) return null;
        // A failed stale restore may have outlived the host's one retry. Never
        // overwrite that journal with another capture of our own wallpaper.
        if (_load() is { } text && (!RestoreCore(Parse(text).Handle) || _load() != null)) return null;
        var screens = _desktop.Read();
        if (!Valid(screens, requireFiles: true)) return null;
        var handle = "mac-wallpaper-" + Guid.NewGuid().ToString("N");
        _session = new Journal(handle, screens, null, null, _desktop.SpaceVersion);
        return handle;
    }, null);

    public bool Apply(string path, WallpaperFit fit) => Run(() =>
    {
        if (!Local(path) || !_exists(path)) return false;
        if (_session is { Pending: not null } pending && !RestoreCore(pending.Handle, forRetry: true)) return false;
        if (_session is not { } before || !Valid(before.Original, requireFiles: true)) return false;
        var current = _desktop.Read();
        if (before.SpaceVersion != _desktop.SpaceVersion || !Same(current, before.Active ?? before.Original)) return false;
        var target = before.Original.Select(s => new MacScreen(s.Id, Fit(s.Picture, path, fit))).ToArray();
        var staged = before with { Pending = target };
        _save(JsonSerializer.Serialize(staged));
        _session = staged;
        bool committed = false;
        try
        {
            foreach (var screen in target)
                if (!_desktop.Set(screen.Id, screen.Picture)) return false;
            if (!Same(_desktop.Read(), target)) return false;
            var done = staged with { Active = target, Pending = null };
            _save(JsonSerializer.Serialize(done));
            _session = done;
            committed = true;
            return true;
        }
        finally { if (!committed) RestoreCore(before.Handle, forRetry: true); }
    }, false);

    // NSImageScaling: independent axes = 1, no scaling = 2, proportional = 3.
    private static MacPicture Fit(MacPicture source, string path, WallpaperFit fit) => fit switch
    {
        WallpaperFit.Windows => source with { Path = path },
        WallpaperFit.Fill => new(path, 3, true),
        WallpaperFit.Fit => new(path, 3, false),
        WallpaperFit.Stretch => new(path, 1, false),
        WallpaperFit.Center => new(path, 2, false),
        _ => throw new NotSupportedException() // NSWorkspace has no single image spanning displays.
    };

    public bool Restore(string snapshot)
    {
        if (!snapshot.StartsWith("mac-wallpaper-", StringComparison.Ordinal)) return false;
        Volatile.Write(ref _retry, snapshot);
        return Run(() => RestoreCore(snapshot), false);
    }

    private void Retry()
    {
        if (Volatile.Read(ref _retry) is { } handle) Restore(handle);
    }

    private bool RestoreCore(string snapshot, bool forRetry = false)
    {
        var entry = _session ?? (_load() is { } text ? Parse(text) : null);
        if (entry == null)
        {
            Interlocked.CompareExchange(ref _retry, null, snapshot);
            return true;
        }
        if (entry.Handle != snapshot || !Valid(entry.Original, requireFiles: false)) return false;
        var current = _desktop.Read();
        if (current.Length == 0 || current.Select(s => s.Id).Distinct().Count() != current.Length) return false;
        bool complete = true;
        bool uncertain = entry.SpaceVersion == null || entry.SpaceVersion != _desktop.SpaceVersion;
        var deferred = new System.Collections.Generic.List<MacScreen>();
        foreach (var original in entry.Original)
        {
            var now = Find(current, original.Id);
            if (now == null) { complete = false; continue; }
            var active = Find(entry.Active, original.Id);
            var pending = Find(entry.Pending, original.Id);
            if (now != active && now != pending)
            {
                // Even the original file could belong to a different Space. Leave
                // manual fit changes alone and retain only ambiguous display records.
                if (uncertain && active != null && now.Path != active.Path && now.Path != pending?.Path)
                    deferred.Add(original);
                continue;
            }
            if (now == original.Picture) continue;
            if (!_exists(original.Picture.Path) || !_desktop.Set(original.Id, original.Picture) ||
                Find(_desktop.Read(), original.Id) != original.Picture) complete = false;
        }
        if (!complete || (deferred.Count > 0 && forRetry)) return false;
        if (deferred.Count > 0)
        {
            _save(JsonSerializer.Serialize(entry with { Original = deferred.ToArray() }));
            _session = null;
            return true;
        }
        _save(null);
        // The host keeps its original handle after an apply failure. Only a stop ends the session.
        _session = forRetry ? entry with { Active = null, Pending = null } : null;
        Interlocked.CompareExchange(ref _retry, null, snapshot);
        return true;
    }

    private static Journal Parse(string json) =>
        JsonSerializer.Deserialize<Journal>(json) ?? throw new InvalidDataException();

    private static MacPicture? Find(MacScreen[]? screens, string id) =>
        screens?.SingleOrDefault(s => s.Id == id)?.Picture;

    private static bool Same(MacScreen[] screens, MacScreen[] expected) =>
        screens.Length == expected.Length && expected.All(s => Find(screens, s.Id) == s.Picture);

    // Only restorable static local images. Dynamic HEIC, videos and folders
    // have state that a URL and fit alone cannot put back.
    private static bool Local(string path) => Path.IsPathFullyQualified(path) && !path.Contains('\0') &&
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".tif" or ".tiff";

    private bool Valid(MacScreen[] screens, bool requireFiles) =>
        screens.Length is > 0 and <= 32 && screens.Select(s => s.Id).Distinct().Count() == screens.Length &&
        screens.All(s => !string.IsNullOrEmpty(s.Id) && Local(s.Picture.Path) &&
            (s.Picture.Scale == null || s.Picture.Scale is >= 0 and <= 3) && (!requireFiles || _exists(s.Picture.Path)));

    private T Run<T>(Func<T> operation, T fallback)
    {
        T Safe()
        {
            try { return operation(); }
            catch { return fallback; }
        }

        if (_desktop is not MacWallpaperDesktop) return Safe();
        if (!Allowed) return fallback;
        if (Dispatcher.UIThread.CheckAccess()) return Safe();
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        int waiting = 1;
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Interlocked.Exchange(ref waiting, 0) == 1) result.TrySetResult(Safe());
            });
            // An unstarted operation cannot run after its caller timed out.
            if (!result.Task.Wait(750) && Interlocked.Exchange(ref waiting, 0) == 1) return fallback;
            return result.Task.GetAwaiter().GetResult();
        }
        catch { return fallback; }
    }
}
