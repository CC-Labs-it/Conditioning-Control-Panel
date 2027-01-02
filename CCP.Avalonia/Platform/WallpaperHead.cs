using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF <c>App.Wallpaper</c> + <c>App.DynamicWallpaper</c> on this head: one <see cref="WallpaperHost"/> for the
/// Takeover shuffle AND Studio > Wallpaper (they share the write queue and the #692 breadcrumb, as WPF's one
/// WallpaperService does), over the Win32 desktop on Windows and the desktop's own setter on Linux. The owner's
/// instruction of 2026-12-09 (the full 1 to 1) replaces the 2026-11-01 / 2026-11-11 decisions that kept the
/// Wallpaper door shut here. A sandbox run (CCP_USERDATA_DIR) never touches the real desktop.
/// </summary>
internal static class WallpaperHead
{
    internal static WallpaperHost? Service;
    /// <summary>The Linux desktop with no wallpaper interface CCP can write and put back, or null (Windows, or a
    /// supported desktop). The Studio page names it.</summary>
    internal static string? UnsupportedDesktop;
    private static AppSettings? _hooked;

    internal static void Initialize()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"))) return;
        IWallpaperPlatform platform;
        if (OperatingSystem.IsWindows()) platform = new WindowsWallpaperPlatform(new Win32Desktop());
        else if (OperatingSystem.IsLinux())
        {
            var linux = new LinuxWallpaperPlatform();
            UnsupportedDesktop = linux.UnsupportedDesktop;
            platform = linux;
        }
        else if (OperatingSystem.IsMacOS() && MacWallpaperPlatform.Create() is { } mac) platform = mac;
        else return;
        ReadResetWallpaper(CorePaths.UserData, CoreSettings.Current);
        Service = new WallpaperHost(platform, EmptyPool);
        Service.Dynamic = DynamicWallpaperFactory.Create(Service);
        CollageComposer.PrimaryScreenProvider = PrimaryScreenPixels;
        // WPF DynamicWallpaperService ctor: a saved Dynamic choice under performance mode falls back to Static.
        var s = CoreSettings.Current;
        if (s.PerformanceMode && s.CollageMode == WallpaperMode.Dynamic) { s.CollageMode = WallpaperMode.Static; CoreSettings.Save(); }
        Hook(s);
        if (CoreSettings.Service is { } svc) svc.CurrentReplaced += () => Hook(CoreSettings.Current);
        if (string.IsNullOrEmpty(s.WallpaperOriginalPath)) _ = Service.RestoreStaleAsync();
        else _ = RestoreOnLaunch(Service, CorePaths.UserData);
    }

    private const string ResetWallpaper = "wallpaper.pre-reset";

    internal static async Task PrepareResetAsync(string dir, AppSettings settings, WallpaperHost? host)
    {
        if (host == null) return;
        var snapshot = settings.WallpaperOriginalPath;
        try
        {
            // Stop the dynamic host on its UI thread. Shutdown queues disk and desktop work on its worker.
            if (await host.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(2))) return;
        }
        catch (Exception ex) { Log.Warning(ex, "[RESET] Wallpaper restore deferred"); }
        if (string.IsNullOrEmpty(snapshot)) snapshot = settings.WallpaperOriginalPath;
        if (!string.IsNullOrEmpty(snapshot))
            LocalFileSafety.Replace(Path.Combine(dir, ResetWallpaper), temp => File.WriteAllText(temp, snapshot));
    }

    internal static void ReadResetWallpaper(string dir, AppSettings settings)
    {
        try
        {
            var marker = Path.Combine(dir, ResetWallpaper);
            if (string.IsNullOrEmpty(settings.WallpaperOriginalPath) && File.Exists(marker))
                settings.WallpaperOriginalPath = File.ReadAllText(marker);
        }
        catch (Exception ex) { Log.Warning(ex, "[RESET] Could not read the saved desktop"); }
    }

    internal static async Task RestoreOnLaunch(WallpaperHost host, string dir)
    {
        try
        {
            if (await host.RestoreStaleAsync()) File.Delete(Path.Combine(dir, ResetWallpaper));
        }
        catch (Exception ex) { Log.Warning(ex, "[RESET] Wallpaper recovery failed"); }
    }

    private static void Hook(AppSettings? settings)
    {
        if (_hooked != null) _hooked.PropertyChanged -= OnSettingChanged;
        _hooked = settings;
        if (_hooked != null) _hooked.PropertyChanged += OnSettingChanged;
    }

    /// <summary>WPF DynamicWallpaperService.OnSettingChanged: performance mode switched on while Dynamic is picked
    /// makes the saved mode Static, and a running Dynamic wallpaper hands over.</summary>
    private static void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.PerformanceMode)) return;
        var s = CoreSettings.Current;
        if (!s.PerformanceMode || s.CollageMode != WallpaperMode.Dynamic) return;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                s.CollageMode = WallpaperMode.Static;
                CoreSettings.Save();
                Log.Information("[DynamicWallpaper] Performance mode on - wallpaper switched to Static");
                if (Service?.CollageRunning == true || Service?.Dynamic?.IsRunning == true)
                    Service?.RestartCollage();
            }
            catch (Exception ex) { Log.Warning("[DynamicWallpaper] Performance-mode switch failed: {Error}", ex.Message); }
        });
    }

    /// <summary>The primary screen in physical pixels, for the Static collage canvas (WPF GetSystemMetrics).</summary>
    internal static (int W, int H) PrimaryScreenPixels()
    {
        var screens = (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow?.Screens;
        var primary = screens?.Primary;
        if (primary != null) return (primary.Bounds.Width, primary.Bounds.Height);
        return (1920, 1080);
    }

    /// <summary>WPF App.xaml.cs:2023 KillAllAudio: the collage first (Deactivate refuses while it runs), then the
    /// Takeover wallpaper. Every stop-everything gesture, "Run with CCP" or not.</summary>
    internal static void PanicStop()
    {
        var host = Service;
        if (host == null) return;
        host.StopCollage();
        _ = host.DeactivateAsync();
    }

    // WPF WallpaperService.cs:203-208. Fire hands off to the UI thread, so the host's worker may call this.
    internal static void EmptyPool()
    {
        RemoteMediaOffer.Offer("wallpaper");
        Views.Windows.EmiDesk.EmiOffers.AnnounceEmptyLibrary();
    }
}
