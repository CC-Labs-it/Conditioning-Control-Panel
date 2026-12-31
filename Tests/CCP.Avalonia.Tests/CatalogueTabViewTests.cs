using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.UI;
using Newtonsoft.Json.Linq;
using Xunit;
using AppA = ConditioningControlPanel.Avalonia.App;
using Face = ConditioningControlPanel.Avalonia.Views.Tabs.CatalogueTabView.Face;
using Look = ConditioningControlPanel.Avalonia.Views.Tabs.CatalogueCard.Look;

namespace CCP.Avalonia.Tests;

/// <summary>Library &gt; Catalogue (owner 2026-12-24): every door, every answer the website can give, adding each kind, what
/// is remembered and what a Lockdown refuses. Over a fake website; nothing leaves the process.</summary>
public sealed class CatalogueTabViewTests
{
    private const string Home = "http://127.0.0.1:8799";

    /// <summary>A small website: pages of <see cref="Total"/> items, one file for every download.</summary>
    private sealed class Web : HttpMessageHandler
    {
        public readonly List<string> Seen = new();
        public int Total = 3, PageSize = 24;
        public HttpStatusCode List = HttpStatusCode.OK, File = HttpStatusCode.OK;
        public bool Down;
        public string Body = "";
        public byte[]? Picture;
        public string? Withdrawn;

        public IEnumerable<string> Asked { get { lock (Seen) return Seen.Where(s => s.Contains("/browse")).ToArray(); } }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!;
            lock (Seen) Seen.Add(url.PathAndQuery);
            if (Down) throw new HttpRequestException("no network");
            var path = url.AbsolutePath;
            if (path.EndsWith("/browse", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(List) { Content = new StringContent(List == HttpStatusCode.OK ? Page(url) : "{}") });
            if (path.StartsWith("/pic/", StringComparison.Ordinal))
                return Task.FromResult(Picture == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Picture) });
            return Task.FromResult(new HttpResponseMessage(File) { Content = new StringContent(File == HttpStatusCode.OK ? Body : "gone") });
        }

        private string Page(Uri url)
        {
            var q = System.Web.HttpUtility.ParseQueryString(url.Query);
            string kind = q["kind"]!;
            int page = int.Parse(q["page"]!), total = q["q"] == "nothing" ? 0 : Total;
            var items = new JArray();
            for (int i = (page - 1) * PageSize; i < Math.Min(total, page * PageSize); i++)
                items.Add(new JObject
                {
                    ["id"] = $"{kind}-{i}", ["title"] = $"Item {i}", ["creator_name"] = "Rowan", ["tags"] = new JArray("calm", "slow", "warm", "long"),
                    ["difficulty"] = kind == "sessions" ? "hard" : null, ["duration_minutes"] = kind == "sessions" ? 30 : null, ["count"] = 1234,
                    ["license"] = kind == "enhancements" ? "CC BY 4.0" : null, ["mod_version"] = kind == "mods" ? "1.2" : null,
                    ["thumb_url"] = Picture != null && i == 0 ? Home + "/pic/0" : null,
                    ["download_url"] = $"{Home}/api/catalogue/{kind}/{i}/download", ["external"] = kind == "mods",
                });
            return new JObject
            {
                ["kind"] = kind, ["page"] = page, ["page_size"] = PageSize, ["matched"] = total, ["total"] = Total,
                ["top_tags"] = new JArray(new JObject { ["tag"] = "calm", ["count"] = 3 }, new JObject { ["tag"] = "slow", ["count"] = 2 }), ["items"] = items,
            }.ToString();
        }
    }

    private static Task Run(Func<MainShellWindow, Web, Task> body, Web? web = null, CatalogueBrowse? browse = null) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown, s.AssetsNudgeShown, s.MotionLevel) = (true, true, 1, true, MotionLevel.Off);
        web ??= new Web();
        var (oldBrowse, oldLookup, oldClient, oldShell, oldLock) = (AppA.CatalogueBrowse, AppA.CatalogueLookup, AppA.Catalogue, ExternalOpener.Shell, LockdownService.Current);
        var added = Path.Combine(CorePaths.UserData, CatalogueAdded.FileName);
        File.Delete(added);
        AppA.CatalogueBrowse = browse ?? new CatalogueBrowse("test", web, Home);
        AppA.CatalogueLookup = new CatalogueLookup(() => DeeperLocalLibrary.DefaultFolder, "test", AppA.OnUiThread, web);
        AppA.Catalogue = new CatalogueClient(() => null, () => null, "test", web);
        ExternalOpener.Shell = _ => throw new InvalidOperationException("the browser was not expected");
        var shell = new MainShellWindow { Width = 1400, Height = 900 };
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            await body(shell, web);
        }
        finally
        {
            SettingsPaletteWindow.CloseIfOpen();
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            (AppA.CatalogueBrowse, AppA.CatalogueLookup, AppA.Catalogue, ExternalOpener.Shell, LockdownService.Current) = (oldBrowse, oldLookup, oldClient, oldShell, oldLock);
            LocalizationManager.Instance.SetLanguage("en");
            CoreSettings.ServiceProvider = null;
            File.Delete(added);
        }
    });

    private static CatalogueTabView Page(MainShellWindow shell) => shell.Named<CatalogueTabView>("CatalogueTab")!;

    private static async Task<CatalogueTabView> Open(MainShellWindow shell, CatalogueKind kind)
    {
        shell.OpenCataloguePage(kind);
        var page = Page(shell);
        await page.Asking;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(kind, page.Kind);
        return page;
    }

    private static T Part<T>(CatalogueTabView page, string name) where T : Control => page.FindControl<T>(name)!;
    private static string Text(CatalogueTabView page, string name) => Part<TextBlock>(page, name).Text ?? "";
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }

    private static async Task Press(CatalogueTabView page, CatalogueCard card)
    {
        Click(card.Action);
        await page.Pressing;
        Dispatcher.UIThread.RunJobs();
    }

    private static string PresetFile(string name)
    {
        var preset = Preset.GetDefaultPresets().First();
        (preset.Id, preset.Name) = ("shared-" + Guid.NewGuid().ToString("N"), name);
        return new PresetFileService().SerializePreset(preset);
    }

    private static string SessionFile(string name)
    {
        var path = Path.Combine(CorePaths.UserData, "make.session.json");
        new SessionFileService().ExportSession(new SessionDefinition { Id = "shared-" + Guid.NewGuid().ToString("N"), Name = name, DurationMinutes = 20 }, path);
        try { return File.ReadAllText(path); }
        finally { File.Delete(path); }
    }

    // ---- doors ----------------------------------------------------------------------------------------

    [Fact]
    public Task Every_door_opens_the_page_on_its_own_kind_and_none_the_browser() => Run(async (shell, web) =>
    {
        void Away() { shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs(); Assert.False(Page(shell).IsEffectivelyVisible); }
        void On(CatalogueKind kind)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("catalogue", shell.CurrentTab);
            Assert.True(Page(shell).IsEffectivelyVisible);
            Assert.Equal(kind, Page(shell).Kind);
            Assert.Equal(kind, Kinds(Page(shell)).Single(k => k.Button.IsChecked == true).Kind);
        }

        shell.ShowTab("assets");
        Dispatcher.UIThread.RunJobs();
        var strip = shell.Named<SectionTabStrip>("SectionStrip")!;
        Click(strip.PillFor("catalogue")!);
        On(CatalogueKind.Enhancements);
        Assert.Equal("catalogue", strip.ActivePillKey);
        Assert.Contains(Loc.Get("nav_help_catalogue"), (string)ToolTip.GetTip(strip.PillFor("catalogue")!)!);

        Away();
        shell.ShowTab("presets");
        Dispatcher.UIThread.RunJobs();
        shell.Named<PresetsTabView>("PresetsTab")!.FindControl<Border>("SessionDropZone")!
            .RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        On(CatalogueKind.Presets);

        foreach (var name in new[] { "BtnDeeperPlayCatalogue", "BtnDeeperCatalogue", "BtnDeeperEmptyCatalogue" })
        {
            await Open(shell, CatalogueKind.Mods);
            Away();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();
            Click(shell.Named<DeeperTabView>("DeeperTab")!.FindControl<Button>(name)!);
            On(CatalogueKind.Enhancements);
        }

        Away();
        shell.GetType().GetMethod("BtnManageMods_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(shell, new object?[] { null, new RoutedEventArgs() });
        Dispatcher.UIThread.RunJobs();
        var manager = shell.OwnedWindows.OfType<ModManagerDialog>().Single();
        Click(manager.FindControl<Button>("BtnBrowseCatalogue")!);
        Assert.Empty(shell.OwnedWindows.OfType<ModManagerDialog>());
        On(CatalogueKind.Mods);

        // The doors that belong to no kind keep the one that was open: Home, Ctrl+K and an old favourite.
        Away();
        var home = shell.Named<SettingsTabView>("SettingsTab")!.FindControl<Button>("VelvetBtnCatalogue")!;
        Assert.Equal(Loc.Get("nav_help_catalogue"), ToolTip.GetTip(home));
        Click(home);
        On(CatalogueKind.Mods);
        var row = SettingsPaletteIndex.All.Single(e => e.Id == "launch.catalogue");
        Assert.True(row.Available);
        Away();
        SettingsPaletteWindow.Navigate(shell, row);
        On(CatalogueKind.Mods);
        Away();
        shell.OpenDestination(row);
        On(CatalogueKind.Mods);
        Assert.Contains("launch.catalogue", CoreSettings.Current.RailRecent);
        await Page(shell).Asking;
    });

    private static IEnumerable<(FeatureButton Button, CatalogueKind Kind)> Kinds(CatalogueTabView page) =>
        Enum.GetValues<CatalogueKind>().Select(k => (page.FindControl<FeatureButton>("Kind" + k)!, k));

    [Fact]
    public Task Folders_is_no_pill_but_its_key_still_finds_the_folder_picker() => Run((shell, _) =>
    {
        shell.ShowTab("folders");
        Dispatcher.UIThread.RunJobs();
        var strip = shell.Named<SectionTabStrip>("SectionStrip")!;
        Assert.DoesNotContain("folders", strip.PillKeys);
        Assert.Contains("catalogue", strip.PillKeys);
        Assert.Equal("assets", strip.ActivePillKey);
        var assets = shell.Named<AssetsTabView>("AssetsTab")!;
        Assert.True(assets.IsVisible);
        Assert.True(assets.IsFoldersZoneFocused);
        Assert.DoesNotContain(strip.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("nav_tab_folders"));
        Assert.False(strip.MovedNoteShown);
        // Coming back to the section opens Assets itself, not the picker again.
        Assert.Equal("assets", MainShellWindow.NavLastTabFor("library"));
        return Task.CompletedTask;
    });

    // ---- the list -------------------------------------------------------------------------------------

    [Fact]
    public Task Cards_say_what_the_website_says_and_a_kind_is_picked_not_switched_off() => Run(async (shell, web) =>
    {
        var page = await Open(shell, CatalogueKind.Sessions);
        Assert.Equal(Face.Cards, page.State);
        Assert.Equal(3, page.Cards.Count);
        Assert.Equal("/api/catalogue/browse?kind=sessions&page=1", web.Asked.Last());
        var words = page.Cards[0].GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        foreach (var word in new[] { "Item 0", "by Rowan", "calm", "slow", "warm", Loc.GetF("rack_duration", 30), Loc.Get("btn_add") }) Assert.Contains(word, words);
        Assert.DoesNotContain("long", words);   // three tags at most
        Assert.Equal("Hard  ·  Downloads: " + 1234.ToString("N0"), page.Cards[0].FactsText);
        Assert.Equal(Loc.Get("btn_add") + ": Item 0", AutomationProperties.GetName(page.Cards[0].Action));

        var button = Part<FeatureButton>(page, "KindSessions");
        int asked = web.Asked.Count();
        Click(button);
        Assert.True(button.IsChecked);
        Assert.Equal(asked, web.Asked.Count());
        Click(Part<FeatureButton>(page, "KindEnhancements"));
        await page.Asking;
        Assert.False(button.IsChecked);
        Assert.Equal("Views: " + 1234.ToString("N0") + "  ·  CC BY 4.0", page.Cards[0].FactsText);
        Assert.Equal(4, Kinds(page).Count(k => k.Button.Choice));
    });

    [Fact]
    public Task Search_tag_and_order_are_sent_and_nothing_found_offers_everything() => Run(async (shell, web) =>
    {
        var page = await Open(shell, CatalogueKind.Presets);
        var search = Part<TextBox>(page, "TxtSearch");
        search.Text = "soft & slow";
        Assert.True(Part<Button>(page, "BtnClearSearch").IsVisible);
        search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await page.Asking;
        Assert.EndsWith("&q=soft%20%26%20slow", web.Asked.Last());

        var tags = Part<WrapPanel>(page, "TagRow").Children.OfType<ToggleButton>().ToArray();
        Assert.Equal(new string?[] { null, "calm", "slow" }, tags.Select(t => t.Tag as string));
        Click(tags[1]);
        await page.Asking;
        Assert.EndsWith("&q=soft%20%26%20slow&tag=calm", web.Asked.Last());
        Assert.Equal("calm", page.ChosenTag);
        Assert.Equal(new[] { false, true, false }, Part<WrapPanel>(page, "TagRow").Children.OfType<ToggleButton>().Select(t => t.IsChecked == true));

        Part<ComboBox>(page, "CmbSort").SelectedIndex = 1;
        await page.Asking;
        Assert.Contains("&sort=downloads&", web.Asked.Last());

        search.Text = "nothing";
        page.Ask();
        await page.Asking;
        Assert.Equal((Face.Empty, Loc.Get("catpage_none_title")), (page.State, Text(page, "TxtStateTitle")));
        Click(Part<Button>(page, "BtnStateMain"));
        await page.Asking;
        Assert.Equal((Face.Cards, "", null), (page.State, search.Text, page.ChosenTag));
        Assert.EndsWith("?kind=presets&page=1&sort=downloads", web.Asked.Last());   // the chosen order stays
        int asked = web.Asked.Count();
        await Task.Delay(450);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(asked, web.Asked.Count());   // emptying the box is not typing

        // Another kind starts clean, with its own orders.
        search.Text = "x";
        page.Choose(CatalogueKind.Sessions);
        await page.Asking;
        Assert.Equal("", search.Text);
        Assert.Equal(4, Part<ComboBox>(page, "CmbSort").ItemCount);
        Assert.EndsWith("?kind=sessions&page=1", web.Asked.Last());
    });

    [Fact]
    public Task Typing_asks_once_it_rests() => Run(async (shell, web) =>
    {
        var page = await Open(shell, CatalogueKind.Presets);
        int before = web.Asked.Count();
        foreach (var part in new[] { "s", "so", "sof", "soft" }) { Part<TextBox>(page, "TxtSearch").Text = part; Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(before, web.Asked.Count());
        for (int i = 0; i < 60 && web.Asked.Count() == before; i++) { await Task.Delay(25); Dispatcher.UIThread.RunJobs(); }
        await page.Asking;
        Assert.Equal(before + 1, web.Asked.Count());
        Assert.EndsWith("&q=soft", web.Asked.Last());
    });

    [Fact]
    public Task More_comes_near_the_end_and_a_refusal_keeps_the_cards_and_waits_for_a_press() => Run(async (shell, web) =>
    {
        var page = await Open(shell, CatalogueKind.Enhancements);
        var scroll = Part<ScrollViewer>(page, "PageScroll");
        HeadlessFrame.Publish(shell);
        Assert.Equal(24, page.Cards.Count);
        Assert.True(Part<StackPanel>(page, "MoreBox").IsVisible);

        web.List = HttpStatusCode.TooManyRequests;
        int asked = web.Asked.Count();
        scroll.Offset = new Vector(0, 99999);
        HeadlessFrame.Publish(shell);
        await page.Asking;
        for (int i = 0; i < 5; i++) { scroll.Offset = new Vector(0, 99999 - i * 40); HeadlessFrame.Publish(shell); }
        Assert.Equal(asked + 1, web.Asked.Count());   // no loop
        Assert.Equal((Face.Cards, 24), (page.State, page.Cards.Count));
        Assert.Equal(Loc.Get("catpage_busy_title"), Text(page, "TxtMoreProblem"));

        web.List = HttpStatusCode.OK;
        Click(Part<Button>(page, "BtnMore"));
        await page.Asking;
        HeadlessFrame.Publish(shell);
        Assert.Equal(30, page.Cards.Count);
        Assert.Equal(30, page.Cards.Select(c => c.Item.Id).Distinct().Count());
        Assert.False(Part<StackPanel>(page, "MoreBox").IsVisible);
    }, new Web { Total = 30 });

    [Fact]
    public Task A_busy_website_leaves_what_is_on_the_wall() => Run(async (shell, web) =>
    {
        var page = await Open(shell, CatalogueKind.Presets);
        web.List = HttpStatusCode.TooManyRequests;
        Part<TextBox>(page, "TxtSearch").Text = "more";
        page.Ask();
        await page.Asking;
        Assert.Equal((Face.Cards, 3, 1.0), (page.State, page.Cards.Count, Part<CatalogueWall>(page, "Wall").Opacity));
        Assert.True(Part<Border>(page, "NoticeBox").IsVisible);
        Assert.StartsWith(Loc.Get("catpage_busy_title"), Text(page, "TxtNotice"));
        web.List = HttpStatusCode.OK;
        Click(Part<Button>(page, "BtnNotice"));
        await page.Asking;
        Assert.False(Part<Border>(page, "NoticeBox").IsVisible);
        Assert.EndsWith("&q=more", web.Asked.Last());
    });

    [Theory]
    [InlineData(404, Face.NotYet, "catpage_soon_title", "catpage_website", null)]
    [InlineData(429, Face.Busy, "catpage_busy_title", "btn_try_again", "catpage_website")]
    [InlineData(500, Face.Fault, "catpage_fault_title", "btn_try_again", "catpage_website")]
    [InlineData(0, Face.Offline, "catpage_offline_title", "btn_try_again", "catpage_website")]
    internal Task Each_answer_is_said_and_leads_on(int status, Face face, string title, string main, string? second) => Run(async (shell, web) =>
    {
        var opened = new List<string>();
        ExternalOpener.Shell = t => { opened.Add(t); return true; };
        var page = await Open(shell, CatalogueKind.Sessions);
        Assert.Equal((face, Loc.Get(title)), (page.State, Text(page, "TxtStateTitle")));
        Assert.True(Part<Border>(page, "StateBox").IsVisible);
        Assert.False(Part<CatalogueWall>(page, "Wall").IsVisible);
        Assert.False(Part<WrapPanel>(page, "TagRow").IsVisible);
        string? Word(string b) => Part<Button>(page, b) is { IsVisible: true, Content: TextBlock t } ? t.Text : null;
        Assert.Equal((Loc.Get(main), second == null ? null : Loc.Get(second)), (Word("BtnStateMain"), Word("BtnStateSecond")));

        Click(Part<Button>(page, second == null ? "BtnStateMain" : "BtnStateSecond"));
        await page.Pressing;
        Assert.Equal(new[] { Home + "/catalogue/sessions" }, opened);

        // Coming back to the page asks again, and the answer clears the line.
        (web.List, web.Down) = (HttpStatusCode.OK, false);
        shell.ShowTab("settings");
        shell.ShowTab("catalogue");
        await page.Asking;
        Assert.Equal((Face.Cards, false), (page.State, Part<Border>(page, "StateBox").IsVisible));
    }, new Web { List = status == 0 ? HttpStatusCode.OK : (HttpStatusCode)status, Down = status == 0 });

    [Fact]
    public Task A_test_profile_says_so_and_has_no_dead_button() => Run(async (shell, _) =>
    {
        var page = await Open(shell, CatalogueKind.Presets);
        Assert.Equal((Face.TestProfile, Loc.Get("catpage_test_title")), (page.State, Text(page, "TxtStateTitle")));
        Assert.False(Part<Button>(page, "BtnStateMain").IsVisible);
        Assert.False(Part<Button>(page, "BtnStateSecond").IsVisible);
    }, browse: new CatalogueBrowse("test", null, null));

    [Fact]
    public Task A_picture_takes_the_sign_s_place_and_a_bad_one_does_not() => Run(async (shell, web) =>
    {
        async Task<bool> Shown()
        {
            var page = Page(shell);
            page.Ask();
            await page.Asking;
            for (int i = 0; i < 40 && !page.Cards[0].HasPicture; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            return page.Cards[0].HasPicture;
        }
        using (var ink = new RenderTargetBitmap(new PixelSize(64, 36)))
        using (var into = new MemoryStream()) { ink.Save(into); web.Picture = into.ToArray(); }
        await Open(shell, CatalogueKind.Enhancements);
        Assert.True(await Shown());
        web.Picture = new byte[] { 1, 2, 3 };
        Assert.False(await Shown());
        Assert.Null(CatalogueCard.Decode(Array.Empty<byte>()));
        using (var strip = new RenderTargetBitmap(new PixelSize(10, 400)))   // a tiny file that would unfold to 560 x 22,400
        using (var into = new MemoryStream()) { strip.Save(into); Assert.Null(CatalogueCard.Decode(into.ToArray())); }
    });

    // ---- the one button -------------------------------------------------------------------------------

    [Fact]
    public Task A_preset_is_added_like_a_dropped_one_shown_and_forgotten_once_deleted() => Run(async (shell, web) =>
    {
        web.Body = PresetFile("Shared Calm");
        var page = await Open(shell, CatalogueKind.Presets);
        var before = CoreSettings.Current.UserPresets.Count;
        await Press(page, page.Cards[1]);
        Assert.Equal(Look.Added, page.Cards[1].State);
        Assert.Equal(Look.Offer, page.Cards[0].State);
        var mine = Assert.Single(CoreSettings.Current.UserPresets, p => p.Name == "Shared Calm");
        Assert.Equal(before + 1, CoreSettings.Current.UserPresets.Count);
        Assert.Equal(mine.Id, shell.CataloguePlaceOf(page.Cards[1].Item));
        Assert.True(File.Exists(Path.Combine(CorePaths.UserData, CatalogueAdded.FileName)));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "ccp-catalogue-*"));

        // Known again after a new list, and the button now shows it on its page.
        page.Ask();
        await page.Asking;
        Assert.Equal(Look.Added, page.Cards[1].State);
        await Press(page, page.Cards[1]);
        Assert.Equal("presets", shell.CurrentTab);

        CoreSettings.Current.UserPresets.Remove(mine);
        shell.ShowTab("catalogue");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Look.Offer, page.Cards[1].State);
        Assert.Null(shell.CataloguePlaceOf(page.Cards[1].Item));
    });

    [Fact]
    public Task A_session_is_added_like_a_dropped_one_and_shown() => Run(async (shell, web) =>
    {
        web.Body = SessionFile("Shared Drift");
        var page = await Open(shell, CatalogueKind.Sessions);
        await Press(page, page.Cards[0]);
        Assert.Equal((Look.Added, null), (page.Cards[0].State, page.Cards[0].NoteKey));
        var file = shell.CataloguePlaceOf(page.Cards[0].Item)!;
        Assert.True(File.Exists(file));
        await Press(page, page.Cards[0]);
        Assert.Equal("presets", shell.CurrentTab);
        Assert.EndsWith("Shared Drift", shell.Named<PresetsTabView>("PresetsTab")!.FindControl<TextBlock>("TxtDetailTitle")!.Text);

        File.Delete(file);
        shell.ShowTab("catalogue");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Look.Offer, page.Cards[0].State);
    });

    [Fact]
    public Task An_enhancement_lands_in_the_library_and_plays() => Run(async (shell, web) =>
    {
        web.Body = EnhancementSerializer.Save(new Enhancement());
        var page = await Open(shell, CatalogueKind.Enhancements);
        await Press(page, page.Cards[2]);
        Assert.Equal(Look.Added, page.Cards[2].State);
        var file = shell.CataloguePlaceOf(page.Cards[2].Item)!;
        try
        {
            Assert.Equal(DeeperLocalLibrary.DefaultFolder, Path.GetDirectoryName(file));
            Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
            await Press(page, page.Cards[2]);
            Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
        }
        finally { File.Delete(file); }
    });

    [Theory]
    [InlineData(CatalogueKind.Presets, 200, "catpage_failed_file")]
    [InlineData(CatalogueKind.Sessions, 200, "catpage_failed_file")]
    [InlineData(CatalogueKind.Enhancements, 200, "catpage_failed_file")]
    [InlineData(CatalogueKind.Presets, 500, "catpage_failed_download")]
    [InlineData(CatalogueKind.Enhancements, 500, "catpage_failed_download")]
    [InlineData(CatalogueKind.Presets, 404, "catpage_failed_gone")]
    [InlineData(CatalogueKind.Sessions, 404, "catpage_failed_gone")]
    [InlineData(CatalogueKind.Enhancements, 404, "catpage_failed_gone")]
    public Task A_failed_add_says_why_on_the_card_and_adds_nothing(CatalogueKind kind, int status, string line) => Run(async (shell, web) =>
    {
        (web.File, web.Body) = ((HttpStatusCode)status, "<html>not a file");
        var page = await Open(shell, kind);
        int presets = CoreSettings.Current.UserPresets.Count;
        await Press(page, page.Cards[0]);
        bool gone = status == 404;
        Assert.Equal((gone ? Look.Gone : Look.Offer, line), (page.Cards[0].State, page.Cards[0].NoteKey));
        Assert.Contains(page.Cards[0].GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == Loc.Get(line));
        Assert.Equal(!gone, page.Cards[0].Action.IsVisible);
        Assert.Null(shell.CataloguePlaceOf(page.Cards[0].Item));
        Assert.Equal(presets, CoreSettings.Current.UserPresets.Count);
        shell.ShowTab("settings");
        shell.ShowTab("catalogue");
        Assert.Equal(line, page.Cards[0].NoteKey);   // still said after a look elsewhere
    });

    [Fact]
    public Task A_mod_opens_its_creator_s_page_and_never_downloads() => Run(async (shell, web) =>
    {
        var opened = new List<string>();
        ExternalOpener.Shell = t => { opened.Add(t); return true; };
        var page = await Open(shell, CatalogueKind.Mods);
        var card = page.Cards[0];
        Assert.Equal((true, Loc.Get("catpage_mod_note")), (Part<TextBlock>(page, "TxtKindNote").IsEffectivelyVisible, Text(page, "TxtKindNote")));
        Assert.StartsWith("v1.2", card.FactsText);
        await Press(page, card);
        Assert.Equal(new[] { Home + "/api/catalogue/mods/0/download" }, opened);
        Assert.Equal((Look.Offer, "catpage_mod_opened"), (card.State, card.NoteKey));
        Assert.DoesNotContain(web.Seen, s => s.EndsWith("/download", StringComparison.Ordinal));
        await Open(shell, CatalogueKind.Presets);
        Assert.False(Part<TextBlock>(page, "TxtKindNote").IsVisible);
    });

    // ---- locks ----------------------------------------------------------------------------------------

    [Fact]
    public Task A_Lockdown_keeps_the_browser_shut_and_an_import_under_way_refuses_the_next() => Run(async (shell, web) =>
    {
        var opened = new List<string>();
        ExternalOpener.Shell = t => { opened.Add(t); return true; };
        web.Body = PresetFile("Not Now");
        var lockdown = LockdownService.Current = new LockdownService();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            Assert.True(MainShellWindow.LockdownActive);
            var page = await Open(shell, CatalogueKind.Mods);
            await Press(page, page.Cards[0]);
            Assert.Equal("tooltip_you_are_in_lockdown_mode_there_is_no_escape", page.Cards[0].NoteKey);
            web.List = HttpStatusCode.InternalServerError;
            page.Ask();
            await page.Asking;
            Click(Part<Button>(page, "BtnStateSecond"));
            await page.Pressing;
            Assert.Equal(Loc.Get("tooltip_you_are_in_lockdown_mode_there_is_no_escape"), Text(page, "TxtStateLine"));
            Assert.Empty(opened);
        }
        finally { lockdown.Deactivate(); }

        web.List = HttpStatusCode.OK;
        var presets = await Open(shell, CatalogueKind.Presets);
        int run = shell._dropImport.Begin(), before = CoreSettings.Current.UserPresets.Count;
        await Press(presets, presets.Cards[0]);
        Assert.Equal("drop_import_refused", presets.Cards[0].NoteKey);
        Assert.Equal(before, CoreSettings.Current.UserPresets.Count);
        shell._dropImport.End(run);
        await Press(presets, presets.Cards[0]);
        Assert.Equal(Look.Added, presets.Cards[0].State);
        CoreSettings.Current.UserPresets.RemoveAll(p => p.Name == "Not Now");
    });

    // ---- the look -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("ru")]
    [InlineData("ja")]
    public Task Every_card_fits_at_the_smallest_panel(string language) => Run(async (shell, _) =>
    {
        LocalizationManager.Instance.SetLanguage(language);
        (shell.Width, shell.Height) = (shell.MinWidth, shell.MinHeight);
        foreach (var kind in Enum.GetValues<CatalogueKind>())
        {
            var page = await Open(shell, kind);
            HeadlessFrame.Publish(shell);
            foreach (var (button, _) in Kinds(page))
            {
                var name = button.GetVisualDescendants().OfType<TextBlock>().Last(t => t.IsVisible && t.Text?.Length > 0);
                Assert.False(name.TextLayout.TextLines.Any(l => l.HasCollapsed), $"{language}: {name.Text} is cut");
            }
            foreach (var card in page.Cards)
            {
                Assert.True(card.Bounds.Width >= CatalogueWall.Narrowest, card.Bounds.ToString());
                foreach (var t in card.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0))
                    Assert.False(t.TextLayout.TextLines.Any(l => l.HasCollapsed), $"{language}/{kind}: {t.Text} is cut");
                var foot = card.Action.TranslatePoint(new Point(0, card.Action.Bounds.Height), card)!.Value.Y;
                Assert.InRange(foot, 100, card.Bounds.Height - 8);
            }
            Assert.Single(page.Cards.Take(CatalogueWall.ColumnsFor(Part<CatalogueWall>(page, "Wall").Bounds.Width)).Select(c => c.Bounds.Height).Distinct());
        }
    });

    [Fact]
    public Task The_four_scenes_move_only_when_picked_and_stay_out_of_the_Studio_s() => Run(async (shell, _) =>
    {
        StreetClock.CalmForTests = false;
        try
        {
            var page = await Open(shell, CatalogueKind.Sessions);
            for (int i = 0; i < 20; i++) { Thread.Sleep(10); HeadlessFrame.Publish(shell); }
            Assert.Equal(new[] { CatalogueKind.Sessions }, Kinds(page).Where(k => k.Button.Scene!.IsMoving).Select(k => k.Kind));
            Assert.Equal(19, FeatureScenes.Keys.Count());   // sixteen in the Studio, three on Assets
            Assert.Empty(FeatureScenes.Keys.Intersect(FeatureScenes.CatalogueKeys));
            StreetClock.CalmForTests = true;
            HeadlessFrame.Publish(shell);
        }
        finally { StreetClock.CalmForTests = null; }
    });

    /// <summary>Pictures for the owner. CCP_CATALOGUE_SHOTS=base|folder|mod|language draws the page in the real shell over the
    /// stand-in website at that address; without it nothing runs.</summary>
    [Fact]
    public async Task Shots()
    {
        if (Environment.GetEnvironmentVariable("CCP_CATALOGUE_SHOTS") is not { Length: > 0 } job) return;
        var part = job.Split('|');
        var (site, folder, tag, language) = (part[0], part[1], part[2], part[3]);
        Directory.CreateDirectory(folder);
        await Run(async (shell, _) =>
        {
            LocalizationManager.Instance.SetLanguage(language);
            if (AppA.Mods is null) AppA.StartMods();
            var start = AppA.Mods!.ActiveModId;
            var mod = tag switch { "bambi" => BuiltInMods.BambiSleepId, "locked" => BuiltInMods.LockedId, _ => BuiltInMods.CCPDefaultId };
            if (start != mod) AppA.Mods.ActivateMod(mod);
            shell.ApplyActiveModChange();
            StreetClock.CalmForTests = false;
            using var remote = new HttpClient();
            async Task Snap(string name, double width = 1400, double height = 900, double scroll = 0)
            {
                (shell.Width, shell.Height) = (width, height);
                HeadlessFrame.Publish(shell);
                Part<ScrollViewer>(Page(shell), "PageScroll").Offset = new Vector(0, scroll);
                for (int i = 0; i < 60; i++) { await Task.Delay(25); HeadlessFrame.Publish(shell); }
                using var frame = shell.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(folder, $"{tag}-{language}-{name}.png"));
            }
            try
            {
                foreach (var kind in Enum.GetValues<CatalogueKind>())
                {
                    await Open(shell, kind);
                    await Snap(CatalogueBrowse.KeyOf(kind));
                }
                var page = Page(shell);
                if (part.Length < 5) return;
                await Open(shell, CatalogueKind.Enhancements);
                await Snap("enhancements-1500", 1500, 950);
                await Snap("enhancements-smallest", shell.MinWidth, shell.MinHeight);
                await Snap("enhancements-scrolled", 1400, 900, 700);
                Part<TextBox>(page, "TxtSearch").Text = "a";
                page.Ask(); await page.Asking;
                await Snap("search");
                Part<TextBox>(page, "TxtSearch").Text = "zzzzz";
                page.Ask(); await page.Asking;
                await Snap("no-results");
                await Open(shell, CatalogueKind.Presets);
                await Press(page, page.Cards[0]);
                Assert.Equal(Look.Added, page.Cards[0].State);
                await Snap("added");
                await remote.GetAsync(site + "/__set?file=404");
                await Press(page, page.Cards[1]);
                await Snap("withdrawn");
                foreach (var state in new[] { "404", "500" })
                {
                    await remote.GetAsync(site + "/__set?list=" + state);
                    page.Ask(); await page.Asking;
                    await Snap("answer-" + state);
                }
                await remote.GetAsync(site + "/__set?reset");
                AppA.CatalogueBrowse = new CatalogueBrowse("test", null, "http://127.0.0.1:9");
                page.Ask(); await page.Asking;
                await Snap("offline");
                AppA.CatalogueBrowse = new CatalogueBrowse("test", null, null);
                page.Ask(); await page.Asking;
                await Snap("test-profile");
            }
            finally
            {
                StreetClock.CalmForTests = null;
                if (AppA.Mods.ActiveModId != start) AppA.Mods.ActivateMod(start);
            }
        }, browse: new CatalogueBrowse("test", null, site));
    }
}
