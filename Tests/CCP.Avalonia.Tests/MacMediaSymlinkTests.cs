using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

// The cache directory override is process-wide. All files, including every link
// target, belong to the test. A link creation failure must fail the case.
[Collection(RunsAloneCollection.Name)]
public sealed class MacMediaSymlinkTests
{
    [Fact]
    public void CleanupLeavesALinkedMediaDirectoryAndItsContentsIntact()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Mac cache directory links");
        Assert.True(SandboxNet.Active);
        var previous = GameWindow.GlassroadScrolllerCacheDirOverride;
        var root = Directory.CreateTempSubdirectory("ccp-mac-cache-");
        try
        {
            var cache = root.CreateSubdirectory("cache");
            var stale = Path.Combine(cache.FullName, "old.png");
            File.WriteAllBytes(stale, [1]);
            GameWindow.GlassroadScrolllerCacheDirOverride = () => cache.FullName;
            Assert.Equal(1, GameWindow.PurgeAllGlassroadScrolllerCache());
            Assert.False(File.Exists(stale));

            var media = root.CreateSubdirectory("media");
            var original = Path.Combine(media.FullName, "keep.png");
            byte[] expected = [17, 18, 19];
            File.WriteAllBytes(original, expected);
            var link = Directory.CreateSymbolicLink(Path.Combine(root.FullName, "linked-cache"), media.FullName);
            Assert.NotNull(link.LinkTarget);
            Assert.True(File.Exists(Path.Combine(link.FullName, "keep.png")));
            GameWindow.GlassroadScrolllerCacheDirOverride = () => link.FullName;
            Assert.True(GameWindow.IsProtectedUserFolder(link.FullName));
            Assert.Equal(0, GameWindow.PurgeAllGlassroadScrolllerCache());
            Assert.Equal(expected, File.ReadAllBytes(original));
            Assert.NotNull(new DirectoryInfo(link.FullName).LinkTarget);
        }
        finally
        {
            GameWindow.GlassroadScrolllerCacheDirOverride = previous;
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AtlasRejectsProtectedLinkTargetsBeforeDecode(bool assets, bool directoryLink)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Mac media folder links");
        Assert.True(SandboxNet.Active);
        var root = Directory.CreateTempSubdirectory("ccp-mac-atlas-");
        try
        {
            var web = root.CreateSubdirectory("web");
            File.WriteAllText(Path.Combine(web.FullName, "index.html"), "<p>offline</p>");
            var media = root.CreateSubdirectory("media");
            File.WriteAllBytes(Path.Combine(media.FullName, "plain.png"), [1]);

            // A visible alias must not expose a hidden asset. On the picked-folder
            // route, use a non-media target so legitimate linked pictures stay valid.
            var target = assets ? media.CreateSubdirectory(".hidden") : root.CreateSubdirectory("other");
            var file = Path.Combine(target.FullName, assets ? "item.png" : "item.txt");
            byte[] marker = [2, 3];
            File.WriteAllBytes(file, marker);
            string relative;
            if (directoryLink)
            {
                if (!assets) File.CreateSymbolicLink(Path.Combine(target.FullName, "item.png"), file);
                Directory.CreateSymbolicLink(Path.Combine(media.FullName, "alias"), target.FullName);
                relative = "alias/item.png";
            }
            else
            {
                relative = "alias.png";
                File.CreateSymbolicLink(Path.Combine(media.FullName, relative), file);
            }
            Assert.Equal(marker, File.ReadAllBytes(Path.Combine(media.FullName, relative)));

            int decodes = 0;
            using var server = new WebAssetServer(web.FullName)
            {
                AssetsRoot = () => media.FullName,
                DisabledAssets = () => null,
                ScrolllerFetch = (_, _) => throw new InvalidOperationException("Offline fixture"),
                AtlasDecodeOverride = (_, px, _, _) =>
                {
                    Interlocked.Increment(ref decodes);
                    return new WebAssetServer.RaceAtlasEntry([1], "image/webp", 1, 1, 0, "1", px);
                }
            };
            server.SetGlassroadFolder(media.FullName);
            string Atlas(string name) => assets ? server.MediaAtlasAssetUrl(name, 128)
                : server.RaceAtlasFolderUrl(name, 128);
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
            var token = TestContext.Current.CancellationToken;
            async Task<HttpStatusCode> Get(string path)
            {
                var uri = new Uri(path);
                Assert.Equal("127.0.0.1", uri.Host);
                Assert.Equal(server.Port, uri.Port);
                using var response = await http.GetAsync(uri, token);
                return response.StatusCode;
            }

            // Establish the fixture's cookie and prove a real file reaches the fake decoder.
            Assert.Equal(HttpStatusCode.OK, await Get(server.Url("index.html")));
            Assert.Equal(HttpStatusCode.OK, await Get(Atlas("plain.png")));
            Assert.Equal(1, Volatile.Read(ref decodes));
            Assert.Equal(HttpStatusCode.NotFound, await Get(Atlas(relative)));
            Assert.Equal(1, Volatile.Read(ref decodes));
        }
        finally { root.Delete(recursive: true); }
    }
}
