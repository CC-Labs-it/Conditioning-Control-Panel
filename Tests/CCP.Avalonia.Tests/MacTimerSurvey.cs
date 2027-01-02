using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Avalonia.Views.Windows;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class MacTimerSurvey
{
    [Fact]
    public Task RecordDelays() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var emi = new EmiTestScope();
        var report = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(10).ConfigureAwait(true);
            var first = sw.ElapsedMilliseconds;
            var threadPool = await Task.Run(async () =>
            {
                var other = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(10).ConfigureAwait(false);
                var elapsed = other.ElapsedMilliseconds;
                System.Threading.Thread.Sleep(10);
                return (elapsed, other.ElapsedMilliseconds - elapsed);
            });
            report.Add($"90 {i} {first} {threadPool.Item1} {threadPool.Item2} {sw.ElapsedMilliseconds}");
        }
        var desk = EmiDeskService.Instance;
        var fire = EmiBookOffer.Fire;
        var content = EmiBookOffer.HasContent; var open = EmiBookOffer.IsOpen; var opens = EmiBookOffer.Opens;
        var delay = EmiBookOffer.DelayMs;
        try
        {
            EmiBookOffer.HasContent = () => true;
            EmiBookOffer.IsOpen = () => false;
            EmiBookOffer.Opens = () => 0;
            EmiBookOffer.DelayMs = 80;
            for (int i = 0; i < 12; i++)
            {
                var sw = new System.Diagnostics.Stopwatch();
                var shots = new List<long>();
                EmiBookOffer.Fire = (id, context) => { if (id == "bookOffer") shots.Add(sw.ElapsedMilliseconds); };
                var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                long restart = -1;
                void Rearm()
                {
                    restart = sw.ElapsedMilliseconds;
                    EmiBookOffer.Schedule("tourSkipped");
                    source.TrySetResult();
                }
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                timer.Tick += (_, _) => { timer.Stop(); Rearm(); };
                if (i % 3 == 2) await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                sw.Start();
                EmiBookOffer.Schedule("tourFinished");
                var start = sw.ElapsedMilliseconds;
                try
                {
                    if (i % 3 == 0) timer.Start();
                    else { await Task.Delay(40); Rearm(); }
                    await source.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Task.Delay(160);
                    report.Add($"{i} {i % 3} {start} {restart} {sw.ElapsedMilliseconds} {shots.Count} {string.Join(" ", shots)}");
                }
                finally { timer.Stop(); EmiBookOffer.Stop(); }
            }
        }
        finally
        {
            EmiBookOffer.Fire = fire; TutorialHead.ResetForTests();
            EmiBookOffer.HasContent = content; EmiBookOffer.IsOpen = open; EmiBookOffer.Opens = opens; EmiBookOffer.DelayMs = delay;
        }
        File.WriteAllLines(Environment.GetEnvironmentVariable("CCP_TIMER_SURVEY")!, report);
    });
}
