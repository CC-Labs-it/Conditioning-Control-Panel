using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1932/#1933: the first start after the update froze for about 9 s while LibVLC loaded its 321
/// plugin DLLs on the UI thread. App start-up now builds the native engine on a background task and the audio step
/// awaits it; the cheap half (shared engine, options, user agent) stays on the UI thread in today's order.</summary>
public sealed class LibVlcStartupOffUiThreadTests
{
    [Fact]
    public async Task The_native_engine_is_built_off_the_calling_thread_and_the_caller_is_not_held()
    {
        var caller = Environment.CurrentManagedThreadId;
        var builtOn = 0;
        string[]? seen = null;
        using var gate = new ManualResetEventSlim(false);
        var task = LibVlcAudio.StartNative(Array.Empty<string>(), options =>
        {
            builtOn = Environment.CurrentManagedThreadId;
            seen = options;
            gate.Wait(TimeSpan.FromSeconds(10));
            throw new DllNotFoundException("libvlc");
        });
        // The plugin load is still running, and StartNative has already handed control back.
        Assert.False(task.IsCompleted);
        gate.Set();
        var native = await task;
        Assert.NotEqual(caller, builtOn);
        Assert.Contains("--no-video-title-show", seen!);   // the same options today's constructor opens with
        Assert.Contains("--quiet", seen!);
        Assert.Null(native.Engine);
        // The failure path stays as today: the UI-thread half throws what libvlc threw, and the caller's catch
        // leaves audio unseeded.
        var thrown = Assert.Throws<DllNotFoundException>(() => new LibVlcAudio(native));
        Assert.Equal("libvlc", thrown.Message);
    }

    [Fact]
    public async Task A_factory_failure_never_faults_the_task()
    {
        // A start-up that fails before the audio step never awaits this task; a faulted one would surface later as
        // an unobserved task exception in the crash log.
        var task = LibVlcAudio.StartNative(Array.Empty<string>(), _ => throw new InvalidOperationException("boom"));
        var native = await task;
        Assert.True(task.IsCompletedSuccessfully);
        Assert.NotNull(native.Error);
    }

    [Fact]
    public async Task The_real_engine_built_in_the_background_seeds_the_shared_engine()
    {
        var native = await LibVlcAudio.StartNative(new[] { "--aout=dummy" });
        Assert.Null(native.Error);
        Assert.NotNull(native.Engine);
        Assert.Equal("--aout=dummy", native.Options[0]);
        _ = new LibVlcAudio(native);
        Assert.NotNull(LibVlcAudio.Shared);   // this engine, or the one an earlier test in the process already set
        Assert.Contains("--no-video-title-show", LibVlcAudio.SharedOptions);
    }

    /// <summary>Row C33 (review TEST-HEALTH TH8, completed in part 6): the fix for the #1932 start-up freeze is pinned
    /// in App.StartDesktop's source, comments stripped. The native LibVLC start begins before the first splash step;
    /// the UI-thread constructor without the native result appears once, only under "nativeVlc is null", and the
    /// native result is awaited; the start-up art is handed the stock list (an argument, built off the UI thread).</summary>
    [Fact]
    public void StartDesktop_keeps_the_LibVlc_start_and_the_stock_list_off_the_UI_thread()
    {
        var source = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
        var from = source.IndexOf("private async Task StartDesktop(", StringComparison.Ordinal);
        Assert.True(from >= 0, "StartDesktop not found");
        var body = source.Substring(from);
        // The next member at the same depth ends the method's text.
        var next = System.Text.RegularExpressions.Regex.Match(body.Substring(1), @"\n        (private|internal|public|protected)\s");
        if (next.Success) body = body.Substring(0, next.Index + 1);
        body = System.Text.RegularExpressions.Regex.Replace(body, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        body = System.Text.RegularExpressions.Regex.Replace(body, @"//[^\n]*", "");

        var native = body.IndexOf("LibVlcAudio.StartNative(", StringComparison.Ordinal);
        var firstStep = body.IndexOf("await step(", StringComparison.Ordinal);
        Assert.True(native >= 0 && firstStep >= 0 && native < firstStep, "the native LibVLC start must begin before the first splash step");

        var plain = System.Text.RegularExpressions.Regex.Matches(body, @"new\s+Platform\.LibVlcAudio\s*\(\s*\)");
        Assert.Single(plain);
        Assert.Matches(@"if\s*\(\s*nativeVlc\s+is\s+null\s*\)\s*vlc\s*=\s*new\s+Platform\.LibVlcAudio\s*\(\s*\)", body);
        Assert.Matches(@"await\s+nativeVlc\b", body);

        var art = System.Text.RegularExpressions.Regex.Match(body, @"StartupArt\.Start\(([^;]*)\);");
        Assert.True(art.Success, "the start-up art call is gone");
        Assert.Contains("StartupArt.StockList", art.Groups[1].Value);
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "..", ".."));
}
