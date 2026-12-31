using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// How the bought 3D companion ships on this head (owner 2026-12-10, into 1210 for everyone; store terms: no raw file
/// a player can copy out): only her encrypted pack goes into the build, a build without it runs with her absent, and
/// the dressing room's files leave the pack decrypted only over the loopback server, never cached.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class Avatar3dPackShippingTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Version.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    /// <summary>The build output (this test's bin, which takes the head's Content items as publish does) holds no
    /// folder of her raw files, and her pack folder, when a cut put one there, holds only encrypted .bin files.</summary>
    [Fact]
    public void TheBuildCarriesNoRawFileOfHers()
    {
        var resources = Path.Combine(AppContext.BaseDirectory, "Resources");
        Assert.False(Directory.Exists(Path.Combine(resources, Avatar3dShipped.EmotesFolder)));
        Assert.False(Directory.Exists(Path.Combine(resources, Avatar3dShipped.TubeFolder)));
        Assert.False(Directory.Exists(Path.Combine(resources, "web", "dressing", "build")));
        var pack = Path.Combine(resources, Avatar3dPack.FolderName);
        if (Directory.Exists(pack))
        {
            Assert.Empty(Directory.GetDirectories(pack));
            Assert.All(Directory.GetFiles(pack), f => Assert.Matches("^([0-9a-f]{20}|pack)\\.bin$", Path.GetFileName(f)));
        }
        // Her model by name anywhere, and no model, texture or clip under the dressing room page (other games' own
        // models, the Back Room's among them, are theirs).
        Assert.Empty(Directory.EnumerateFiles(AppContext.BaseDirectory, "avatar.glb", SearchOption.AllDirectories));
        var dressing = Path.Combine(resources, "web", "dressing");
        if (Directory.Exists(dressing))
            Assert.Empty(Directory.EnumerateFiles(dressing, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".glb" or ".ktx2" or ".webp" or ".jpg" or ".jpeg"));
    }

    /// <summary>The head's project names her only through the encrypted pack folder, and git ignores her folders.</summary>
    [Fact]
    public void TheProjectShipsOnlyHerPackAndGitIgnoresHerFiles()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "CCP.Avalonia.csproj"));
        var includes = Regex.Matches(csproj, "Include=\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.DoesNotContain(includes, i => i.Contains("avatar3d_emotes", StringComparison.OrdinalIgnoreCase)
                                            || i.Contains("avatar3d_tube", StringComparison.OrdinalIgnoreCase)
                                            || i.Contains("ccp-avatar", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(@"..\Assets\avatar3d_pack\*.bin", Assert.Single(includes, i => i.Contains("avatar3d", StringComparison.OrdinalIgnoreCase)));
        var ignore = File.ReadAllText(Path.Combine(RepoRoot(), ".gitignore"));
        foreach (var line in new[] { "/Assets/avatar3d_emotes/", "/Assets/avatar3d_tube/", "/Assets/avatar3d_pack/" })
            Assert.Contains(line, ignore);
    }

    /// <summary>No pack (CI, a fresh clone): every lookup of hers answers missing, no door, and the V2 slot is empty.</summary>
    [Fact]
    public void ABuildWithoutHerPackRunsWithHerAbsent()
    {
        Assert.Null(Avatar3dShipped.Pack);
        Assert.False(ShippedAsset.Exists("avatar3d_emotes/emotes.json"));
        Assert.Null(ShippedAsset.ResolveUri("avatar3d_tube/tube3d.json"));
        Assert.Null(ShippedAsset.TryOpen("avatar3d_emotes/idle.webp"));
        Assert.False(Avatar3dShipped.HasRoom);
        Assert.Throws<FileNotFoundException>(() => Avatar3dShipped.OpenMedia(new Uri("ccp-avatar3d:///emotes/idle.webp")));
        Assert.Null(AvatarTubeWindow.PlayableV2Folder("avatar3d_emotes"));
        Assert.Equal("avatar0_emotes", AvatarTubeWindow.PlayableV2Folder("avatar0_emotes"));   // a loose set is unchanged
        Assert.False(RainV2Gate.RainDoorsOn);
    }

    [Fact]
    public void HerPackAnswersHerTwoFoldersAndNothingElse()
    {
        var src = Directory.CreateTempSubdirectory("avatar3d-src-").FullName;
        try
        {
            var emotes = Directory.CreateDirectory(Path.Combine(src, "emotes")).FullName;
            File.WriteAllText(Path.Combine(emotes, "emotes.json"), "{\"fadeMs\":0}");
            var tube = Directory.CreateDirectory(Path.Combine(src, "tube")).FullName;
            File.WriteAllText(Path.Combine(tube, "tube3d.json"), "{\"layers\":1}");
            using var pack = Avatar3dTestPack.Build(emotes, tube);
            Assert.True(ShippedAsset.Exists("avatar3d_emotes/emotes.json"));
            Assert.Equal(new Uri("ccp-avatar3d:///tube/tube3d.json"), ShippedAsset.ResolveUri("avatar3d_tube/tube3d.json"));
            using (var reader = new StreamReader(ShippedAsset.TryOpen("avatar3d_emotes/emotes.json")!))
                Assert.Equal("{\"fadeMs\":0}", reader.ReadToEnd());
            using (var reader = new StreamReader(Avatar3dShipped.OpenMedia(ShippedAsset.ResolveUri("avatar3d_tube/tube3d.json")!)))
                Assert.Equal("{\"layers\":1}", reader.ReadToEnd());
            Assert.False(ShippedAsset.Exists("avatar3d_emotes/tube3d.json"));
            Assert.Equal("avatar3d_emotes", AvatarTubeWindow.PlayableV2Folder("avatar3d_emotes"));
        }
        finally { Directory.Delete(src, true); }
    }

    /// <summary>The dressing room reads her room from the pack through the loopback server: decrypted as it streams,
    /// ranges answered, sent no-store; only what DressingRoom.Serves lists; a private folder override still wins.</summary>
    [Fact]
    public async Task TheServerStreamsTheRoomFromThePackNoStore()
    {
        var src = Directory.CreateTempSubdirectory("avatar3d-room-").FullName;
        var outDir = Path.Combine(src, "pack");
        var web = Directory.CreateDirectory(Path.Combine(src, "web")).FullName;
        try
        {
            var room = Directory.CreateDirectory(Path.Combine(src, "room")).FullName;
            var model = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 20000).Select(i => (char)('a' + i % 26))));
            File.WriteAllBytes(Path.Combine(room, "avatar.glb"), model);
            File.WriteAllText(Path.Combine(room, "manifest.json"), "{\"rev\":1}");
            Avatar3dPack.Build(outDir, null, null, room);
            var pack = Avatar3dPack.Open(outDir)!;
            string? privateFolder = null;
            using var server = new WebAssetServer(web) { Avatar3dRoot = () => privateFolder, Avatar3dPackSource = () => pack };
            using var http = new HttpClient(new HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer() });

            var whole = await http.GetAsync(server.Url("dressing/build/avatar.glb"));
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal("model/gltf-binary", whole.Content.Headers.ContentType!.MediaType);
            Assert.True(whole.Headers.CacheControl!.NoStore);
            Assert.Equal(model, await whole.Content.ReadAsByteArrayAsync());

            var req = new HttpRequestMessage(HttpMethod.Get, server.Url("dressing/build/avatar.glb"));
            req.Headers.TryAddWithoutValidation("Range", "bytes=10000-10009");
            var slice = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.PartialContent, slice.StatusCode);
            Assert.Equal(model.Skip(10000).Take(10).ToArray(), await slice.Content.ReadAsByteArrayAsync());

            Assert.Equal("{\"rev\":1}", await http.GetStringAsync(server.Url("dressing/build/manifest.json")));
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.Url("dressing/build/hair/missing.glb"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(server.Url("dressing/build/pack.bin"))).StatusCode);

            // A private build's folder override wins over the pack.
            var plain = Directory.CreateDirectory(Path.Combine(src, "plain")).FullName;
            File.WriteAllText(Path.Combine(plain, "manifest.json"), "{\"rev\":2}");
            File.WriteAllText(Path.Combine(plain, "avatar.glb"), "x");
            privateFolder = plain;
            Assert.Equal("{\"rev\":2}", await http.GetStringAsync(server.Url("dressing/build/manifest.json")));
        }
        finally { try { Directory.Delete(src, true); } catch (IOException) { } }
    }
}
