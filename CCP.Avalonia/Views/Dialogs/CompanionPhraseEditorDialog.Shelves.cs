using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>What the two lists of the phrase manager are filled with, and the names of the shelves.</summary>
    public abstract class PhraseNotify : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Changed([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // ---------------------------------------------------------------- the rail

    /// <summary>One entry of the rail: a category, All, Your own, Barks, or one kind of bark.</summary>
    public class PhraseShelf : PhraseNotify
    {
        private int _on;
        private bool _isOpen;

        internal PhraseShelf(string key, string name, IconKind icon, IBrush hue, IEnumerable<PhraseRow> rows,
                             IEnumerable<PhraseRow>? home = null)
        {
            Key = key;
            Name = name;
            Icon = icon;
            Hue = hue;
            Rows = rows.ToList();
            Home = home is null ? Rows : home.ToList();
            Recount();
        }

        public string Key { get; }
        public string Name { get; }
        public IconKind Icon { get; }
        /// <summary>The colour of the shelf's group: its icon, and the title once it is open.</summary>
        public IBrush Hue { get; }
        /// <summary>The same colour as a wash behind the icon.</summary>
        public IBrush Wash => (Hue as ISolidColorBrush)?.Color is { } c ? new SolidColorBrush(c, 0.16) : Brushes.Transparent;
        /// <summary>Everything the shelf shows, your own phrases for the category included.</summary>
        internal List<PhraseRow> Rows { get; }
        /// <summary>The rows that live here and nowhere else, so All and a search list a phrase once.</summary>
        internal List<PhraseRow> Home { get; }

        public virtual bool IsHeading => false;
        public bool IsPickable => !IsHeading;
        /// <summary>The Barks row opens to one entry per kind of bark.</summary>
        public bool Folds { get; init; }
        public bool IsOpen { get => _isOpen; set { _isOpen = value; Changed(); Changed(nameof(FoldTip)); } }
        public string? FoldTip => Folds ? Loc.Get(_isOpen ? "phr_barks_close" : "phr_barks_open") : null;

        public int On => _on;
        public int Total => Rows.Count;
        /// <summary>"12 of 14 on"; nothing to count reads as nothing (Your own, before the first phrase).</summary>
        public string CountText => Rows.Count == 0 ? "" : Loc.GetF("phr_count", _on, Rows.Count);
        public bool IsSilent => Rows.Count > 0 && _on == 0;
        public string Spoken => Rows.Count == 0 ? Name : $"{Name}, {CountText}";

        internal void Recount()
        {
            _on = Rows.Count(r => r.Phrase.IsEnabled);
            Changed(nameof(On)); Changed(nameof(Total)); Changed(nameof(CountText));
            Changed(nameof(IsSilent)); Changed(nameof(Spoken));
        }

        public override string ToString() => Spoken;
    }

    /// <summary>One kind of bark, under the open Barks row.</summary>
    public sealed class PhraseTrigger : PhraseShelf
    {
        internal PhraseTrigger(string trigger, string name, IBrush hue, IEnumerable<PhraseRow> rows)
            : base(CompanionPhraseEditorDialog.BarkCategory + ":" + trigger, name, IconKind.Megaphone, hue, rows) => Trigger = trigger;
        internal string Trigger { get; }
    }

    /// <summary>A plain heading in the rail; never selected.</summary>
    public sealed class PhraseHeading : PhraseShelf
    {
        internal PhraseHeading(string name, IBrush hue, bool small = false)
            : base("", name, IconKind.Circle, hue, Array.Empty<PhraseRow>()) => IsSmall = small;
        public override bool IsHeading => true;
        public bool IsSmall { get; }
        public bool IsLarge => !IsSmall;
    }

    // ---------------------------------------------------------------- the phrases

    /// <summary>One line of the phrase list: a phrase, or the name above a run of them.</summary>
    public abstract class PhraseEntry : PhraseNotify
    {
        public virtual bool IsHead => false;
        public bool IsRow => !IsHead;
        public abstract string Spoken { get; }
        public override string ToString() => Spoken;
    }

    /// <summary>The name above a run of phrases in All, in a search and in Barks; pressing it opens that category.</summary>
    public sealed class PhraseHead : PhraseEntry
    {
        private readonly bool _found;

        internal PhraseHead(PhraseShelf shelf, string name, List<PhraseRow> rows, bool found)
        {
            Shelf = shelf;
            Name = name;
            Rows = rows;
            _found = found;
        }

        internal PhraseShelf Shelf { get; }
        internal List<PhraseRow> Rows { get; }
        public string Name { get; }
        public IBrush Hue => Shelf.Hue;
        public string CountText => _found ? Loc.GetF("phr_found", Rows.Count)
                                          : Loc.GetF("phr_count", Rows.Count(r => r.Phrase.IsEnabled), Rows.Count);
        public override bool IsHead => true;
        public override string Spoken => $"{Name}, {CountText}";
        internal void Recount() { Changed(nameof(CountText)); Changed(nameof(Spoken)); }
    }

    /// <summary>One phrase as the list shows it. The phrase itself stays the shared Core model.</summary>
    public sealed class PhraseRow : PhraseEntry
    {
        private bool? _hasSound;
        private bool _isPlaying, _isEditing;
        private string _caption = "", _draft = "";

        internal PhraseRow(CompanionPhrase phrase) => Phrase = phrase;

        public CompanionPhrase Phrase { get; }
        public string Text => Phrase.Text;
        public override string Spoken => HasCaption ? $"{Text}, {Caption}" : Text;
        public bool IsOwn => !Phrase.IsBuiltIn;
        internal bool IsPack => IsOwn && Phrase.Id.StartsWith("preset:", StringComparison.Ordinal);

        /// <summary>Asked of the disk once, when the row is first shown: the list holds well over a thousand rows.</summary>
        public bool HasSound => _hasSound ??= Phrase.HasAudio;
        /// <summary>A bark and a built-in voice line are their sound: an override would be saved and never played.</summary>
        public bool CanSetSound => Phrase.CanBrowseAudio && !(Phrase.IsVoiceLine && Phrase.IsBuiltIn);
        public bool CanClearSound => HasSound && Phrase.CanClearAudio;
        public string SoundTip => Loc.Get(HasSound ? "phr_sound_change" : "phr_sound_add");
        public string PlayTip => Loc.Get(_isPlaying ? "phr_sound_stop" : "phr_sound_play");

        public string Caption { get => _caption; set { _caption = value; Changed(); Changed(nameof(HasCaption)); Changed(nameof(Spoken)); } }
        public bool HasCaption => _caption.Length > 0;
        public bool IsPlaying { get => _isPlaying; set { _isPlaying = value; Changed(); Changed(nameof(PlayTip)); } }
        public bool IsEditing { get => _isEditing; set { _isEditing = value; Changed(); } }
        public string Draft { get => _draft; set { _draft = value; Changed(); } }

        internal void SoundChanged()
        {
            _hasSound = null;
            Changed(nameof(HasSound)); Changed(nameof(CanClearSound)); Changed(nameof(SoundTip));
        }

        internal void TextChanged() { Changed(nameof(Text)); Changed(nameof(Spoken)); }
    }

    // ---------------------------------------------------------------- names

    public partial class CompanionPhraseEditorDialog
    {
        /// <summary>The rail's groups in order: heading, hue, and each category with its picture. Voice lines and
        /// barks follow under their own heading.</summary>
        private static readonly (string Heading, string Hue, (string Key, IconKind Icon)[] Categories)[] Groups =
        {
            ("phr_head_hello", "SectionHueGeneralBrush", new[]
            {
                ("Greeting", IconKind.HandRight), ("StartupGreeting", IconKind.Rocket), ("Idle", IconKind.WeatherMoon),
                ("RandomFloating", IconKind.ArrowShuffle), ("Generic", IconKind.Comment),
            }),
            ("phr_head_doing", "SectionHueNotificationsBrush", new[]
            {
                ("Gaming", IconKind.Games), ("Browsing", IconKind.Globe), ("Shopping", IconKind.ShoppingBag),
                ("Social", IconKind.People), ("Discord", IconKind.Chat), ("TrainingSite", IconKind.HatGraduation),
                ("HypnoContent", IconKind.BrainCircuit), ("Working", IconKind.TaskList), ("Media", IconKind.Video),
                ("Learning", IconKind.BookOpen), ("WindowAwarenessIdle", IconKind.HourglassHalf),
            }),
            ("phr_head_effects", "SectionHueAccountBrush", new[]
            {
                ("FlashPre", IconKind.Flash), ("FlashClicked", IconKind.HandPoint), ("SubliminalAck", IconKind.Eye),
                ("RandomBubble", IconKind.BubbleMultiple), ("BubblePop", IconKind.Sparkle), ("BubbleMissed", IconKind.CircleHint),
                ("BubbleCountMercy", IconKind.Heart), ("GameFailed", IconKind.Alert), ("MindWipe", IconKind.WeatherSqualls),
                ("BrainDrain", IconKind.Drop), ("LevelUp", IconKind.ArrowCircleUp), ("EngineStop", IconKind.Stop),
            }),
        };

        /// <summary>Words other screens already have in ten languages; every other name is phr_cat_*.</summary>
        private static readonly Dictionary<string, string> CategoryKeys = new()
        {
            ["Discord"] = "billboard_discord_title",
            ["BubblePop"] = "shop_sheet_at_bubble_pop",
            ["BubbleMissed"] = "phr_bark_bubble_missed",
            ["MindWipe"] = "mindwipe_title",
            ["BrainDrain"] = "label_braindrain",
            ["LevelUp"] = "phr_bark_level_up",
        };

        /// <summary>The kinds of bark, gathered so that a hundred of them can be read. Anything new, or from a
        /// creator's mod, lands under More with its own words.</summary>
        private static readonly (string Heading, string[] Triggers)[] BarkGroups =
        {
            ("phr_bk_you", new[] { "Idle", "AvatarClicked", "ChatMessage", "VoiceCommand", "WakeBambiRequested", "AvatarBubbleEgg",
                "IdleStateChanged", "AppOpened", "StreakMilestone", "PersistentMemoryRecalled", "ModChanged", "AvatarChanged",
                "KeywordTriggerFired", "ActivityChanged", "StillOnActivity" }),
            ("sd_head_sessions", new[] { "Session*" }),
            ("phr_head_effects", new[] { "FlashDisplayed", "SubliminalDisplayed", "BouncingTextCorner", "BubblePopped", "BubbleMissed",
                "BubbleCount*", "LockCardCompleted", "Video*", "AttentionCheck*", "Mantra*", "QuizCompleted", "EnhancementApplied",
                "BrainDrainTriggered", "MindWipeTriggered" }),
            ("phr_bk_webcam", new[] { "Blink", "LongStare", "GazePopped", "FaceLost", "FaceFound", "MouthOpen", "TongueOut",
                "TrackingStateChanged" }),
            ("phr_bk_rewards", new[] { "XPChanged", "LevelUp", "CompanionLevelUp", "SkillUnlocked", "LuckyProc", "PinkRush*",
                "AchievementUnlocked", "Roadmap*", "Quest*", "LeaderboardViewed" }),
            ("phr_bk_lockdown", new[] { "Lockdown*", "Possession*", "EmergencyExit*", "Panic" }),
            ("phr_bk_app", new[] { "TabNavigated", "FeatureOpened", "SettingChanged", "UiAction", "UpdateAvailable", "PatreonTierChanged",
                "TutorialCompleted", "DiscordAuthChanged", "RemoteCommandReceived", "ControllerConnectedChanged" }),
            ("phr_bk_descent", new[] { "Descent*" }),
            ("explore_go_rabbit", new[] { "Chaos*" }),
        };

        private const string MoreBarks = "phr_bk_more";

        internal static string BarkGroupOf(string trigger)
        {
            foreach (var (heading, triggers) in BarkGroups)
                foreach (var t in triggers)
                    if (t[^1] == '*' ? trigger.StartsWith(t[..^1], StringComparison.Ordinal) : t == trigger)
                        return heading;
            return MoreBarks;
        }

        private static readonly Regex Words = new("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.Compiled);

        private static string Snake(string id) => Words.Replace(id, "_").ToLowerInvariant();

        /// <summary>A category or trigger nobody has named yet, in readable words: "PuppyPraise" is "Puppy praise".</summary>
        private static string Readable(string id)
        {
            var words = Words.Replace(id, " ").Replace('_', ' ').Trim();
            return words.Length < 2 ? words : words[..1] + words[1..].ToLower(Loc.Culture);
        }

        private static string Named(string key, string id) => Loc.Get(key) is var name && name != key ? name : Readable(id);

        internal static string BarkNameKey(string trigger) => trigger switch
        {
            "BrainDrainTriggered" => "label_braindrain",
            "MindWipeTriggered" => "mindwipe_title",
            _ => "phr_bark_" + Snake(trigger),
        };

        internal static string BarkName(string trigger) => Named(BarkNameKey(trigger), trigger);

        internal static string CategoryKey(string category) =>
            CategoryKeys.TryGetValue(category, out var shared) ? shared : "phr_cat_" + Snake(category);

        internal static string CategoryName(string category) =>
            category.Length == 0 ? Loc.Get("phr_cat_custom") : Named(CategoryKey(category), category);

        /// <summary>LoadPhrases labels a bark "Bark · {trigger}"; this is the trigger back.</summary>
        private static string TriggerOf(CompanionPhrase p) =>
            p.GroupLabel.LastIndexOf('·') is var dot and >= 0 ? p.GroupLabel[(dot + 1)..].Trim() : p.GroupLabel;
    }
}
