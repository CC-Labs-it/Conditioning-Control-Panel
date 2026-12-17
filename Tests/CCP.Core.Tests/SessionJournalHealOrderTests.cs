using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding HB3 (row B43): the launch heal saves the healed values at once before it deletes the
/// session journal. Row C11: when that save fails it is tried twice more, and the journal goes either way.</summary>
public sealed class SessionJournalHealOrderTests
{
    [Theory]
    [InlineData("saved")]
    [InlineData("refused")]
    [InlineData("threw")]
    public void TheHealSavesBeforeItDeletesTheJournal(string save)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-journal-order-").FullName;
        try
        {
            var path = Path.Combine(dir, SessionSettingsJournal.FileName);
            SessionSettingsJournal.Write(dir, SessionSettingsJournal.Build(new AppSettings { FlashFrequency = 20 }, null, null, null, null));
            var onDisk = new AppSettings { FlashFrequency = 77 };
            var fileAtSave = false;
            Assert.True(SessionSettingsJournal.HealOnLaunch(dir, onDisk, () =>
            {
                fileAtSave |= File.Exists(path);
                Assert.Equal(20, onDisk.FlashFrequency);   // the healed value is what gets saved
                return save == "saved" ? true : save == "refused" ? false : throw new IOException("disk full");
            }, out var deleted));
            Assert.True(fileAtSave);
            Assert.True(deleted.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(File.Exists(path));   // row C11: never kept past the launch that healed it
        }
        finally { Directory.Delete(dir, true); }
    }

    // Row C11: a save that fails once is tried again a moment later, and then the journal goes.
    [Fact]
    public void ASaveThatFailsOnceThenSucceedsKeepsNothing()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-journal-order-").FullName;
        var sink = new WarningSink();
        var previous = Serilog.Log.Logger;
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        Serilog.Log.Logger = logger;
        try
        {
            var path = Path.Combine(dir, SessionSettingsJournal.FileName);
            SessionSettingsJournal.Write(dir, SessionSettingsJournal.Build(new AppSettings { FlashFrequency = 20 }, null, null, null, null));
            var saves = 0;
            Assert.True(SessionSettingsJournal.HealOnLaunch(dir, new AppSettings { FlashFrequency = 77 },
                () => ++saves > 1, out var deleted));
            Assert.True(deleted.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(2, saves);
            Assert.False(File.Exists(path));
            Assert.DoesNotContain(sink.Lines, l => l.Contains("after three tries"));
        }
        finally { Serilog.Log.Logger = previous; Directory.Delete(dir, true); }
    }

    // Row C11: a save that never works still deletes the journal after three tries, with a Warning.
    [Fact]
    public void ASaveThatAlwaysFailsDeletesTheJournalAndWarns()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-journal-order-").FullName;
        var sink = new WarningSink();
        var previous = Serilog.Log.Logger;
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        Serilog.Log.Logger = logger;
        try
        {
            var path = Path.Combine(dir, SessionSettingsJournal.FileName);
            SessionSettingsJournal.Write(dir, SessionSettingsJournal.Build(new AppSettings { FlashFrequency = 20 }, null, null, null, null));
            var saves = 0;
            Assert.True(SessionSettingsJournal.HealOnLaunch(dir, new AppSettings { FlashFrequency = 77 },
                () => { saves++; return false; }, out var deleted));
            Assert.True(deleted.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(3, saves);
            Assert.False(File.Exists(path));
            Assert.Contains(sink.Lines, l => l.Contains("after three tries") && l.Contains("the session journal"));
        }
        finally { Serilog.Log.Logger = previous; Directory.Delete(dir, true); }
    }

    internal sealed class WarningSink : Serilog.Core.ILogEventSink
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();
        public System.Collections.Generic.IEnumerable<string> Lines => _lines;
        public void Emit(Serilog.Events.LogEvent e)
        {
            if (e.Level == Serilog.Events.LogEventLevel.Warning) _lines.Enqueue(e.RenderMessage());
        }
    }

    [Fact]
    public void NothingToHealDeletesTheJournalWithoutASave()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-journal-order-").FullName;
        try
        {
            var path = Path.Combine(dir, SessionSettingsJournal.FileName);
            SessionSettingsJournal.Write(dir, "{\"at\":1}");   // a journal with no fields
            var saves = 0;
            Assert.False(SessionSettingsJournal.HealOnLaunch(dir, new AppSettings(), () => { saves++; return true; }));
            Assert.Equal(0, saves);
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(dir, true); }
    }
}
