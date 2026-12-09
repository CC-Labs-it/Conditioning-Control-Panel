using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Packs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// EMI Desk moments WPF 7.4.5 fires and this head had no fire site for: the session group
/// (WPF SessionEngine.cs:255-889), lockCardSolved (LockCardService.cs:68) and contentPackInstalled
/// (ContentPackService.cs:588, :680). Each is driven from its real source event, checked for WPF's
/// payload, and the payload is shown to draw a line from the shipped desk-lines.json.
/// </summary>
public sealed class EmiDeskParityMomentsTests
{
    private static object? Get(object? ctx, string name) => ctx?.GetType().GetProperty(name)?.GetValue(ctx);

    private static readonly Lazy<string> ShippedJson = new(() => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Resources", "emi", "desk-lines.json")));
    private static EmiLineEngine ShippedEngine() => EmiLineEngine.FromJson(ShippedJson.Value);

    /// <summary>A line is dealt from the moment's own shipped pool with this payload, and the moment
    /// pipeline draws a line for it. A lost odds roll still spends a per-run or per-launch limit, so
    /// each roll gets a fresh engine, as a fresh run or launch would.</summary>
    internal static void AssertShippedLine(string moment, object? payload)
    {
        var engine = ShippedEngine();
        var ctx = EmiLineEngine.ToCtx(payload);
        Assert.True(engine.PoolSizeForTests(moment) > 0, moment + " has no pool in desk-lines.json");
        Assert.NotNull(engine.DealForTests(moment, ctx));
        LineDraw? line = null;
        for (int i = 0; i < 80 && line == null; i++) line = ShippedEngine().Draw(moment, ctx);
        Assert.NotNull(line);
        Assert.False(line!.Hold);
        Assert.False(string.IsNullOrWhiteSpace(line.Text) && string.IsNullOrEmpty(line.Chain), moment + " drew an empty line");
        Assert.DoesNotContain("{", line.Text ?? "");
    }

    [Fact]
    public Task SessionRunFiresWpfsSessionMomentsWithTheirContext() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var fired = new List<(string Moment, object? Ctx)>();
        var oldFire = EmiSessionMoments.FireDesk;
        var oldEver = EmiSessionMoments.SessionsStartedEver;
        var runner = new SessionRunner(new SessionLogService());
        int ever = 1;
        EmiSessionMoments.FireDesk = (m, c) => fired.Add((m, c));
        EmiSessionMoments.SessionsStartedEver = () => ever;
        CoreBouncingText.StartAction = CoreBouncingText.StopAction = null;
        using var watch = EmiSessionMoments.Attach(runner);
        try
        {
            var session = new Session
            {
                Id = "emi-parity", Name = "Pink Hour", DurationMinutes = 20, BonusXP = 400,
                Phases = { new() { StartMinute = 0, Name = "Settling In" }, new() { StartMinute = 6, Name = "Going Deep" } },
                Settings = new SessionSettings
                {
                    BubblesEnabled = true, BubblesStartMinute = 2, BubblesFrequency = 3,
                    AudioWhispersEnabled = true, AudioWhispersStartMinute = 4,
                },
            };
            runner.Start(session);
            Assert.Equal(new[] { "sessionStarted", "firstSessionEver" }, fired.Select(f => f.Moment));
            Assert.Equal("pink hour", Get(fired[0].Ctx, "target"));
            Assert.Equal(20, Get(fired[0].Ctx, "minutes"));
            Assert.Null(fired[1].Ctx);
            fired.Clear();

            runner.Tick(TimeSpan.FromMinutes(1));
            Assert.Empty(fired);   // the start's first-phase announcement is not a phase change (WPF :307-311)

            runner.Tick(TimeSpan.FromMinutes(4.5));
            var arrived = Assert.Single(fired, f => f.Moment == "sessionFeatureArrived");
            Assert.Equal("audio whispers", Get(arrived.Ctx, "target"));
            Assert.Equal(4, Get(arrived.Ctx, "n"));
            Assert.DoesNotContain(fired, f => f.Moment == "rampStepUp");   // 2.5 min past the start: step 0
            fired.Clear();

            runner.Tick(TimeSpan.FromMinutes(7.5));
            var phase = Assert.Single(fired, f => f.Moment == "sessionPhaseChanged");
            Assert.Equal("going deep", Get(phase.Ctx, "target"));
            Assert.Equal(2, Get(phase.Ctx, "n"));
            var ramp = Assert.Single(fired, f => f.Moment == "rampStepUp");
            Assert.Equal(1, Get(ramp.Ctx, "n"));
            fired.Clear();
            runner.Tick(TimeSpan.FromMinutes(8));
            Assert.Empty(fired);   // the same step and phase are never said twice

            runner.Tick(TimeSpan.FromMinutes(10.4));
            var half = Assert.Single(fired);
            Assert.Equal("sessionHalfway", half.Moment);
            Assert.Equal(10, Get(half.Ctx, "minutes"));
            fired.Clear();

            runner.Pause();
            var paused = Assert.Single(fired);
            Assert.Equal("sessionPaused", paused.Moment);
            Assert.Equal(1, Get(paused.Ctx, "n"));
            fired.Clear();
            runner.Resume();
            var resumed = Assert.Single(fired);
            Assert.Equal("sessionResumed", resumed.Moment);
            Assert.Equal((int)Math.Round(runner.Remaining.TotalMinutes), Get(resumed.Ctx, "minutes"));
            fired.Clear();

            runner.Tick(TimeSpan.FromMinutes(19.2));
            Assert.Contains(fired, f => f.Moment == "sessionLastMinute" && f.Ctx == null);
            Assert.DoesNotContain(fired, f => f.Moment == "sessionHalfway");
            fired.Clear();

            runner.Tick(TimeSpan.FromMinutes(20));
            var done = Assert.Single(fired);
            Assert.Equal("sessionCompleted", done.Moment);
            Assert.Equal("pink hour", Get(done.Ctx, "target"));
            Assert.Equal(20, Get(done.Ctx, "minutes"));
            Assert.Equal(SessionXp.Compute(400, 1, CoreSettings.Current.PlayerLevel, TimeSpan.FromMinutes(20)), Get(done.Ctx, "n"));
            fired.Clear();

            // A walk-out: warm sessionAbandoned with its minutes, and a later run starts its latches afresh.
            ever = 2;
            runner.Start(new Session { Id = "emi-parity-2", Name = "Short", DurationMinutes = 10 });
            Assert.Equal(new[] { "sessionStarted" }, fired.Select(f => f.Moment));
            runner.Tick(TimeSpan.FromMinutes(5));
            Assert.Contains(fired, f => f.Moment == "sessionHalfway");
            fired.Clear();
            runner.Stop();
            var left = Assert.Single(fired);
            Assert.Equal("sessionAbandoned", left.Moment);
        }
        finally
        {
            runner.Stop();
            CoreEngine.Stop();
            EmiSessionMoments.FireDesk = oldFire;
            EmiSessionMoments.SessionsStartedEver = oldEver;
            CoreSession.IsSessionRunningProvider = null;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("sessionStarted")]
    [InlineData("firstSessionEver")]
    [InlineData("sessionCompleted")]
    [InlineData("sessionAbandoned")]
    [InlineData("sessionPaused")]
    [InlineData("sessionResumed")]
    [InlineData("sessionHalfway")]
    [InlineData("sessionLastMinute")]
    [InlineData("sessionPhaseChanged")]
    [InlineData("rampStepUp")]
    [InlineData("sessionFeatureArrived")]
    [InlineData("lockCardSolved")]
    [InlineData("contentPackInstalled")]
    [InlineData("brainDrainOn")]
    [InlineData("brainDrainOff")]
    public void EachPortedMomentDrawsAShippedLine(string moment)
    {
        object? payload = moment switch
        {
            "sessionStarted" => new { target = "pink hour", minutes = 20 },
            "sessionCompleted" => new { target = "pink hour", minutes = 20, n = 900 },
            "sessionAbandoned" => new { minutes = 4 },
            "sessionPaused" => new { n = 2 },
            "sessionResumed" or "sessionHalfway" => new { minutes = 8 },
            "sessionPhaseChanged" => new { target = "going deep", n = 2 },
            "rampStepUp" => new { n = 1 },
            "sessionFeatureArrived" => new { target = "lock cards", n = 5 },
            "lockCardSolved" => new { n = 3 },
            "contentPackInstalled" => new { target = "pink pack" },
            "brainDrainOn" => new { n = 60, melt = true },
            "brainDrainOff" => new { minutes = 3 },
            _ => null,
        };
        AssertShippedLine(moment, payload);
    }

    [Fact]
    public Task SolvedLockCardFiresLockCardSolvedWithTries() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var fired = new List<(string Moment, object? Ctx)>();
        var oldFire = LockCardWindow.EmiDeskFire;
        LockCardWindow.EmiDeskFire = (m, c) => fired.Add((m, c));
        try
        {
            void Solve(string phrase, bool isTest, bool typo)
            {
                LockCardWindow.ShowOnAllMonitors(phrase, 1, strictMode: false, isTest: isTest);
                Dispatcher.UIThread.RunJobs();
                var card = LockCardWindow.Primary!;
                card.FindControl<TextBox>("TxtInput")!.Focus();
                if (typo)
                {
                    card.KeyTextInput("x");
                    Dispatcher.UIThread.RunJobs();
                    card.FindControl<TextBox>("TxtInput")!.Text = "";
                    Dispatcher.UIThread.RunJobs();
                }
                foreach (var c in phrase) { card.KeyTextInput(c.ToString()); Dispatcher.UIThread.RunJobs(); }
                Assert.True(card.IsCompleted);
                LockCardWindow.ForceCloseAll();
                Dispatcher.UIThread.RunJobs();
            }

            Solve("obey", isTest: true, typo: false);
            Assert.Empty(fired);   // WPF: a test card never notifies
            Solve("obey", isTest: false, typo: false);
            var clean = Assert.Single(fired);
            Assert.Equal("lockCardSolved", clean.Moment);
            Assert.Null(clean.Ctx);   // a clean card carries no number ("1 tries")
            fired.Clear();
            Solve("obey", isTest: false, typo: true);
            var tried = Assert.Single(fired);
            Assert.Equal(2, Get(tried.Ctx, "n"));
        }
        finally
        {
            LockCardWindow.EmiDeskFire = oldFire;
            LockCardWindow.ForceCloseAll();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public async Task InstalledPackFiresContentPackInstalledFromTheLocalZipPath()
    {
        var fired = new List<(string Moment, object? Ctx)>();
        var oldFire = EmiPackMoments.FireDesk;
        EmiPackMoments.FireDesk = (m, c) => fired.Add((m, c));
        var dir = Directory.CreateTempSubdirectory("ccp-emi-pack-").FullName;
        var settings = new AppSettings();
        var store = new ContentPackStore(() => dir, () => settings, () => { });
        var service = new ContentPackService(store, baseUrl: () => null, settings: () => settings, save: () => { });
        EmiPackMoments.Attach(service);
        try
        {
            var zip = Path.Combine(dir, "pack.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("images/one.png");
                using var stream = entry.Open();
                stream.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 });
            }
            var pack = new ContentPack { Id = "emi-pink", Name = "Pink Pack" };
            await service.InstallPackFromLocalZipAsync(pack, zip);
            var moment = Assert.Single(fired);
            Assert.Equal("contentPackInstalled", moment.Moment);
            Assert.Equal("pink pack", Get(moment.Ctx, "target"));
        }
        finally
        {
            EmiPackMoments.Detach(service);
            EmiPackMoments.FireDesk = oldFire;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
