using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 hard-codes each game host's WindowTitle in English, so the title bar and taskbar name never
/// follow the language; the launcher tiles do (their TitleKey stays translated).</summary>
public sealed class GameWindowTitleTests
{
    [Theory]
    [InlineData("raceclassic", "Racing Thoughts")]         // CaucusHostService.cs:204
    [InlineData("glassroad", "Racing Thoughts")]           // GlassroadHostService.cs:31
    [InlineData("race", "Racing Thoughts")]
    [InlineData("breakout", "Breakout")]                   // BackRoomHostService.cs:374
    [InlineData("breakoutdemo", "Breakout")]
    [InlineData("dtrh", "Down the Rabbit Hole")]           // DtrhHostService.cs:211
    [InlineData("fyp", "For You")]                         // FypHostService.cs:103
    [InlineData("justdrop", "Just Drop")]                  // JustDropHostService.cs:128
    [InlineData("piecebypiece", "Piece by Piece")]         // PieceByPieceHostService.cs:80
    [InlineData("loom", "The Loom")]                       // LoomHostService.cs:62
    [InlineData("tc", "Terms & Conditioning")]             // TcHostService.cs:28
    [InlineData("goon", "Goon Game")]                      // GoonHostService.cs:60
    [InlineData("backroom", "The Back Room")]              // BackRoomHostService.cs:25
    [InlineData("prizecounter", "Prize Counter")]          // PrizeCounterHostService.cs:27
    public void EveryGameWindowCarriesWpfsUntranslatedTitle(string id, string expected) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        GameWindow? window = null;
        try
        {
            loc.SetLanguage("de");
            var spec = GameWindow.Games[id];
            window = new GameWindow(spec);
            Assert.Equal(expected, window.Title);
            Assert.Equal(expected, GameWindow.WindowTitleFor(spec));
        }
        finally
        {
            window?.Close();
            loc.SetLanguage(previous);
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Fact]
    public void ArcademyAndTheTileNamesKeepTheirWpfShape() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("de");
            Assert.Equal("The Arcademy", GameWindow.WindowTitleFor(GameWindow.ArcademySpec));   // ArcademyHostService.cs:45
            // The launcher tile keeps its translated name: only the window title is WPF's literal.
            Assert.Equal(Loc.Get("launcher_game_raceclassic_title"), Loc.Get(GameWindow.Games["raceclassic"].TitleKey));
            // Every game this head registers has a WPF title (none falls back to a tile name).
            foreach (var spec in GameWindow.Games.Values) Assert.True(GameWindow.WpfWindowTitles.ContainsKey(spec.Id), spec.Id);
        }
        finally { loc.SetLanguage(previous); }
    });
}
