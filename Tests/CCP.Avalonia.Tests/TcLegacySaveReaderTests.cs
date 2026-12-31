using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json;
using Xunit;
using Reader = ConditioningControlPanel.Avalonia.Platform.TcLegacySaveReader;

namespace CCP.Avalonia.Tests;

/// <summary>The 7.4.7 T&amp;C save reader's file handling, with a stand-in for the hidden web view (no test creates a real
/// WebView2): copy first, the old folder untouched, the copy gone on every path, the state file's three tries.</summary>
public sealed class TcLegacySaveReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-tcreader-" + Guid.NewGuid().ToString("N"));
    private string UserData => Path.Combine(_root, "data");
    private string Old => Path.Combine(_root, "old", "browser_data_tc", "EBWebView", "Default", "Local Storage");
    private string Temp => Path.Combine(UserData, Reader.ImportProfileFolder);

    private const string Save = "{\"v\":2,\"run\":null,\"life\":{\"runs\":2},\"extras\":{}}";

    public TcLegacySaveReaderTests()
    {
        Directory.CreateDirectory(UserData);
        var db = Path.Combine(Old, "leveldb");
        Directory.CreateDirectory(db);
        File.WriteAllText(Path.Combine(db, "LOCK"), "");
        File.WriteAllText(Path.Combine(db, "CURRENT"), "MANIFEST-000001\n");
        File.WriteAllBytes(Path.Combine(db, "000003.log"), Encoding.UTF8.GetBytes("leveldb bytes " + Save));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static string Message(Dictionary<string, string> keys, bool asText = false)
    {
        var json = JsonConvert.SerializeObject(new { type = "tc-import", keys, n = keys.Count, err = false });
        return asText ? JsonConvert.ToString(json) : json;   // an adapter may hand the object over as its JSON text
    }

    private Task<Reader.Outcome> Run(Func<string, CancellationToken, Task<string?>> page, CancellationToken ct = default)
        => Reader.RunOnceAsync(UserData, Old, page, ct);

    private string State => File.ReadAllText(Reader.StatePath(UserData));

    private Dictionary<string, (string Hash, DateTime Time)> Snapshot() => Directory.EnumerateFiles(Old, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(Old, f), f => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), File.GetLastWriteTimeUtc(f)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_copies_first_writes_the_host_file_and_deletes_the_copy(bool asText)
    {
        var before = Snapshot();
        string? seenProfile = null;
        var outcome = await Run((profile, _) =>
        {
            seenProfile = profile;
            var copy = Path.Combine(profile, "EBWebView", "Default", "Local Storage", "leveldb");
            Assert.True(File.Exists(Path.Combine(copy, "000003.log")));   // the browser opens the COPY, in the data folder
            Assert.False(File.Exists(Path.Combine(copy, "LOCK")));
            return Task.FromResult<string?>(Message(new Dictionary<string, string> { [TcLegacySave.SaveKey] = Save, ["fuzz.tips.v1"] = "[1]", ["other"] = "x" }, asText));
        });
        Assert.Equal(Reader.Outcome.Read, outcome);
        Assert.Equal(Temp, seenProfile);
        Assert.False(Directory.Exists(Temp));
        Assert.Equal("read", State);
        var host = TcLegacySave.FromHostJson(File.ReadAllText(Reader.HostPath(UserData)))!;
        Assert.Equal(new[] { TcLegacySave.SaveKey, "fuzz.tips.v1" }, host.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(Save, host[TcLegacySave.SaveKey]);
        Assert.Equal(before, Snapshot());   // the old folder: same files, bytes and write times
    }

    [Fact]
    public async Task No_old_profile_means_none_and_no_web_view()
    {
        Directory.Delete(Path.Combine(_root, "old"), true);
        var called = false;
        Assert.Equal(Reader.Outcome.Nothing, await Run((_, _) => { called = true; return Task.FromResult<string?>(null); }));
        Assert.False(called);
        Assert.Equal("none nofolder", State);
        Assert.False(Directory.Exists(Temp));
    }

    [Fact]
    public async Task A_save_the_game_would_refuse_is_none_and_writes_no_host_file()
    {
        var outcome = await Run((_, _) => Task.FromResult<string?>(Message(new Dictionary<string, string> { [TcLegacySave.SaveKey] = "{\"v\":1}" })));
        Assert.Equal(Reader.Outcome.Nothing, outcome);
        Assert.Equal("none nosave", State);
        Assert.False(File.Exists(Reader.HostPath(UserData)));
        Assert.False(Directory.Exists(Temp));
    }

    [Fact]
    public async Task Three_failed_starts_end_in_none_and_the_copy_goes_every_time()
    {
        var before = Snapshot();
        Assert.Equal(Reader.Outcome.Failed, await Run((_, _) => throw new InvalidOperationException("engine")));
        Assert.Equal("pending 1", State);
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(Reader.Outcome.Failed, await Run((_, _) => Task.FromResult<string?>(null)));   // no answer
        Assert.Equal("pending 2", State);
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(Reader.Outcome.Failed, await Run((_, _) => Task.FromResult<string?>("{\"type\":\"other\"}")));
        Assert.Equal("none failed", State);
        Assert.False(Directory.Exists(Temp));
        Assert.Equal(Reader.Outcome.Skipped, await Run((_, _) => throw new Xunit.Sdk.XunitException("must not run")));
        Assert.False(File.Exists(Reader.HostPath(UserData)));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_page_that_never_answers_times_out_as_one_failed_try()
    {
        var outcome = await Reader.RunOnceAsync(UserData, Old,
            async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null; }, default, TimeSpan.FromMilliseconds(200));
        Assert.Equal(Reader.Outcome.Failed, outcome);
        Assert.Equal("pending 1", State);
        Assert.False(Directory.Exists(Temp));
    }

    [Theory]
    [InlineData(".ldb")]
    [InlineData(".log")]
    public async Task An_empty_page_cannot_settle_a_copy_containing_the_save_key(string extension)
    {
        File.WriteAllText(Path.Combine(Old, "leveldb", "other" + extension), "prefix" + TcLegacySave.SaveKey);
        Assert.Equal(Reader.Outcome.Failed, await Run((_, _) => Task.FromResult<string?>(Message(new()))));
        Assert.Equal("pending 1", State);
    }

    [Fact]
    public async Task An_empty_origin_without_save_bytes_has_its_own_reason()
    {
        Assert.Equal(Reader.Outcome.Nothing, await Run((_, _) => Task.FromResult<string?>(Message(new()))));
        Assert.Equal("none empty", State);
    }

    [Fact]
    public async Task A_try_is_reserved_before_the_browser_and_restored_on_panic_or_shutdown()
    {
        File.WriteAllText(Reader.StatePath(UserData), "pending 1");
        using var cts = new CancellationTokenSource();
        string? during = null;
        var result = await Run((_, _) =>
        {
            during = State;
            cts.Cancel();
            return Task.FromResult<string?>(null);
        }, cts.Token);
        Assert.Equal("pending 2", during);
        Assert.Equal(Reader.Outcome.Skipped, result);
        Assert.Equal("pending 1", State);
        Assert.False(Directory.Exists(Temp));
    }

    [Fact]
    public async Task A_native_crash_on_the_last_attempt_does_not_launch_a_fourth_browser()
    {
        File.WriteAllText(Reader.StatePath(UserData), "pending 3");
        Assert.Equal(Reader.Outcome.Skipped, await Run((_, _) => throw new InvalidOperationException()));
        Assert.Equal("none failed", State);
    }

    [Fact]
    public async Task A_copy_left_by_a_crash_is_deleted_before_the_next_copy()
    {
        Directory.CreateDirectory(Path.Combine(Temp, "EBWebView", "Default", "Local Storage", "leveldb"));
        File.WriteAllText(Path.Combine(Temp, "EBWebView", "Default", "Local Storage", "leveldb", "000003.log"), "stale");
        var outcome = await Run((profile, _) =>
        {
            Assert.Equal(File.ReadAllText(Path.Combine(Old, "leveldb", "000003.log")),
                File.ReadAllText(Path.Combine(profile, "EBWebView", "Default", "Local Storage", "leveldb", "000003.log")));
            return Task.FromResult<string?>(Message(new Dictionary<string, string> { [TcLegacySave.SaveKey] = Save }));
        });
        Assert.Equal(Reader.Outcome.Read, outcome);
        Assert.False(Directory.Exists(Temp));
    }

    [Theory]
    [InlineData("read", true)]
    [InlineData("done", false)]
    [InlineData("none", false)]
    public async Task A_settled_state_reads_nothing(string state, bool hostFile)
    {
        Directory.CreateDirectory(Temp);
        File.WriteAllText(Path.Combine(Temp, "stale"), "left after a crash");
        File.WriteAllText(Reader.StatePath(UserData), state);
        if (hostFile) File.WriteAllText(Reader.HostPath(UserData), TcLegacySave.ToHostJson(new Dictionary<string, string> { [TcLegacySave.SaveKey] = Save }));
        Assert.Equal(Reader.Outcome.Skipped, await Run((_, _) => throw new Xunit.Sdk.XunitException("must not run")));
        Assert.Equal(state, State);
        Assert.False(Directory.Exists(Temp));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("not json", false)]
    [InlineData("{\"type\":\"tc-import\"}", false)]
    [InlineData("{\"type\":\"ready\",\"keys\":{}}", false)]
    [InlineData("{\"type\":\"tc-import\",\"keys\":[]}", false)]
    [InlineData("{\"type\":\"tc-import\",\"keys\":{}}", false)]
    [InlineData("{\"type\":\"tc-import\",\"keys\":{},\"n\":0,\"err\":true}", false)]
    [InlineData("{\"type\":\"tc-import\",\"keys\":{},\"n\":0,\"err\":false}", true)]
    public void PageAnswer_takes_only_the_import_message(string? body, bool answered)
    {
        Assert.Equal(answered, Reader.PageAnswer(body, out var keys));
        Assert.Null(keys);
    }

    [Theory]
    [InlineData("https://ccp.game/index.html", true)]
    [InlineData("https://CCP.GAME/index.html", true)]
    [InlineData("http://ccp.game/index.html", false)]
    [InlineData("https://ccp.game/other.html", false)]
    [InlineData("https://ccp.game/index.html?x=1", false)]
    [InlineData("https://ccp.game/index.html#x", false)]
    [InlineData("https://ccp.game:8443/index.html", false)]
    [InlineData("https://u@ccp.game/index.html", false)]
    [InlineData("https://ccp.game.evil.example/index.html", false)]
    [InlineData("https://ccp.assets/index.html", false)]
    public void The_fence_admits_only_the_import_page(string url, bool admitted) => Assert.Equal(admitted, Reader.IsPage(new Uri(url)));

    [Fact]
    public void The_argument_string_blocks_every_name_and_the_proxy()
    {
        // In --host-resolver-rules the first matching rule wins: one block-all rule, never a MAP to an address.
        Assert.Single(Regex.Matches(Reader.BrowserArguments, "MAP "));
        Assert.Contains("--host-resolver-rules=\"MAP * ~NOTFOUND\"", Reader.BrowserArguments);
        Assert.Contains("--no-proxy-server", Reader.BrowserArguments);
        Assert.Contains("--disable-background-networking", Reader.BrowserArguments);
        Assert.NotEqual(Reader.ImportProfileFolder, "browser_data_avalonia_tc");   // never the live T&C profile
    }

    [Theory]
    [InlineData("https://ccp.game/index.html", true, "ccp.game", true, true)]
    [InlineData("https://ccp.game/index.html", true, "ccp.game", false, false)]   // Linux has no mapped host
    [InlineData("https://ccp.game/index.html", true, null, true, false)]          // every other web view: as before
    [InlineData("http://ccp.game/index.html", true, "ccp.game", true, false)]
    [InlineData("https://example.com/", true, "ccp.game", true, false)]
    [InlineData("http://127.0.0.1:5173/fuzz/index.html", true, null, true, true)]
    [InlineData("https://example.com/", false, null, true, true)]                 // outside a sandbox nothing changes
    public void A_sandbox_admits_the_mapped_host_and_nothing_else_new(string url, bool sandboxed, string? host, bool windows, bool allowed)
        => Assert.Equal(allowed, WebHost.SandboxAllows(new Uri(url), sandboxed, host, windows));

    [Fact]
    public void The_import_page_loads_nothing_and_its_script_matches_its_policy()
    {
        var html = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "web", Reader.PageFolder, "index.html"));
        var csp = Regex.Match(html, "http-equiv=\"Content-Security-Policy\" content=\"([^\"]+)\"").Groups[1].Value;
        Assert.StartsWith("default-src 'none';", csp);
        var scripts = Regex.Matches(html, "<script>(.*?)</script>", RegexOptions.Singleline);
        var script = Assert.Single(scripts).Groups[1].Value;
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        Assert.Contains("script-src 'sha256-" + hash + "'", csp);
        Assert.DoesNotMatch("(?i)\\s(src|href|action)\\s*=", html);
        Assert.Contains("'tc-import'", script);
        Assert.Contains("n=s.length", script);
        Assert.Contains("catch(e){err=true;}", script);
        Assert.Contains("n:n,err:err", script);
        Assert.Contains("/^(fuzz|expo|tc)\\./", script);   // the same three families TcLegacySave.Prefixes keeps
        Assert.Equal(new[] { "fuzz.", "expo.", "tc." }, TcLegacySave.Prefixes);
    }

    [Fact]
    public void The_page_ships_with_the_app()
    {
        var csproj = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia", "CCP.Avalonia.csproj"));
        Assert.Contains("<Content Include=\"..\\Assets\\web\\**\\*\" Link=\"Resources\\web\\%(RecursiveDir)%(Filename)%(Extension)\"", csproj);
        var exclude = Regex.Match(csproj, "<Content Include=\"\\.\\.\\\\Assets\\\\web\\\\\\*\\*\\\\\\*\"[^>]*Exclude=\"([^\"]+)\"", RegexOptions.Singleline).Groups[1].Value;
        Assert.NotEmpty(exclude);
        Assert.DoesNotContain("tc-import", exclude);
        Assert.EndsWith(Path.Combine("Resources", "web", "tc-import"), Reader.PageFolderPath);
    }
}
