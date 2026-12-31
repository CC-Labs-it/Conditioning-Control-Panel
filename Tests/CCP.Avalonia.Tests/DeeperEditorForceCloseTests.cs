using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorForceCloseTests
{
    private static readonly FieldInfo PlaybackDisposedField =
        typeof(DeeperEditorWindow).GetField("_playbackDisposed", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static bool PlaybackDisposed(DeeperEditorWindow editor) => (bool)PlaybackDisposedField.GetValue(editor)!;

    private static DeeperEditorWindow OpenDirty(MainShellWindow? owner = null)
    {
        var editor = new DeeperEditorWindow(new Enhancement { MediaSource = "*" }, null);
        if (owner is not null) editor.Show(owner); else editor.Show();
        Dispatcher.UIThread.RunJobs();
        editor.HeroEffectHaptic.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.EndsWith("*", editor.Title);
        return editor;
    }

    private static Task WithShell(bool withTray, Action<MainShellWindow, List<DeeperEditorWindow>> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var accepted = CoreSettings.Current.HasAcceptedAgeVerification;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        if (withTray) MainShellWindow.TraySandboxed = () => false;
        var shell = new MainShellWindow { TrayHostPresent = () => withTray };
        var editors = new List<DeeperEditorWindow>();
        try
        {
            shell.Show();
            if (withTray) shell.CreateTray();
            Dispatcher.UIThread.RunJobs();
            body(shell, editors);
        }
        finally
        {
            foreach (var ed in editors)
            {
                foreach (var w in ed.OwnedWindows.ToArray()) w.Close();
                ed.ForceClose();
            }
            if (withTray) MainShellWindow.TraySandboxed = () => global::ConditioningControlPanel.Services.SandboxNet.Active;
            shell.TrayHostPresent = () => false;
            shell.Close();
            shell.Tray?.Dispose();
            if (withTray) TrayIcon.SetIcons(Application.Current!, null!);
            Dispatcher.UIThread.RunJobs();
            CoreSettings.Current.HasAcceptedAgeVerification = accepted;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ShellShutdownForceClosesOpenDirtyEditorsWithoutPrompting() => WithShell(withTray: false, (shell, editors) =>
    {
        var owned = OpenDirty(shell); editors.Add(owned);
        var unowned = OpenDirty(); editors.Add(unowned);
        var (shellClosed, ownedClosed, unownedClosed, cancels) = (false, false, false, 0);
        shell.Closed += (_, _) => shellClosed = true;
        owned.Closed += (_, _) => ownedClosed = true;
        unowned.Closed += (_, _) => unownedClosed = true;
        owned.Closing += (_, e) => { if (e.Cancel) cancels++; };
        unowned.Closing += (_, e) => { if (e.Cancel) cancels++; };

        shell.RequestExit();
        Dispatcher.UIThread.RunJobs();

        Assert.True(shellClosed && ownedClosed && unownedClosed);
        Assert.Equal(0, cancels);
        Assert.Empty(owned.OwnedWindows);
        Assert.Empty(unowned.OwnedWindows);
        Assert.True(PlaybackDisposed(owned) && PlaybackDisposed(unowned));
        Assert.DoesNotContain(owned, DeeperEditorWindow.OpenEditors);
        Assert.DoesNotContain(unowned, DeeperEditorWindow.OpenEditors);
    });

    [Fact]
    public Task DirectShellCloseWithoutTrayForceClosesOwnedDirtyEditorWithoutPrompting() => WithShell(withTray: false, (shell, editors) =>
    {
        var owned = OpenDirty(shell); editors.Add(owned);
        var (shellClosed, ownedClosed, cancels) = (false, false, 0);
        shell.Closed += (_, _) => shellClosed = true;
        owned.Closed += (_, _) => ownedClosed = true;
        owned.Closing += (_, e) => { if (e.Cancel) cancels++; };

        shell.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(shellClosed && ownedClosed);
        Assert.Equal(0, cancels);
        Assert.Empty(owned.OwnedWindows);
        Assert.True(PlaybackDisposed(owned));
        Assert.DoesNotContain(owned, DeeperEditorWindow.OpenEditors);
    });

    [Fact]
    public Task TrayHideAndPanicKeepOwnedAndUnownedDirtyEditorsIntactAndDirectClosePrompts() => WithShell(withTray: true, (shell, editors) =>
    {
        var owned = OpenDirty(shell); editors.Add(owned);
        var unowned = OpenDirty(); editors.Add(unowned);
        var (shellClosed, ownedClosed, unownedClosed) = (false, false, false);
        shell.Closed += (_, _) => shellClosed = true;
        owned.Closed += (_, _) => ownedClosed = true;
        unowned.Closed += (_, _) => unownedClosed = true;

        // X-to-tray hides the shell without prompting or tearing down owned or unowned editors.
        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(shellClosed || shell.IsVisible);
        Assert.False(ownedClosed || unownedClosed);
        Assert.Empty(owned.OwnedWindows);
        Assert.False(PlaybackDisposed(owned));
        Assert.Contains(owned, DeeperEditorWindow.OpenEditors);
        Assert.Contains(unowned, DeeperEditorWindow.OpenEditors);

        // Panic pauses editor media/fullscreen without closing editors.
        PanicSurfaces.StopAll("test");
        Dispatcher.UIThread.RunJobs();
        Assert.False(ownedClosed || unownedClosed);

        // Direct user close of a dirty editor still cancels and opens the unsaved-changes prompt.
        unowned.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(unownedClosed);
        var prompt = Assert.Single(unowned.OwnedWindows.OfType<UnsavedChangesDialog>());
        prompt.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(unownedClosed);

        // Real shell exit force-closes both dirty editors cleanly.
        shell.RequestExit();
        Dispatcher.UIThread.RunJobs();
        Assert.True(shellClosed && ownedClosed && unownedClosed);
        Assert.True(PlaybackDisposed(owned) && PlaybackDisposed(unowned));
        Assert.DoesNotContain(owned, DeeperEditorWindow.OpenEditors);
        Assert.DoesNotContain(unowned, DeeperEditorWindow.OpenEditors);
    });

    [Fact]
    public Task LockdownRefusesShellCloseAndRequestExitWithOwnedDirtyEditorAndFiresCloseTripwire() => WithShell(withTray: false, (shell, editors) =>
    {
        var s = CoreSettings.Current;
        var (tripwires, forceStrict, disablePanic, priorLockdown) =
            (s.LockdownTripwiresEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, LockdownService.Current);
        s.LockdownTripwiresEnabled = true;
        s.LockdownForceStrictLock = false;
        s.LockdownDisablePanicKey = false;
        var ld = LockdownService.Current = new LockdownService();
        var escapes = new List<string>();
        ld.EscapeAttempted += a => escapes.Add(a.Kind);
        try
        {
            var owned = OpenDirty(shell); editors.Add(owned);
            ld.Activate(TimeSpan.FromMinutes(10));
            Dispatcher.UIThread.RunJobs();
            var (shellClosed, ownedClosed) = (false, false);
            shell.Closed += (_, _) => shellClosed = true;
            owned.Closed += (_, _) => ownedClosed = true;

            shell.RequestExit();
            Dispatcher.UIThread.RunJobs();
            Assert.False(shellClosed || ownedClosed);
            Assert.Empty(owned.OwnedWindows);
            Assert.False(PlaybackDisposed(owned));

            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(shellClosed || ownedClosed);
            Assert.Empty(owned.OwnedWindows);
            Assert.False(PlaybackDisposed(owned));
            Assert.Contains(EscapeKinds.Close, escapes);
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = priorLockdown;
            s.LockdownTripwiresEnabled = tripwires;
            s.LockdownForceStrictLock = forceStrict;
            s.LockdownDisablePanicKey = disablePanic;
        }
    });

    [Theory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public Task AppShutdownClosesUnownedDirtyEditorWithoutPrompting(WindowCloseReason reason) => WithShell(withTray: false, (_, editors) =>
    {
        var editor = OpenDirty(); editors.Add(editor);
        var closed = false;
        editor.Closed += (_, _) => closed = true;

        // The lifetime's shutdown path: Avalonia closes each window with this reason, no ForceClose.
        typeof(Window).GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, new object[] { reason, true, false });
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
        Assert.Empty(editor.OwnedWindows);
        Assert.True(PlaybackDisposed(editor));
    });
}
