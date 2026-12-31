using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane s10 item 5, WPF Dialogs/CataloguePickerDialog.xaml.cs:194-225 BuildThumbnail: a row shows the server's
/// thumbnail_url when it is an absolute http(s) URL, and the placeholder for anything else or when the picture fails.</summary>
public sealed class CataloguePickerThumbnailTests
{
    private static CatalogueEntry Entry(string id, string? thumb) =>
        new(id, "Title " + id, "", "velvet", null, new List<string>(), null, 1, "https://hypnotube.example/v/1", thumb, "https://app.cclabs.app/files/" + id + ".ccp");

    [Fact]
    public Task RowsShowTheServersHttpThumbnailAndThePlaceholderOtherwise() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var png = Path.Combine(Path.GetTempPath(), "ccp-cat-thumb-" + Guid.NewGuid().ToString("N") + ".png");
        using (var rt = new RenderTargetBitmap(new PixelSize(16, 10))) rt.Save(png);
        var bytes = File.ReadAllBytes(png);
        var old = CataloguePickerDialog.FetchThumbnail;
        var asked = new List<string>();
        try
        {
            CataloguePickerDialog.FetchThumbnail = (uri, _) =>
            {
                lock (asked) asked.Add(uri.AbsoluteUri);
                return uri.AbsolutePath switch
                {
                    "/ok.png" => Task.FromResult<byte[]?>(bytes),
                    "/junk.png" => Task.FromResult<byte[]?>(new byte[] { 1, 2, 3 }),
                    "/refused.png" => Task.FromResult<byte[]?>(null),
                    _ => throw new System.Net.Http.HttpRequestException("down"),
                };
            };
            var dialog = new CataloguePickerDialog(new List<CatalogueEntry>
            {
                Entry("a", "https://cdn.example.com/ok.png"),
                Entry("b", "http://cdn.example.com/ok.png"),
                Entry("c", "thumbnails/abc.jpg"),            // a storage path: placeholder, no fetch
                Entry("d", null),
                Entry("e", "file:///C:/secret.png"),         // not http(s): placeholder, no fetch
                Entry("f", "https://cdn.example.com/junk.png"),
                Entry("g", "https://cdn.example.com/refused.png"),
                Entry("h", "https://cdn.example.com/down.png"),
            }, "ht-1");
            await Task.WhenAll(dialog.ThumbnailLoads);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { "https://cdn.example.com/ok.png", "http://cdn.example.com/ok.png", "https://cdn.example.com/junk.png",
                "https://cdn.example.com/refused.png", "https://cdn.example.com/down.png" }.OrderBy(x => x), asked.OrderBy(x => x));
            var rows = ((IEnumerable<Control>)dialog.FindControl<ItemsControl>("EntriesList")!.ItemsSource!).ToArray();
            Border Tile(int i) => (Border)((Grid)((Border)rows[i]).Child!).Children[0];
            for (int i = 0; i < rows.Length; i++)
            {
                var child = Tile(i).Child;
                if (i < 2)
                {
                    var img = Assert.IsType<Image>(child);
                    Assert.NotNull(img.Source);
                    Assert.Equal(global::Avalonia.Media.Stretch.UniformToFill, img.Stretch);
                }
                else Assert.IsType<IconGlyph>(child);
            }
            dialog.Close();
        }
        finally
        {
            CataloguePickerDialog.FetchThumbnail = old;
            try { File.Delete(png); } catch { }
        }
    });
}
