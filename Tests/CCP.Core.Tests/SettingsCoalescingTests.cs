using System;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

public class SettingsCoalescingTests
{
    [Fact]
    public void ChangesDuringSlowPublicationReachDiskTogether()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-slow-settings-");
        var path = Path.Combine(dir.FullName, "settings.json");
        using var writing = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        int published = 0, completed = 0;
        var service = new SettingsService(path) { SaveDebounceDueTimeMilliseconds = 15 };
        try
        {
            service.BeforeAtomicPublishForTests = _ =>
            {
                if (Interlocked.Increment(ref published) == 1)
                {
                    writing.Set();
                    resume.Wait(TimeSpan.FromSeconds(10));
                }
            };
            service.DebouncedSaveCompletedForTest = ok =>
            {
                if (ok && Interlocked.Increment(ref completed) == 2) finished.Set();
            };
            service.Save(true);
            Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));
            for (int i = 0; i < 4; i++)
            {
                service.Current.DeeperEditorTimelineHeight = 180 + i;
                service.Save(true);
                Thread.Sleep(55);
            }
            resume.Set();
            Assert.True(finished.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(183, new SettingsService(path).Current.DeeperEditorTimelineHeight);
            Assert.Equal(2, Volatile.Read(ref published));
        }
        finally
        {
            resume.Set();
            service.SealForReset();
            dir.Delete(true);
        }
    }
}
