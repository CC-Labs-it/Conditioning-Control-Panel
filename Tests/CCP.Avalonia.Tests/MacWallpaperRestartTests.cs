using System;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

// The original worker may not even reach InitDevice until after Stop and
// Start both return. Pin it there while the dispatcher changes the owner.
public sealed class MacWallpaperRestartTests
{
    private sealed class Desktop : IWallpaperPlatform
    {
        public string? Capture() => null;
        public bool Apply(string path) => throw new InvalidOperationException();
        public bool Restore(string snapshot) => throw new InvalidOperationException();
    }

    private sealed class Delayed : DynamicWallpaperBase<SKImage>
    {
        public readonly ManualResetEventSlim Entered = new(false), Released = new(false);
        public bool? Resumed;
        public bool Cancelled, Exited;
        public Delayed() : base(new WallpaperHost(new Desktop())) { InputOverride = () => new(); }
        protected override string Backend => "test";
        protected override bool InitDevice()
        {
            Entered.Set();
            return Released.Wait(TimeSpan.FromSeconds(15));
        }
        protected override bool PrepareDesktop() => true;
        protected override void RunLoop() => Resumed = OwnsRun;
        protected override void RequestThreadExit() => Cancelled = true;
        protected override void DestroySurfaces() => Exited = true;
        protected override void ReleaseDevice() { }
        protected override bool HasSurfaces => false;
        protected override bool CreateSurfaces() => throw new InvalidOperationException();
        protected override void MarkAllDirty() { }
        protected override void UpdateDesktopState() { }
        protected override SKImage UploadFrame(SKSurface s, int w, int h) => throw new InvalidOperationException();
        protected override bool DrawSurfaces(DynamicCollageSet<SKImage> current, DynamicCollageSet<SKImage>? outgoing,
            float fade, bool dirty) => throw new InvalidOperationException();
    }

    [Fact]
    public Task RestartCannotReviveAWorkerPausedOnEntry() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var backend = new Delayed();
        try
        {
            backend.Start();
            Assert.True(backend.Entered.Wait(TimeSpan.FromSeconds(5)));
            backend.Stop();
            Assert.True(backend.Cancelled);
            backend.Start();
            Assert.True(backend.IsRunning);
            backend.Released.Set();
            Assert.True(backend.WaitStopped(TimeSpan.FromSeconds(5)));
            Assert.False(backend.Resumed);
            Assert.True(backend.Exited);
        }
        finally
        {
            backend.Released.Set();
            backend.Stop();
            if (backend.WaitStopped(TimeSpan.FromSeconds(5)))
            {
                backend.Entered.Dispose();
                backend.Released.Dispose();
            }
        }
        return Task.CompletedTask;
    });
}
