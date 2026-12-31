using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class ProfilePlateTests
{
    // A tester's level 199 covered the gold "1" of the Year One frame (2026-12-28).
    [Theory]
    [InlineData(null, false)]
    [InlineData("lock_vault", false)]
    [InlineData("drone_control", true)]
    public Task TheLevelLeavesTheYearOneMedalFree(string? banner, bool tall) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var look = new ProfileCosmetics { AvatarId = "avatar_circe_1", BannerId = banner, FrameId = ConditioningControlPanel.FrameCore.ProfileFrames.YearOne };
        var plate = new ProfilePlate();
        plate.Compose(look, "Velvet", "199", null, false, true, export: tall ? new PixelSize(1080, 1920) : null);
        var window = new Window { Width = tall ? 540 : 1200, Height = tall ? 960 : 400, Content = plate };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var level = plate.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "199").FindAncestorOfType<Border>()!;
            var portrait = plate.Portrait!;
            var surface = (Visual)portrait.GetVisualParent()!;
            Rect On(Visual v) => new Rect(v.Bounds.Size).TransformToAABB(v.TransformToVisual(surface)!.Value);
            var face = On(portrait);
            var frame = 238 / ShopCosmeticsRegistry.FrameWindowRatio;
            // The medal as ProfileFrames.YearOneFrame draws it: on the ring at 45 degrees down to the right.
            var centre = face.Center + new Vector(1, 1) * (0.5 * Math.Sqrt(0.5) * frame);
            var stamp = On(level);
            var medal = new Rect(centre.X - 0.1 * frame, centre.Y - 0.1 * frame, 0.2 * frame, 0.2 * frame);
            Assert.False(stamp.Intersects(medal), $"level {stamp} over medal {medal}");
            Assert.True(stamp.Bottom <= surface.Bounds.Height, $"level {stamp} cut by {surface.Bounds}");
            if (Environment.GetEnvironmentVariable("CCP_PLATE_PROOF_DIR") is { } dir)
            {
                Directory.CreateDirectory(dir);
                HeadlessRendering.RenderLiveTree(window);
                using var shot = window.CaptureRenderedFrame();
                shot!.Save(Path.Combine(dir, $"yearone-{banner ?? "blank"}-{(tall ? "tall" : "wide")}.png"));
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LocalExportUsesOnlyOptedInDetailsAndEveryFormatRenders() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var directory = Environment.GetEnvironmentVariable("CCP_PLATE_PROOF_DIR");
        if (directory != null) Directory.CreateDirectory(directory);
        var settings = new SettingsService(Path.Combine(Path.GetTempPath(), $"profile-plate-{Guid.NewGuid():N}.json"));
        var original = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => settings;
        settings.Current.OfflineMode = true;
        settings.Current.UserDisplayName = "CherryPop";
        settings.Current.PlayerLevel = 42;
        var pins = new[] { "pillow_talk", "corner_hit", "modder", "top_of_the_class" };
        var arcade = new ProfileCosmetics { AvatarId = "avatar_bambi_3", BannerId = "bambi_arcade", TitleId = pins[0],
            PinnedAchievements = pins.ToList(), Charms = new() { "bambi_plush_bunny" } };
        var vault = new ProfileCosmetics { AvatarId = "avatar_circe_1", BannerId = "lock_vault", TitleId = "throw_away_the_key",
            PinnedAchievements = pins.Take(3).ToList() };
        var control = new ProfileCosmetics { AvatarId = "avatar_drone_3", BannerId = "drone_control", TitleId = "modder",
            PinnedAchievements = pins.Take(3).ToList() };
        async Task Proof(Window window, string name)
        {
            if (directory == null) return;
            for (var i = 0; i < 10; ++i)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(32);
            }
            HeadlessRendering.RenderLiveTree(window);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(directory, name + ".png"));
        }
        try
        {
            foreach (var scene in new[] { "arcade", "control", "vault" })
            {
                Assert.NotNull(ProfilePlate.StudioImage(scene));
                Assert.NotNull(ProfilePlate.StudioImage(scene + "-ring"));
            }
            var share = new ProfileCardExport(vault, "Velvet", "42", 100);
            try
            {
                share.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(share.Output);
                var choices = share.GetVisualDescendants().OfType<CheckBox>().ToList();
                Assert.Equal(3, choices.Count);
                Assert.All(choices, c => Assert.False(c.IsChecked));
                if (directory != null) share.Output.Save(Path.Combine(directory, "anonymous.png"));
                foreach (var choice in choices) choice.IsChecked = true;
                var picker = share.GetVisualDescendants().OfType<ComboBox>().Single();
                var formats = new[] { (1200, 630), (1080, 1080), (1080, 1350), (1080, 1920) };
                await Proof(share, "share");
                for (int i = 0; i < formats.Length; i++)
                {
                    picker.SelectedIndex = i;
                    Assert.NotNull(share.Output);
                    Assert.Equal(new PixelSize(formats[i].Item1, formats[i].Item2), share.Output.PixelSize);
                    using var png = new MemoryStream();
                    share.Output.Save(png);
                    Assert.True(png.Length > 30000);
                    if (directory != null) File.WriteAllBytes(Path.Combine(directory, $"vault-{i}.png"), png.ToArray());
                }
            }
            finally { share.Close(); }
            if (directory == null) return;
            File.WriteAllText(Path.Combine(directory, "pid.txt"), Environment.ProcessId.ToString());
            var editor = new ProfileCustomizeDialog(control, Achievement.All.Values.Select(a => (a.Id, a.TitleName)),
                displayName: "Unit_042", level: "42");
            try
            {
                editor.Show();
                await Proof(editor, "editor");
                var tabs = editor.FindControl<Control>("SectionTabs")!;
                var title = editor.FindControl<TextBlock>("SectionTitle")!;
                Assert.True(tabs.TranslatePoint(new Point(0, tabs.Bounds.Height), title)!.Value.Y <= 0);
                editor.SetPreview("share");
                await Proof(editor, "studio-share");
                editor.SetPreview("profile");
                editor.SelectSection("banner");
                await Proof(editor, "studio-scenes");
                editor.SelectSection("wardrobe");
                await Proof(editor, "studio-wardrobe");
            }
            finally { editor.Close(); }
            var shelf = ProfileStudioDraft.FileFor(directory, "test-fixture");
            ProfileStudioRecovery.Store(shelf, vault);
            var recovered = new ProfileCustomizeDialog(control, null, displayName: "Unit_042", level: "42", shelfFile: shelf);
            try
            {
                recovered.Show();
                await Proof(recovered, "recovery");
            }
            finally
            {
                recovered.Close();
                ProfileStudioRecovery.Remove(shelf, ProfileStudioRecovery.Read(shelf)!.Version);
            }
            var main = new MainShellWindow { Width = 1366, Height = 768 };
            try
            {
                main.Show();
                main.ShowTab("discord");
                main.ProfilePage!.DisplayOwnProfile();
                main.ApplyViewedProfileWardrobe(arcade);
                await Proof(main, "home");
                main.ApplyViewedProfileWardrobe(null);
                await Proof(main, "neutral");
                main.SetProfileViewingSelf(false);
                Assert.False(main.ProfilePage.FindControl<Button>("BtnProfileShare")!.IsVisible);
                main.ApplyViewedProfileWardrobe(control);
                await Proof(main, "view-other");
                var plate = main.ProfilePage.FindControl<ProfilePlate>("MemberPlate")!;
                Assert.Contains(plate.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == CoreMods.MakeModAware(Achievement.All["modder"].TitleName));
                Assert.DoesNotContain(plate.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == CoreMods.MakeModAware(Achievement.All["pillow_talk"].TitleName));
            }
            finally { main.Close(); }
        }
        finally { Dispatcher.UIThread.RunJobs(); CoreSettings.ServiceProvider = original; }
    });
}
