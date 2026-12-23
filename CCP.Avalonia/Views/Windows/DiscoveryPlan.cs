using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// A slot is permanent. Its route can change with the user's setup, including after a trial ends.
internal sealed record Discovery(string Key, string Page, string? Rack = null, string? Anchor = null)
{
    internal string Title => Loc.Get(Key switch
    {
        "shop" => "help_counter_title",
        "profile" => "tab_profile",
        "skills" => "tab_enhancements",
        "folders" => "nav_tab_folders",
        "library" => "catalogue_lookup_action_open_library",
        _ => "explore_" + Key
    });
    internal bool IsStudio => Rack != null && Key != "look";
    internal bool SavePreset => Key is "save" or "second";
}

internal sealed record DiscoveryPlan(bool Basic, bool Prime, bool Pop, bool ClickablePictures,
    bool SeveralDisplays, bool Games, bool Dtrh, bool Race, bool Arcade, bool HasPreset, bool Busy=false)
{
    internal bool Available(int slot) => !Busy || At(slot).Rack == null;
    internal int StartSlot(int slot) => slot == 11 && !HasPreset ? 5 : slot;
    private static Discovery Studio(string task, string rack) => new(task, "studio", rack);
    private static Discovery Presets(string task, string anchor = "PresetCardsPanel") => new(task, "presets", Anchor: anchor);
    internal Discovery At(int slot) => slot switch
    {
        0 => Pop ? Studio("pop","bubbles") : Studio("size","bubbles"),
        1 => Studio("rate","bubbles"),
        2 => new("media","assets", Anchor: "RemoteSourceChips"),
        3 => Studio("flash","flash"),
        4 => Pop ? Studio("size","bubbles") : Studio("look","bubbles"),
        5 => Presets("save","BtnNewPreset"),
        6 => Studio("triggers","bubbles"),
        7 => Studio("center","flash"),
        8 => Studio("bounce","bouncingtext"),
        9 => Studio("sub","subliminal"),
        10 => Studio("pink","pinkfilter"),
        11 => Presets("second","BtnNewPreset"),
        12 => Studio("spiral","spiral"),
        13 => Studio("wipe","mindwipe"),
        14 => Studio("drain","braindrain"),
        15 => Presets("session","SessionRackPanel"),
        16 => Studio("sound","bubbles"),
        17 => Basic && ClickablePictures ? Studio("deck","flash") : Studio("speed","bubbles"),
        18 => !Games ? new("skills","enhancements") :
            new(Prime && Arcade ? "arcade" : "game","play"),
        19 => new("meet","companion"),
        20 => new("style","personality"),
        21 => new("quests","quests"),
        22 => Games ? new("shop","settings",Anchor:"HeaderSparkleWallet") : new("progress","achievements"),
        23 => !Games ? new("profile","discord") :
            new(Prime && Race ? "race" : Dtrh ? "rabbit" : "another","play"),
        24 => Studio("ramp","ramp"),
        25 => Studio("scheduler","scheduler"),
        26 => SeveralDisplays ? new("monitor","appsettings") :
            HasPreset ? Presets("favorite") : new("library","assets", Anchor:"AssetTreeView"),
        27 => Basic ? Studio("froth","bubbles") : Pop ? Studio("look","bubbles") :
            new("folders","folders", Anchor:"BtnPickAssetsFolder"),
        28 => Presets("create","BtnCreateSession"),
        29 => Presets("finale"),
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    // Defer disliked subjects without hiding a chapter or putting a date lock on anything.
    internal int Suggest(DiscoveryBook book, DateTime today, bool swap = false)
    {
        var avoid = new HashSet<string>();
        for (int i = 0; i < 30; i++)
            if (book.Preference(i) < 0) avoid.Add(Topic(At(i)));
        static string Topic(Discovery activity) => activity.Rack ?? activity.Page;
        bool Preferred(int i) => Available(i) && !book.IsComplete(i) && !avoid.Contains(Topic(At(i)));
        bool restrict = !swap && Enumerable.Range(0,30).Any(Preferred);
        bool Eligible(int i) => Available(i) && (!restrict || Preferred(i));
        if (swap) book.Swap(today, Eligible);
        return book.Recommend(today, Eligible);
    }

    internal int Replay(DiscoveryBook book, DateTime today)
    {
        if (book.Count != 30) return -1;
        var choices = Enumerable.Range(0,30).Where(i => Available(i) && book.Preference(i) >= 0).ToArray();
        var favorites = choices.Where(i => book.Preference(i) > 0).ToArray();
        if (favorites.Length != 0) choices = favorites;
        return choices.Length == 0 ? -1 : choices[DateOnly.FromDateTime(today).DayNumber % choices.Length];
    }

    // Only credit concrete saved work. Merely having a factory effect enabled is not evidence.
    internal static void Recognize(DiscoveryBook book, AppSettings s)
    {
        if (s.UserPresets.Count > 0) book.Complete(5);
        if (s.UserPresets.Count > 1) book.Complete(11);
        if (s.BubblesFrequency != 5) book.Complete(1);
        if (s.BubblesSize != BubbleSizing.UserPercentDefault) book.Complete(s.BubblesClickable ? 4 : 0);
        if (s.BubblesVolume != 50) book.Complete(16);
        if (s.BubbleTriggersEnabled) book.Complete(6);
    }
}
