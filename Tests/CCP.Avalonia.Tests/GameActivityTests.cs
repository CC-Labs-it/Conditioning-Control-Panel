using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public class GameActivityTests
{
    [Fact]
    public void GameHidesAndRestoresSpeech() => AvaloniaTestDispatcher.Run(() =>
    {
        var tube = new AvatarTubeWindow(null);
        var game = new GameWindow(GameWindow.Games["breakoutdemo"]);
        int changes = 0;
        Action changed = () => changes++;
        try
        {
            tube.Show();
            tube.GigglePriority("A line.", playSound: false, aiGenerated: false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tube.ShouldShowBubble());
            Assert.True(tube.BubbleWindow!.IsVisible);
            GameActivity.GameActiveChanged += changed;
            game.Show();
            Assert.Equal(1, changes);
            Assert.False(tube.ShouldShowBubble());
            Assert.False(tube.BubbleWindow.IsVisible);
            game.Close();
            Assert.Equal(2, changes);
            Assert.True(tube.ShouldShowBubble());
            Assert.True(tube.BubbleWindow.IsVisible);
        }
        finally
        {
            GameActivity.GameActiveChanged -= changed;
            game.Close();
            tube.Close();
        }
    });

    [Theory]
    [InlineData("fyp")]
    [InlineData("loom")]
    [InlineData("emergency-exit")]
    [InlineData("codex")]
    public void NonGamesDoNotCount(string id) => AvaloniaTestDispatcher.Run(() =>
    {
        Window window = id switch
        {
            "emergency-exit" => new EmergencyExitWindow(),
            "codex" => new EmiCodexWindow("bundle"),
            _ => new GameWindow(GameWindow.Games[id]),
        };
        int changes = 0, hostChanges = 0;
        Action changed = () => changes++;
        Action hostChanged = () => hostChanges++;
        GameActivity.GameActiveChanged += changed;
        GameActivity.HostActiveChanged += hostChanged;
        try
        {
            window.Show();
            Assert.False(GameActivity.AnyGameActive);
            Assert.True(GameActivity.AnyHostActive);
            window.Close();
            Assert.Equal(0, changes);
            Assert.False(GameActivity.AnyHostActive);
            Assert.Equal(2, hostChanges);
        }
        finally
        {
            GameActivity.GameActiveChanged -= changed;
            GameActivity.HostActiveChanged -= hostChanged;
            window.Close();
        }
    });

    [Fact]
    public void IntakeCounts() => AvaloniaTestDispatcher.Run(() =>
    {
        var window = new IntakeHostWindow();
        int changes = 0;
        Action changed = () => changes++;
        GameActivity.GameActiveChanged += changed;
        try
        {
            window.Show();
            Assert.True(GameActivity.AnyGameActive);
            Assert.True(GameActivity.AnyHostActive);
            window.Close();
            Assert.False(GameActivity.AnyGameActive);
            Assert.False(GameActivity.AnyHostActive);
            Assert.Equal(2, changes);
        }
        finally { GameActivity.GameActiveChanged -= changed; window.Close(); }
    });

    [Fact]
    public void AttachedTubeStandsDownAndSinksWhileAnyHostIsActive() => AvaloniaTestDispatcher.Run(() =>
    {
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-tube-zorder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var service = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var settings = service.Current;
        Window? shell = null; AvatarTubeWindow? tube = null; GameWindow? host = null;
        try
        {
            settings.AvatarTubeDetached = false;
            shell = new Window();
            tube = new AvatarTubeWindow(shell);
            host = new GameWindow(GameWindow.Games["fyp"]);
            int restacks = 0, sinks = 0;
            tube.RestackAboveForTests = (_, _) => restacks++;
            tube.SinkToMainForTests = (_, _) => sinks++;
            shell.Show();
            tube.Show();
            Assert.Equal(1, restacks);
            Assert.Equal(0, sinks);
            tube.OnParentActivated(shell, EventArgs.Empty);
            Assert.Equal(2, restacks);

            tube.Topmost = true; // stray topmost before a non-game host opens
            host.Show();
            Assert.True(tube.SuppressSelfRaiseForGameHost);
            Assert.False(tube.Topmost);
            Assert.Equal(2, restacks);
            Assert.Equal(1, sinks);

            tube.ApplyStacking();
            tube.OnParentActivated(shell, EventArgs.Empty);
            Assert.Equal(2, restacks);
            Assert.Equal(3, sinks);

            // Hidden tube skips sink; re-showing while a host is active sinks again.
            tube.Hide();
            tube.SinkToMainZOrder();
            Assert.Equal(3, sinks);
            tube.Show();
            Assert.Equal(4, sinks);

            // Detached tube stays topmost and exempt from sink/stand-down.
            tube.Detach();
            Assert.False(tube.SuppressSelfRaiseForGameHost);
            Assert.True(tube.Topmost);
            tube.SinkToMainZOrder();
            Assert.True(tube.Topmost);
            Assert.Equal(4, sinks);

            // Re-attaching while host is still active stands down and sinks again.
            tube.Attach();
            Assert.True(tube.SuppressSelfRaiseForGameHost);
            Assert.False(tube.Topmost);
            Assert.Equal(2, restacks);
            Assert.Equal(5, sinks);

            host.Close();
            Assert.False(tube.SuppressSelfRaiseForGameHost);
            tube.ApplyStacking();
            Assert.Equal(3, restacks);
        }
        finally
        {
            host?.Close(); tube?.Close(); shell?.Close();
            CoreSettings.ServiceProvider = oldProvider;
            service.SealForReset();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void NativeOwnerSinksAttachedTubeAndSlotsHostAboveVisibleTube() => AvaloniaTestDispatcher.Run(() =>
    {
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-tube-zorder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var service = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var settings = service.Current;
        var oldHandle = NativeWindowOwner.HandleForTests;
        Window? shell = null; AvatarTubeWindow? tube = null;
        try
        {
            settings.AvatarTubeDetached = false;
            shell = new Window();
            tube = new AvatarTubeWindow(shell);
            var hostHwnd = new IntPtr(30);
            var shellHwnd = new IntPtr(10);
            var tubeHwnd = new IntPtr(20);
            var log = new List<string>();
            tube.SinkToMainForTests = (_, _) => log.Add("sink");
            NativeWindowOwner.HandleForTests = w =>
                ReferenceEquals(w, tube) ? new PlatformHandle(tubeHwnd, "HWND") :
                ReferenceEquals(w, shell) ? new PlatformHandle(shellHwnd, "HWND") : null;
            shell.Show();
            tube.Show();
            Assert.Equal(tubeHwnd, tube.AttachedHandleOrZero);

            NativeWindowOwner.SlotAboveOwner(hostHwnd, shellHwnd, topmost: true, tube,
                isVisible: h => h == tubeHwnd,
                restackAbove: (h, sibling) => { log.Add($"above:{h}:{sibling}"); return true; },
                setWindowPos: (h, after, flags) => { log.Add($"pos:{h}:{after}:{flags:x}"); return true; });
            Assert.Equal(new[] { "sink", $"above:{hostHwnd}:{tubeHwnd}", $"pos:{hostHwnd}:-1:213" }, log);

            // Hidden attached tube falls back to slotting against the owner handle.
            log.Clear();
            NativeWindowOwner.SlotAboveOwner(hostHwnd, shellHwnd, topmost: false, tube,
                isVisible: _ => false,
                restackAbove: (h, sibling) => { log.Add($"above:{h}:{sibling}"); return true; },
                setWindowPos: (h, after, flags) => { log.Add($"pos:{h}:{after}:{flags:x}"); return true; });
            Assert.Equal(new[] { "sink", $"pos:{hostHwnd}:{shellHwnd}:213" }, log);

            // Detached tube is not sunk and falls back to the owner handle.
            log.Clear();
            tube.Detach();
            Assert.Equal(IntPtr.Zero, tube.AttachedHandleOrZero);
            NativeWindowOwner.SlotAboveOwner(hostHwnd, shellHwnd, topmost: false, tube,
                isVisible: _ => true,
                restackAbove: (h, sibling) => { log.Add($"above:{h}:{sibling}"); return true; },
                setWindowPos: (h, after, flags) => { log.Add($"pos:{h}:{after}:{flags:x}"); return true; });
            Assert.Equal(new[] { $"pos:{hostHwnd}:{shellHwnd}:213" }, log);
        }
        finally
        {
            NativeWindowOwner.HandleForTests = oldHandle;
            tube?.Close(); shell?.Close();
            CoreSettings.ServiceProvider = oldProvider;
            service.SealForReset();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });
}
