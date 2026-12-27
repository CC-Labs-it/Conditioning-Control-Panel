using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DiscoveryBookTests : IDisposable
{
    // ccp-bugs #2020: all thirty done gives Home its place back; Settings brings the panel back and that choice stays.
    [Fact]
    public void AFinishedBookLeavesHomeUntilItIsAskedBack()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-book-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var book = DiscoveryBook.Load(path);
            for (int i = 0; i < 29; i++) book.Complete(i);
            Assert.True(book.OnHome);
            book.OnHome = false;
            Assert.False(DiscoveryBook.Load(path).OnHome);
            book.OnHome = true;
            book = DiscoveryBook.Load(path);
            book.Complete(29);
            Assert.True(book.OnHome);   // asked for by hand
            book.OnHome = false;
            Assert.False(DiscoveryBook.Load(path).OnHome);

            var untouched = DiscoveryBook.Load("");
            for (int i = 0; i < 30; i++) untouched.Complete(i);
            Assert.False(untouched.OnHome || untouched.Hidden);
            untouched.OnHome = true;
            Assert.True(untouched.OnHome);
        }
        finally { foreach (var f in new[] { path, path + ".bak" }) try { System.IO.File.Delete(f); } catch { } }
    }

    private static readonly DateTime Today = new(2026, 12, 31, 8, 0, 0);
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("ccp-discovery-");
    private string FileName => Path.Combine(_dir.FullName, "local", "book.json");
    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void UnlocksPayByChapterOnceAcrossRestartsEvenOutOfOrder()
    {
        var s = new AppSettings();
        for (int i=29; i>=0; i--)
        {
            int expected = new[] {30,50,70,90,110}[i/6];
            Assert.Equal(expected,DiscoveryRewards.Credit(s,i,true));
            Assert.Equal(0,DiscoveryRewards.Credit(s,i,true));
        }
        var restored = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(s))!;
        for (int i=0; i<30; i++) Assert.Equal(0,DiscoveryRewards.Credit(restored,i,true));
        Assert.Equal(2100,restored.SkillPoints);
    }

    [Fact]
    public void PreviewRespectsTheWalletCapAndCannotCreditALiveProfile()
    {
        var s = new AppSettings { SkillPoints=SparklePoints.Cap-7 };
        Assert.Equal(0,DiscoveryRewards.Credit(s,0,false));
        Assert.Equal(0,DiscoveryRewards.Credit(s,-1,true));
        Assert.Equal(0,DiscoveryRewards.Credit(s,30,true));
        Assert.Equal(0,s.SandboxDiscoveryClaims);
        Assert.Equal(7,DiscoveryRewards.Credit(s,29,true));
        Assert.Equal(0,DiscoveryRewards.Credit(s,0,true));
        Assert.Equal(1<<29,s.SandboxDiscoveryClaims);
        Assert.Equal(SparklePoints.Cap,s.SkillPoints);
    }

    [Fact]
    public void AnySlotCanFinishOnceAndEachChapterNeedsItsOwnSix()
    {
        var book = DiscoveryBook.Load(FileName);
        for (int i = 29; i >= 0; i--)
        {
            Assert.False(book.IsChapterComplete(i / 6));
            Assert.True(book.Complete(i));
            Assert.False(book.Complete(i));
            Assert.Equal(i % 6 == 0, book.IsChapterComplete(i / 6));
        }
        var loaded = DiscoveryBook.Load(FileName);
        Assert.Equal(30, loaded.Count);
        Assert.True(loaded.IsComplete(29));
        Assert.Equal(-1, loaded.Recommend(Today, _ => true));
        Assert.False(loaded.IsChapterComplete(5));
        Assert.False(loaded.Complete(-1));
        Assert.False(loaded.Complete(30));
    }

    [Fact]
    public void DailyPickSurvivesRestartThenCyclesThroughEarlyUnfinishedChoices()
    {
        var book = DiscoveryBook.Load(FileName);
        Assert.Equal(1, book.Recommend(Today, i => i > 0));
        book.Complete(2);
        book = DiscoveryBook.Load(FileName);
        Assert.Equal(1, book.Recommend(Today.AddHours(15), _ => true));
        Assert.Equal(3, book.Recommend(Today.AddDays(1), _ => true));
        Assert.Equal(4, book.Recommend(Today.AddDays(9), _ => true));
        Assert.Equal(5, book.Recommend(Today.AddDays(10), _ => true));
        Assert.Equal(0, book.Recommend(Today.AddDays(11), _ => true));
        book.Complete(0);
        Assert.Equal(1, book.Recommend(Today.AddDays(11), _ => true));
    }

    [Fact]
    public void SwapCanCrossChaptersAndUnavailableChoicesAreReplacedRightAway()
    {
        var book = DiscoveryBook.Load(FileName);
        static bool Options(int i) => i is 4 or 17;
        Assert.Equal(-1, book.Recommend(Today, _ => false));
        Assert.Equal(4, book.Recommend(Today, Options));
        book.Swap(Today, Options);
        book = DiscoveryBook.Load(FileName);
        Assert.Equal(17, book.Recommend(Today, Options));
        book.Swap(Today, Options);
        Assert.Equal(4, book.Recommend(Today, Options));
        Assert.Equal(17, book.Recommend(Today, i => i == 17));
        book.Swap(Today, i => i == 17);
        Assert.Equal(17, book.Recommend(Today, Options));
        Assert.Equal(4, book.Recommend(Today.AddDays(1), Options));
    }

    [Fact]
    public void FeedbackIsIndependentOfCompletionAndCanChange()
    {
        var book = DiscoveryBook.Load(FileName);
        Assert.Equal(0, book.Preference(7));
        book.RememberPreference(7, false);
        Assert.Equal(-1, DiscoveryBook.Load(FileName).Preference(7));
        Assert.Equal(0, book.Count);
        book.Complete(7);
        book.RememberPreference(7, true);
        Assert.Equal(1, DiscoveryBook.Load(FileName).Preference(7));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"Done\":[],\"Preferences\":[]}")]
    public void DamagedMainFileFallsBackToLatestBackupAndPreservesOriginal(string broken)
    {
        DiscoveryBook.Load(FileName).Complete(22);
        File.WriteAllText(FileName, broken);
        var book = DiscoveryBook.Load(FileName);
        Assert.True(book.IsComplete(22));
        book.Complete(7);
        var saved = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(FileName)!, "*.damaged-*"));
        Assert.Equal(broken, File.ReadAllText(saved));
        Assert.Equal(2, DiscoveryBook.Load(FileName).Count);
    }

    [Fact]
    public void WhenBothCopiesAreBrokenTheOriginalBytesSurviveTheNextSave()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName, "null");
        File.WriteAllText(FileName + ".bak", "{");
        var book = DiscoveryBook.Load(FileName);
        Assert.Equal(0, book.Count);
        Assert.True(book.Complete(3));
        var damaged = Array.ConvertAll(Directory.GetFiles(Path.GetDirectoryName(FileName)!, "*.damaged-*"),
            File.ReadAllText);
        Assert.Contains("null", damaged);
        Assert.Contains("{", damaged);
        Assert.True(DiscoveryBook.Load(FileName).IsComplete(3));
    }

    [Fact]
    public void ABlockedDirectoryLeavesProgressUsableInMemory()
    {
        File.WriteAllText(Path.GetDirectoryName(FileName)!, "occupied");
        var book = DiscoveryBook.Load(FileName);
        Assert.True(book.Complete(0));
        Assert.Equal(1, book.Recommend(Today, _ => true));
        Assert.False(book.Complete(0));
    }
}
