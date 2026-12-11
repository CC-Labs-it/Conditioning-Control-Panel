using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// W3 Piece 1 — picker dialog shown when /api/enhancements/by-ht-url returns
    /// 2+ entries for the user's current HT video. Clicking a row dismisses the
    /// dialog and exposes the chosen entry via <see cref="SelectedEntry"/>; the
    /// caller is responsible for kicking off the download/open flow.
    ///
    /// Single-result lookups SKIP this dialog entirely — they go straight to
    /// the download path from the toast's "Use one" action.
    ///
    /// Keyboard model:
    ///   • Tab cycles through row borders + footer controls
    ///   • Enter or Space on a focused row selects it
    ///   • Esc / Close button dismisses without selecting (result = false)
    ///
    /// PORTED from ConditioningControlPanel/Dialogs/CataloguePickerDialog.xaml.cs. Deviations:
    ///  - WPF's <c>DialogResult</c> becomes <c>Close(bool)</c>, because Avalonia carries the result
    ///    through <c>ShowDialog&lt;bool?&gt;</c> (same shape as the ported TextEditorDialog).
    ///  - <c>MouseLeftButtonUp</c> -> <c>PointerReleased</c>, <c>MouseEnter/MouseLeave</c> ->
    ///    <c>PointerEntered/PointerExited</c>, <c>PreviewKeyDown</c> -> <c>KeyDown</c> with
    ///    <c>RoutingStrategies.Tunnel</c>.
    ///  - <c>WindowChromeHelper.ApplyDarkTitleBar</c> is a Win32 head service and is dropped:
    ///    the window has no system decorations to darken.
    ///  - WPF's <c>new BitmapImage(uri)</c> downloads the server's http(s) thumbnail_url on its own; Avalonia's
    ///    Bitmap takes a stream, so <see cref="BuildThumbnail"/> fetches it off the UI thread (guarded handler,
    ///    capped) and keeps the placeholder up until it lands, and for good when it fails.
    ///  - <see cref="CatalogueEntry"/> is the Core record (CCP.Core/Services/Catalogue/CatalogueLookup.cs).
    ///
    /// <para>Opened by <c>MainShellWindow.OpenCataloguePickerDialog</c> (MainShellWindow.DeeperTab.cs),
    /// the "pick one" action on the lookup toast; the selection is downloaded through Core
    /// <c>CatalogueLookup</c> and opened in the player. The lookup fires from WebHost's
    /// NavigationCompleted with the live URL (MainShellWindow.OnBrowserNavigationCompleted), as WPF
    /// does at MainWindow.Browser.cs:158.</para>
    /// </summary>
    public partial class CataloguePickerDialog : Window
    {
        public CatalogueEntry? SelectedEntry { get; private set; }

        /// <summary>The row whose "Send to headset" was pressed (a video with VR), instead of a download.</summary>
        public CatalogueEntry? HeadsetEntry { get; private set; }

        private readonly ItemsControl _entriesList;

        /// <summary>Render/design constructor: sample data so --render-view can draw the dialog.</summary>
        internal CataloguePickerDialog() : this(SampleEntries(), "ht-9f2c41") { }

        public CataloguePickerDialog(List<CatalogueEntry> entries, string? htVideoId)
        {
            AvaloniaXamlLoader.Load(this);

            _entriesList = this.FindControl<ItemsControl>("EntriesList")!;

            this.FindControl<TextBlock>("TxtSubtitle")!.Text =
                Loc.GetF("dialog_catalogue_picker_subtitle_fmt", entries.Count);

            // Browse all on web: deep-link to the catalogue filtered to this HT video. Falls back
            // to the unfiltered catalogue when we couldn't extract an id (defensive — won't happen
            // in practice since the dialog only opens for HT-eligible URLs). HyperlinkButton opens
            // it through the platform launcher, which is what Process.Start(UseShellExecute) did.
            this.FindControl<HyperlinkButton>("LinkBrowseWeb")!.NavigateUri = new Uri(
                string.IsNullOrEmpty(htVideoId)
                    ? "https://app.cclabs.app/catalogue"
                    : $"https://app.cclabs.app/catalogue?video={Uri.EscapeDataString(htVideoId)}");

            this.FindControl<Button>("BtnClose")!.Click += (_, _) =>
            {
                SelectedEntry = null;
                Close(false);
            };

            var rows = new List<Control>();
            foreach (var entry in entries)
                rows.Add(BuildEntryRow(entry));
            _entriesList.ItemsSource = rows;

            // Esc to dismiss (WPF got this from PreviewKeyDown plus IsCancel="True" on BtnClose;
            // Avalonia has neither, so one tunnelling handler covers both).
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    SelectedEntry = null;
                    Close(false);
                }
            }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        private IBrush Res(string key) => (IBrush)this.FindResource(key)!;

        private Border BuildEntryRow(CatalogueEntry entry)
        {
            // Whole row is one focusable, clickable Border with a faux button
            // role for screen readers. Inline thumbnail (left), text body (center),
            // metadata footer (bottom).
            var row = new Border
            {
                Background = Res("PanelBgBrush"),
                BorderBrush = Res("DeeperAccentTransparent40Brush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = true,
            };
            AutomationProperties.SetName(row,
                $"{entry.Title} {(string.IsNullOrEmpty(entry.RemixerName)
                    ? Loc.GetF("dialog_catalogue_picker_by_fmt", entry.CreatorName)
                    : Loc.GetF("dialog_catalogue_picker_remix_by_fmt", entry.RemixerName))}");

            row.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left) Select(entry);
            };
            row.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Space)
                {
                    e.Handled = true;
                    Select(entry);
                }
            };
            row.PointerEntered += (_, _) => row.Background = Res("DeeperAccentTransparent20Brush");
            row.PointerExited += (_, _) => row.Background = Res("PanelBgBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Thumbnail (or placeholder when the server didn't send one).
            grid.Children.Add(BuildThumbnail(entry));

            var textStack = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(textStack, 1);

            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Title) ? "Untitled" : entry.Title,
                Foreground = Res("TextLightBrush"),
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (entry.Vr != null)
            {
                // The VR tag beside the title, and a quiet "Send to headset" on the right (WPF CataloguePickerDialog).
                var titleRow = new DockPanel();
                var tag = new VrTag();
                DockPanel.SetDock(tag, Dock.Right);
                titleRow.Children.Add(tag);
                titleRow.Children.Add(title);
                textStack.Children.Add(titleRow);

                var send = new Button
                {
                    Name = "BtnSendToHeadset",
                    // TextBlock content: Avalonia's Button would read '_' in a label as an access key.
                    Content = new TextBlock { Text = Loc.Get("vr_picker_send"), FontWeight = FontWeight.SemiBold, Foreground = Res("TextLightBrush") },
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Brushes.Transparent,
                    BorderBrush = Res("DeeperAccentTransparent40Brush"),
                    BorderThickness = new Thickness(1),
                };
                send.Click += (_, e) =>
                {
                    e.Handled = true;
                    SendToHeadset(entry);
                };
                Grid.SetColumn(send, 2);
                grid.Children.Add(send);
            }
            else
            {
                textStack.Children.Add(title);
            }

            var byline = new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.RemixerName)
                    ? Loc.GetF("dialog_catalogue_picker_by_fmt", entry.CreatorName)
                    : Loc.GetF("dialog_catalogue_picker_remix_by_fmt", entry.RemixerName),
                Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xC0)),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
            };
            textStack.Children.Add(byline);

            if (!string.IsNullOrWhiteSpace(entry.Description))
            {
                var desc = new TextBlock
                {
                    Text = entry.Description,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 2, // WPF MaxHeight 38: ~2 lines at 13pt
                    Margin = new Thickness(0, 6, 0, 0),
                };
                textStack.Children.Add(desc);
            }

            if (entry.Tags != null && entry.Tags.Count > 0)
            {
                var tagWrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var tag in entry.Tags)
                {
                    tagWrap.Children.Add(new Border
                    {
                        Background = Res("DeeperAccentTransparent20Brush"),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(8, 2, 8, 2),
                        Margin = new Thickness(0, 0, 6, 4),
                        Child = new TextBlock
                        {
                            Text = tag,
                            FontSize = 11,
                            Foreground = Res("TextLightBrush"),
                        },
                    });
                }
                textStack.Children.Add(tagWrap);
            }

            // Footer row: view count + license, separated visually from body
            // copy by a thin gap.
            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0),
            };
            footer.Children.Add(new IconLabel
            {
                Kind = IconKind.Eye,
                Text = entry.ViewCount.ToString(),
                IconSize = 11,
                Spacing = 4,
                [TextElement.FontSizeProperty] = 11d,
                [TextElement.ForegroundProperty] = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0xA8)),
                Margin = new Thickness(0, 0, 14, 0),
            });
            footer.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.License)
                    ? Loc.Get("dialog_catalogue_picker_no_license")
                    : entry.License,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0xA8)),
            });
            textStack.Children.Add(footer);

            grid.Children.Add(textStack);
            row.Child = grid;
            return row;
        }

        /// <summary>The thumbnail's bytes (test seam). Null on any refusal or failure; the placeholder stays.</summary>
        internal static Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<byte[]?>> FetchThumbnail = GetThumbnailAsync;

        internal const int ThumbnailMaxBytes = 4 * 1024 * 1024;

        private static readonly System.Net.Http.HttpClient ThumbHttp =
            new(ConditioningControlPanel.Services.Deeper.UrlSafety.CreateGuardedHandler()) { Timeout = TimeSpan.FromSeconds(15) };

        private static async System.Threading.Tasks.Task<byte[]?> GetThumbnailAsync(Uri uri, System.Threading.CancellationToken token)
        {
            using var response = await ThumbHttp.GetAsync(uri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > ThumbnailMaxBytes) return null;
            await using var body = await response.Content.ReadAsStreamAsync(token);
            using var copy = new System.IO.MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(buffer, token)) > 0)
            {
                if (copy.Length + n > ThumbnailMaxBytes) return null;
                copy.Write(buffer, 0, n);
            }
            return copy.ToArray();
        }

        /// <summary>The fetch and decode of one row's thumbnail, once it has run (tests).</summary>
        internal readonly List<System.Threading.Tasks.Task> ThumbnailLoads = new();

        // Build the 80x50 thumbnail tile. WPF (CataloguePickerDialog.xaml.cs:194-225) shows the server's thumbnail_url
        // when it is an absolute http(s) URL and the placeholder for anything else (a storage path, nothing); it
        // applies no remote-media consent here (catalogue art, not the user's media), so neither does this.
        private Control BuildThumbnail(CatalogueEntry entry)
        {
            var container = new Border
            {
                Width = 80,
                Height = 50,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x2E)),
                BorderBrush = Res("DeeperAccentTransparent20Brush"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true,
            };

            container.Child = new IconGlyph
            {
                Kind = IconKind.Play,
                Variant = IconVariant.Filled,
                Size = 22,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x80)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (!string.IsNullOrWhiteSpace(entry.ThumbnailPath) &&
                Uri.TryCreate(entry.ThumbnailPath, UriKind.Absolute, out var thumbUri) &&
                (thumbUri.Scheme == Uri.UriSchemeHttp || thumbUri.Scheme == Uri.UriSchemeHttps))
                ThumbnailLoads.Add(LoadThumbnailAsync(container, thumbUri));
            return container;
        }

        /// <summary>Fetch and decode off the UI thread (80x50 tile, decoded 160 wide), then swap the placeholder for the
        /// picture; any failure keeps the placeholder (WPF falls through to it on a decode failure).</summary>
        private async System.Threading.Tasks.Task LoadThumbnailAsync(Border container, Uri uri)
        {
            global::Avalonia.Media.Imaging.Bitmap? bmp = null;
            try
            {
                bmp = await System.Threading.Tasks.Task.Run(async () =>
                {
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var bytes = await FetchThumbnail(uri, cts.Token).ConfigureAwait(false);
                    if (bytes == null || bytes.Length == 0) return null;
                    using var s = new System.IO.MemoryStream(bytes);
                    return global::Avalonia.Media.Imaging.Bitmap.DecodeToWidth(s, 160);
                });
            }
            catch (Exception ex)
            {
                // swallow: a thumbnail that cannot be fetched or read leaves the placeholder, as WPF's decode failure does
                Serilog.Log.Debug("CataloguePicker: thumbnail from {Host} failed: {Error}", uri.Host, ex.Message);
            }
            if (bmp == null) return;
            if (!IsVisible && PlatformImpl == null) { bmp.Dispose(); return; }   // the dialog closed meanwhile
            container.Child = new Image { Stretch = Stretch.UniformToFill, Source = bmp };
        }

        private void Select(CatalogueEntry entry)
        {
            SelectedEntry = entry;
            Close(true);
        }

        /// <summary>WPF "Send to headset": the row goes to the headset instead of a download.</summary>
        private void SendToHeadset(CatalogueEntry entry)
        {
            HeadsetEntry = entry;
            SelectedEntry = null;
            Close(true);
        }

        private static List<CatalogueEntry> SampleEntries() => new()
        {
            new CatalogueEntry("e1", "Spiral Descent — Deep Focus Mix",
                "A slow ten-minute induction layered over the original audio, with breath cues on the downbeat.",
                "velvet", null, new List<string> { "induction", "spiral", "slow" }, "CC BY-SA 4.0", 1842,
                "https://hypnotube.example/v/9f2c41", null, "https://app.cclabs.app/files/e1.ccp"),
            new CatalogueEntry("e2", "Spiral Descent — Trigger Remix",
                "Adds three keyword triggers and a shorter tail. Built on velvet's mix.",
                "velvet", "mirrorfade", new List<string> { "triggers", "remix" }, null, 613,
                "https://hypnotube.example/v/9f2c41", null, "https://app.cclabs.app/files/e2.ccp"),
            new CatalogueEntry("e3", "Quiet Version", "", "cinder", null,
                new List<string>(), "CC BY-NC 4.0", 97,
                "https://hypnotube.example/v/9f2c41", null, "https://app.cclabs.app/files/e3.ccp"),
        };
    }
}
