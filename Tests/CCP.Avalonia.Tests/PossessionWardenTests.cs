using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System.Reflection;
using ConditioningControlPanel.Services.Possession;
using ConditioningControlPanel.Services.Bark;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class PossessionWardenTests
{
    [Fact]
    public void InstallConnectsDirectorToWarden() => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        var lockdown = new LockdownService();
        var oldWarden = PossessionAvaloniaHead.Warden;
        var oldPrompt = ConditioningControlPanel.Services.Companion.Brain.PromptAssembler.PossessionState;
        PossessionAvaloniaHead.Warden = null;
        PossessionDirector? director = null;
        try
        {
            director = PossessionAvaloniaHead.Install(lockdown);
            Assert.NotNull(PossessionAvaloniaHead.Warden);
            Assert.Same(PossessionAvaloniaHead.Warden, director.Warden);
        }
        finally
        {
            director?.Dispose(); PossessionAvaloniaHead.Warden?.Dispose(); PossessionAvaloniaHead.Warden = oldWarden;
            PossessionAudio.Uninstall(); PossessionRemember.ResetForTests();
            ConditioningControlPanel.Services.Companion.Brain.PromptAssembler.PossessionState = oldPrompt;
            lockdown.Dispose(); CoreSettings.ServiceProvider = null;
        }
    });

    [Fact]
    public void AvailabilityFollowsWardenToggle() => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.LockdownWardenEnabled = true;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube;
            Assert.True(warden.IsAvailable);
            CoreSettings.Current.LockdownWardenEnabled = false;
            Assert.False(warden.IsAvailable);
        }
        finally { warden.Stop(); AvatarTubeWindow.TestLive = null; tube.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Fact]
    public Task LeaveShowsNoteAndReturnRestoresTube() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true;
        CoreSettings.Current.LockdownPossessionEnabled = true;
        CoreSettings.Current.LockdownForceStrictLock = false;
        CoreSettings.Current.LockdownDisablePanicKey = false;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), PossessionAvaloniaHead.CreateDirectorHead()) { Warden = warden };
        var oldBark = BarkHead.Engine; var spoken = new List<string>();
        var bark = new BarkEngine(() => new BarkRuleSet(new[] { new BarkRule { Id = "warden_leave",
            Trigger = PossessionBarkTriggers.Warden, VariantPool = new() { new BarkVariant("{verb}") } } }))
            { Speak = line => spoken.Add(line.Text) };
        try
        {
            bark.Start(); BarkHead.Engine = bark; tube.Show(); AvatarTubeWindow.TestLive = tube;
            tube.Position = new PixelPoint(200, 250);
            var note = tube.FindControl<Border>("PossessionNoteCard")!;
            lockdown.Activate(TimeSpan.FromMinutes(2));
            Assert.True(warden.IsAvailable);
            await warden.LeaveAsync(CancellationToken.None);
            Assert.NotEqual(new PixelPoint(200, 250), tube.Position);
            Assert.True(note.IsVisible);
            Assert.False(string.IsNullOrWhiteSpace(tube.FindControl<TextBlock>("TxtPossessionNote")!.Text));
            Assert.False(warden.IsAvailable); // appearance cooldown
            lockdown.Deactivate(); // the director returns her after reassembly
            await NoteGoneAsync(note);   // WPF fades it out over 200 ms
            Assert.NotEqual(new PixelPoint(200, 250), tube.Position);
            for (int i = 0; i < 200 && (tube.Position != new PixelPoint(200, 250) || spoken.Count < 2); i++) await Task.Delay(25);
            Assert.Equal(new PixelPoint(200, 250), tube.Position);
            Assert.Equal(new[] { "leave", "return" }, spoken);
        }
        finally { warden.Stop(); BarkHead.Engine = oldBark; AvatarTubeWindow.TestLive = null; tube.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NewLockdownLetsPriorReturnFinishOrPanicStopIt(bool panic) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true; CoreSettings.Current.LockdownPossessionEnabled = true;
        CoreSettings.Current.LockdownForceStrictLock = false; CoreSettings.Current.LockdownDisablePanicKey = false;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), PossessionAvaloniaHead.CreateDirectorHead()) { Warden = warden };
        var previous = PossessionAvaloniaHead.Warden; var oldBark = BarkHead.Engine; var spoken = new List<string>();
        var bark = new BarkEngine(() => new BarkRuleSet(new[] { new BarkRule { Id = "warden_reset_return",
            Trigger = PossessionBarkTriggers.Warden, VariantPool = new() { new BarkVariant("{verb}") } } }))
            { Speak = line => spoken.Add(line.Text) };
        try
        {
            bark.Start(); BarkHead.Engine = bark; tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(200, 250); tube.Position = home;
            lockdown.Activate(TimeSpan.FromMinutes(2));
            await warden.LeaveAsync(CancellationToken.None);
            lockdown.Deactivate();
            await Task.Delay(80);
            Assert.NotEqual(home, tube.Position);
            var before = tube.Position;
            lockdown.Activate(TimeSpan.FromMinutes(2));
            Assert.Equal(before, tube.Position); // reset does not snap the previous return
            await NoteGoneAsync(tube.FindControl<Border>("PossessionNoteCard")!);   // WPF fades it out over 200 ms
            if (panic)
            {
                PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
                Assert.Equal(home, tube.Position);
                await Task.Delay(450);
                Assert.Equal(home, tube.Position);
            }
            else
            {
                for (int i = 0; i < 200 && (tube.Position != home || !warden.IsAvailable); i++) await Task.Delay(25);
                Assert.Equal(home, tube.Position);
                Assert.True(warden.IsAvailable);
            }
            Assert.Equal(new[] { "leave" }, spoken); // the previous leave cannot announce a return in the new lockdown
        }
        finally { warden.Stop(); PossessionAvaloniaHead.Warden = previous; BarkHead.Engine = oldBark; AvatarTubeWindow.TestLive = null; tube.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReturnWaitsForAnInFlightLeave(bool panic) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var previousSettings = CoreSettings.ServiceProvider;
        var previousTube = AvatarTubeWindow.TestLive;
        var previousWarden = PossessionAvaloniaHead.Warden;
        // The detached tube saves its position, so keep it out of the shared settings.json.
        var settingsDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-warden-leave-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(settingsDir);
        var settings = new SettingsService(System.IO.Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = true;
        using var lockdown = new LockdownService();
        using var warden = new Warden(lockdown);
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        try
        {
            tube.Show();
            AvatarTubeWindow.TestLive = tube;
            PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(200, 50);
            tube.Position = home;
            var leaving = warden.LeaveAsync(CancellationToken.None);
            while (!leaving.IsCompleted && tube.Position.Y - home.Y < 50)
                await Task.WhenAny(leaving, Task.Delay(10));
            Assert.False(leaving.IsCompleted);
            var beforeReturn = tube.Position;
            Assert.True(beforeReturn.Y - home.Y >= 50);

            var returning = warden.ReturnAsync(CancellationToken.None);
            Assert.Equal(beforeReturn, tube.Position);
            if (panic)
            {
                PanicSurfaces.All.Single(surface => surface.Id == "possession").Stop(null);
                Assert.Equal(home, tube.Position);
            }
            await Task.WhenAll(leaving, returning);
            Assert.Equal(home, tube.Position);
            await NoteGoneAsync(tube.FindControl<Border>("PossessionNoteCard")!);   // WPF fades it out over 200 ms
        }
        finally
        {
            warden.Stop();
            PossessionAvaloniaHead.Warden = previousWarden;
            AvatarTubeWindow.TestLive = previousTube;
            tube.Close();
            CoreSettings.ServiceProvider = previousSettings;
            try { System.IO.Directory.Delete(settingsDir, recursive: true); } catch (System.IO.IOException) { }
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicRestoresDuringLeaveOrReturn(bool returning) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        var previous = PossessionAvaloniaHead.Warden;
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(200, 250); tube.Position = home;
            Task move;
            if (returning) { await warden.LeaveAsync(CancellationToken.None); move = warden.ReturnAsync(CancellationToken.None); }
            else move = warden.LeaveAsync(CancellationToken.None);
            await Task.Delay(90);
            Assert.NotEqual(home, tube.Position);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.Equal(home, tube.Position);
            Assert.False(tube.FindControl<Border>("PossessionNoteCard")!.IsVisible);
            Assert.False(warden.IsAvailable);
            await move;
            await Task.Delay(120);
            Assert.Equal(home, tube.Position);
            Assert.False(tube.FindControl<Border>("PossessionNoteCard")!.IsVisible);
        }
        finally { warden.Stop(); PossessionAvaloniaHead.Warden = previous; AvatarTubeWindow.TestLive = null; tube.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task KnockAndStareMoveThenPanicRestores(bool stare) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.AvatarMuted = false;
        CoreSettings.Current.LockdownWardenEnabled = true;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        var button = new Button { Content = "card", Width = 120, Height = 60 };
        var window = new Window { Width = 320, Height = 240, Content = button, Position = new PixelPoint(500, 300) };
        var field = typeof(Application).GetField("_applicationLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var oldLifetime = field.GetValue(Application.Current);
        using var lifetime = new ClassicDesktopStyleApplicationLifetime { MainWindow = window, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var warden = new Warden(lockdown);
        var previous = PossessionAvaloniaHead.Warden;
        try
        {
            field.SetValue(Application.Current, lifetime);
            window.Show(); tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(50, 50); tube.Position = home;
            var move = stare ? warden.StareAsync("stop", CancellationToken.None)
                : warden.KnockAsync(new PossessionTarget { Visual = button, Key = "card", Role = PossessionRole.Card }, CancellationToken.None);
            await Task.Delay(stare ? 550 : 200);
            Assert.NotEqual(home, tube.Position);
            if (stare && BarkHead.Engine == null)
            {
                var bubble = tube.FindControl<Border>("SpeechBubble")!;
                for (int i = 0; i < 120 && !bubble.IsVisible; i++) await Task.Delay(25);
                Assert.True(bubble.IsVisible);
            }
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.Equal(home, tube.Position);
            Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
            await move;
            await Task.Delay(100);
            Assert.Equal(home, tube.Position);
        }
        finally
        {
            warden.Stop(); PossessionAvaloniaHead.Warden = previous; AvatarTubeWindow.TestLive = null;
            tube.Close(); window.Close(); field.SetValue(Application.Current, oldLifetime); lifetime.MainWindow = null;
            lockdown.Dispose(); CoreSettings.ServiceProvider = null;
        }
    });

    [Theory]
    [InlineData("lockdown")]
    [InlineData("engine")]
    [InlineData("remote")]
    [InlineData("remote-session")]
    public Task StopRoutesSettleAnActiveGlide(string route) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true;
        CoreSettings.Current.LockdownPossessionEnabled = true;
        CoreSettings.Current.LockdownForceStrictLock = false;
        CoreSettings.Current.LockdownDisablePanicKey = false;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), PossessionAvaloniaHead.CreateDirectorHead()) { Warden = warden };
        var previous = PossessionAvaloniaHead.Warden;
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(200, 250); tube.Position = home;
            if (route == "lockdown") lockdown.Activate(TimeSpan.FromMinutes(2));
            var move = warden.LeaveAsync(CancellationToken.None);
            await Task.Delay(90);
            Assert.NotEqual(home, tube.Position);
            if (route == "lockdown")
            {
                lockdown.Deactivate();
                Assert.NotEqual(home, tube.Position); // normal reassembly glides home
                await move;
                for (int i = 0; i < 200 && tube.Position != home; i++) await Task.Delay(25);
                Assert.Equal(home, tube.Position);
                await Task.Delay(70);
                Assert.Equal(home, tube.Position);
                await NoteGoneAsync(tube.FindControl<Border>("PossessionNoteCard")!);   // WPF fades it out over 200 ms
                return;
            }
            // WPF StopEngineCore (MainWindow.StartStop.cs:452), StopSessionFromRemote (MainWindow.RemoteControl.cs:1407)
            // and StopAllRemoteEffects (RemoteControlService.cs:953) all leave the warden alone.
            if (route == "engine") MainShellWindow.StopEngine();
            else if (route == "remote-session") MainShellWindow.StopSessionFromRemote();
            else
            {
                var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                RemoteStopPass.Post();
                Dispatcher.UIThread.Post(() => dispatched.SetResult());
                await dispatched.Task;
            }
            Assert.NotEqual(home, tube.Position);
            await move;
            Assert.True(tube.FindControl<Border>("PossessionNoteCard")!.IsVisible);
        }
        finally { warden.Stop(); PossessionAvaloniaHead.Warden = previous; AvatarTubeWindow.TestLive = null; tube.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Fact]
    public Task PanicRedocksAttachedTube() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = false;
        CoreSettings.Current.LockdownWardenEnabled = true;
        var lockdown = new LockdownService();
        var parent = new Window { Width = 400, Height = 350, Position = new PixelPoint(300, 200) };
        var tube = new AvatarTubeWindow(parent) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        var previous = PossessionAvaloniaHead.Warden;
        try
        {
            parent.Show(); tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            tube.UpdatePosition(); var home = tube.Position;
            var move = warden.LeaveAsync(CancellationToken.None);
            await Task.Delay(100);
            Assert.NotEqual(home, tube.Position);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.Equal(home, tube.Position);
            await move;
            Assert.Equal(home, tube.Position);
        }
        finally { warden.Stop(); PossessionAvaloniaHead.Warden = previous; AvatarTubeWindow.TestLive = null; tube.Close(); parent.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Fact]
    public Task PanicBeforeDeferredOpenLayoutRedocksToDockedHome() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = false;
        CoreSettings.Current.LockdownWardenEnabled = true;
        var lockdown = new LockdownService();
        var parent = new Window { Width = 400, Height = 350, Position = new PixelPoint(300, 200) };
        var tube = new AvatarTubeWindow(parent) { PossessionMoveSupportedOverride = true };
        using var warden = new Warden(lockdown);
        var previous = PossessionAvaloniaHead.Warden;
        try
        {
            parent.Show(); tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            Assert.False(tube.IsDockingReady);
            var move = warden.LeaveAsync(CancellationToken.None);
            await Task.Delay(100);
            Assert.NotEqual(default, tube.Position);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            var redocked = tube.Position;
            Assert.NotEqual(default, redocked);
            await move;
            tube.UpdatePosition();
            Assert.Equal(redocked, tube.Position);
        }
        finally { warden.Stop(); PossessionAvaloniaHead.Warden = previous; AvatarTubeWindow.TestLive = null; tube.Close(); parent.Close(); lockdown.Dispose(); CoreSettings.ServiceProvider = null; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task KnockAndStareCompleteAndNameTheirVerb(bool stare) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true; CoreSettings.Current.BarkChatSuppressionMs = 0;
        var lockdown = new LockdownService();
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        var button = new Button { Content = "card", Width = 120, Height = 60 };
        var window = new Window { Width = 320, Height = 240, Content = button, Position = new PixelPoint(500, 300) };
        var field = typeof(Application).GetField("_applicationLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var oldLifetime = field.GetValue(Application.Current); var oldBark = BarkHead.Engine;
        using var lifetime = new ClassicDesktopStyleApplicationLifetime { MainWindow = window, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var warden = new Warden(lockdown);
        string? spoken = null;
        var bark = new BarkEngine(() => new BarkRuleSet(new[] { new BarkRule { Id = "warden_test",
            Trigger = PossessionBarkTriggers.Warden, VariantPool = new() { new BarkVariant("{verb}") } } }))
            { Speak = line => spoken = line.Text };
        try
        {
            bark.Start(); BarkHead.Engine = bark; field.SetValue(Application.Current, lifetime);
            window.Show(); tube.Show(); AvatarTubeWindow.TestLive = tube;
            var home = new PixelPoint(50, 50); tube.Position = home;
            if (stare) await warden.StareAsync("stop", CancellationToken.None);
            else await warden.KnockAsync(new PossessionTarget { Visual = button, Key = "card", Role = PossessionRole.Card }, CancellationToken.None);
            Assert.Equal(stare ? "stare" : "knock", spoken);
            if (stare) Assert.Equal(home, tube.Position);
            else { Assert.NotEqual(home, tube.Position); warden.Stop(); Assert.Equal(home, tube.Position); }
        }
        finally
        {
            warden.Stop(); BarkHead.Engine = oldBark; AvatarTubeWindow.TestLive = null;
            tube.Close(); window.Close(); field.SetValue(Application.Current, oldLifetime); lifetime.MainWindow = null;
            lockdown.Dispose(); CoreSettings.ServiceProvider = null;
        }
    });

    [Fact]
    public Task PanicCancelsStealLeaseAndRejectsQueuedMove() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true;
        using var lockdown = new LockdownService();
        using var warden = new Warden(lockdown);
        var previous = PossessionAvaloniaHead.Warden;
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube; PossessionAvaloniaHead.Warden = warden;
            var home = new PixelPoint(50, 50); tube.Position = home;
            var lease = warden.BeginSteal(CancellationToken.None, out var owned);
            Assert.NotNull(lease); Assert.Same(tube, owned);
            var move = tube.GlideToScreenPointAsync(new PixelPoint(500, 300), lease.Token);
            await Task.Delay(100);
            Assert.NotEqual(home, tube.Position);
            await warden.LeaveAsync(CancellationToken.None);
            PanicSurfaces.All.Single(s => s.Id == "possession").Stop(null);
            Assert.True(lease.IsCancellationRequested);
            Assert.Null(warden.BeginSteal(CancellationToken.None, out _));
            try { await move; } catch (OperationCanceledException) { }
            await warden.EndStealAsync(lease, tube);
            await Task.Delay(100);
            Assert.Equal(home, tube.Position);
            Assert.False(warden.IsAvailable);
        }
        finally
        {
            warden.Stop(); PossessionAvaloniaHead.Warden = previous;
            AvatarTubeWindow.TestLive = null; tube.Close(); CoreSettings.ServiceProvider = null;
        }
    });

    [Fact]
    public Task LockdownEndsDuringStealClearsNote() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true; CoreSettings.Current.LockdownPossessionEnabled = true;
        CoreSettings.Current.LockdownForceStrictLock = false; CoreSettings.Current.LockdownDisablePanicKey = false;
        using var lockdown = new LockdownService();
        using var warden = new Warden(lockdown);
        using var director = new PossessionDirector(lockdown, Array.Empty<IPossessionEffect>(), PossessionAvaloniaHead.CreateDirectorHead()) { Warden = warden };
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube;
            var home = new PixelPoint(200, 250); tube.Position = home;
            lockdown.Activate(TimeSpan.FromMinutes(2));
            await warden.LeaveAsync(CancellationToken.None);
            var note = tube.FindControl<Border>("PossessionNoteCard")!;
            Assert.True(note.IsVisible);
            var lease = warden.BeginSteal(CancellationToken.None, out var owned);
            Assert.NotNull(lease); Assert.Same(tube, owned);
            var returning = warden.EndStealAsync(lease, tube);
            lockdown.Deactivate();
            await NoteGoneAsync(note);   // WPF fades it out over 200 ms
            Assert.False((bool)typeof(Warden).GetField("_hasLeft", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(warden)!);
            await returning;
            Assert.Equal(home, tube.Position);
            await NoteGoneAsync(note);   // WPF fades it out over 200 ms
        }
        finally { warden.Stop(); AvatarTubeWindow.TestLive = null; tube.Close(); CoreSettings.ServiceProvider = null; }
    });

    [Fact]
    public Task StealRetainsTubeUntilReturnFinishes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var settings = new SettingsService(); CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.AvatarEnabled = true; CoreSettings.Current.AvatarTubeDetached = true;
        CoreSettings.Current.LockdownWardenEnabled = true;
        using var lockdown = new LockdownService();
        using var warden = new Warden(lockdown);
        var tube = new AvatarTubeWindow(null) { PossessionMoveSupportedOverride = true };
        try
        {
            tube.Show(); AvatarTubeWindow.TestLive = tube;
            var home = new PixelPoint(50, 50); tube.Position = home;
            var lease = warden.BeginSteal(CancellationToken.None, out _);
            Assert.NotNull(lease);
            await tube.GlideToScreenPointAsync(new PixelPoint(500, 300), lease.Token);
            var returning = warden.EndStealAsync(lease, tube);
            Assert.Null(warden.BeginSteal(CancellationToken.None, out _));
            await warden.ReturnAsync(CancellationToken.None);
            Assert.False(warden.IsAvailable);
            await returning;
            Assert.Equal(home, tube.Position);
            Assert.True(warden.IsAvailable);
        }
        finally { warden.Stop(); AvatarTubeWindow.TestLive = null; tube.Close(); CoreSettings.ServiceProvider = null; }
    });

    /// <summary>WPF takes the note down with a 200 ms fade (AvatarTubeWindow.xaml.cs:868), then collapses it.</summary>
    internal static async Task NoteGoneAsync(Border note)
    {
        for (int i = 0; i < 60 && note.IsVisible; i++) await Task.Delay(20);
        Assert.False(note.IsVisible);
    }
}
