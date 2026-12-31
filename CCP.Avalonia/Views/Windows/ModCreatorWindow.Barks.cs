using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>
/// Barks panel for the mod creator, ported whole from WPF Windows/ModCreatorWindow.Barks.cs (audit e5 part A):
/// authors the mod-side <c>resources/sounds/companion_audio/bark_rules.json</c> that the bark loader merges over
/// the shipped manifest. Two card modes, picked in the card's Mode combo: NEW RULE (every field) and OVERRIDE
/// BASE RULE (id + variant_pool only, the rest inherits from the base rule). Each card keeps its raw
/// <see cref="JObject"/> as the backing store, so fields this form does not show (pool_ref) survive a load and
/// export. The English is WPF's: loc keys carry WPF's text in en.json, WPF literals with no key stay literals.
/// </summary>
public partial class ModCreatorWindow
{
    // ─── Barks state ─────────────────────────────────────────
    private StackPanel? _barkCardsPanel;
    private readonly List<BarkCardState> _barkCards = new();
    internal string BarkBaseManifestPath = ContentLocator.Resolve(Path.Combine(
        CompanionContentResolver.CompanionAudioRelativeDir, CompanionContentResolver.BarkRulesFileName));

    private sealed class BarkVariantRowState
    {
        public StackPanel Row = null!;
        public TextBox TextBox = null!;
        public TextBlock FileLabel = null!;
        public Button PlayButton = null!;
        /// <summary>Absolute path to copy the mp3 from on export. Null = no audio or missing source.</summary>
        public string? SourcePath;
        /// <summary>Filename referenced in JSON and written beside bark_rules.json.</summary>
        public string? TargetFileName;
    }

    private sealed class BarkCardState
    {
        public Border Card = null!;
        /// <summary>Raw backing rule object; unsurfaced fields round-trip through here.</summary>
        public JObject Json = new();
        public bool LoadedFromFile;
        public ComboBox ModeCombo = null!;
        public StackPanel NewFieldsPanel = null!;
        public StackPanel OverridePanel = null!;
        public TextBox IdBox = null!;
        public TextBox TriggerBox = null!;
        public TextBox PriorityBox = null!;
        public TextBox CooldownBox = null!;
        public TextBox ChanceBox = null!;
        public CheckBox RepeatableCheck = null!;
        public ComboBox ScopeCombo = null!;
        public ComboBox ClassCombo = null!;
        public TextBox MoodBox = null!;
        public TextBox ConditionsBox = null!;
        public ComboBox? OverrideIdCombo;   // present when the base manifest parsed
        public TextBox? OverrideIdBox;      // fallback when it did not
        public StackPanel VariantsPanel = null!;
        public readonly List<BarkVariantRowState> Variants = new();
        public bool IsOverride => ModeCombo.SelectedIndex == 1;
    }

    // ─── Section build ───────────────────────────────────────
    private void BuildBarksSection()
    {
        var stack = new StackPanel();
        CreateSectionPanel("barks").Child = stack;

        stack.Children.Add(CreateSectionHeader("Barks"));
        stack.Children.Add(CreateSectionDescription(Loc.Get("mod_barks_text_help")));

        _barkCardsPanel = new StackPanel();
        stack.Children.Add(_barkCardsPanel);

        var addRuleBtn = CreateBarkAccentButton(Loc.Get("mod_barks_add"));
        addRuleBtn.Margin = new Thickness(0, 6, 0, 0);
        addRuleBtn.Click += (_, _) => AddBarkRuleCard(null, null);
        stack.Children.Add(addRuleBtn);
    }

    /// <summary>WPF Barks.cs:98-125: the shipped manifest's triggers and ids for the pickers; an unreadable
    /// manifest leaves free text boxes. Read per card here so a test can point it elsewhere.</summary>
    internal static (string[] Triggers, string[] Ids) ReadBarkPickerItems(string path)
    {
        try
        {
            if (!File.Exists(path)) return (Array.Empty<string>(), Array.Empty<string>());
            var rules = JArray.Parse(File.ReadAllText(path)).OfType<JObject>().ToArray();
            string[] Values(string key) => rules.Select(r => r.Value<string>(key))
                .Where(v => !string.IsNullOrWhiteSpace(v)).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray();
            return (Values("trigger"), Values("id"));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException || ex is InvalidCastException || ex is FormatException)
        { return (Array.Empty<string>(), Array.Empty<string>()); }
    }

    // ─── Card ────────────────────────────────────────────────
    private BarkCardState AddBarkRuleCard(JObject? loaded, string? audioDir)
    {
        var (baseTriggers, baseRuleIds) = ReadBarkPickerItems(BarkBaseManifestPath);
        var card = new BarkCardState();
        var body = new StackPanel();
        card.Card = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#23233F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#35355A")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10),
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = body
        };

        // Header row: mode picker + remove (WPF :145-176; "✕ Remove" is the Fluent Dismiss icon, decision 2026-10-10).
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var removeBtn = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = new IconLabel { Kind = IconKind.Dismiss, Text = Loc.Get("mod_barks_remove"), Spacing = 4 },
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(255, 100, 100)),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        removeBtn.Click += (_, _) =>
        {
            StopBarkPreviewIn(card.Variants);
            _barkCardsPanel?.Children.Remove(card.Card);
            _barkCards.Remove(card);
        };
        DockPanel.SetDock(removeBtn, Dock.Right);
        header.Children.Add(removeBtn);

        header.Children.Add(new TextBlock
        {
            Text = "Mode ",
            Foreground = new SolidColorBrush(Color.FromRgb(128, 128, 128)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        card.ModeCombo = CreateBarkCombo(200, "New rule", Loc.Get("mod_barks_override"));
        card.ModeCombo.Tag = "bark_mode";
        card.ModeCombo.SelectedIndex = 0;
        header.Children.Add(card.ModeCombo);
        body.Children.Add(header);

        // ── New-rule fields ──
        card.NewFieldsPanel = new StackPanel();
        body.Children.Add(card.NewFieldsPanel);

        card.NewFieldsPanel.Children.Add(CreateFieldLabel(Loc.Get("mod_barks_id")));
        card.IdBox = CreateDarkTextBox(Loc.Get("mod_barks_id_example"));
        card.IdBox.Tag = "bark_id";
        card.IdBox.Width = 260;
        card.IdBox.LostFocus += (_, _) =>
        {
            var v = BarkValue(card.IdBox);
            if (!string.IsNullOrWhiteSpace(v)) SetTextBoxValue(card.IdBox, BarkSlug(v));
        };
        card.NewFieldsPanel.Children.Add(card.IdBox);

        card.NewFieldsPanel.Children.Add(CreateFieldLabel(Loc.Get("mod_barks_trigger")));
        var trigRow = new StackPanel { Orientation = Orientation.Horizontal };
        card.TriggerBox = CreateDarkTextBox(Loc.Get("mod_barks_trigger_example"));
        card.TriggerBox.Tag = "bark_trigger";
        card.TriggerBox.Width = 240;
        trigRow.Children.Add(card.TriggerBox);
        if (baseTriggers.Length > 0)
        {
            var trigPick = CreateBarkCombo(200, baseTriggers);
            trigPick.Tag = "bark_trigger_picker";
            trigPick.Margin = new Thickness(8, 0, 0, 4);
            trigPick.SelectionChanged += (_, _) =>
            {
                if (trigPick.SelectedItem is string t) SetTextBoxValue(card.TriggerBox, t);
            };
            trigRow.Children.Add(trigPick);
        }
        card.NewFieldsPanel.Children.Add(trigRow);

        // Numeric row: priority / cooldown / chance
        var numRow = new StackPanel { Orientation = Orientation.Horizontal };
        card.PriorityBox = AddBarkInlineField(numRow, "mod_barks_priority", "0", 60, first: true);
        card.CooldownBox = AddBarkInlineField(numRow, "mod_barks_cooldown", "0", 80);
        card.ChanceBox = AddBarkInlineField(numRow, "mod_barks_chance", "1.0", 60);
        card.NewFieldsPanel.Children.Add(numRow);

        // Enum row: repeatable / scope / class
        var enumRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        card.RepeatableCheck = new CheckBox
        {
            Content = Loc.Get("mod_barks_repeatable"),
            IsChecked = true,
            Foreground = new SolidColorBrush(Color.FromRgb(192, 192, 192)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        enumRow.Children.Add(card.RepeatableCheck);
        enumRow.Children.Add(CreateBarkInlineLabel(Loc.Get("mod_barks_scope")));
        card.ScopeCombo = CreateBarkCombo(100, "session", "tier", "lifetime");
        card.ScopeCombo.Tag = "mod_barks_scope";
        card.ScopeCombo.SelectedIndex = 0;
        enumRow.Children.Add(card.ScopeCombo);
        enumRow.Children.Add(CreateBarkInlineLabel(Loc.Get("mod_barks_class")));
        card.ClassCombo = CreateBarkCombo(110, "normal", "easter_egg", "safety");
        card.ClassCombo.Tag = "mod_barks_class";
        card.ClassCombo.SelectedIndex = 0;
        enumRow.Children.Add(card.ClassCombo);
        card.NewFieldsPanel.Children.Add(enumRow);

        card.NewFieldsPanel.Children.Add(CreateFieldLabel(Loc.Get("mod_barks_mood")));
        card.MoodBox = CreateDarkTextBox(Loc.Get("mod_barks_mood_example"));
        card.MoodBox.Tag = "mood";
        card.MoodBox.Width = 260;
        card.NewFieldsPanel.Children.Add(card.MoodBox);

        card.NewFieldsPanel.Children.Add(CreateFieldLabel(Loc.Get("mod_barks_conditions")));
        card.ConditionsBox = CreateDarkTextBox("{ \"level_gte\": 10 }", multiline: true, height: 56);
        card.ConditionsBox.Tag = "conditions";
        card.ConditionsBox.Width = 400;
        card.ConditionsBox.FontFamily = new FontFamily("Consolas, Courier New");
        card.NewFieldsPanel.Children.Add(card.ConditionsBox);

        // ── Override fields ──
        card.OverridePanel = new StackPanel { IsVisible = false };
        body.Children.Add(card.OverridePanel);
        card.OverridePanel.Children.Add(CreateFieldLabel("Base rule to override (your variants replace its lines)"));
        if (baseRuleIds.Length > 0)
        {
            card.OverrideIdCombo = CreateBarkCombo(300, baseRuleIds);
            card.OverrideIdCombo.Tag = "bark_id_picker";
            card.OverridePanel.Children.Add(card.OverrideIdCombo);
        }
        else
        {
            card.OverrideIdBox = CreateDarkTextBox(Loc.Get("mod_barks_base_id_hint"));
            card.OverrideIdBox.Tag = "bark_override_id";
            card.OverrideIdBox.Width = 300;
            card.OverridePanel.Children.Add(card.OverrideIdBox);
        }

        card.ModeCombo.SelectionChanged += (_, _) =>
        {
            card.NewFieldsPanel.IsVisible = !card.IsOverride;
            card.OverridePanel.IsVisible = card.IsOverride;
        };

        // ── Variant pool ──
        body.Children.Add(CreateSubHeader(Loc.Get("mod_barks_line")));
        card.VariantsPanel = new StackPanel();
        body.Children.Add(card.VariantsPanel);
        var addVariantBtn = CreateBarkAccentButton(Loc.Get("mod_barks_variant"));
        addVariantBtn.FontSize = 11;
        addVariantBtn.Padding = new Thickness(10, 4, 10, 4);
        addVariantBtn.Margin = new Thickness(0, 4, 0, 0);
        addVariantBtn.Click += (_, _) => AddBarkVariantRow(card, "", null, null);
        body.Children.Add(addVariantBtn);

        _barkCards.Add(card);
        _barkCardsPanel?.Children.Add(card.Card);

        if (loaded != null) PopulateBarkCard(card, loaded, audioDir);
        else AddBarkVariantRow(card, "", null, null); // start with one empty line

        return card;
    }

    private void PopulateBarkCard(BarkCardState card, JObject loaded, string? audioDir)
    {
        card.Json = (JObject)loaded.DeepClone();
        card.LoadedFromFile = true;
        var id = loaded.Value<string>("id") ?? "";

        // A pool-only overlay (no trigger field) is an override of a base rule.
        bool isOverride = loaded["trigger"] == null;
        card.ModeCombo.SelectedIndex = isOverride ? 1 : 0;
        card.NewFieldsPanel.IsVisible = !isOverride;
        card.OverridePanel.IsVisible = isOverride;

        if (isOverride)
        {
            if (card.OverrideIdCombo != null)
            {
                var match = card.OverrideIdCombo.Items.OfType<string>()
                    .FirstOrDefault(b => string.Equals(b, id, StringComparison.OrdinalIgnoreCase));
                if (match != null) card.OverrideIdCombo.SelectedItem = match;
                else { card.OverrideIdCombo.Items.Add(id); card.OverrideIdCombo.SelectedItem = id; }
            }
            else if (card.OverrideIdBox != null)
            {
                SetTextBoxValue(card.OverrideIdBox, id);
            }
        }

        SetTextBoxValue(card.IdBox, id);
        SetTextBoxValue(card.TriggerBox, loaded.Value<string>("trigger") ?? "");
        // WPF reads these with Value<int>/Value<double>, which throws on a JSON null and stops the whole bark
        // load (WPF defect, not ported): a null reads as absent here and the null stays in the backing store.
        SetTextBoxValue(card.PriorityBox, loaded.Value<int?>("priority")?.ToString(CultureInfo.InvariantCulture) ?? "");
        SetTextBoxValue(card.CooldownBox, loaded.Value<int?>("cooldown_ms")?.ToString(CultureInfo.InvariantCulture) ?? "");
        SetTextBoxValue(card.ChanceBox, loaded.Value<double?>("chance")?.ToString(CultureInfo.InvariantCulture) ?? "");
        card.RepeatableCheck.IsChecked = loaded.Value<bool?>("repeatable") ?? true;
        SelectBarkComboValue(card.ScopeCombo, loaded.Value<string>("scope") ?? "session");
        SelectBarkComboValue(card.ClassCombo, loaded.Value<string>("class") ?? "normal");
        SetTextBoxValue(card.MoodBox, loaded.Value<string>("mood") ?? "");
        if (loaded["conditions"] is JObject cond)
            SetTextBoxValue(card.ConditionsBox, cond.ToString(Formatting.Indented));

        if (loaded["variant_pool"] is JArray pool)
        {
            foreach (var token in pool)
            {
                if (token.Type == JTokenType.String)
                {
                    AddBarkVariantRow(card, token.Value<string>() ?? "", null, null);
                }
                else if (token is JObject vo)
                {
                    var text = (string?)(vo["text"] ?? vo["display"]) ?? "";
                    var audio = (string?)(vo["audio"] ?? vo["file"]);
                    if (string.IsNullOrWhiteSpace(audio))
                    {
                        AddBarkVariantRow(card, text, null, null);
                    }
                    else
                    {
                        // Re-link to the mp3 in the same folder; missing → keep the name, flag it. Stricter than
                        // WPF: a name that is not a bare file name ("../x.mp3") never links outside the folder.
                        var src = audioDir != null && IsBareBarkFileName(audio) ? Path.Combine(audioDir, audio) : null;
                        AddBarkVariantRow(card, text, audio, src != null && File.Exists(src) ? src : null);
                    }
                }
            }
        }
        if (card.Variants.Count == 0) AddBarkVariantRow(card, "", null, null);
    }

    // ─── Variant rows ────────────────────────────────────────
    private void AddBarkVariantRow(BarkCardState card, string text, string? targetFileName, string? sourcePath)
    {
        var row = new BarkVariantRowState { TargetFileName = targetFileName, SourcePath = sourcePath };
        row.Row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };

        row.TextBox = CreateDarkTextBox(Loc.Get("mod_barks_line_example"));
        row.TextBox.Width = 280;
        row.TextBox.Margin = new Thickness(0, 0, 6, 0);
        if (!string.IsNullOrEmpty(text)) SetTextBoxValue(row.TextBox, text);
        row.Row.Children.Add(row.TextBox);

        var attachBtn = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = Loc.Get("mod_event_attach"),
            Background = new SolidColorBrush(Color.FromRgb(50, 50, 80)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 10,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Row.Children.Add(attachBtn);

        row.FileLabel = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 128)),
            FontSize = 11,
            FontStyle = FontStyle.Italic,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            MaxWidth = 160,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        row.Row.Children.Add(row.FileLabel);

        // "▶" is the Fluent Play icon (decision 2026-10-10); size, colour and tooltip are WPF's.
        row.PlayButton = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = new IconGlyph { Kind = IconKind.Play, Variant = IconVariant.Filled, Size = 10 },
            [AutomationProperties.NameProperty] = Loc.Get("mod_event_preview"),
            Width = 24, Height = 24,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 200, 100)),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        ToolTip.SetTip(row.PlayButton, Loc.Get("mod_event_preview"));
        row.PlayButton.Click += (_, _) =>
        {
            if (row.SourcePath != null) ToggleAudioPreview(row.SourcePath, row.PlayButton);
        };
        row.Row.Children.Add(row.PlayButton);

        // "✕" is the Fluent Dismiss icon; the accessible name is an extra WPF's glyph button lacks.
        var removeBtn = new Button
        {
            Theme = Aero2ButtonTheme,
            Content = new IconGlyph { Kind = IconKind.Dismiss, Size = 9 },
            [AutomationProperties.NameProperty] = Loc.Get("mod_barks_remove"),
            Width = 20, Height = 20,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(255, 100, 100)),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 9,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        removeBtn.Click += (_, _) =>
        {
            StopBarkPreviewIn(new[] { row });
            card.VariantsPanel.Children.Remove(row.Row);
            card.Variants.Remove(row);
        };
        row.Row.Children.Add(removeBtn);

        attachBtn.Click += async (_, _) =>
        {
            // WPF "MP3 Audio|*.mp3". Avalonia filters are case-sensitive on Linux, so every case of the extension.
            var picked = await PickFilesAsync("Select bark voiceline", new[] { "*.mp3", "*.mP3", "*.Mp3", "*.MP3" }, false, "MP3 Audio");
            if (picked.Count == 0 || !card.Variants.Contains(row)) return;
            AttachBarkAudio(card, row, picked[0]);
        };

        UpdateBarkVariantFileLabel(row);
        card.Variants.Add(row);
        card.VariantsPanel.Children.Add(row.Row);
    }

    /// <summary>WPF Barks.cs:431-439: a new attachment gets a collision-free name derived from the rule id.</summary>
    private void AttachBarkAudio(BarkCardState card, BarkVariantRowState row, string source)
    {
        StopBarkPreviewIn(new[] { row });
        row.SourcePath = source;
        row.TargetFileName = NextBarkAudioName(GetBarkCardId(card));
        UpdateBarkVariantFileLabel(row);
    }

    private static void UpdateBarkVariantFileLabel(BarkVariantRowState row)
    {
        if (row.TargetFileName == null)
        {
            row.FileLabel.Text = Loc.Get("mod_barks_text_only");
            row.FileLabel.FontStyle = FontStyle.Italic;
            row.FileLabel.Foreground = new SolidColorBrush(Color.FromRgb(96, 96, 128));
            row.PlayButton.IsVisible = false;
            return;
        }
        bool missing = row.SourcePath == null || !File.Exists(row.SourcePath);
        row.FileLabel.Text = missing ? Loc.GetF("mod_mantra_missing_fmt", row.TargetFileName) : row.TargetFileName;
        row.FileLabel.FontStyle = FontStyle.Normal;
        row.FileLabel.Foreground = missing
            ? new SolidColorBrush(Color.FromRgb(255, 150, 100))
            : Brushes.White;
        row.PlayButton.IsVisible = !missing;
    }

    /// <summary>Collision-free target filename for a freshly attached mp3: {ruleId}_{n}.mp3.</summary>
    private string NextBarkAudioName(string ruleId)
    {
        var baseId = string.IsNullOrWhiteSpace(ruleId) ? "bark" : BarkSlug(ruleId);
        var taken = new HashSet<string>(
            _barkCards.SelectMany(c => c.Variants)
                      .Where(v => v.TargetFileName != null)
                      .Select(v => v.TargetFileName!),
            StringComparer.OrdinalIgnoreCase);
        for (int n = 1; ; n++)
        {
            var name = $"{baseId}_{n}.mp3";
            if (!taken.Contains(name)) return name;
        }
    }

    /// <summary>WPF leaves a removed row's preview playing with no button left to stop it (WPF defect, not
    /// ported): stop it when the row or card that owns the playing button goes.</summary>
    private void StopBarkPreviewIn(IEnumerable<BarkVariantRowState> rows)
    {
        if (_activePlayButton != null && rows.Any(r => r.PlayButton == _activePlayButton)) StopAudioPreview();
    }

    // ─── Export ──────────────────────────────────────────────
    /// <returns>The rule ids whose Conditions JSON did not parse; the export path shows WPF's warning for them.</returns>
    internal List<string> WriteBarksTo(string resourcesDir)
    {
        var badConditions = new List<string>();
        if (_barkCards.Count == 0) return badConditions;

        var arr = new JArray();
        var copies = new List<(string Source, string Target)>();
        var skipped = new List<string>();

        foreach (var card in _barkCards)
        {
            var id = GetBarkCardId(card);
            if (string.IsNullOrWhiteSpace(id)) { skipped.Add(Loc.Get("mod_barks_no_id")); continue; }

            var cardCopies = new List<(string Source, string Target)>();
            var pool = BuildBarkVariantPool(card, cardCopies);
            var o = card.Json;

            if (card.IsOverride)
            {
                if (pool.Count == 0) { skipped.Add(id); continue; }
                if (!card.LoadedFromFile) o.RemoveAll(); // fresh override: emit only {id, variant_pool}
                o["id"] = id;
                o["variant_pool"] = pool;
            }
            else
            {
                var trigger = BarkValue(card.TriggerBox).Trim();
                if (string.IsNullOrEmpty(trigger)) { skipped.Add(id); continue; }
                o["id"] = id;
                o["trigger"] = trigger;
                // Only emit numeric fields the author actually filled in, so a loaded
                // rule that omitted them round-trips without gaining explicit zeros.
                SetBarkIntField(o, "priority", card.PriorityBox);
                SetBarkIntField(o, "cooldown_ms", card.CooldownBox);

                var chanceText = BarkValue(card.ChanceBox).Trim();
                if (double.TryParse(chanceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var chance))
                    o["chance"] = Math.Clamp(chance, 0.0, 1.0);
                else
                    o.Remove("chance");

                o["repeatable"] = card.RepeatableCheck.IsChecked == true;
                o["scope"] = card.ScopeCombo.SelectedItem as string ?? "session";
                o["class"] = card.ClassCombo.SelectedItem as string ?? "normal";

                var mood = BarkValue(card.MoodBox).Trim();
                if (mood.Length > 0) o["mood"] = mood; else o.Remove("mood");

                var condText = BarkValue(card.ConditionsBox).Trim();
                if (condText.Length == 0)
                {
                    o.Remove("conditions");
                }
                else
                {
                    try { o["conditions"] = JObject.Parse(condText); }
                    catch (JsonException) { badConditions.Add(id); } // keep whatever the backing store had
                }

                if (pool.Count > 0) o["variant_pool"] = pool;
                else o.Remove("variant_pool");
                if (pool.Count == 0 && string.IsNullOrWhiteSpace(o.Value<string>("pool_ref")))
                {
                    skipped.Add(id);
                    continue;
                }
            }

            arr.Add(o.DeepClone());
            copies.AddRange(cardCopies);
        }

        if (arr.Count == 0)
        {
            if (skipped.Count > 0)
                _txtStatus.Text = $"Barks: nothing exported ({skipped.Count} incomplete rule(s) skipped)";
            return badConditions;
        }

        var dir = Path.Combine(resourcesDir, "sounds", "companion_audio");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, CompanionContentResolver.BarkRulesFileName), arr.ToString(Formatting.Indented));

        foreach (var (source, target) in copies.DistinctBy(c => c.Target, StringComparer.OrdinalIgnoreCase))
        {
            // Stricter than WPF: a target is a bare file name inside the audio folder, never a path out of it.
            if (!IsBareBarkFileName(target)) continue;
            var dest = Path.Combine(dir, target);
            try { if (Path.GetFullPath(source) != Path.GetFullPath(dest)) File.Copy(source, dest, overwrite: true); }
            catch (IOException) { /* unreadable source: JSON still references the name */ }
            catch (UnauthorizedAccessException) { }
        }

        var notes = new List<string>();
        if (skipped.Count > 0) notes.Add(Loc.GetF("mod_barks_skipped", skipped.Count, string.Join(", ", skipped)));
        if (badConditions.Count > 0)
            notes.Add((notes.Count == 0 ? "Barks: " : "") + $"invalid conditions dropped on {string.Join(", ", badConditions)}");
        if (notes.Count > 0) _txtStatus.Text = string.Join("; ", notes);
        return badConditions;
    }

    /// <summary>
    /// Build variant_pool JSON: object {text, audio} for voiced lines, bare string for
    /// text-only (both shapes are accepted by BarkVariantJsonConverter.ReadJson).
    /// </summary>
    private static JArray BuildBarkVariantPool(BarkCardState card, List<(string Source, string Target)> copies)
    {
        var pool = new JArray();
        foreach (var v in card.Variants)
        {
            var text = BarkValue(v.TextBox).Trim();
            if (text.Length == 0 && v.TargetFileName == null) continue; // empty row

            if (v.TargetFileName != null)
            {
                pool.Add(new JObject { ["text"] = text, ["audio"] = v.TargetFileName });
                if (v.SourcePath != null && File.Exists(v.SourcePath))
                    copies.Add((v.SourcePath, v.TargetFileName));
            }
            else
            {
                pool.Add(new JValue(text));
            }
        }
        return pool;
    }

    // ─── Import ──────────────────────────────────────────────
    internal void LoadBarksFrom(string resourcesDir)
    {
        ClearBarksSection();
        var dir = Path.Combine(resourcesDir, "sounds", "companion_audio");
        var path = Path.Combine(dir, CompanionContentResolver.BarkRulesFileName);
        if (!File.Exists(path)) return;

        try
        {
            var arr = JArray.Parse(File.ReadAllText(path));
            foreach (var obj in arr.OfType<JObject>())
                AddBarkRuleCard(obj, dir);
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException
                                   || ex is FormatException || ex is InvalidCastException || ex is OverflowException || ex is ArgumentException)
        {
            Log.Warning(ex, "ModCreator: failed to load bark_rules.json from {Path}", path);
            _txtStatus.Text = Loc.Get("mod_barks_load_error");
        }
    }

    internal void ClearBarksSection()
    {
        StopBarkPreviewIn(_barkCards.SelectMany(c => c.Variants));
        _barkCards.Clear();
        _barkCardsPanel?.Children.Clear();
    }

    // ─── Helpers ─────────────────────────────────────────────
    private string GetBarkCardId(BarkCardState card)
    {
        if (card.IsOverride)
        {
            if (card.OverrideIdCombo != null) return card.OverrideIdCombo.SelectedItem as string ?? "";
            return BarkValue(card.OverrideIdBox).Trim();
        }
        return BarkSlug(BarkValue(card.IdBox));
    }

    private static string BarkSlug(string s) =>
        Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

    /// <summary>WPF GetTextBoxValue (ModCreatorWindow.xaml.cs:513-518): WPF's hint is the box's own text, so a
    /// box whose text equals its hint reads as empty. The same rule here, against the real placeholder.</summary>
    private static string BarkValue(TextBox? tb) =>
        tb == null || tb.Text == tb.PlaceholderText ? "" : tb.Text ?? "";

    private static bool IsBareBarkFileName(string name) =>
        name.Length > 0 && name == Path.GetFileName(name) && !name.Contains('\\') && !name.Contains('/') && name != "." && name != "..";

    private static void SetBarkIntField(JObject o, string field, TextBox box)
    {
        var text = BarkValue(box).Trim();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            o[field] = v;
        else
            o.Remove(field);
    }

    private static void SelectBarkComboValue(ComboBox combo, string value)
    {
        foreach (var item in combo.Items)
        {
            if (item is string s && string.Equals(s, value?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    /// <summary>WPF Barks.cs:677-693: the app's DarkComboBoxStyle at 12 px, 6 px from what it follows.</summary>
    private ComboBox CreateBarkCombo(double width, params string[] items)
    {
        var combo = new ComboBox
        {
            Width = width,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        if (this.TryFindResource("DarkComboBoxStyle", out var dark) && dark is ControlTheme theme)
            combo.Theme = theme;
        foreach (var item in items) combo.Items.Add(item);
        return combo;
    }

    /// <summary>WPF Barks.cs:695-710: an unstyled (stock Aero2) button in the mod's accent.</summary>
    private Button CreateBarkAccentButton(string content)
    {
        var accent = BrushFromHex(AccentColorHex);
        return new Button
        {
            Theme = Aero2ButtonTheme,
            Content = content,
            Background = new SolidColorBrush(Color.Parse("#2A2A4A")),
            Foreground = accent,
            BorderThickness = new Thickness(1),
            BorderBrush = accent,
            Padding = new Thickness(16, 8, 16, 8),
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left
        };
    }

    private static TextBlock CreateBarkInlineLabel(string text) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromRgb(128, 128, 128)),
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(14, 0, 0, 0)
    };

    private TextBox AddBarkInlineField(StackPanel row, string labelKey, string placeholder, double width, bool first = false)
    {
        var lbl = CreateBarkInlineLabel(Loc.Get(labelKey));
        if (first) lbl.Margin = new Thickness(0, 0, 0, 0);
        row.Children.Add(lbl);
        var box = CreateDarkTextBox(placeholder);
        box.Tag = labelKey;
        box.Width = width;
        box.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(box);
        return box;
    }
}
