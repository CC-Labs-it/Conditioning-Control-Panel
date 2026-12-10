using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using System.IO.Enumeration;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Tests;
using Newtonsoft.Json.Linq;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Mod Creator Barks section, ported whole from WPF Windows/ModCreatorWindow.Barks.cs (audit e5 part A, GAPS
/// Y48-R): a Mode combo per card, WPF's field labels and layout, the Mod Creator dark boxes, the accent and Aero2
/// buttons, the variant row, WPF's export shape and WPF's status and dialog text. Stills of the section go to
/// CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class ModCreatorBarksTests
{
    private readonly ITestOutputHelper _out;
    public ModCreatorBarksTests(ITestOutputHelper output) => _out = output;

    private static void Run(Action<ModCreatorWindow, string> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("fonts:Inter#Inter"),
                FontStyle.Normal, FontWeight.Bold), out _))
            FontManager.Current.AddFontCollection(new global::Avalonia.Fonts.Inter.InterFontCollection());
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var root = Path.Combine(Path.GetTempPath(), "ccp-barks-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var w = new ModCreatorWindow();
        try { body(w, root); }
        finally
        {
            w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(root, true);
            LocalizationManager.Instance.SetLanguage(language);
        }
    });

    private static StackPanel Cards(ModCreatorWindow w) =>
        (StackPanel)typeof(ModCreatorWindow).GetField("_barkCardsPanel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
    private static StackPanel Card(ModCreatorWindow w, int index = 0) => (StackPanel)((Border)Cards(w).Children[index]).Child!;
    private static StackPanel NewFields(StackPanel card) => card.Children.OfType<StackPanel>().ElementAt(0);
    private static StackPanel OverridePanel(StackPanel card) => card.Children.OfType<StackPanel>().ElementAt(1);
    private static StackPanel Variants(StackPanel card) => card.Children.OfType<StackPanel>().ElementAt(2);
    private static List<TextBox> Lines(StackPanel card) =>
        Variants(card).Children.OfType<StackPanel>().Select(r => r.Children.OfType<TextBox>().Single()).ToList();
    private static TextBox Box(Control scope, string tag) => scope.GetLogicalDescendants().OfType<TextBox>().Single(b => Equals(b.Tag, tag));
    private static ComboBox Combo(Control scope, string tag) => scope.GetLogicalDescendants().OfType<ComboBox>().Single(b => Equals(b.Tag, tag));
    private static ComboBox? MaybeCombo(Control scope, string tag) => scope.GetLogicalDescendants().OfType<ComboBox>().SingleOrDefault(b => Equals(b.Tag, tag));
    private static void SetOverride(StackPanel card, bool on = true) => Combo(card, "bark_mode").SelectedIndex = on ? 1 : 0;
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Click(Control scope, string key) => Click(scope.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.Get(key))));
    private static Button Named(Control scope, string key) => scope.GetLogicalDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == Loc.Get(key));
    private static Button CardRemove(StackPanel card) => card.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single();
    private static string Status(ModCreatorWindow w) => w.FindControl<TextBlock>("TxtStatus")!.Text ?? "";
    private static string FileAt(string root) => Path.Combine(root, "sounds", "companion_audio", "bark_rules.json");
    private static void Navigate(ModCreatorWindow w) =>
        typeof(ModCreatorWindow).GetMethod("NavigateToSection", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object[] { "barks" });
    private static T Field<T>(ModCreatorWindow w, string name) =>
        (T)typeof(ModCreatorWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
    private static JArray Export(ModCreatorWindow w, string root)
    {
        // Exercise the actual export hook, not just the panel helper.
        typeof(ModCreatorWindow).GetMethod("WriteSideFilesTo", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object[] { root });
        return JArray.Parse(File.ReadAllText(FileAt(root)));
    }
    private static void NewRule(StackPanel card, string id, string trigger, string line)
    {
        Box(card, "bark_id").Text = id; Box(card, "bark_trigger").Text = trigger; Lines(card)[0].Text = line;
    }
    private static void Attach(ModCreatorWindow w, int card, int row, string source)
    {
        var cards = Field<System.Collections.IList>(w, "_barkCards");
        var rows = (System.Collections.IList)cards[card]!.GetType().GetField("Variants")!.GetValue(cards[card])!;
        typeof(ModCreatorWindow).GetMethod("AttachBarkAudio", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new[] { cards[card], rows[row], source });
    }
    private static string Hex(IBrush? b) => b is ISolidColorBrush s ? $"#{s.Color.ToUInt32():x8}" : "";

    [Fact]
    public void BaseManifestPickersSelectValuesAndMissingManifestLeavesTextFields() => Run((w, root) =>
    {
        var manifest = Path.Combine(SourceRoots.RepoRoot, "Assets", "sounds", "companion_audio", "bark_rules.json");
        var rules = JArray.Parse(File.ReadAllText(manifest)).OfType<JObject>().ToArray();
        var trigger = rules.Select(r => r.Value<string>("trigger")).First(v => !string.IsNullOrWhiteSpace(v))!;
        var id = rules.Select(r => r.Value<string>("id")).First(v => !string.IsNullOrWhiteSpace(v))!;
        w.BarkBaseManifestPath = manifest;
        Click(w, "mod_barks_add");
        var card = Card(w);
        var triggerPicker = Combo(card, "bark_trigger_picker");
        Assert.True(NewFields(card).IsVisible); Assert.False(OverridePanel(card).IsVisible);
        // WPF :193-206: the picker sits beside the trigger box in one row.
        Assert.Same(Box(card, "bark_trigger").Parent, triggerPicker.Parent);
        triggerPicker.SelectedItem = trigger; Assert.Equal(trigger, Box(card, "bark_trigger").Text);
        SetOverride(card);
        Assert.False(NewFields(card).IsVisible); Assert.True(OverridePanel(card).IsVisible);
        Combo(card, "bark_id_picker").SelectedItem = id;
        Lines(card)[0].Text = "line";
        Assert.Equal(id, Export(w, root)[0].Value<string>("id"));
        w.ClearBarksSection();
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Click(w, "mod_barks_add"); card = Card(w);
        Assert.Null(MaybeCombo(card, "bark_trigger_picker"));   // WPF builds no picker without a base list
        Assert.Null(MaybeCombo(card, "bark_id_picker"));
        SetOverride(card);
        Box(card, "bark_override_id").Text = "custom";
        Lines(card)[0].Text = "line";
        Assert.Equal("custom", Export(w, Path.Combine(root, "fallback"))[0].Value<string>("id"));
        File.WriteAllText(w.BarkBaseManifestPath, "broken");
        Assert.Empty(ModCreatorWindow.ReadBarkPickerItems(w.BarkBaseManifestPath).Ids);
    });

    [Theory]
    [InlineData("BASE.ONE", "base.one")]
    [InlineData("unknown.rule", "unknown.rule")]
    public void LoadedOverrideSelectsItsIdAndExportUsesSelection(string loadedId, string selectedId) => Run((w, root) =>
    {
        var manifest = Path.Combine(root, "base.json");
        File.WriteAllText(manifest, "[{id:'base.one',trigger:'Event'},{id:'base.two',trigger:'Other'}]");
        w.BarkBaseManifestPath = manifest;
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), $"[{{id:'{loadedId}',variant_pool:['line']}}]");
        w.LoadBarksFrom(root);
        var card = Card(w);
        var picker = Combo(card, "bark_id_picker");
        Assert.Equal(1, Combo(card, "bark_mode").SelectedIndex);
        Assert.False(NewFields(card).IsVisible);
        Assert.True(OverridePanel(card).IsVisible);
        Assert.Equal(selectedId, picker.SelectedItem);
        Assert.Equal(loadedId, Box(card, "bark_id").Text);   // WPF :316 fills the new-rule id box too
        Assert.Equal(selectedId, Export(w, Path.Combine(root, "loaded"))[0].Value<string>("id"));
        picker.SelectedItem = "base.two";
        Box(card, "bark_id").Text = "different";
        Assert.Equal("base.two", Export(w, Path.Combine(root, "selected"))[0].Value<string>("id"));
        SetOverride(card, false);
        Assert.True(NewFields(card).IsVisible);
        Assert.False(OverridePanel(card).IsVisible);
    });

    [Fact]
    public void LoadedOverrideWithWhitespaceIdIsSkipped() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "base.json");
        File.WriteAllText(w.BarkBaseManifestPath, "[{id:'base.one',trigger:'Event'}]");
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        var rules = new JArray(
            new JObject { ["id"] = "  ", ["variant_pool"] = new JArray("bad") },
            new JObject { ["id"] = "base.one", ["variant_pool"] = new JArray("good") });
        File.WriteAllText(FileAt(root), rules.ToString());
        w.LoadBarksFrom(root);
        Assert.Equal("  ", Combo(Card(w), "bark_id_picker").SelectedItem);
        var exported = Export(w, Path.Combine(root, "out"));
        Assert.Equal("base.one", Assert.Single(exported).Value<string>("id"));
        // WPF :494, :583, :585 verbatim.
        Assert.Equal("Barks: 1 incomplete rule(s) skipped ((no id))", Status(w));
    });

    [Fact]
    public void LoadedOverrideUsesFreeTextWhenManifestIsAbsent() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'custom',variant_pool:['line']}]");
        w.LoadBarksFrom(root);
        var card = Card(w);
        var overrideBox = Box(card, "bark_override_id");
        Assert.True(OverridePanel(card).IsVisible);
        Assert.Equal("custom", overrideBox.Text);
        overrideBox.Text = "changed";
        Assert.Equal("changed", Export(w, Path.Combine(root, "out"))[0].Value<string>("id"));
    });

    /// <summary>WPF :555-585 and ModCreatorWindow.xaml.cs:2605-2606: the bark notes are WPF's, and a finished
    /// export overwrites them with the export line (E5-13).</summary>
    [Fact]
    public Task StatusNotesAreWpfsAndTheExportLineReplacesThem() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var root = Path.Combine(Path.GetTempPath(), "ccp-barks-status-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var oldFactory = ModCreatorWindow.DraftStoreFactory;
        ModCreatorWindow.DraftStoreFactory = () => new ModCreatorDraftStore(Path.Combine(root, "store"), Path.Combine(root, "volatile"));
        var w = new ModCreatorWindow();
        try
        {
            w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
            Click(w, "mod_barks_add"); Click(w, "mod_barks_add");
            NewRule(Card(w), "valid", "Event", "line");
            w.WriteBarksTo(Path.Combine(root, "a"));
            Assert.Equal("Barks: 1 incomplete rule(s) skipped ((no id))", Status(w));

            Box(Card(w), "conditions").Text = "[bad";
            w.WriteBarksTo(Path.Combine(root, "b"));
            Assert.Equal("Barks: 1 incomplete rule(s) skipped ((no id)); invalid conditions dropped on valid", Status(w));

            Click(CardRemove(Card(w, 1)));
            w.WriteBarksTo(Path.Combine(root, "c"));
            Assert.Equal("Barks: invalid conditions dropped on valid", Status(w));

            Box(Card(w), "bark_trigger").Text = "";
            w.WriteBarksTo(Path.Combine(root, "d"));
            Assert.Equal("Barks: nothing exported (1 incomplete rule(s) skipped)", Status(w));
            Assert.False(File.Exists(FileAt(Path.Combine(root, "d"))));

            Box(Card(w), "bark_trigger").Text = "Event"; Box(Card(w), "conditions").Text = "";
            Click(w, "mod_barks_add");   // a blank card: skipped, so the bark note is written first
            Field<TextBox>(w, "_txtModName").Text = "Bark Mod";
            Field<TextBox>(w, "_txtAuthor").Text = "Eve";
            var save = Path.Combine(root, "barks.ccpmod");
            Assert.True(await w.ExportToFileAsync(save, showDialogs: false));
            Assert.Equal(Loc.GetF("mod_exported_filename", "barks.ccpmod"), Status(w));
            Assert.Null(typeof(ModCreatorWindow).GetMethod("BarkExportStatus", BindingFlags.NonPublic | BindingFlags.Instance));
        }
        finally
        {
            w.Close(); Dispatcher.UIThread.RunJobs();
            ModCreatorWindow.DraftStoreFactory = oldFactory;
            LocalizationManager.Instance.SetLanguage(language);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    /// <summary>E5-12: WPF :557-561, title "Barks - invalid conditions" and one id per line.</summary>
    [Fact]
    public void InvalidConditionsDialogReadsAsWpfs() => Run((w, root) =>
    {
        Assert.Equal("Barks - invalid conditions", Loc.Get("mod_barks_conditions_title"));
        var ids = new[] { "one", "two" };
        Assert.Equal("The Conditions JSON is invalid for these bark rules:\n\n  " + string.Join("\n  ", ids) +
                     "\n\nThose rules were exported without the invalid conditions.",
            Loc.GetF("mod_barks_conditions_invalid", string.Join("\n  ", ids)));
        var source = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "Views", "Windows", "ModCreatorWindow.axaml.cs"));
        Assert.Contains("Loc.GetF(\"mod_barks_conditions_invalid\", string.Join(\"\\n  \", badBarkConditions))", source);
    });

    [Fact]
    public void NewRuleSlugsIdTrimsVariantsAndSkipsIncompleteCards() => Run((w, root) =>
    {
        Click(w, "mod_barks_add"); Click(w, "mod_barks_add");
        var card = Card(w);
        NewRule(card, " My Rule ", " ChaosRunStarted ", " hello ");
        Click(card, "mod_barks_variant"); // blank variant skipped
        var rule = (JObject)Assert.Single(Export(w, root));
        Assert.Equal("my_rule", rule.Value<string>("id"));
        Assert.Equal("ChaosRunStarted", rule.Value<string>("trigger"));
        Assert.Equal("hello", Assert.Single((JArray)rule["variant_pool"]!).Value<string>());
        Assert.True(rule.Value<bool>("repeatable"));
        Assert.Equal("session", rule.Value<string>("scope"));
        Assert.Equal("normal", rule.Value<string>("class"));
    });

    /// <summary>E5-8: WPF :185-189 slugs the rule id the moment the box loses focus.</summary>
    [Fact]
    public void RuleIdIsSluggedWhenTheBoxLosesFocus() => Run((w, root) =>
    {
        w.Show();
        Navigate(w);
        Click(w, "mod_barks_add");
        Dispatcher.UIThread.RunJobs();
        var card = Card(w);
        var id = Box(card, "bark_id");
        id.Text = "My Custom Bark!";
        Assert.True(id.Focus()); Dispatcher.UIThread.RunJobs();
        Assert.True(Box(card, "bark_trigger").Focus()); Dispatcher.UIThread.RunJobs();
        Assert.Equal("my_custom_bark", id.Text);
        id.Text = ""; id.Focus(); Box(card, "mood").Focus(); Dispatcher.UIThread.RunJobs();
        Assert.Equal("", id.Text);
    });

    [Fact]
    public void OverrideEmitsOnlyIdAndPoolAndRemoveAndResetClearState() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Click(w, "mod_barks_add");
        var card = Card(w);
        SetOverride(card);
        Box(card, "bark_override_id").Text = "Base.Id"; Lines(card)[0].Text = "replacement";
        var rule = (JObject)Assert.Single(Export(w, root));
        Assert.Equal(new[] { "id", "variant_pool" }, rule.Properties().Select(p => p.Name));
        Assert.Equal("Base.Id", rule.Value<string>("id"));
        Click(Named(Variants(card), "mod_barks_remove")); // remove variant
        Assert.Empty(Variants(card).Children);
        Click(CardRemove(card));
        Assert.Empty(Cards(w).Children);
        Click(w, "mod_barks_add");
        typeof(ModCreatorWindow).GetMethod("ClearSideFileState", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, null);
        Assert.Empty(Cards(w).Children);
        var empty = Path.Combine(root, "empty"); w.WriteBarksTo(empty);
        Assert.False(File.Exists(FileAt(empty)));
    });

    /// <summary>WPF :592-612: a voiced line exports as {text, audio} only, legacy {display, file} included.</summary>
    [Fact]
    public void LoadRetainsUnknownRuleFieldsConditionsAudioAndMissingReferencesAndReplacesOldState() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'loaded',trigger:'Event',pool_ref:'shared',conditions:{x:1},future:42,variant_pool:[{text:'old',audio:'a.mp3',extra:1},{display:'missing',file:'missing.mp3'},{text:'outside',audio:'../outside.mp3'}]},{id:'overlay',future:7,variant_pool:['line']}]");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(FileAt(root))!, "a.mp3"), "audio");
        typeof(ModCreatorWindow).GetMethod("LoadSideFilesFrom", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object[] { root });
        var card = Card(w);
        Lines(card)[0].Text = "edited";
        File.WriteAllText(Path.Combine(root, "sounds", "outside.mp3"), "outside");
        var output = Path.Combine(root, "out"); var result = Export(w, output);
        Assert.False(File.Exists(Path.Combine(output, "sounds", "outside.mp3")));
        Assert.Equal(2, result.Count);
        Assert.Equal(42, result[0].Value<int>("future"));
        Assert.Equal(1, result[0]["conditions"]!.Value<int>("x"));
        Assert.Equal("shared", result[0].Value<string>("pool_ref"));
        var pool = (JArray)result[0]["variant_pool"]!;
        Assert.Equal(new[] { "text", "audio" }, ((JObject)pool[0]).Properties().Select(p => p.Name));
        Assert.Equal("edited", pool[0]!.Value<string>("text"));
        Assert.Equal(new[] { "text", "audio" }, ((JObject)pool[1]).Properties().Select(p => p.Name));
        Assert.Equal("missing", pool[1]!.Value<string>("text"));
        Assert.Equal("missing.mp3", pool[1]!.Value<string>("audio"));
        Assert.Equal("../outside.mp3", pool[2]!.Value<string>("audio"));
        Assert.Equal("audio", File.ReadAllText(Path.Combine(Path.GetDirectoryName(FileAt(output))!, "a.mp3")));
        Assert.Equal(7, result[1].Value<int>("future"));
        File.WriteAllText(FileAt(root), "broken"); w.LoadBarksFrom(root);
        Assert.Empty(Cards(w).Children);
        w.LoadBarksFrom(Path.Combine(root, "absent"));
        Assert.Empty(Cards(w).Children);
    });

    [Fact]
    public void MixedVariantTypesAreIgnoredAndBlankAudioBecomesTextOnly() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'mixed',trigger:'Event',variant_pool:[5,true,null,[],['bad'],'keep',{text:'object'}, {text:'null',audio:null},{text:'empty',audio:''},{text:'spaces',audio:'  '},{display:'legacy',file:'  '},{text:'voiced',audio:'valid.mp3'}]}]");
        w.LoadBarksFrom(root);
        var lines = Lines(Card(w));
        Assert.Equal(new[] { "keep", "object", "null", "empty", "spaces", "legacy", "voiced" }, lines.Select(b => b.Text));
        var first = (JArray)Export(w, Path.Combine(root, "before"))[0]["variant_pool"]!;
        Assert.All(first.Take(6), token => Assert.Equal(JTokenType.String, token.Type));
        foreach (var line in lines.Skip(1).Take(5)) line.Text = " ";
        var pool = (JArray)Export(w, Path.Combine(root, "after"))[0]["variant_pool"]!;
        Assert.Equal(2, pool.Count);
        Assert.Equal("keep", pool[0].Value<string>());
        Assert.Equal("valid.mp3", pool[1].Value<string>("audio"));
    });

    /// <summary>WPF :353: a loaded card whose pool held nothing usable still opens with one empty line.</summary>
    [Fact]
    public void LoadedCardWithNoUsableVariantStartsWithOneEmptyLine() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'a',trigger:'Event',pool_ref:'shared'},{id:'b',trigger:'Event',variant_pool:[5]}]");
        w.LoadBarksFrom(root);
        Assert.Equal("", Assert.Single(Lines(Card(w, 0))).Text ?? "");
        Assert.Equal("", Assert.Single(Lines(Card(w, 1))).Text ?? "");
    });

    [Fact]
    public void RuleSettingsLoadEditAndExportWithWpfParsing() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'loaded',trigger:'Event',priority:4,cooldown_ms:20,chance:0.4,repeatable:false,scope:'tier',class:'safety',mood:'soft',conditions:{level_gte:10},future:42,variant_pool:['line']}]");
        w.LoadBarksFrom(root);
        var card = Card(w);
        var repeatable = card.GetLogicalDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, Loc.Get("mod_barks_repeatable")));
        Assert.Equal("4", Box(card, "mod_barks_priority").Text);
        Assert.Equal("20", Box(card, "mod_barks_cooldown").Text);
        Assert.Equal("0.4", Box(card, "mod_barks_chance").Text);
        Assert.False(repeatable.IsChecked);
        Assert.Equal("tier", Combo(card, "mod_barks_scope").SelectedItem);
        Assert.Equal("safety", Combo(card, "mod_barks_class").SelectedItem);
        Assert.Equal("soft", Box(card, "mood").Text);
        Assert.Equal(10, JObject.Parse(Box(card, "conditions").Text!).Value<int>("level_gte"));
        Box(card, "mod_barks_priority").Text = "-3"; Box(card, "mod_barks_cooldown").Text = "bad";
        Box(card, "mod_barks_chance").Text = "1.7"; repeatable.IsChecked = true;
        Combo(card, "mod_barks_scope").SelectedItem = "lifetime"; Combo(card, "mod_barks_class").SelectedItem = "easter_egg";
        Box(card, "mood").Text = " teasing "; Box(card, "conditions").Text = "{level_gte:20}";
        var rule = (JObject)Assert.Single(Export(w, Path.Combine(root, "edited")));
        Assert.Equal(-3, rule.Value<int>("priority")); Assert.Null(rule["cooldown_ms"]);
        Assert.Equal(1.0, rule.Value<double>("chance")); Assert.True(rule.Value<bool>("repeatable"));
        Assert.Equal("lifetime", rule.Value<string>("scope")); Assert.Equal("easter_egg", rule.Value<string>("class"));
        Assert.Equal("teasing", rule.Value<string>("mood")); Assert.Equal(20, rule["conditions"]!.Value<int>("level_gte"));
        Assert.Equal(42, rule.Value<int>("future"));
        Box(card, "mod_barks_priority").Text = ""; Box(card, "mod_barks_chance").Text = "-2";
        Box(card, "mood").Text = " "; Box(card, "conditions").Text = "";
        rule = (JObject)Assert.Single(Export(w, Path.Combine(root, "cleared")));
        Assert.Null(rule["priority"]); Assert.Equal(0.0, rule.Value<double>("chance"));
        Assert.Null(rule["mood"]); Assert.Null(rule["conditions"]);
    });

    [Fact]
    public void InvalidConditionsAreReportedAndPreviousObjectIsKept() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'loaded',trigger:'Event',conditions:{safe:true},variant_pool:['line']}]");
        w.LoadBarksFrom(root);
        var card = Card(w);
        var conditions = Box(card, "conditions");
        conditions.Text = "{safe:false}";
        Assert.Empty(w.WriteBarksTo(Path.Combine(root, "valid")));
        conditions.Text = "[invalid]";
        var output = Path.Combine(root, "invalid");
        var invalid = w.WriteBarksTo(output);
        Assert.Equal(new[] { "loaded" }, invalid);
        Assert.False(JArray.Parse(File.ReadAllText(FileAt(output)))[0]["conditions"]!.Value<bool>("safe"));
        SetOverride(card);
        Assert.False(NewFields(card).IsVisible);
        Assert.Empty(w.WriteBarksTo(Path.Combine(root, "override")));
    });

    [Fact]
    public void FreshRuleExportedThenChangedToOverrideExportsOnlyOverlayFields() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Click(w, "mod_barks_add");
        var card = Card(w);
        NewRule(card, "my_rule", "Event", "hello");
        Box(card, "mod_barks_priority").Text = "9";
        Box(card, "conditions").Text = "{level_gte:10}";
        var original = (JObject)Assert.Single(Export(w, Path.Combine(root, "new")));
        Assert.Equal("Event", original.Value<string>("trigger"));
        Assert.Equal(9, original.Value<int>("priority"));
        Assert.Equal(10, original["conditions"]!.Value<int>("level_gte"));

        SetOverride(card);
        Box(card, "bark_override_id").Text = "Base.Id";
        var result = (JObject)Assert.Single(Export(w, Path.Combine(root, "override")));
        Assert.Equal(new[] { "id", "variant_pool" }, result.Properties().Select(p => p.Name));
        Assert.Equal("Base.Id", result.Value<string>("id"));
        Assert.Equal("hello", Assert.Single((JArray)result["variant_pool"]!).Value<string>());
    });

    [Fact]
    public void LoadedRuleChangedToOverrideKeepsBackingFields() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'loaded',trigger:'Event',conditions:{level_gte:10},future:42,variant_pool:['line']}]");
        w.LoadBarksFrom(root);
        var card = Card(w);
        SetOverride(card);
        // WPF's override box is its own box (:259-261), filled only for a loaded override: empty here.
        Assert.Equal("", Box(card, "bark_override_id").Text ?? "");
        Assert.Empty(w.WriteBarksTo(Path.Combine(root, "skipped")));
        Assert.False(File.Exists(FileAt(Path.Combine(root, "skipped"))));
        Box(card, "bark_override_id").Text = "loaded";
        var result = (JObject)Assert.Single(Export(w, Path.Combine(root, "override")));
        Assert.Equal("Event", result.Value<string>("trigger"));
        Assert.Equal(10, result["conditions"]!.Value<int>("level_gte"));
        Assert.Equal(42, result.Value<int>("future"));
        Assert.Equal("line", Assert.Single((JArray)result["variant_pool"]!).Value<string>());
    });

    [Theory]
    [InlineData("-3", "-7", -3, -7)]
    [InlineData("4", "-7", 4, -7)]
    [InlineData("4.5", "-2.5", 4, -2)]
    [InlineData("4", "-2.5", 4, -2)]
    public void LoadedIntegerSettingsRoundTripUnderSwedishCulture(string priority, string cooldown, int expectedPriority, int expectedCooldown) => Run((w, root) =>
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
            File.WriteAllText(FileAt(root), $"[{{id:'loaded',trigger:'Event',priority:{priority},cooldown_ms:{cooldown},variant_pool:['line']}}]");
            w.LoadBarksFrom(root);
            var result = (JObject)Assert.Single(Export(w, Path.Combine(root, "out")));
            Assert.Equal(expectedPriority, result.Value<int?>("priority"));
            Assert.Equal(expectedCooldown, result.Value<int?>("cooldown_ms"));
            var card = Card(w);
            Assert.Equal(expectedPriority.ToString(CultureInfo.InvariantCulture), Box(card, "mod_barks_priority").Text);
            Assert.Equal(expectedCooldown.ToString(CultureInfo.InvariantCulture), Box(card, "mod_barks_cooldown").Text);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    });

    [Theory]
    [InlineData("en", "Mood (comma-separated flavor words)", "e.g. teasing, soft")]
    [InlineData("fr", "Humeur (mots d'ambiance séparés par des virgules)", "p. ex. teasing, soft")]
    [InlineData("de", "Stimmung (durch Kommas getrennte Stimmungswörter)", "z. B. teasing, soft")]
    [InlineData("es", "Ánimo (palabras de ambiente separadas por comas)", "p. ej. teasing, soft")]
    [InlineData("it", "Umore (parole descrittive separate da virgole)", "es. teasing, soft")]
    [InlineData("ja", "雰囲気（カンマ区切りの表現）", "例: teasing, soft")]
    [InlineData("ko", "분위기 (쉼표로 구분한 표현)", "예: teasing, soft")]
    [InlineData("pt-BR", "Humor (palavras de ambiente separadas por vírgulas)", "ex. teasing, soft")]
    [InlineData("ru", "Настроение (слова через запятую)", "напр. teasing, soft")]
    [InlineData("zh-CN", "情绪（用逗号分隔的描述词）", "例如: teasing, soft")]
    public void MoodFieldShowsLocalizedFormatAndExample(string language, string label, string example) => Run((w, root) =>
    {
        var add = w.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Content, Loc.Get("mod_barks_add")));
        LocalizationManager.Instance.SetLanguage(language);
        Click(add);
        var mood = Box(Card(w), "mood");
        var fields = (StackPanel)mood.Parent!;
        Assert.Contains(fields.Children.OfType<TextBlock>(), t => t.Text == label);
        Assert.Equal(example, mood.PlaceholderText);
    });

    [Theory]
    [InlineData("priority")]
    [InlineData("cooldown_ms")]
    [InlineData("chance")]
    public void NullNumericFieldsLoadWithoutAbortingAndPreserveOverrides(string key) => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), $"[{{id:'overlay',{key}:null,variant_pool:['line']}},{{id:'new',trigger:'Event',{key}:null,variant_pool:['line']}}]");
        typeof(ModCreatorWindow).GetMethod("LoadSideFilesFrom", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object[] { root });
        Assert.Equal(2, Cards(w).Children.Count);
        var rules = Export(w, Path.Combine(root, "out"));
        Assert.Equal(JTokenType.Null, rules[0][key]!.Type);
        Assert.Null(rules[1][key]);
    });

    [Theory]
    [InlineData("priority", "'bad'")]
    [InlineData("priority", "2147483648")]
    [InlineData("cooldown_ms", "[]")]
    [InlineData("chance", "'bad'")]
    public void MalformedNumericFieldsStopBarkLoadLocallyAndKeepPriorCards(string key, string value) => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), $"[{{id:'good',trigger:'Event',variant_pool:['line']}},{{id:'bad',trigger:'Event',{key}:{value},variant_pool:['line']}},{{id:'later',trigger:'Event',variant_pool:['line']}}]");
        typeof(ModCreatorWindow).GetMethod("LoadSideFilesFrom", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object[] { root });
        Assert.Equal(2, Cards(w).Children.Count);
        Assert.Equal("good", Box(Card(w), "bark_id").Text);
        Assert.Equal("Barks: could not parse the mod's bark_rules.json", Status(w));   // WPF :631
    });

    [Fact]
    public void LoadedZeroFieldsMatchWpfPlaceholderAndChanceFormatting() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'loaded',trigger:'Event',priority:0,cooldown_ms:0,chance:1.0,variant_pool:['line']}]");
        w.LoadBarksFrom(root);
        var rule = (JObject)Assert.Single(Export(w, Path.Combine(root, "out")));
        Assert.Null(rule["priority"]); Assert.Null(rule["cooldown_ms"]);
        Assert.Equal(1.0, rule.Value<double>("chance"));
    });

    [Theory]
    [InlineData("priority", "0", false)]
    [InlineData("cooldown_ms", "0", false)]
    [InlineData("chance", "1.0", false)]
    [InlineData("priority", " 0 ", true)]
    [InlineData("cooldown_ms", " 0 ", true)]
    [InlineData("chance", " 1.0 ", true)]
    [InlineData("chance", "1", true)]
    public void NumericPlaceholderTextIsOmittedBeforeTrimming(string key, string value, bool present) => Run((w, root) =>
    {
        Click(w, "mod_barks_add");
        var card = Card(w);
        NewRule(card, "rule", "Event", "line");
        Box(card, key == "cooldown_ms" ? "mod_barks_cooldown" : "mod_barks_" + key).Text = value;
        var rule = (JObject)Assert.Single(Export(w, root));
        if (present) Assert.NotNull(rule[key]); else Assert.Null(rule[key]);
    });

    [Theory]
    [InlineData("repeatable", "'bad'")]
    [InlineData("scope", "[]")]
    [InlineData("mood", "[]")]
    [InlineData("id", "[]")]
    public void MalformedLoadedFieldsKeepTheCard(string key, string value) => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        var property = key == "id" ? $"id:{value}" : $"id:'bad',{key}:{value}";
        File.WriteAllText(FileAt(root), $"[{{{property},trigger:'Event',variant_pool:['line']}}]");
        w.LoadBarksFrom(root);
        Assert.Single(Cards(w).Children);
        Assert.Equal(Loc.Get("mod_barks_load_error"), Status(w));
    });

    /// <summary>WPF GetTextBoxValue: a box whose text is its hint reads as empty, a padded copy does not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExamplesAreEmptyOnlyBeforeTrimming(bool padded) => Run((w, root) =>
    {
        Click(w, "mod_barks_add");
        var card = Card(w);
        NewRule(card, "rule", "Event", "line");
        var mood = Box(card, "mood");
        var conditions = Box(card, "conditions");
        mood.Text = padded ? " " + mood.PlaceholderText + " " : mood.PlaceholderText;
        conditions.Text = padded ? " " + conditions.PlaceholderText + " " : conditions.PlaceholderText;
        var rule = (JObject)Assert.Single(Export(w, root));
        if (padded)
        {
            Assert.Equal(mood.PlaceholderText, rule.Value<string>("mood"));
            Assert.Equal(10, rule["conditions"]!.Value<int>("level_gte"));
        }
        else { Assert.Null(rule["mood"]); Assert.Null(rule["conditions"]); }
        // The same rule holds for the trigger box (WPF :509).
        Box(card, "bark_trigger").Text = Box(card, "bark_trigger").PlaceholderText;
        Assert.Empty(w.WriteBarksTo(Path.Combine(root, "hint")));
        Assert.False(File.Exists(FileAt(Path.Combine(root, "hint"))));
    });

    [Fact]
    public void BarkAudioLabelsAndAttachmentsRoundTrip() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'Rule',trigger:'Event',variant_pool:['text',{text:'missing',audio:'rule_1.mp3'}]}]");
        w.LoadBarksFrom(root);
        var variants = Variants(Card(w));
        var labels = variants.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.MaxWidth == 160).ToList();
        Assert.Equal("text only", labels[0].Text);
        Assert.Equal(FontStyle.Italic, labels[0].FontStyle);
        Assert.Equal("#ff606080", Hex(labels[0].Foreground));
        Assert.Equal("rule_1.mp3 (missing)", labels[1].Text);
        Assert.Equal(FontStyle.Normal, labels[1].FontStyle);
        Assert.Equal("#ffff9664", Hex(labels[1].Foreground));
        var source = Path.Combine(root, "input.mp3"); File.WriteAllText(source, "audio");
        Attach(w, 0, 0, source);
        Assert.Equal("rule_2.mp3", labels[0].Text);
        Assert.Equal("#ffffffff", Hex(labels[0].Foreground));
        var output = Path.Combine(root, "out");
        var rules = Export(w, output);
        Assert.Equal("rule_2.mp3", rules[0]["variant_pool"]![0]!["audio"]!.Value<string>());
        Assert.Equal("audio", File.ReadAllText(Path.Combine(Path.GetDirectoryName(FileAt(output))!, "rule_2.mp3")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(FileAt(output))!, "rule_1.mp3")));
    });

    /// <summary>WPF :437, :642-649: an attachment on an override card is named after the base rule it overrides.</summary>
    [Fact]
    public void OverrideAttachmentTakesTheOverriddenRulesName() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Click(w, "mod_barks_add");
        var card = Card(w);
        Box(card, "bark_id").Text = "ignored";
        SetOverride(card);
        Box(card, "bark_override_id").Text = "Base Rule";
        var source = Path.Combine(root, "x.mp3"); File.WriteAllText(source, "a");
        Attach(w, 0, 0, source);
        var rule = (JObject)Assert.Single(Export(w, root));
        Assert.Equal("base_rule_1.mp3", rule["variant_pool"]![0]!.Value<string>("audio"));
    });

    [Fact]
    public void LoadedBarkPreviewUsesSharedPanicStop() => Run((w, root) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        var clip = Path.Combine(Path.GetDirectoryName(FileAt(root))!, "clip.mp3");
        File.WriteAllText(clip, "audio");
        File.WriteAllText(FileAt(root), "[{id:'rule',trigger:'Event',variant_pool:[{text:'line',audio:'clip.mp3'}]}]");
        var old = ConditioningControlPanel.CoreAudio.PlayStoppableProvider;
        var stops = 0; string? played = null;
        ConditioningControlPanel.CoreAudio.PlayStoppableProvider = (path, _, _, _, _) => { played = path; return () => stops++; };
        try
        {
            w.LoadBarksFrom(root);
            var play = Named(Variants(Card(w)), "mod_event_preview");
            Assert.True(play.IsVisible);
            Click(play);
            Assert.Equal(clip, played);
            typeof(ModCreatorWindow).GetMethod("StopPreviewsForPanic", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
            Assert.Equal(1, stops);
            Click(play);
            Click(Named(Variants(Card(w)), "mod_barks_remove"));   // removing the playing line stops it
            Assert.Equal(2, stops);
        }
        finally { ConditioningControlPanel.CoreAudio.PlayStoppableProvider = old; }
    });

    [Fact]
    public void BarkAttachPickerIsWpfsAndOffersEveryMp3Case() => Run((w, root) =>
    {
        var path = Path.Combine(root, "clip.MP3"); File.WriteAllText(path, "audio");
        var file = DispatchProxy.Create<IStorageFile, NewEnhancementSourceTests.ItemProxy>();
        ((NewEnhancementSourceTests.ItemProxy)(object)file).PathValue = new Uri(path);
        var provider = DispatchProxy.Create<IStorageProvider, NewEnhancementSourceTests.PickerProxy>();
        var picker = (NewEnhancementSourceTests.PickerProxy)(object)provider; picker.Result = file;
        using var scope = NewEnhancementSourceTests.BindStorageProvider(new NewEnhancementSourceTests.Factory(provider));
        Directory.CreateDirectory(Path.GetDirectoryName(FileAt(root))!);
        File.WriteAllText(FileAt(root), "[{id:'Rule',trigger:'Event',variant_pool:['text']}]");
        w.Show();
        w.LoadBarksFrom(root);
        Click(Variants(Card(w)), "mod_event_attach");
        Dispatcher.UIThread.RunJobs();
        var options = Assert.IsType<FilePickerOpenOptions>(picker.Options);
        Assert.Equal("Select bark voiceline", options.Title);   // WPF :433
        var filter = Assert.Single(options.FileTypeFilter!);
        Assert.Equal("MP3 Audio", filter.Name);
        foreach (var name in new[] { "x.mp3", "x.mP3", "x.Mp3", "x.MP3" })
            Assert.Contains(filter.Patterns!, pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: false));
        Assert.DoesNotContain(filter.Patterns!, pattern => FileSystemName.MatchesSimpleExpression(pattern, "x.wav", ignoreCase: false));
        var output = Path.Combine(root, "out");
        var rules = Export(w, output);
        Assert.Equal("rule_1.mp3", rules[0]["variant_pool"]![0]!["audio"]!.Value<string>());
        Assert.Equal("audio", File.ReadAllText(Path.Combine(Path.GetDirectoryName(FileAt(output))!, "rule_1.mp3")));
    });

    /// <summary>E5-2 to E5-6, E5-9: the English a player reads in the section is WPF's, character for character.</summary>
    [Fact]
    public void SectionTextIsWpfsInEnglish() => Run((w, root) =>
    {
        w.BarkBaseManifestPath = Path.Combine(root, "absent.json");
        Assert.Equal("Reactive companion voicelines that fire on in-app events (bubble pops, level ups, feature opens...). " +
            "Each rule listens to a trigger and speaks one line from its variant pool. Text-only variants are valid " +
            "- they show as a speech bubble with no audio. You can add brand-new rules, or override a base rule's " +
            "lines while inheriting its trigger, mood and cooldown.", Loc.Get("mod_barks_text_help"));
        var add = w.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, "+ Add rule"));
        Click(add);
        var card = Card(w);
        var header = card.Children.OfType<DockPanel>().Single();
        Assert.Equal("Mode ", header.Children.OfType<TextBlock>().Single().Text);
        Assert.Equal(new object[] { "New rule", "Override base rule" }, Combo(card, "bark_mode").Items.Cast<object>().ToArray());
        var remove = Assert.IsType<IconLabel>(CardRemove(card).Content);
        Assert.Equal(("Remove", IconKind.Dismiss), (remove.Text, remove.Kind));
        Assert.Equal(new[] { "Rule id (unique, snake_case)", "Trigger (event that fires this bark)",
                             "Mood (comma-separated flavor words)", "Conditions (advanced, raw JSON object - leave empty for none)" },
            NewFields(card).Children.OfType<TextBlock>().Select(t => t.Text));
        var inline = NewFields(card).Children.OfType<StackPanel>().SelectMany(r => r.Children.OfType<TextBlock>()).Select(t => t.Text);
        Assert.Equal(new[] { "Priority", "Cooldown ms", "Chance 0-1", "Scope", "Class" }, inline);
        Assert.Equal("Repeatable", card.GetLogicalDescendants().OfType<CheckBox>().Single().Content);
        Assert.Equal(new[] { "e.g. my_custom_bark", "e.g. ChaosRunStarted", "0", "0", "1.0", "e.g. teasing, soft", "{ \"level_gte\": 10 }" },
            NewFields(card).GetLogicalDescendants().OfType<TextBox>().Select(b => b.PlaceholderText));
        Assert.Equal("Base rule to override (your variants replace its lines)", OverridePanel(card).Children.OfType<TextBlock>().Single().Text);
        Assert.Equal("base rule id", Box(card, "bark_override_id").PlaceholderText);
        Assert.Equal("Variant pool", card.Children.OfType<TextBlock>().Single().Text);
        Assert.Equal("+ Add variant", card.Children.OfType<Button>().Single().Content);
        var row = Variants(card).Children.OfType<StackPanel>().Single();
        Assert.Equal("Line text...", row.Children.OfType<TextBox>().Single().PlaceholderText);
        Assert.Equal("Attach mp3…", row.Children.OfType<Button>().First().Content);
        Assert.Equal("Play preview", ToolTip.GetTip(Named(row, "mod_event_preview")));
        Assert.Equal("text only", row.Children.OfType<TextBlock>().Single().Text);
    });

    /// <summary>E5-1 (Y48-R), E5-4, E5-5, E5-7, E5-9, E5-10, E5-11: sizes, colours and themes as WPF :91-463, :677-731.
    /// Still: z17-barks.png.</summary>
    [Fact]
    public void SectionLooksAsWpf() => Run((w, root) =>
    {
        var manifest = Path.Combine(root, "base.json");
        File.WriteAllText(manifest, "[{id:'pop_praise',trigger:'BubblePopped'},{id:'level_up',trigger:'LevelUp'}]");
        w.BarkBaseManifestPath = manifest;
        w.Width = 1100; w.Height = 1300;
        w.Show();
        Navigate(w);
        var dark = (ControlTheme)w.FindResource("DarkTextBox")!;
        var aero = (ControlTheme)w.FindResource("Aero2Button")!;
        var darkCombo = (ControlTheme)w.FindResource("DarkComboBoxStyle")!;
        var add = w.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.Get("mod_barks_add")));
        Assert.Same(aero, add.Theme);
        Assert.Equal((new Thickness(16, 8, 16, 8), 12d, new Thickness(1), new Thickness(0, 6, 0, 0), HorizontalAlignment.Left),
            (add.Padding, add.FontSize, add.BorderThickness, add.Margin, add.HorizontalAlignment));
        Assert.Equal("#ff2a2a4a", Hex(add.Background));
        Assert.Equal(Hex(add.Foreground), Hex(add.BorderBrush));
        Click(add); Click(add);
        var card = Card(w);
        NewRule(card, "pop_praise_extra", "BubblePopped", "Pop! Good girl~");
        Box(card, "mood").Text = "teasing, soft";
        Box(card, "conditions").Text = "{ \"level_gte\": 10 }";
        Click(card, "mod_barks_variant");
        Lines(card)[1].Text = "Another one";
        var second = Card(w, 1);
        SetOverride(second);
        Combo(second, "bark_id_picker").SelectedItem = "level_up";
        Lines(second)[0].Text = "Look at you go";

        // Every box is the Mod Creator dark box (WPF CreateDarkTextBox), never the head's input style.
        var boxes = Cards(w).GetLogicalDescendants().OfType<TextBox>().ToList();
        Assert.All(boxes, b => Assert.Same(dark, b.Theme));
        Assert.All(boxes, b => Assert.Equal(13, b.FontSize));
        Assert.Equal(260, Box(card, "bark_id").Width);
        Assert.Equal(240, Box(card, "bark_trigger").Width);
        Assert.Equal((60d, 80d, 60d), (Box(card, "mod_barks_priority").Width, Box(card, "mod_barks_cooldown").Width, Box(card, "mod_barks_chance").Width));
        Assert.All(new[] { "mod_barks_priority", "mod_barks_cooldown", "mod_barks_chance" }, t => Assert.Equal(new Thickness(6, 0, 0, 0), Box(card, t).Margin));
        Assert.Equal(260, Box(card, "mood").Width);
        var conditions = Box(card, "conditions");
        Assert.Equal((400d, 56d, true), (conditions.Width, conditions.Height, conditions.AcceptsReturn));
        Assert.Equal(new[] { "Consolas", "Courier New" }, conditions.FontFamily.FamilyNames);

        // Combos: DarkComboBoxStyle at 12 px, WPF widths and margins.
        var mode = Combo(card, "bark_mode");
        Assert.Equal((200d, 12d, new Thickness(6, 0, 0, 0)), (mode.Width, mode.FontSize, mode.Margin));
        var trigPick = Combo(card, "bark_trigger_picker");
        Assert.Equal((200d, new Thickness(8, 0, 0, 4)), (trigPick.Width, trigPick.Margin));
        Assert.Equal((100d, 110d), (Combo(card, "mod_barks_scope").Width, Combo(card, "mod_barks_class").Width));
        Assert.Equal(300d, Combo(second, "bark_id_picker").Width);
        Assert.All(Cards(w).GetLogicalDescendants().OfType<ComboBox>(), c => Assert.Same(darkCombo, c.Theme));

        // Inline labels #808080 12 px, the first flush left; Repeatable #C0C0C0 12 px.
        var numLabels = ((StackPanel)Box(card, "mod_barks_priority").Parent!).Children.OfType<TextBlock>().ToList();
        Assert.All(numLabels, l => Assert.Equal(("#ff808080", 12d), (Hex(l.Foreground), l.FontSize)));
        Assert.Equal(new[] { new Thickness(0), new Thickness(14, 0, 0, 0), new Thickness(14, 0, 0, 0) }, numLabels.Select(l => l.Margin));
        var repeatable = card.GetLogicalDescendants().OfType<CheckBox>().Single();
        Assert.Equal(("#ffc0c0c0", 12d), (Hex(repeatable.Foreground), repeatable.FontSize));

        // Card remove: red, 11 px, no border, stock Aero2.
        var remove = CardRemove(card);
        Assert.Same(aero, remove.Theme);
        Assert.Equal(("#ffff6464", 11d, new Thickness(0)), (Hex(remove.Foreground), remove.FontSize, remove.BorderThickness));
        var addVariant = card.Children.OfType<Button>().Single();
        Assert.Equal((11d, new Thickness(10, 4, 10, 4), new Thickness(0, 4, 0, 0)), (addVariant.FontSize, addVariant.Padding, addVariant.Margin));

        // Variant row (WPF :357-444).
        var row = Variants(card).Children.OfType<StackPanel>().First();
        var line = row.Children.OfType<TextBox>().Single();
        Assert.Equal((280d, new Thickness(0, 0, 6, 0)), (line.Width, line.Margin));
        var attach = row.Children.OfType<Button>().First();
        Assert.Same(aero, attach.Theme);
        Assert.Equal(("#ff323250", "#ffffffff", 10d, new Thickness(8, 4, 8, 4)), (Hex(attach.Background), Hex(attach.Foreground), attach.FontSize, attach.Padding));
        var label = row.Children.OfType<TextBlock>().Single();
        Assert.Equal((11d, 160d, new Thickness(6, 0, 0, 0), TextTrimming.CharacterEllipsis), (label.FontSize, label.MaxWidth, label.Margin, label.TextTrimming));
        var play = Named(row, "mod_event_preview");
        Assert.Equal((24d, 24d, 10d, "#ff64c864", new Thickness(4, 0, 0, 0)), (play.Width, play.Height, play.FontSize, Hex(play.Foreground), play.Margin));
        Assert.Equal(IconKind.Play, Assert.IsType<IconGlyph>(play.Content).Kind);
        var lineRemove = Named(row, "mod_barks_remove");
        Assert.Equal((20d, 20d, 9d, "#ffff6464", new Thickness(6, 0, 0, 0)), (lineRemove.Width, lineRemove.Height, lineRemove.FontSize, Hex(lineRemove.Foreground), lineRemove.Margin));
        Assert.Equal((IconKind.Dismiss, 9d), (Assert.IsType<IconGlyph>(lineRemove.Content).Kind, ((IconGlyph)lineRemove.Content!).Size));
        Assert.All(new[] { play, lineRemove }, b => Assert.Same(aero, b.Theme));

        for (var i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        // Y48-R: where the typed text starts inside the box (the DarkTextBox pads twice, as WPF's template does).
        var id = Box(card, "bark_id");
        var presenter = id.GetVisualDescendants().OfType<TextPresenter>().First();
        var textX = presenter.TranslatePoint(new Point(0, 0), id)!.Value.X;
        _out.WriteLine($"bark id box: text starts at {textX:0.0} px, box height {id.Bounds.Height:0.0} px");
        Assert.Equal(id.BorderThickness.Left + 2 * id.Padding.Left, textX, 1);

        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            HeadlessRendering.RenderLiveTree(w);
            using var frame = w.CaptureRenderedFrame();
            frame?.Save(Path.Combine(dir, "z17-barks.png"));
        }
    });

    [Fact]
    public void ConditionsEditorWrapsLongJson() => Run((w, root) =>
    {
        Click(w, "mod_barks_add");
        Assert.Equal(TextWrapping.Wrap, Box(Card(w), "conditions").TextWrapping);
    });
}
