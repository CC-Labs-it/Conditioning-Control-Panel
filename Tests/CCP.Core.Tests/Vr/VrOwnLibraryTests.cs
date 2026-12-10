using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using CCP.Core.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr
{
    public class VrOwnLibraryTests
    {
        private static readonly byte[] Key = new byte[32];

        private static JsonElement Manifest(VrOwnLibrary lib) => JsonDocument.Parse(lib.ManifestJson).RootElement;

        [Fact]
        public void The_manifest_carries_opaque_addresses_and_never_a_path_or_a_file_name()
        {
            var files = new[]
            {
                new VrOwnFile(@"C:\Users\Someone\assets\images\private name one.jpg", VrOwnKind.Image),
                new VrOwnFile(@"C:\Users\Someone\assets\images\loop.GIF", VrOwnKind.Image),
                new VrOwnFile(@"C:\Users\Someone\assets\videos\clip two.mp4", VrOwnKind.Video),
                new VrOwnFile(@"C:\Users\Someone\assets\videos\old.wmv", VrOwnKind.Video),
                new VrOwnFile(@"C:\Users\Someone\assets\images\wrong kind.mp4", VrOwnKind.Image),
            };
            var lib = VrOwnLibrary.Build(files, new VrMediaSettings("mixed", true, false), Key, _ => 1000);
            var text = Encoding.UTF8.GetString(lib.ManifestJson);
            Assert.DoesNotContain("Someone", text);
            Assert.DoesNotContain("private", text);
            Assert.DoesNotContain("clip", text);
            Assert.DoesNotContain("loop", text);
            Assert.DoesNotContain("\\\\", text);

            var m = Manifest(lib);
            var images = m.GetProperty("images").EnumerateArray().ToList();
            var videos = m.GetProperty("videos").EnumerateArray().ToList();
            Assert.Equal(2, images.Count);
            Assert.Single(videos);
            Assert.Equal(2, m.GetProperty("skipped").GetInt32());
            Assert.False(m.GetProperty("truncated").GetBoolean());
            foreach (var e in images.Concat(videos))
            {
                var url = e.GetProperty("url").GetString()!;
                Assert.Matches("^/__media/own/[A-Za-z0-9_-]{22}\\.(jpg|gif|mp4)$", url);
                Assert.Equal(url.Substring("/__media/own/".Length), e.GetProperty("name").GetString());
                Assert.NotNull(VrBridgeRules.OwnIdOfPath(url));
            }
            Assert.Contains(images, e => e.GetProperty("url").GetString()!.EndsWith(".gif"));
            Assert.Equal(3, lib.Files.Count);
        }

        [Fact]
        public void The_web_block_says_the_apps_source_consent_and_offline_and_holds_the_own_library()
        {
            var files = new[] { new VrOwnFile("/home/x/a.png", VrOwnKind.Image), new VrOwnFile("/home/x/b.webm", VrOwnKind.Video) };
            var web = Manifest(VrOwnLibrary.Build(files, new VrMediaSettings("online", true, true), Key, _ => 10)).GetProperty("web");
            Assert.Equal("online", web.GetProperty("source").GetString());
            Assert.True(web.GetProperty("consent").GetBoolean());
            Assert.True(web.GetProperty("offline").GetBoolean());
            Assert.Equal(2, web.GetProperty("local").GetInt32());
            Assert.Equal(0, web.GetProperty("scrolller").GetInt32());
            Assert.False(web.GetProperty("scrolllerState").GetProperty("wanted").GetBoolean());
            Assert.Single(web.GetProperty("own").GetProperty("images").EnumerateArray());
            Assert.Single(web.GetProperty("own").GetProperty("videos").EnumerateArray());

            var odd = Manifest(VrOwnLibrary.Build(null, new VrMediaSettings("everything", false, false), Key)).GetProperty("web");
            Assert.Equal("local", odd.GetProperty("source").GetString());
            Assert.False(odd.GetProperty("consent").GetBoolean());
            Assert.Equal(0, odd.GetProperty("local").GetInt32());
        }

        [Fact]
        public void Empty_missing_and_oversized_files_are_left_out()
        {
            var sizes = new Dictionary<string, long>
            {
                ["/a/empty.jpg"] = 0,
                ["/a/gone.jpg"] = -1,
                ["/a/huge.jpg"] = VrBridgeRules.MaxImageBytes + 1,
                ["/a/fine.jpg"] = VrBridgeRules.MaxImageBytes,
                ["/a/huge.mp4"] = VrBridgeRules.MaxVideoBytes + 1,
                ["/a/fine.mp4"] = VrBridgeRules.MaxVideoBytes,
            };
            var files = sizes.Keys.Select(p => new VrOwnFile(p, p.EndsWith(".mp4") ? VrOwnKind.Video : VrOwnKind.Image)).ToList();
            var lib = VrOwnLibrary.Build(files, null, Key, p => sizes[p]);
            Assert.Equal(2, lib.Files.Count);
            Assert.All(lib.Files.Values, e => Assert.Contains("fine", e.FullPath));
            Assert.Equal(4, Manifest(lib).GetProperty("skipped").GetInt32());
        }

        [Fact]
        public void A_huge_library_is_sampled_to_the_cap_keeping_the_ratio()
        {
            var files = Enumerable.Range(0, 6000).Select(i => new VrOwnFile($"/p/{i}.jpg", VrOwnKind.Image))
                .Concat(Enumerable.Range(0, 2000).Select(i => new VrOwnFile($"/v/{i}.mp4", VrOwnKind.Video))).ToList();
            var lib = VrOwnLibrary.Build(files, null, Key, _ => 5);
            var m = Manifest(lib);
            Assert.True(m.GetProperty("truncated").GetBoolean());
            Assert.Equal(VrBridgeRules.MaxEntries, lib.Files.Count);
            Assert.Equal(3750, m.GetProperty("images").GetArrayLength());
            Assert.Equal(1250, m.GetProperty("videos").GetArrayLength());
        }
    }
}
