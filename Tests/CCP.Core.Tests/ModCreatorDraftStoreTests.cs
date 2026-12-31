using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

public sealed class ModCreatorDraftStoreTests
{
    [Fact]
    public void RoundTripsCopiesAndPrunesDraftFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var temp = Path.Combine(root, "volatile");
            Directory.CreateDirectory(temp);
            var source = Path.Combine(temp, "image.png");
            File.WriteAllText(source, "image");
            var store = new ModCreatorDraftStore(Path.Combine(root, "store"), temp);
            var now = DateTime.UtcNow;
            var draft = new ModCreatorDraft { SavedAtUtc = now, Manifest = new ModManifest { Name = "test" } };
            draft.Images["logo"] = source;
            store.Save(draft);
            var loaded = store.Offer();
            Assert.NotNull(loaded);
            Assert.Equal("test", loaded!.Manifest!.Name);
            Assert.NotEqual(source, loaded.Images["logo"]);
            Assert.Equal("image", File.ReadAllText(loaded.Images["logo"]));
            store.PruneIfNoDraft();
            Assert.True(File.Exists(loaded.Images["logo"]));
            store.MarkExported(now.AddSeconds(1));
            Assert.Null(store.Offer());
            store.PruneIfNoDraft();
            Assert.False(File.Exists(loaded.Images["logo"]));
            store.Save(new ModCreatorDraft { SavedAtUtc = now, Manifest = new ModManifest() });
            Assert.Null(store.Offer());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
