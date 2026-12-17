using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Tc;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The T&amp;C window's half of the 7.4.7 save import (GameWindow.Tc.Import.cs): the seed is set where the first
/// navigation is held, the window waits at most its limit for a running reader and then opens without it, and the
/// page's marker after a load settles the import. No real web view: the headless WebHost and its script seam.</summary>
public sealed partial class GameWindowTests
{
    private const string ImportSave = "{\"v\":2,\"run\":null,\"life\":{\"runs\":3},\"extras\":{}}";

    private static string ImportData(string? state, bool hostFile)
    {
        var dir = Path.Combine(TestUserDataProfile.Root, "tc-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (state != null) File.WriteAllText(TcLegacySaveReader.StatePath(dir), state);
        if (hostFile) File.WriteAllText(TcLegacySaveReader.HostPath(dir),
            TcLegacySave.ToHostJson(new Dictionary<string, string> { [TcLegacySave.SaveKey] = ImportSave }));
        return dir;
    }

    /// <summary>Pumps the UI thread until <paramref name="task"/> ends (its file read resumes on the UI context).</summary>
    private static void Pump(Task task, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!task.IsCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(5); }
        Assert.True(task.IsCompleted, "the seed step did not finish");
        task.GetAwaiter().GetResult();
    }

    private static void RunTcImport(string dir, Func<Task> reader, Action<GameWindow> body)
    {
        GameWindow.TcImportOnWindows = () => true;
        GameWindow.TcImportUserData = () => dir;
        GameWindow.TcImportReader = reader;
        RunTc("full", (_, w, _) => body(w));
    }

    [Fact]
    public void TcImport_ARead_SaveIsSeededBeforeTheFirstNavigation() =>
        RunTcImport(ImportData("read", hostFile: true), () => throw new Xunit.Sdk.XunitException("the reader must not be waited on"), w =>
        {
            Assert.NotNull(w.Web.BeforeDocumentStart);
            Assert.Equal(TcLegacySaveReader.Timeout, GameWindow.TcImportWait);
            Assert.True(w.Web.BeforeDocumentStartLimit > GameWindow.TcImportWait);
            Assert.Equal(TimeSpan.FromSeconds(6), new WebHost().BeforeDocumentStartLimit);
            Pump(w.Web.BeforeDocumentStart!());
            Assert.True(w.TcSeedInstalled);
            var script = w.Web.WindowsDocumentStartScript!;
            Assert.Contains(TcLegacySave.JsString(w.PageUrl!.GetLeftPart(UriPartial.Authority)), script);   // this page's origin only
            Assert.Contains(TcLegacySave.JsString(ImportSave), script);
            Assert.Contains(TcLegacySave.JsString(TcLegacySave.MarkerKey), script);
        });

    [Fact]
    public void TcImport_AReaderStillRunningIsWaitedOnAtMostTheLimit_ThenTcOpensWithoutTheSeed()
    {
        var old = GameWindow.TcImportWait;
        try
        {
            GameWindow.TcImportWait = TimeSpan.FromMilliseconds(200);
            var started = false;
            RunTcImport(ImportData(null, hostFile: false), () => { started = true; return new TaskCompletionSource().Task; }, w =>
            {
                var t = w.Web.BeforeDocumentStart!();
                Pump(t, seconds: 5);
                Assert.True(started);   // a T&C opened before the start-up read starts the read itself
                Assert.Null(w.Web.WindowsDocumentStartScript);
                Assert.False(w.TcSeedInstalled);
            });
        }
        finally { GameWindow.TcImportWait = old; }
    }

    [Fact]
    public void TcImport_AReaderThatFinishesInTimeGivesTheSeed()
    {
        var dir = ImportData(null, hostFile: false);
        RunTcImport(dir, () => Task.Run(() =>
        {
            File.WriteAllText(TcLegacySaveReader.HostPath(dir), TcLegacySave.ToHostJson(new Dictionary<string, string> { [TcLegacySave.SaveKey] = ImportSave }));
            File.WriteAllText(TcLegacySaveReader.StatePath(dir), "read");
        }), w =>
        {
            Pump(w.Web.BeforeDocumentStart!());
            Assert.True(w.TcSeedInstalled);
            Assert.NotNull(w.Web.WindowsDocumentStartScript);
        });
    }

    [Theory]
    [InlineData("done", true)]
    [InlineData("none", true)]
    [InlineData("none", false)]
    public void TcImport_ASettledImportNeitherWaitsNorSeeds(string state, bool hostFile) =>
        RunTcImport(ImportData(state, hostFile), () => throw new Xunit.Sdk.XunitException("the reader must not be waited on"), w =>
        {
            Pump(w.Web.BeforeDocumentStart!());
            Assert.Null(w.Web.WindowsDocumentStartScript);
            Assert.False(w.TcSeedInstalled);
        });

    [Fact]
    public void TcImport_TheMarkerAfterALoadSettlesTheImport()
    {
        var dir = ImportData("read", hostFile: true);
        RunTcImport(dir, () => Task.CompletedTask, w =>
        {
            Pump(w.Web.BeforeDocumentStart!());
            var asked = new List<string>();
            var answer = "\"\"";
            w.Web.ScriptInvoker = s => { asked.Add(s); return Task.FromResult<string?>(answer); };
            Pump(w.ConfirmTcSeedAsync(new Uri("http://127.0.0.1:1/other/index.html"), true));   // another origin: not asked
            Pump(w.ConfirmTcSeedAsync(w.PageUrl!, false));                                      // a failed load: not asked
            Assert.Empty(asked);
            Pump(w.ConfirmTcSeedAsync(w.PageUrl!, true));                                       // no marker yet: still read
            Assert.Equal(TcLegacySave.MarkerProbeScript, Assert.Single(asked));
            Assert.Equal("read", File.ReadAllText(TcLegacySaveReader.StatePath(dir)));
            answer = "\"parked\"";
            Pump(w.ConfirmTcSeedAsync(w.PageUrl!, true));
            Assert.Equal("done", File.ReadAllText(TcLegacySaveReader.StatePath(dir)));
            Pump(w.ConfirmTcSeedAsync(w.PageUrl!, true));
            Assert.Equal(2, asked.Count);   // settled once: later reloads are not asked again
        });
    }

    [Fact]
    public void TcImport_IsWindowsOnly()
    {
        GameWindow.TcImportOnWindows = () => false;
        RunTc("full", (_, w, _) => Assert.Null(w.Web.BeforeDocumentStart));
    }

    [Fact]
    public Task WebHost_BeforeDocumentStartRunsFirstAndItsScriptIsInstalled() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
    {
        string? installed = null;
        var web = new WebHost { DocumentStartInstaller = s => { installed = s; return Task.CompletedTask; } };
        web.BeforeDocumentStart = async () => { await Task.Yield(); web.WindowsDocumentStartScript = "seed"; };
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(1, true);
        Assert.Equal("seed", installed);
        Assert.True(web.ScrolllerGate);
    });

    [Fact]
    public Task WebHost_AStalledBeforeDocumentStartNeverHoldsThePageForGood() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var web = new WebHost { BeforeDocumentStart = () => new TaskCompletionSource().Task };
        web.NewScrolllerEngine();
        await web.PrepareScrolllerGate(1, true).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(web.ScrolllerGate);
    });
}
