using System;
using System.IO;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DiscoveryBookTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 12, 31, 8, 0, 0);
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("ccp-discovery-");
    private string FileName => Path.Combine(_dir.FullName, "local", "book.json");
    public void Dispose() => _dir.Delete(recursive: true);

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
