using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using System.Text.RegularExpressions;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class ModCreatorWindow
    {
        // WPF ModCreatorWindow.TextList.cs:28-44, 106-265: a framed browser of the original texts, title with the
        // count, the help line, a 12 px search box with its #9A9AB8 overlay hint beside a SecondaryButton "Export
        // list", then a 240 px list on #1A1A2E: one row per text (12 px, cut with an ellipsis, the full text as its
        // tooltip) with its source in 10.5 px #9A9AB8 on the right, under pink bold group headers.
        private void AddOriginalTextBrowser(StackPanel stack)
        {
            try
            {
                var entries = ModTextCatalog.Build();
                var white = Brushes.White;
                var grey = Brush.Parse("#9A9AB8");
                var pink = Brush.Parse("#FF69B4");
                var browser = new StackPanel();
                var frame = new Border
                {
                    Background = Brush.Parse("#20203A"), BorderBrush = Brush.Parse("#353550"),
                    BorderThickness = new global::Avalonia.Thickness(1), CornerRadius = new global::Avalonia.CornerRadius(8),
                    Padding = new global::Avalonia.Thickness(10), Margin = new global::Avalonia.Thickness(0, 4, 0, 12), Child = browser
                };
                var title = new TextBlock { Foreground = white, FontSize = 13, FontWeight = FontWeight.SemiBold };
                browser.Children.Add(title);
                browser.Children.Add(new TextBlock { Text = Loc.Get("mod_text_browser_help"), FontSize = 11,
                    Foreground = grey, TextWrapping = TextWrapping.Wrap, Margin = new global::Avalonia.Thickness(0, 2, 0, 8) });
                // WPF ModCreatorWindow.TextList.cs:142-149: DarkTextBox at 12 px, padding 6,4; the hint is an overlay at
                // x 10 in #9A9AB8 that stays while the box is focused.
                var search = new TextBox
                {
                    Theme = DarkTextBoxTheme, FontSize = 12, Padding = new global::Avalonia.Thickness(6, 4, 6, 4),
                    PlaceholderText = Loc.Get("mod_text_search"), PlaceholderForeground = grey,
                };
                global::Avalonia.Automation.AutomationProperties.SetName(search, "Search original texts");
                ConditioningControlPanel.Avalonia.Controls.PlaceholderLook.SetLeft(search, 10);
                search.Classes.Add("hintStays");
                ModCreatorEditSignal.MarkPassive(search);
                var rows = new ListBox
                {
                    Height = 240,
                    Background = Brush.Parse("#1A1A2E"),
                    Foreground = white,
                    BorderThickness = new global::Avalonia.Thickness(0),
                };
                global::Avalonia.Automation.AutomationProperties.SetName(rows, "Original texts");
                ScrollViewer.SetHorizontalScrollBarVisibility(rows, global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
                rows.AddHandler(KeyDownEvent, (_, e) =>
                {
                    if (e.Key == Key.Enter && rows.SelectedItem is ListBoxItem { Tag: ModTextEntry entry })
                    { PickOriginalText(entry.Text); e.Handled = true; }
                }, RoutingStrategies.Tunnel);
                // WPF TextList.cs:152-157: SecondaryButton, padding 10,4, with its tooltip.
                var export = new Button
                {
                    Content = Loc.Get("mod_text_export"),
                    Theme = (ControlTheme)this.FindResource("SecondaryButton")!,
                    Padding = new global::Avalonia.Thickness(10, 4, 10, 4),
                    Margin = new global::Avalonia.Thickness(8, 0, 0, 0),
                };
                ToolTip.SetTip(export, "Save every original text as a .txt file for modders");
                ModCreatorEditSignal.MarkPassive(export);
                export.Click += async (_, _) => await ExportOriginalTexts(entries);
                var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new global::Avalonia.Thickness(0, 0, 0, 6) };
                Grid.SetColumn(export, 1);
                bar.Children.Add(search);
                bar.Children.Add(export);
                browser.Children.Add(bar);
                browser.Children.Add(rows);
                void Refresh()
                {
                    var matches = ModTextCatalog.Search(entries, search.Text, ShownLabels);
                    // WPF TextList.cs:129, 197-199: "Original texts (N)", and "(n of N)" while a search is typed.
                    title.Text = string.IsNullOrWhiteSpace(search.Text)
                        ? Loc.Get("mod_text_originals") + " (" + entries.Count + ")"
                        : Loc.Get("mod_text_originals") + " (" + Loc.GetF("mod_text_count", matches.Count, entries.Count) + ")";
                    rows.Items.Clear();
                    string? group = null;
                    foreach (var entry in matches)
                    {
                        if (entry.Group != group)
                        {
                            group = entry.Group;
                            // A WPF group header is not a list item: no item padding, never dimmed, never selected.
                            rows.Items.Add(new ListBoxItem
                            {
                                IsEnabled = false, Focusable = false, Opacity = 1, Padding = new global::Avalonia.Thickness(0), MinHeight = 0,
                                Content = new TextBlock
                                {
                                    Text = LocalizeTextGroup(group), Foreground = pink, FontWeight = FontWeight.Bold, FontSize = 12,
                                    Margin = new global::Avalonia.Thickness(2, 8, 0, 2),
                                },
                            });
                        }
                        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                        ToolTip.SetTip(line, entry.Text);
                        line.Children.Add(new TextBlock { Text = entry.Text, Foreground = white, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                        var source = new TextBlock
                        {
                            Text = LocalizeTextSource(entry.Source), Foreground = grey, FontSize = 10.5,
                            Margin = new global::Avalonia.Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                        };
                        Grid.SetColumn(source, 1);
                        line.Children.Add(source);
                        var item = new ListBoxItem { Tag = entry, Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                        item.AddHandler(PointerReleasedEvent, (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) PickOriginalText(entry.Text); }, RoutingStrategies.Bubble, true);
                        rows.Items.Add(item);
                    }
                }
                search.TextChanged += (_, _) => Refresh();
                Refresh();
                stack.Children.Add(frame);
            }
            catch (Exception ex)
            {
                // The manual replacement editor remains available when catalog creation fails.
                Log.Warning(ex, "Mod Creator original text browser unavailable");
            }
        }

        internal static string LocalizeTextGroup(string group) => group.StartsWith("Skill: ", StringComparison.Ordinal)
            ? Loc.GetF("mod_text_skill_group", group.Substring(7)) : Loc.Get("mod_text_meta_" + MetadataKey(group));

        internal static string LocalizeTextSource(string source) => source.StartsWith("rank title, level ", StringComparison.Ordinal)
            ? Loc.GetF("mod_text_rank_source", source.Substring(18).TrimEnd('+')) : Loc.Get("mod_text_meta_" + MetadataKey(source));

        // The browser shows translated group and source labels, so search them too.
        internal static string ShownLabels(ModTextEntry e) => LocalizeTextGroup(e.Group) + " " + LocalizeTextSource(e.Source);

        private static string MetadataKey(string value) => Regex.Replace(value.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

        private void PickOriginalText(string text)
        {
            var row = _textReplacements.FirstOrDefault(r => r.From.Text == text);
            if (row.From == null)
            {
                row = _textReplacements.LastOrDefault(r => string.IsNullOrWhiteSpace(r.From.Text) && string.IsNullOrWhiteSpace(r.To.Text));
                if (row.From == null)
                {
                    AddReplacementRow(text, "");
                    row = _textReplacements.Last();
                }
                else row.From.Text = text;
                NoteDraftEdit();
            }
            var target = row.To;
            Dispatcher.UIThread.Post(() => { target.BringIntoView(); target.Focus(); target.CaretIndex = target.Text?.Length ?? 0; });
        }

        private async Task ExportOriginalTexts(IReadOnlyList<ModTextEntry> entries)
        {
            try
            {
                // WPF TextList.cs:81-86.
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export original texts", SuggestedFileName = "ccp-original-texts.txt",
                    FileTypeChoices = new[] { new FilePickerFileType("Text files (*.txt)") { Patterns = new[] { "*.txt" } } }
                });
                if (file == null) return;
                await WriteOriginalTexts(file, entries);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Mod Creator original text export failed");
                // WPF TextList.cs:97: "Could not save the list: " and the reason, captioned "Export list".
                // The other languages still end on a full stop with no space; the reason follows after one.
                var lead = Loc.Get("mod_text_export_error");
                if (!lead.EndsWith(' ')) lead += " ";
                await MessageDialog.ShowAsync(this, Loc.Get("mod_text_export"), lead + ex.Message, MessageIcon.Warning);
            }
        }
        internal async Task WriteOriginalTexts(IStorageFile file, IReadOnlyList<ModTextEntry> entries)
        {
            await using (var stream = await file.OpenWriteAsync())
            {
                // OpenWriteAsync does not truncate; a shorter export would keep the old file's tail.
                stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(ModTextCatalog.ToExportText(entries, CoreReleaseContent.AppVersion, Loc.Get, LocalizeTextGroup));
            }
            _txtStatus.Text = Loc.GetF("mod_text_export_success", entries.Count, file.Name);
        }
    }
}
