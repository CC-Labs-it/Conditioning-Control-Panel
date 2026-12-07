using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public class VideoWedgeWatchdogTests
{
    // Uninitialized engines have no native handle; their finalizer must never run.
    private static LibVLCSharp.Shared.LibVLC Fake()
    {
        var engine = (LibVLCSharp.Shared.LibVLC)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(LibVLCSharp.Shared.LibVLC));
        GC.SuppressFinalize(engine);
        return engine;
    }

    [Fact]
    public void RetireCapKeepsTheSharedEngine()
    {
        var retired = (List<LibVLCSharp.Shared.LibVLC>)typeof(LibVlcAudio)
            .GetField("_retired", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var gate = typeof(LibVlcAudio).GetField("_engineGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        lock (gate)
        {
            using var isolated = LibVlcAudio.IsolateRetiredForTests();
            var old = LibVlcAudio.Shared;
            var suspect = Fake();
            try
            {
                Assert.Empty(retired);
                for (var i = 0; i < 3; i++) retired.Add(Fake());
                var fourth = Fake();
                Assert.True(LibVlcAudio.Retire(fourth));
                Assert.True(LibVlcAudio.Retire(fourth));
                Assert.Equal(4, retired.Count);
                LibVlcAudio.Shared = suspect;
                LibVlcAudio.Retire(suspect);
                Assert.True(ReferenceEquals(suspect, LibVlcAudio.Shared));
                Assert.False(LibVlcAudio.IsRetired(suspect));
                var replacements = 0;
                var overlay = new MandatoryVideoOverlay(null) { ReplaceEngineForTests = () => { replacements++; return true; } };
                var replace = typeof(MandatoryVideoOverlay).GetMethod("ReplaceVideoEngine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                Assert.True((bool)replace.Invoke(overlay, new object?[] { suspect })!);
                Assert.Equal(0, replacements);
                Assert.False((bool)typeof(MandatoryVideoOverlay).GetField("_engineUnusable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(overlay)!);
            }
            finally { LibVlcAudio.Shared = old; }
        }
    }

    [Fact]
    public Task BrowserPlaybackDisarmsWatchdogAndCloseRemainsSafe() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new MandatoryVideoBrowserTests.Rig();
        await rig.Open(strict: true);
        var overlay = MandatoryVideoOverlay.Instance;
        Assert.NotNull(overlay.Browser);
        Assert.True(overlay._wedge is { Live: false });   // unarmed, escape hatch kept
        Assert.True(overlay.VetoStrictClose(true));
        rig.Video.Stop();
        Assert.Empty(overlay.Windows);
        Assert.Null(overlay.Browser);
        Assert.Null(overlay._wedge);
    });

    [Fact]
    public void PreRollAndTeardownStallsRunNoDestructiveRung()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            var preRoll = new ConcurrentQueue<VideoWedgeLadder.WedgeAction>();
            var teardown = new ConcurrentQueue<VideoWedgeLadder.WedgeAction>();
            var live = new ConcurrentQueue<VideoWedgeLadder.WedgeAction>();
            using var unarmed = new VideoWedgeWatchdog((_, _) => { }, rescue: preRoll.Enqueue);
            using var closing = new VideoWedgeWatchdog((_, _) => { }, cleaning: () => true, rescue: teardown.Enqueue);
            using var playing = new VideoWedgeWatchdog((_, _) => { }, rescue: live.Enqueue);
            closing.ArmPlayback();
            playing.ArmPlayback();
            Thread.Sleep(TimeSpan.FromSeconds(21));
            Assert.Empty(preRoll);
            Assert.Empty(teardown);
            Assert.Equal(new[] { VideoWedgeLadder.WedgeAction.StopPlayers, VideoWedgeLadder.WedgeAction.RetireInstance }, live.ToArray());
            Assert.True(unarmed.StallSeen && closing.StallSeen && playing.StallSeen);
        });
    }

    private sealed class Decoder : IMandatoryPlayback
    {
        internal readonly ManualResetEventSlim Stopped = new();
        internal int StopThread;
        public long Time { get; set; }
        public long Length => 60000;
        public bool IsPlaying => true;
        public bool IsSeekable => false;
        public bool HasVideo => true;
        public void SetPause(bool paused) { }
        public void Stop() { StopThread = Environment.CurrentManagedThreadId; Stopped.Set(); }
        public void Dispose() { }
    }

    [Fact]
    public Task WedgedPlaybackStopsPlayerOffThreadThenTearsDownWhenTheDispatcherDrains() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var decoder = new Decoder();
        var overlay = new MandatoryVideoOverlay(() => decoder);
        try
        {
            overlay.Show("fake.mp4", false);
            var watchdog = overlay._wedge;
            Assert.NotNull(watchdog);
            Assert.True(watchdog.Live);
            Thread.Sleep(TimeSpan.FromSeconds(10));   // the UI thread is wedged
            Assert.True(decoder.Stopped.Wait(TimeSpan.FromSeconds(5)), "rung 1 did not stop the player while the UI thread was blocked");
            Assert.NotEqual(Environment.CurrentManagedThreadId, decoder.StopThread);
            for (var i = 0; i < 100 && overlay._wedge != null; i++) await Task.Delay(20);
            Assert.Null(overlay._wedge);   // the posted rescue teardown closed the clip
            Assert.Equal(-1, overlay.FirstFrameMs);
        }
        finally { overlay.CloseAll(); }
    });

    [Fact]
    public void BlockedDispatcherReleasesEveryCachedWindowAndStrictVeto()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            var uiThread = Environment.CurrentManagedThreadId;
            var released = new ConcurrentDictionary<IntPtr, int>();
            using var done = new CountdownEvent(2);
            using var watchdog = new VideoWedgeWatchdog((handle, _) =>
            {
                released[handle] = Environment.CurrentManagedThreadId;
                done.Signal();
            });
            var overlay = new MandatoryVideoOverlay(null) { _wedge = watchdog };
            watchdog.Add((IntPtr)1, OverlayBackend.X11);
            watchdog.Add((IntPtr)2, OverlayBackend.Win32);
            watchdog.Add((IntPtr)3, OverlayBackend.X11);
            watchdog.Remove((IntPtr)3);
            Assert.True(overlay.VetoStrictClose(true));
            Thread.Sleep(TimeSpan.FromSeconds(10));
            Assert.True(watchdog.StallSeen);
            Assert.False(overlay.VetoStrictClose(true));
            Assert.Empty(released);
            Assert.True(done.Wait(TimeSpan.FromSeconds(25)), "escape hatch did not run while the UI thread was blocked");
            Assert.Equal(2, released.Count);
            Assert.True(released.ContainsKey((IntPtr)1));
            Assert.True(released.ContainsKey((IntPtr)2));
            Assert.All(released.Values, id => Assert.NotEqual(uiThread, id));
        });
    }

    [Fact]
    public void ABlockedNativeCallDoesNotPreventOtherWindowReleases()
    {
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        using var firstExited = new ManualResetEventSlim();
        using var secondDone = new ManualResetEventSlim();
        AvaloniaTestDispatcher.Run(() =>
        {
            using var watchdog = new VideoWedgeWatchdog((handle, _) =>
            {
                if (handle == (IntPtr)1) { firstStarted.Set(); releaseFirst.Wait(); firstExited.Set(); }
                else secondDone.Set();
            });
            try
            {
                watchdog.ReleaseHandles(new[] {
                    new KeyValuePair<IntPtr, OverlayBackend>((IntPtr)1, OverlayBackend.Win32),
                    new KeyValuePair<IntPtr, OverlayBackend>((IntPtr)2, OverlayBackend.Win32) });
                Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(secondDone.Wait(TimeSpan.FromSeconds(5)));
            }
            finally { releaseFirst.Set(); Assert.True(firstExited.Wait(TimeSpan.FromSeconds(5))); }
        });
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [Fact]
    public void WindowsCloaksTopmostWindowWhileItsOwnerIsBlocked()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Requires Windows DWM");
        using var created = new ManualResetEventSlim();
        using var unblock = new ManualResetEventSlim();
        IntPtr hwnd = IntPtr.Zero;
        var owner = new Thread(() =>
        {
            hwnd = CreateWindowExW(0x8 | 0x08000000, "STATIC", "CCP wedge test", 0x80000000 | 0x10000000,
                -32000, -32000, 100, 100, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            created.Set();
            try { unblock.Wait(); }
            finally { if (hwnd != IntPtr.Zero) DestroyWindow(hwnd); }
        }) { IsBackground = true };
        owner.Start();
        try
        {
            Assert.True(created.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(IntPtr.Zero, hwnd);
            Assert.True(IsWindowVisible(hwnd));
            Assert.NotEqual(0u, Win32Overlay.GetWindowLong(hwnd, -20) & Win32Overlay.WsExTopmost);
            Assert.Equal(0, DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out var before, sizeof(int)));
            Assert.Equal(0, before);
            var rescue = Task.Run(() => Win32Overlay.ReleaseWedgedWindow(hwnd));
            Assert.True(rescue.Wait(TimeSpan.FromSeconds(10)), "window release blocked on its owner");
            Assert.Equal(0, rescue.Result);
            Assert.False(unblock.IsSet);
            Assert.Equal(0, DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)));
            Assert.NotEqual(0, cloaked & 1 /* DWM_CLOAKED_APP */);
        }
        finally
        {
            unblock.Set();
            Assert.True(owner.Join(TimeSpan.FromSeconds(10)), "window owner did not finish");
        }
    }

}
