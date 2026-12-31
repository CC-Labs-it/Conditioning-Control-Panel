using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The dressing room's hanger on the tube (owner 2026-12-08, step one): no door, and nothing loads, while the 3D
/// switch is off, the pill is on Classic or her files are absent.</summary>
public class AvatarTubeDressingDoorTests
{
    private static Task WithTube(Func<AvatarTubeWindow, SettingsService, Func<int>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var root = Path.Combine(Path.GetTempPath(), "dress-door-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        int presses = 0;
        var tube = new AvatarTubeWindow(null) { RainPackRoot = root, RainGateOn = () => true, V2FolderFor = _ => "avatar3d_emotes",
                                                DressingFilesInstalled = () => true, DressingRoomToggle = () => { presses++; return true; },
                                                DressingDoorChanged = _ => { } };   // the room's warm-up stays out of these tests
        try
        {
            CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-bambisleep";
            service.Current.AvatarGeneration = "v2";
            tube.Show();
            await body(tube, service, () => presses);
        }
        finally
        {
            tube.Close();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    private static PointerPressedEventArgs LeftPress(Control t) => new(t, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), t, new Point(5, 5), 0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);

    private static Border Hanger(AvatarTubeWindow tube) => Assert.IsType<Border>(tube.FindControl<Border>("BtnDressingRoom"));

    [Fact]
    public Task TheDoorShowsWithEverythingOnAndAPressOpensTheRoom() => WithTube(async (tube, _, presses) =>
    {
        await tube.RefreshRainPlayback();
        Assert.True(tube.DressingDoorShown);
        var press = LeftPress(Hanger(tube)); Hanger(tube).RaiseEvent(press);
        Assert.True(press.Handled); Assert.Equal(1, presses());
    });

    [Fact]
    public Task NoDoorWhileTheSwitchIsOff() => WithTube(async (tube, _, presses) =>
    {
        tube.RainGateOn = () => false;
        await tube.RefreshRainPlayback();
        Assert.False(tube.DressingDoorShown);
        Hanger(tube).RaiseEvent(LeftPress(Hanger(tube)));
        Assert.Equal(0, presses());
    });

    [Fact]
    public Task NoDoorWhileThePillIsOnClassic() => WithTube(async (tube, service, presses) =>
    {
        service.Current.AvatarGeneration = "v1";
        await tube.RefreshRainPlayback();
        Assert.False(tube.DressingDoorShown);
        Hanger(tube).RaiseEvent(LeftPress(Hanger(tube)));
        Assert.Equal(0, presses());
    });

    [Fact]
    public Task NoDoorWithoutHerFiles() => WithTube(async (tube, _, presses) =>
    {
        tube.DressingFilesInstalled = () => false;
        await tube.RefreshRainPlayback();
        Assert.False(tube.DressingDoorShown);
        Hanger(tube).RaiseEvent(LeftPress(Hanger(tube)));
        Assert.Equal(0, presses());
    });

    [Fact]
    public Task NoDoorWhenTheV2SlotIsRains() => WithTube(async (tube, _, _) =>
    {
        tube.V2FolderFor = _ => "rain_emotes";
        await tube.RefreshRainPlayback();
        Assert.False(tube.DressingDoorShown);
    });

    [Fact]
    public Task TheDoorGoesWhenThePillGoesBackToClassic() => WithTube(async (tube, service, _) =>
    {
        var told = new List<bool>();
        tube.DressingDoorChanged = told.Add;
        await tube.RefreshRainPlayback();
        Assert.True(tube.DressingDoorShown);
        service.Current.AvatarGeneration = "v1";
        await tube.RefreshRainPlayback();
        Assert.False(tube.DressingDoorShown);
        // the host hears each change once (it warms the room while the hanger shows and lets it go after)
        Assert.NotEmpty(told);
        Assert.False(told[^1]);
        Assert.Equal(told.Count, told.Distinct().Count());
    });

    /// <summary>Preview bug 48: the hanger was hard to find for anyone not told. The first time it shows she says where
    /// it is, once per install, and never again after the door comes back.</summary>
    [Fact]
    public Task TheFirstHangerSheSaysWhereHerRoomIsOnce() => WithTube(async (tube, service, _) =>
    {
        var said = new List<string>();
        tube.DressingHintSink = said.Add;
        Assert.False(service.Current.Avatar3dDoorHintSeen);
        await tube.RefreshRainPlayback();
        Assert.True(tube.DressingDoorShown);
        Assert.Equal(new[] { ConditioningControlPanel.Localization.Loc.Get("tube_dressing_room_hint") }, said);
        Assert.NotEqual("tube_dressing_room_hint", said[0]);   // the key resolves to text
        Assert.True(service.Current.Avatar3dDoorHintSeen);

        service.Current.AvatarGeneration = "v1";
        await tube.RefreshRainPlayback();
        service.Current.AvatarGeneration = "v2";
        await tube.RefreshRainPlayback();
        Assert.True(tube.DressingDoorShown);
        Assert.Single(said);
    });

    /// <summary>Preview bug 48: the room is in her right-click menu too, shown exactly while the hanger shows, and the
    /// item does what the hanger does.</summary>
    [Fact]
    public Task TheRightClickMenuOpensTheRoomWhileTheHangerShows() => WithTube(async (tube, service, presses) =>
    {
        tube.DressingHintSink = _ => { };
        var item = Assert.IsType<MenuItem>(tube.FindControl<MenuItem>("MenuItemDressingRoom"));
        await tube.RefreshRainPlayback();
        tube.UpdateQuickMenuState();
        Assert.True(item.IsVisible);
        item.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(1, presses());

        service.Current.AvatarGeneration = "v1";
        await tube.RefreshRainPlayback();
        tube.UpdateQuickMenuState();
        Assert.False(item.IsVisible);
        item.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(1, presses());
    });
}
