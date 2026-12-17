using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding HB3 (row B43): the launch heal saves the healed values at once before it deletes the
/// session journal, and keeps the journal when that save fails, so a crash inside the debounce cannot lose them.</summary>
public sealed class SessionJournalHealOrderTests
{
    [Theory]
    [InlineData("saved")]
    [InlineData("refused")]
    [InlineData("threw")]
    public void TheHealSavesBeforeItDeletesAndKeepsTheJournalWhenTheSaveFails(string save)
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
                fileAtSave = File.Exists(path);
                Assert.Equal(20, onDisk.FlashFrequency);   // the healed value is what gets saved
                return save == "saved" ? true : save == "refused" ? false : throw new IOException("disk full");
            }));
            Assert.True(fileAtSave);
            Assert.Equal(save != "saved", File.Exists(path));
        }
        finally { Directory.Delete(dir, true); }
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
