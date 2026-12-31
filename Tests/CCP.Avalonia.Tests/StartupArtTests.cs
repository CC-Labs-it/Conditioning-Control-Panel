using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using Xunit;
using R = ConditioningControlPanel.Avalonia.Helpers.StartupArt.Request;

namespace CCP.Avalonia.Tests;

/// <summary>Owner WSLg run: "super laggy on load". The shell build decoded ~4 s of art on the UI thread;
/// a launch now decodes the art the last launch's first seconds asked for on worker threads.</summary>
[Collection(RunsAloneCollection.Name)]   // StartupArt is process-wide state, like the startup it serves
public sealed class StartupArtTests
{
    private static string Manifest(out string dir)
    {
        dir = Directory.CreateTempSubdirectory("ccp-startup-art-").FullName;
        return Path.Combine(dir, StartupArt.ManifestName);
    }

    [Fact]
    public void ALaunchRecordsItsLoadsInOrderAndTheNextOneDecodesThemOffTheUiThread()
    {
        var path = Manifest(out var dir);
        try
        {
            // First launch: nothing listed yet, so nothing is prewarmed; the loads are recorded, first-asked first.
            Assert.Null(StartupArt.Start(path, _ => null, (_, _) => throw new InvalidOperationException("no list, no decode")));
            Assert.False(StartupArt.Take(new R("o", "features/flash.png", 800), null, out _));
            Assert.False(StartupArt.Take(new R("b", "Patreon tier1.png", 160), null, out _));
            Assert.False(StartupArt.Take(new R("o", "features/flash.png", 800), null, out _));   // asked twice, listed once
            StartupArt.Finish(path);
            Assert.False(StartupArt.Recording);
            Assert.Equal(new[] { new R("o", "features/flash.png", 800), new R("b", "Patreon tier1.png", 160) }, StartupArt.Read(path));

            // Next launch: both decode on workers, with the override each would have resolved.
            var ui = Environment.CurrentManagedThreadId;
            var decodedOn = new ConcurrentDictionary<R, int>();
            var overrides = new ConcurrentDictionary<R, string?>();
            var task = StartupArt.Start(path, r => r.Kind == "o" ? "/mods/x/flash.png" : null, (r, ov) =>
            {
                decodedOn[r] = Environment.CurrentManagedThreadId;
                overrides[r] = ov;
                return null;
            });
            Assert.NotNull(task);
            Assert.True(task!.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, decodedOn.Count);
            Assert.DoesNotContain(ui, decodedOn.Values);
            Assert.Equal("/mods/x/flash.png", overrides[new R("o", "features/flash.png", 800)]);

            // Handed out once, and only for the same override: a mod switched since then decodes as usual.
            Assert.False(StartupArt.Take(new R("o", "features/flash.png", 800), "/mods/other/flash.png", out _));
            Assert.True(StartupArt.Take(new R("o", "features/flash.png", 800), "/mods/x/flash.png", out _));
            Assert.False(StartupArt.Take(new R("o", "features/flash.png", 800), "/mods/x/flash.png", out _));
            Assert.True(StartupArt.Take(new R("b", "Patreon tier1.png", 160), null, out _));
        }
        finally { StartupArt.Finish(path); Directory.Delete(dir, true); }
    }

    // ccp-bugs #1932: every member coming from the old app has a first launch with no list, so the shell's art was decoded
    // on the UI thread. A launch with no list file now prewarms the stock list, and still writes its own list.
    [Fact]
    public void AFirstLaunchPrewarmsTheStockListOffTheUiThreadAndStillRecordsItsOwn()
    {
        var path = Manifest(out var dir);
        try
        {
            var ui = Environment.CurrentManagedThreadId;
            var decodedOn = new ConcurrentDictionary<R, int>();
            var task = StartupArt.Start(path, _ => null, (r, _) => { decodedOn[r] = Environment.CurrentManagedThreadId; return null; },
                StartupArt.StockList);
            Assert.NotNull(task);
            Assert.True(task!.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(StartupArt.StockList.Distinct().Count(), decodedOn.Count);
            Assert.DoesNotContain(ui, decodedOn.Values);
            Assert.True(StartupArt.Take(new R("o", "nav/door_home.png", 128), null, out _));      // listed: handed over
            Assert.False(StartupArt.Take(new R("o", "features/not_listed.png", 64), null, out _)); // not listed: decoded as before
            StartupArt.Finish(path);
            // The next launch reads this launch's own list, never the stock one again.
            Assert.Equal(new[] { new R("o", "nav/door_home.png", 128), new R("o", "features/not_listed.png", 64) }, StartupArt.Read(path));

            // A list file that exists, even an empty one, is this profile's own answer: the stock list is not used.
            File.WriteAllText(path, "[]");
            Assert.Null(StartupArt.Start(path, _ => null, (_, _) => throw new InvalidOperationException("no stock decode"), StartupArt.StockList));
        }
        finally { StartupArt.Finish(path); Directory.Delete(dir, true); }
    }

    // The stock list names shipped art only, as the default profile's shell asks for it: no mod face, no tier badge.
    [Fact]
    public void EveryStockNameIsShippedArtAndNoneIsAModFace()
    {
        var assets = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets"));
        Assert.True(Directory.Exists(assets), assets);
        foreach (var r in StartupArt.StockList)
        {
            Assert.Equal("o", r.Kind);
            Assert.True(File.Exists(Path.Combine(assets, r.Name.Replace('/', Path.DirectorySeparatorChar))), r.Name);
            Assert.DoesNotMatch(@"_(bambi|sissy|drone|locked)\.png$", r.Name);
            Assert.DoesNotContain("tier_badge", r.Name);
        }
        Assert.InRange(StartupArt.StockList.Count, 1, StartupArt.MaxEntries);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Fact]
    public void AnEntryNotYetStartedIsDecodedByItsFirstAskerOnlyOnce()
    {
        var path = Manifest(out var dir);
        try
        {
            File.WriteAllText(path, "[{\"K\":\"o\",\"N\":\"a.png\",\"W\":700}]");
            using var gate = new ManualResetEventSlim();
            int decodes = 0;
            var task = StartupArt.Start(path, _ => null, (_, _) => { Interlocked.Increment(ref decodes); gate.Wait(TimeSpan.FromSeconds(10)); return null; });
            gate.Set();
            Assert.True(StartupArt.Take(new R("o", "a.png", 700), null, out _));   // waits for the worker's decode, or runs it
            Assert.True(task!.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(1, decodes);
        }
        finally { StartupArt.Finish(path); Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnUnreadableOrHostileListPrewarmsNothing()
    {
        var path = Manifest(out var dir);
        try
        {
            File.WriteAllText(path, "not json");
            Assert.Empty(StartupArt.Read(path));
            File.WriteAllText(path, "[{\"K\":\"x\",\"N\":\"a.png\"},{\"K\":\"o\",\"N\":\" \"},{\"K\":\"o\",\"N\":\"b.png\",\"W\":-1},{\"K\":\"b\",\"N\":\"c.png\",\"W\":99999},{\"K\":\"b\",\"N\":\"ok.png\"}]");
            Assert.Equal(new[] { new R("b", "ok.png", null) }, StartupArt.Read(path));
            File.WriteAllText(path, "[" + string.Join(",", Enumerable.Range(0, 1000).Select(i => $"{{\"K\":\"o\",\"N\":\"{i}.png\",\"W\":64}}")) + "]");
            Assert.Equal(StartupArt.MaxEntries, StartupArt.Read(path).Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FinishAndInvalidateOverridesDisposeUntakenPrewarmedBitmaps()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();

        var path = Manifest(out var dir);
        Bitmap? taken = null;
        try
        {
            StartupArt.Start(path, _ => null, (_, _) => null);
            StartupArt.Take(new R("o", "taken.png", null), null, out _);
            StartupArt.Take(new R("o", "untaken.png", null), null, out _);
            StartupArt.Finish(path);

            Bitmap? untaken = null;
            var task = StartupArt.Start(path, _ => null, (r, _) =>
            {
                var bmp = new WriteableBitmap(
                    new PixelSize(4, 4), new Vector(96, 96));
                if (r.Name == "untaken.png") untaken = bmp;
                return bmp;
            });
            Assert.True(task!.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotNull(untaken);

            Assert.True(StartupArt.Take(new R("o", "taken.png", null), null, out taken));
            Assert.NotNull(taken);
            StartupArt.Finish(path);

            Assert.Equal(new PixelSize(4, 4), taken!.PixelSize);
            var ex1 = Record.Exception(() => _ = untaken!.PixelSize);
            Assert.True(ex1 is ObjectDisposedException or NullReferenceException, $"Expected disposed bitmap failure, got {ex1?.GetType().Name ?? "null"}");

            // Same guarantee when a mod switch invalidates prewarmed overrides mid-startup.
            Bitmap? invalidated = null;
            task = StartupArt.Start(path, _ => null, (r, _) =>
            {
                var bmp = new WriteableBitmap(
                    new PixelSize(4, 4), new Vector(96, 96));
                if (r.Name == "untaken.png") invalidated = bmp;
                return bmp;
            });
            Assert.True(task!.Wait(TimeSpan.FromSeconds(10)));
            StartupArt.InvalidateOverrides();
            var ex2 = Record.Exception(() => _ = invalidated!.PixelSize);
            Assert.True(ex2 is ObjectDisposedException or NullReferenceException, $"Expected disposed bitmap failure, got {ex2?.GetType().Name ?? "null"}");
        }
        finally
        {
            taken?.Dispose();
            StartupArt.Finish(path);
            Directory.Delete(dir, true);
        }
    }
}
