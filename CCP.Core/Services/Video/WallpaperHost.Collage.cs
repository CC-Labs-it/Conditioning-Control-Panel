using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.WallpaperEngine;
using Serilog;

namespace ConditioningControlPanel.Services;

/// <summary>The moving wallpaper (Studio > Wallpaper > Dynamic) as each head draws it. WPF
/// <c>DynamicWallpaperService</c>: Start and Stop never wait (panic runs through Stop), and a PC that cannot run it
/// reports <see cref="IsUnavailable"/>, after which Static stands in for the rest of the run.</summary>
public interface IDynamicWallpaper
{
    bool IsUnavailable { get; }
    /// <summary>Started and not stopped since (WPF _active).</summary>
    bool IsRunning { get; }
    void Start();
    void Stop();
    void RefreshSchedule();
    bool WaitStopped(TimeSpan timeout);
}

/// <summary>
/// PORTED from WPF <c>Services/Video/WallpaperService.Collage.cs</c> (7.4.5): Studio > Wallpaper. A collage composed
/// from the user's own selected images (or one picture they picked), up while a session runs, or the whole time CCP is
/// open with "Run with CCP". Panic always takes it down; a plain Stop leaves it only under "Run with CCP". It shares the
/// Takeover shuffle's write queue and the #692 breadcrumb (<see cref="AppSettings.WallpaperOriginalPath"/>), so a crash
/// still puts the user's own wallpaper back on the next launch (<see cref="RestoreStaleAsync"/>). Every desktop write
/// goes through <see cref="IWallpaperPlatform"/>: the Win32 calls WPF makes on Windows, gsettings / Plasma / xfconf on
/// Linux.
/// </summary>
public sealed partial class WallpaperHost
{
    private readonly object _collageLock = new();
    private volatile bool _collageRunning, _ownImageRunning;
    private int _collageGen, _composing;
    private string? _collageFile;          // the Static collage on the desktop (a temp file the next one replaces)
    private string? _lastPack;             // never the same theme folder twice in a row
    private WallpaperFit _collageFit;      // the fit taken at start; a fit change restarts the wallpaper (#1544)
    private Timer? _collageTimer;
    private bool _modHooked;
    private readonly Random _rng = new();

    /// <summary>Raised (on any thread) when the picture "Save this wallpaper" would copy changes: a new collage, an
    /// own image going up, a stop.</summary>
    public event EventHandler? SavableWallpaperChanged;

    /// <summary>The head's moving wallpaper, or null where this platform has none (Static stands in).</summary>
    public IDynamicWallpaper? Dynamic { get; set; }

    // Test seams.
    internal Func<IReadOnlyList<string>, string, string, string, CollageLayout, string?> Composer =
        (sources, dir, accent, background, layout) => CollageComposer.Compose(sources, dir, accent, background, layout);
    internal Func<CollageSources.Selection> SelectionSnapshot = CollageSources.Snapshot;
    internal Func<string> CollageOutputDir = CorePaths.MediaTemp;
    internal Func<bool> EngineRunning = () => CoreSession.IsEngineRunning;
    internal Task LastCompose { get; private set; } = Task.CompletedTask;

    public bool CollageRunning => _collageRunning;

    /// <summary>Dynamic cannot run here: no engine on this platform, or it failed on this PC this run.</summary>
    public bool DynamicUnavailable => Dynamic is not { IsUnavailable: false };

    /// <summary>WPF DynamicWallpaperService.ShouldRun: on, Dynamic picked, NOT in performance mode, and this PC could
    /// start it.</summary>
    public bool ShouldRunDynamic(AppSettings? s)
        => s != null && s.CollageWallpaperEnabled && s.CollageMode == WallpaperMode.Dynamic && !s.PerformanceMode && !DynamicUnavailable;

    /// <summary>Clamped recompose interval in seconds (10 s to 24 h). Shared with Dynamic.</summary>
    public static int CollageInterval(AppSettings? s) => Math.Clamp(s?.CollageWallpaperIntervalSeconds ?? 60, 10, 86400);

    /// <summary>Whether the collage cycles on the timer. Shared with Dynamic.</summary>
    public static bool RotateOn(AppSettings? s) => s?.CollageWallpaperRotate ?? true;

    /// <summary>WPF ShouldBeUp: switched on, and either the engine runs or "Run with CCP" keeps it up while CCP is
    /// open. The engine state is passed in because the start/stop paths call this before the flag flips.</summary>
    public static bool ShouldBeUp(AppSettings? s, bool engineRunning) =>
        s != null && s.CollageWallpaperEnabled && (engineRunning || s.CollageRunWithCcp);

    /// <summary>WPF WriteWouldLoseDesktop for the page's hint: what a write would destroy, or null. May run a desktop
    /// query (a process on Linux), so call it off the UI thread.</summary>
    public string? WhyDesktopKept()
    {
        try { return _platform.WhyNotWritable(); }
        catch (Exception ex) { Log.Debug(ex, "Wallpaper: desktop check failed"); return null; }
    }

    private void RaiseSavableWallpaperChanged()
    {
        try { SavableWallpaperChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Diag.Swallowed(ex, "savable wallpaper changed"); }
    }

    /// <summary>The picture on the desktop right now that "Save this wallpaper" can copy: the current Static collage
    /// or the Own image. Null while nothing of ours is up, and always in Dynamic mode (it never writes a file).</summary>
    public string? CurrentSavableWallpaper()
    {
        string? path;
        lock (_collageLock)
        {
            if (!_collageRunning) return null;
            path = _ownImageRunning ? Settings().CollageOwnImagePath : _collageFile;
        }
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
    }

    // ---------------------------------------------------------------- run / stop

    /// <summary>WPF StartCollage: begin the wallpaper in the selected mode. No-op unless it is switched on. The real
    /// wallpaper is captured first, on the write queue, before the first write (#692). UI thread.</summary>
    public void StartCollage()
    {
        var s = Settings();
        if (!s.CollageWallpaperEnabled) return;
        lock (_remote) if (_closed) return;

        // Dynamic: the moving collage owns the desktop instead, and it never writes a wallpaper.
        if (ShouldRunDynamic(s))
        {
            Dynamic!.Start();
            return;
        }

        // Own image: one picture, held. Moved or deleted since it was picked: leave the desktop alone.
        string? ownImage = null;
        if (s.CollageMode == WallpaperMode.OwnImage)
        {
            ownImage = s.CollageOwnImagePath;
            if (string.IsNullOrWhiteSpace(ownImage) || !File.Exists(ownImage))
            {
                Log.Warning("[Collage] Own image mode, but the picked image is missing - desktop left alone");
                return;
            }
        }

        int gen;
        lock (_collageLock)
        {
            if (_collageRunning) return;
            _collageRunning = true;
            _ownImageRunning = ownImage != null;
            _collageFit = s.CollageWallpaperFit;
            gen = ++_collageGen;
        }
        var fit = _collageFit;

        _ = Queue(() =>
        {
            if (gen != Volatile.Read(ref _collageGen)) return false;
            if (!IsActive)
            {
                if (_platform.WhyNotWritable() is { } lost)
                {
                    Log.Warning("[Collage] {Why} on the desktop: not writing over it", lost);
                    Abandon(gen);
                    return false;
                }
                var original = _platform.CaptureForCollage();
                if (string.IsNullOrWhiteSpace(original))
                {
                    Log.Warning("[Collage] Could not find a restorable current wallpaper - not taking over");
                    Abandon(gen);
                    return false;
                }
                _original = original;
                Settings().WallpaperOriginalPath = original;
                CoreSettings.SaveImmediate();   // before the first write: a kill must find it (#692)
                IsActive = true;
            }
            if (ownImage == null) return true;
            // Used where it is: never copied, and never held as the collage file (Stop deletes that).
            var ok = _platform.Apply(ownImage, fit);
            if (!ok) Log.Warning("[Collage] The desktop refused the own image");
            else Log.Information("[Collage] Own image up (fit {Fit})", fit);
            RaiseSavableWallpaperChanged();
            return ok;
        });

        if (ownImage != null) return;

        // Recolour at once when the active mod changes.
        if (!_modHooked) { CoreMods.ModChanged += OnModChanged; _modHooked = true; }
        Log.Information("[Collage] Started (rotate={Rotate}, every {Sec}s, fit {Fit})", RotateOn(s), CollageInterval(s), fit);
        TriggerCollageCompose();   // the first one immediately
        RefreshCollageSchedule();  // the rotation timer only if rotation is on
    }

    /// <summary>A start the desktop refused: nothing of ours went up, so nothing is held.</summary>
    private void Abandon(int gen)
    {
        lock (_collageLock)
        {
            if (gen != _collageGen) return;
            _collageRunning = false;
            _ownImageRunning = false;
        }
        StopTimerAndMod();
    }

    private void StopTimerAndMod()
    {
        var timer = Interlocked.Exchange(ref _collageTimer, null);
        try { timer?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex, "collage timer stop"); }
        if (_modHooked) { CoreMods.ModChanged -= OnModChanged; _modHooked = false; }
    }

    /// <summary>WPF StopCollage: stop composing and restore the user's original wallpaper. Safe any time; never waits,
    /// so a panic is not held up (the restore runs on the write queue).</summary>
    public void StopCollage()
    {
        try { Dynamic?.Stop(); } catch (Exception ex) { Log.Warning(ex, "[Collage] Dynamic stop failed"); }

        bool wasRunning;
        lock (_collageLock)
        {
            wasRunning = _collageRunning;
            _collageRunning = false;
            _ownImageRunning = false;
            _collageGen++;
        }
        StopTimerAndMod();
        if (!wasRunning) return;

        _ = Queue(() =>
        {
            var ok = Restore();
            var held = Interlocked.Exchange(ref _collageFile, null);
            TryDeleteCollageFile(held);
            RaiseSavableWallpaperChanged();
            Log.Information("[Collage] Stopped; original wallpaper {State}", ok ? "restored" : "kept for the next launch");
            return ok;
        });
    }

    /// <summary>WPF QueueDesktopRepaint: Dynamic's stop makes every monitor repaint from the user's own picture by
    /// setting it again ("" clears to their colour), in order with every other write.</summary>
    public void QueueDesktopRepaint(string path) => _ = Queue(() => _platform.Apply(path));

    /// <summary>WPF StopAndFlush: exit and logoff take everything down and wait for the restore to land.</summary>
    public void StopAndFlush(TimeSpan timeout)
    {
        StopCollage();
        _ = DeactivateAsync();   // a Takeover wallpaper up without the collage: same rule at logoff
        try { Dynamic?.WaitStopped(timeout); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic wait"); }
        try { WhenIdle.Wait(timeout); } catch (Exception ex) { Diag.Swallowed(ex, "wallpaper flush"); }
    }

    /// <summary>WPF RefreshCollageSchedule: arm or disarm the rotation timer to match Rotate + interval, live.</summary>
    public void RefreshCollageSchedule()
    {
        try { Dynamic?.RefreshSchedule(); } catch (Exception ex) { Diag.Swallowed(ex, "dynamic schedule"); }
        if (!_collageRunning) return;
        if (_ownImageRunning) { Interlocked.Exchange(ref _collageTimer, null)?.Dispose(); return; }
        var s = Settings();
        if (RotateOn(s))
        {
            var period = TimeSpan.FromSeconds(CollageInterval(s));
            var timer = _collageTimer ??= new Timer(_ => CoreDispatch.Post(TriggerCollageCompose));
            timer.Change(period, period);
        }
        else
        {
            _collageTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    /// <summary>WPF ApplyRunPolicy: bring it up or take it down to match <see cref="ShouldBeUp"/> right now.</summary>
    public void ApplyRunPolicy()
    {
        if (ShouldBeUp(Settings(), EngineRunning())) StartCollage();
        else StopCollage();
    }

    /// <summary>WPF RestartCollage: re-apply in whatever mode is now selected (a mode switch, a fit change, a
    /// performance-mode hand-over, Dynamic's Static fallback).</summary>
    public void RestartCollage()
    {
        StopCollage();
        if (ShouldBeUp(Settings(), EngineRunning())) StartCollage();
    }

    /// <summary>WPF ApplyOwnImageNow: a new own image was picked while the wallpaper is up; show it straight away.</summary>
    public void ApplyOwnImageNow()
    {
        var s = Settings();
        var path = s.CollageOwnImagePath;
        if (!s.CollageWallpaperEnabled || s.CollageMode != WallpaperMode.OwnImage ||
            string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        int gen;
        lock (_collageLock)
        {
            if (!_ownImageRunning) gen = -1;
            else gen = _collageGen;
        }
        if (gen < 0) { StartCollage(); return; }
        var fit = _collageFit;
        _ = Queue(() =>
        {
            if (gen != Volatile.Read(ref _collageGen) || !IsActive) return false;
            var ok = _platform.Apply(path, fit);
            Log.Information("[Collage] Own image changed");
            RaiseSavableWallpaperChanged();
            return ok;
        });
    }

    private static readonly CollageLayout[] AllCollageLayouts = { CollageLayout.SideHero, CollageLayout.FillerOnly, CollageLayout.CenterHero };

    /// <summary>Which layout to render this compose: a random roll across all three. Shared with Dynamic.</summary>
    public CollageLayout PickCollageLayout()
    {
        lock (_rng) return AllCollageLayouts[_rng.Next(AllCollageLayouts.Length)];
    }

    private void OnModChanged(object? sender, ModPackage e)
    {
        if (_collageRunning) CoreDispatch.Post(TriggerCollageCompose);
    }

    /// <summary>WPF TriggerCollageCompose: one compose at a time, off the calling thread; the selection is copied on
    /// the calling (UI) thread so the compose never reads the live sets.</summary>
    private void TriggerCollageCompose()
    {
        if (!_collageRunning || _ownImageRunning) return;
        if (Interlocked.CompareExchange(ref _composing, 1, 0) != 0) return;
        CollageSources.Selection selection;
        string accent, background, outDir;
        CollageLayout layout;
        int gen;
        try
        {
            selection = SelectionSnapshot();
            accent = CoreMods.Service?.GetAccentColorHex() ?? "#E84393";
            background = CoreMods.Service?.GetBackgroundColorHex() ?? "#08080C";
            layout = PickCollageLayout();
            gen = Volatile.Read(ref _collageGen);
            try { outDir = CollageOutputDir(); }
            catch { outDir = Path.Combine(CorePaths.EffectiveAssets, ".temp"); }
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _composing, 0);
            Log.Warning("[Collage] Could not read the asset selection: {Error}", ex.Message);
            return;
        }
        LastCompose = Task.Run(async () =>
        {
            try { await ComposeAndApplyCollage(selection, accent, background, layout, outDir, gen).ConfigureAwait(false); }
            catch (Exception ex) { Log.Warning("[Collage] Compose tick failed: {Error}", ex.Message); }
            finally { Interlocked.Exchange(ref _composing, 0); }
        });
    }

    private async Task ComposeAndApplyCollage(CollageSources.Selection selection, string accent, string background,
        CollageLayout layout, string outDir, int gen)
    {
        if (!_collageRunning) return;

        // Only the images the user has SELECTED under assets/images. Deliberately NOT WallpaperSourceFolder: that
        // belongs to the Takeover shuffle.
        var active = CollageSources.ActiveImages(selection);
        if (active.Count < 2)
        {
            Log.Warning("[Collage] Only {N} selected image(s) - need at least 2; desktop left alone", active.Count);
            return;
        }
        List<string> pack;
        lock (_rng) pack = CollageSources.PickPack(active, selection.ImagesRoot, ref _lastPack, _rng);

        var newFile = Composer(pack, outDir, accent, background, layout);
        // A theme folder with under 2 DECODABLE images yields null: fall back to everything once.
        if (string.IsNullOrEmpty(newFile) && pack.Count != active.Count)
            newFile = Composer(active, outDir, accent, background, layout);
        if (string.IsNullOrEmpty(newFile) || !File.Exists(newFile)) return;

        // Check + set + bookkeeping on the queue, in order with Stop's restore and Start's capture: a compose can
        // never land between a Stop and the next Start's capture and be saved as the user's "original" (#692).
        await Queue(() =>
        {
            if (gen != Volatile.Read(ref _collageGen) || !_collageRunning || _ownImageRunning || !IsActive)
            {
                TryDeleteCollageFile(newFile);
                return false;
            }
            var ok = _platform.Apply(newFile, _collageFit);
            if (!ok) Log.Warning("[Collage] The desktop refused the collage {File}", Path.GetFileName(newFile));
            var previous = Interlocked.Exchange(ref _collageFile, newFile);
            if (!string.IsNullOrEmpty(previous) && !string.Equals(previous, newFile, StringComparison.OrdinalIgnoreCase))
                TryDeleteCollageFile(previous);
            RaiseSavableWallpaperChanged();
            return ok;
        }).ConfigureAwait(false);
    }

    private static void TryDeleteCollageFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Debug("[Collage] Could not delete temp {File}: {Error}", path, ex.Message); }
    }
}
