using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1823: the panic hook ran on the UI thread, so a UI stall past LowLevelHooksTimeout
/// made Windows drop it silently and the panic key stayed dead for the session. It now runs on its
/// own thread: the callback only decides the Lockdown swallow and posts every key event, in order,
/// to the UI dispatcher, where the panic handlers run as before.
/// </summary>
public class KeyboardHookOwnThreadTests
{
    private const int VK_TAB = 0x09, VK_ESC = 0x1B, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_A = 0x41, VK_LEFT = 0x25;

    [Theory]
    [InlineData(VK_LWIN, false, false, true)]   // Win
    [InlineData(VK_RWIN, false, false, true)]
    [InlineData(VK_TAB, true, false, true)]     // Alt+Tab
    [InlineData(VK_F4, true, false, true)]      // Alt+F4
    [InlineData(VK_ESC, true, false, true)]     // Alt+Esc
    [InlineData(VK_ESC, false, true, true)]     // Ctrl+Esc (and Ctrl+Shift+Esc)
    [InlineData(VK_ESC, false, false, false)]   // bare Esc is never eaten (#680)
    [InlineData(VK_TAB, false, false, false)]   // plain Tab
    [InlineData(VK_F4, false, false, false)]    // plain F4
    [InlineData(VK_A, true, false, false)]      // Alt+letter: menu mnemonics live (#338)
    [InlineData(VK_LEFT, true, false, false)]   // Alt+Left
    [InlineData(VK_A, false, true, false)]      // Ctrl+A
    public void Lockdown_swallows_only_the_task_switch_and_close_keys(int vk, bool sysKeyDown, bool ctrlDown, bool expected)
        => Assert.Equal(expected, GlobalKeyboardHook.ShouldSuppressSystemKey(vk, sysKeyDown, ctrlDown));

    [Fact]
    public void Posted_keys_reach_the_owner_thread_in_the_order_they_happened()
    {
        using var ui = new DispatcherThread();
        var hook = new GlobalKeyboardHook(ownThread: true);
        hook.SetOwnerForTests(ui.Dispatcher);

        var seen = new List<string>();
        var threads = new HashSet<int>();
        using var done = new ManualResetEventSlim(false);
        hook.KeyPressed += k => { lock (seen) { seen.Add("down " + k); threads.Add(Environment.CurrentManagedThreadId); } };
        hook.KeyPressedWithVkCode += (k, vk) => { lock (seen) seen.Add("vk " + vk); };
        hook.KeyReleased += k => { lock (seen) { seen.Add("up " + k); threads.Add(Environment.CurrentManagedThreadId); } if (k == Key.A) done.Set(); };

        // A held panic key: down, two auto-repeats, up; then another key. The leash hold gate
        // (one press per hold) depends on this order arriving intact.
        hook.Post(VK_ESC, down: true);
        hook.Post(VK_ESC, down: true);
        hook.Post(VK_ESC, down: true);
        hook.Post(VK_ESC, down: false);
        hook.Post(VK_A, down: true);
        hook.Post(VK_A, down: false);

        Assert.True(done.Wait(3000), "the posted keys never ran on the owner dispatcher");
        Assert.Equal(new[]
        {
            "down Escape", "vk 27", "down Escape", "vk 27", "down Escape", "vk 27", "up Escape",
            "down A", "vk 65", "up A",
        }, seen);
        Assert.Equal(new[] { ui.ManagedThreadId }, threads);
    }

    [Fact]
    public void A_handler_that_throws_does_not_stop_the_next_key()
    {
        using var ui = new DispatcherThread();
        var hook = new GlobalKeyboardHook(ownThread: true);
        hook.SetOwnerForTests(ui.Dispatcher);
        using var second = new ManualResetEventSlim(false);
        hook.KeyPressed += k => { if (k == Key.Escape) throw new InvalidOperationException("boom"); second.Set(); };

        hook.Post(VK_ESC, down: true);
        hook.Post(VK_A, down: true);

        Assert.True(second.Wait(3000), "a throwing handler swallowed the next key");
    }

    [Fact]
    public void An_own_thread_hook_installs_off_the_caller_and_is_gone_after_stop()
    {
        var hook = new GlobalKeyboardHook(ownThread: true);
        hook.Start();
        try
        {
            Assert.True(hook.IsInstalled, "Start must return with the hook in place");
            Assert.NotEqual(0u, hook.HookThreadId);
        }
        finally
        {
            hook.Stop();
        }
        Assert.False(hook.IsInstalled);
        Assert.Equal(0u, hook.HookThreadId);

        // And it comes back on the next Start, as the panic toggle expects.
        hook.Start();
        try { Assert.True(hook.IsInstalled); }
        finally { hook.Dispose(); }
        Assert.False(hook.IsInstalled);
    }

    [Fact]
    public void A_stop_that_races_the_thread_start_is_not_lost()
    {
        for (int i = 0; i < 20; i++)
        {
            var hook = new GlobalKeyboardHook(ownThread: true);
            hook.Start();
            hook.Stop();
            Assert.False(hook.IsInstalled, $"run {i}: the hook outlived Stop");
        }
    }

    [Fact]
    public void The_panic_hook_runs_on_its_own_thread()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.xaml.cs"));
        Assert.Contains("_keyboardHook = new GlobalKeyboardHook(ownThread: true);", src);
    }

    /// <summary>A background thread running a WPF dispatcher, standing in for the UI thread.</summary>
    private sealed class DispatcherThread : IDisposable
    {
        public Dispatcher Dispatcher { get; }
        public int ManagedThreadId { get; }
        private readonly Thread _thread;

        public DispatcherThread()
        {
            Dispatcher? d = null;
            int id = 0;
            using var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() =>
            {
                d = Dispatcher.CurrentDispatcher;
                id = Environment.CurrentManagedThreadId;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait();
            Dispatcher = d!;
            ManagedThreadId = id;
        }

        public void Dispose()
        {
            Dispatcher.InvokeShutdown();
            _thread.Join(3000);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }
}
