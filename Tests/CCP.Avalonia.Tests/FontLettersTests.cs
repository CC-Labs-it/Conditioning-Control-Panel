using System;
using System.Threading.Tasks;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF FontPickerHelper.HasLetters (09198da63a): a letterless face is left out of the pickers.</summary>
public sealed class FontLettersTests
{
    private static SKTypeface Load(string uri)
    {
        using var stream = AssetLoader.Open(new Uri(uri));
        return SKTypeface.FromStream(stream);
    }

    [Fact]
    public Task EmojiFaceHasNoLettersAndFredokaHas() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var emoji = Load("avares://CCP.Avalonia/Resources/fonts/NotoEmoji-wght.ttf");
        using var fredoka = Load("avares://CCP.Avalonia/Resources/fonts/fredoka/Fredoka-Bold.ttf");
        Assert.False(FontLetters.HasLetters(emoji));
        Assert.True(FontLetters.HasLetters(fredoka));
        return Task.CompletedTask;
    });

    [Fact]
    public void SymbolCmapIsFoundOnlyForPlatform3Encoding0()
    {
        // cmap header (version 0, 2 tables) then records {platform, encoding, offset}.
        byte[] symbol = { 0, 0, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0 };
        byte[] unicode = { 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 0, 0, 3, 0, 1, 0, 0, 0, 0 };
        Assert.True(FontLetters.IsSymbolCmap(symbol));
        Assert.False(FontLetters.IsSymbolCmap(unicode));
        Assert.False(FontLetters.IsSymbolCmap(new byte[2]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Fredoka (bundled)")]
    [InlineData("No Such Family 09198da63a")]
    public void UnknownOrBundledNamesKeepTheirFace(string? name) => Assert.True(FontLetters.HasLetters(name));

    [Fact]
    public void ProbingAFamilyLeavesItsSharedFaceAlive()
    {
        var held = SKTypeface.FromFamilyName(SKTypeface.Default.FamilyName);
        FontLetters.HasLetters(held.FamilyName);
        Assert.NotEqual(IntPtr.Zero, held.Handle);
        Assert.True(held.ContainsGlyph('A'));
    }
}
