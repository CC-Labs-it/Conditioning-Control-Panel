using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public class TakeoverFullscreenRetryTests
{
    private const string Ask = "{\"type\":\"fsAsk\"}";
    private const string Denied = "{\"type\":\"fsDenied\",\"activation\":false}";

    [Fact]
    public Task RefusalFocusesThenRetriesOnlyOnce() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var shell = new MainShellWindow();
        var host = new WebHost();
        var calls = new List<string>();
        var wait = new TaskCompletionSource();
        try
        {
            shell.TakeoverFocusForTest = _ => calls.Add("focus");
            shell.TakeoverFocusDelay = () => { calls.Add("delay"); return wait.Task; };
            host.FullscreenGestureInvoker = p => { calls.Add(p); return Task.CompletedTask; };
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(Denied); // no ask yet
            Assert.Empty(calls);
            shell.OnBrowserMediaMessage(Ask);
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"activation\":true}");
            Assert.Empty(calls);
            shell.OnBrowserMediaMessage(Denied);
            shell.OnBrowserMediaMessage(Denied);
            Assert.Equal(new[] { "focus", "delay" }, calls);
            wait.SetResult();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, calls.Count);
            using var json = JsonDocument.Parse(calls[2]);
            Assert.True(json.RootElement.GetProperty("userGesture").GetBoolean());
            Assert.Equal(WebHostTakeover.FullscreenRecheckScript, json.RootElement.GetProperty("expression").GetString());
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"reason\":\"recheck TypeError\",\"activation\":false}");
            Assert.Equal(3, calls.Count);
        }
        finally { shell.CancelTakeoverGestureRetry(); shell.Close(); }
        return Task.CompletedTask;
    });

    private sealed class Capture : Serilog.Core.ILogEventSink
    {
        public readonly List<string> Lines = new();
        public void Emit(Serilog.Events.LogEvent e) { lock (Lines) Lines.Add(e.Level + " " + e.RenderMessage()); }
        public bool Has(string text) { lock (Lines) return Lines.Exists(l => l.Contains(text, System.StringComparison.Ordinal)); }
    }

    /// <summary>Preview bug 8 (SOD's log, 11 December): a takeover's refusal logged one line and then nothing, so
    /// nobody could tell whether the gesture retry ran. Every step now logs at Information, ending in the final
    /// state (host window, page fullscreen, the video against the window), and no line carries an address.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EveryStepOfTheRefusalPathIsLogged(bool pageHadActivation) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var shell = new MainShellWindow();
        var host = new WebHost();
        var sink = new Capture();
        var old = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();
        try
        {
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => Task.CompletedTask;
            shell.TakeoverFullscreenReportDelay = System.TimeSpan.FromMilliseconds(1);
            host.FullscreenGestureInvoker = _ => Task.CompletedTask;
            host.ScriptInvoker = _ => Task.FromResult<string?>(JsonSerializer.Serialize(
                "{\"fs\":false,\"vw\":640,\"vh\":360,\"ww\":2560,\"wh\":1440,\"focus\":false,\"act\":false,\"stopped\":false}"));
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(Ask);
            shell.OnBrowserMediaMessage("{\"type\":\"fsDenied\",\"reason\":\"TypeError: not granted\",\"connected\":true,\"visibility\":\"visible\",\"activation\":"
                + (pageHadActivation ? "true" : "false") + "}");
            for (int i = 0; i < 100 && !sink.Has("final state"); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.True(sink.Has("Information Web takeover asks for fullscreen (armed = True"));
            Assert.True(sink.Has("refused by the page: \"TypeError: not granted\" (activation = " + (pageHadActivation ? "True" : "False")));
            if (pageHadActivation)
            {
                Assert.True(sink.Has("Information Web takeover fullscreen refusal: PageHadActivation"));
                Assert.False(sink.Has("one retry"));
            }
            else
            {
                Assert.True(sink.Has("Information Web takeover fullscreen refusal: GestureRetry"));
                Assert.True(sink.Has("Information Web takeover fullscreen: one retry as a user gesture"));
                Assert.True(sink.Has("Information Web takeover fullscreen: gesture re-check sent"));
            }
            Assert.True(sink.Has("final state (" + (pageHadActivation ? "PageHadActivation" : "GestureRetry")
                + "): host window fullscreen = False, page fullscreen = False, video 640x360 in window 2560x1440 (fills = False)"));
            lock (sink.Lines) Assert.DoesNotContain(sink.Lines, l => l.Contains("http", System.StringComparison.OrdinalIgnoreCase));
        }
        finally { Serilog.Log.Logger = old; shell.CancelTakeoverGestureRetry(); shell.Close(); }
    });

    [Fact]
    public Task StopDuringFocusDelayCancelsRetryAndLateAsk() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var shell = new MainShellWindow();
        var host = new WebHost();
        var wait = new TaskCompletionSource();
        var calls = 0;
        try
        {
            shell.TakeoverFocusForTest = _ => { };
            shell.TakeoverFocusDelay = () => wait.Task;
            host.FullscreenGestureInvoker = _ => { calls++; return Task.CompletedTask; };
            shell.ArmTakeoverGestureRetry(host);
            shell.OnBrowserMediaMessage(Ask);
            shell.OnBrowserMediaMessage(Denied);
            shell.EndWebVideoTakeover();
            wait.SetResult();
            Dispatcher.UIThread.RunJobs();
            shell.OnBrowserMediaMessage(Ask);
            shell.OnBrowserMediaMessage(Denied);
            Assert.Equal(0, calls);
        }
        finally { shell.CancelTakeoverGestureRetry(); shell.Close(); }
        return Task.CompletedTask;
    });
}
