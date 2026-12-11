using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// GoonOpenTables keeps one process-wide in-flight fetch, and every RefreshAsync caller gets that same task while it runs.
/// A test that stubs the fetch with a task that never answers (drawer tests do, so OnOpened never reaches the network)
/// leaves it in flight unless it calls ResetForTests; restoring Fetch alone does not clear it. The next test in the same
/// testhost that waited on a refresh then blocked the shared UI thread for good: the Linux shard 1 hangs of 10-11 Dec
/// (LauncherWindowTests.GoonTile_KnownCountArrivesWithItsTile_LaterOneStaggersIn after a FriendsDrawerFoldTests or
/// LeashCardsTests test, in whatever order xUnit drew). This pins the rule: a file that installs a fetch stub resets the
/// gate at least as often.
/// </summary>
public sealed class GoonOpenTablesTestIsolationTests
{
    private static readonly Regex StubInstall = new(@"GoonOpenTables\.Fetch\s*=\s*_\s*=>", RegexOptions.Compiled);
    private static readonly Regex Reset = new(@"GoonOpenTables\.ResetForTests\(\)", RegexOptions.Compiled);

    private static string TestDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    public void EveryFetchStubIsFollowedByAGateReset()
    {
        var files = Directory.EnumerateFiles(TestDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => f.Name != nameof(GoonOpenTablesTestIsolationTests) + ".cs")
            .Select(f => (f.Name, Stubs: StubInstall.Matches(f.Text).Count, Resets: Reset.Matches(f.Text).Count))
            .Where(f => f.Stubs > 0)
            .ToList();

        Assert.True(files.Count >= 4, "the scan found the files that stub GoonOpenTables.Fetch");
        Assert.All(files, f => Assert.True(f.Resets >= f.Stubs,
            $"{f.Name} installs {f.Stubs} GoonOpenTables.Fetch stub(s) but calls GoonOpenTables.ResetForTests() {f.Resets} time(s)"));
    }
}
