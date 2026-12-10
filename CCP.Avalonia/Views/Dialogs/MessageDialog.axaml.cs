using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// The head's message box, standing in for the WPF head's <c>MessageBox.Show</c>. A title, a
    /// message, and either OK alone or OK/Cancel.
    ///
    /// Deliberately not a MessageBox clone: no icon set, no button-set enum, no builder. The
    /// ported call sites only ever needed "tell them" and "ask them", which is the two statics.
    /// A caller wanting the checkbox-gated double confirm still uses <see cref="WarningDialog"/>.
    ///
    /// Cancel and the window X both answer false, matching <c>MessageBoxResult.Cancel</c>.
    /// </summary>
    public partial class MessageDialog : Window
    {
        /// <summary>Render/design constructor: sample data so --render-view can draw the dialog,
        /// with Cancel shown so the PNG proves both buttons. Internal, so no production caller
        /// can ship the sample.</summary>
        internal MessageDialog() : this(
            "Remove 3 phrases?",
            "The selected phrases will be removed from this companion. This cannot be undone.",
            showCancel: true)
        { }

        public MessageDialog(string title, string message, bool showCancel, bool defaultToCancel = false,
                             string? okText = null, string? cancelText = null)
        {
            InitializeComponent();

            Title = title;
            this.FindControl<TextBlock>("TxtTitle")!.Text = title;
            this.FindControl<TextBlock>("TxtMessage")!.Text = message;

            var ok = this.FindControl<Button>("BtnOk")!;
            var cancel = this.FindControl<Button>("BtnCancel")!;
            cancel.IsVisible = showCancel;
            cancel.Click += (_, _) => Close(false);
            ok.Click += (_, _) => Close(true);
            // WPF ShowStyledDialog's yes label (e.g. "Delete"). A new TextBlock, not .Text over the
            // {loc:Str} one, which a language change would undo.
            if (okText != null) ok.Content = new TextBlock { Text = okText };
            if (cancelText != null) cancel.Content = new TextBlock { Text = cancelText };

            // WPF's MessageBox.Show takes a defaultResult, and a guard prompt passes No so that
            // Enter keeps the guard. IsDefault lives on OK in the markup, so it has to MOVE, not
            // just lose focus: leaving it on OK would let Enter answer yes to the one question
            // where a stray keypress must not.
            if (showCancel && defaultToCancel)
            {
                ok.IsDefault = false;
                cancel.IsDefault = true;
                Opened += (_, _) => cancel.Focus();
            }
        }

        // WPF ShowStyledDialog places Yes before No and assigns neither default.
        internal void UseStyledYesNoOrder()
        {
            var yes = this.FindControl<Button>("BtnOk")!;
            var no = this.FindControl<Button>("BtnCancel")!;
            Grid.SetColumn(yes, 1);
            Grid.SetColumn(no, 3);
            yes.Margin = new Thickness(0, 0, 10, 0);
            no.Margin = default;
            yes.IsDefault = false;
            no.IsDefault = false;
        }

        /// <summary>Tells the user something. One OK button, so the result is true unless they
        /// dismissed the window with the X; a caller of this form normally ignores it.</summary>
        public static async Task<bool> ShowAsync(Window owner, string title, string message)
            => await new MessageDialog(title, message, showCancel: false).ShowDialogSafe<bool?>(owner) == true;

        /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt's failure half (Helpers/BrowserLauncher.cs:62-82):
        /// copy <paramref name="url"/> (a locked clipboard never suppresses the prompt), then say where it went.</summary>
        public static async Task ShowLinkCopiedAsync(Window owner, string url, string? purpose = null)
        {
            try { if (owner.Clipboard is { } c) await c.SetTextAsync(url); } catch { /* clipboard may be locked */ }
            var lead = string.IsNullOrEmpty(purpose)
                ? Loc.Get("msg_browser_no_default")
                : Loc.GetF("msg_browser_no_default_for", purpose);
            await ShowAsync(owner, Loc.Get("title_open_link_in_browser"),
                lead + Loc.GetF("msg_browser_link_copied", url));
        }

        /// <summary>Test seam: the launch half (ExternalOpener.OpenAsync, which already runs WPF's browser fallbacks).</summary>
        internal static System.Func<TopLevel?, string, Task<bool>> LaunchLink = Platform.ExternalOpener.OpenAsync;
        /// <summary>Test seam: the failure half (<see cref="ShowLinkCopiedAsync"/>).</summary>
        internal static System.Func<Window, string, string?, Task> LinkCopiedPrompt = ShowLinkCopiedAsync;
        /// <summary>True when the sandbox, not the browser, refused the link: no clipboard write and no prompt,
        /// as <c>SafeHyperlinkButton.Refused</c>. Test seam.</summary>
        internal static System.Func<string, bool> LinkRefused = url => !Platform.ExternalOpener.Allowed(url);

        /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt whole (Helpers/BrowserLauncher.cs:62-82): open
        /// <paramref name="url"/>; when no browser takes it, copy it and say so in a box owned by
        /// <paramref name="top"/>'s window. True when the browser opened.</summary>
        public static async Task<bool> OpenUrlOrPromptAsync(TopLevel? top, string? url, string? purpose = null)
        {
            if (string.IsNullOrWhiteSpace(url) || LinkRefused(url)) return false;
            if (await LaunchLink(top, url)) return true;
            if (top is Window owner) await LinkCopiedPrompt(owner, url, purpose);
            else
            {
                Serilog.Log.Warning("Could not open a link and no window to explain it in; copying it");
                try { if (top?.Clipboard is { } c) await c.SetTextAsync(url); } catch { /* clipboard may be locked */ }
            }
            return false;
        }

        /// <summary>Asks the user something. True only on OK - Cancel and the X both answer false.</summary>
        /// <param name="defaultToCancel">
        /// Puts Enter on Cancel instead of OK, for a question where the safe answer is "no": the
        /// port of a WPF <c>MessageBox.Show(..., MessageBoxResult.No)</c>. Leave it false for the
        /// rest, which defaulted to the first button.
        /// </param>
        public static async Task<bool> ConfirmAsync(Window owner, string title, string message,
                                                    bool defaultToCancel = false, string? okText = null,
                                                    string? cancelText = null)
            => await new MessageDialog(title, message, showCancel: true, defaultToCancel, okText, cancelText)
                .ShowDialogSafe<bool?>(owner) == true;

        /// <summary>WPF <c>MessageBoxButton.YesNoCancel</c>, in WPF's Yes/No/Cancel order.
        /// True = Yes, false = No, null = Cancel or the X.</summary>
        public static async Task<bool?> AskYesNoCancelAsync(Window owner, string title, string message)
        {
            var dialog = new MessageDialog(title, message, showCancel: true,
                okText: Loc.Get("btn_yes"));
            var ok = dialog.FindControl<Button>("BtnOk")!;
            var no = dialog.FindControl<Button>("BtnNo")!;
            var cancel = dialog.FindControl<Button>("BtnCancel")!;
            no.IsVisible = true;
            Grid.SetColumn(ok, 1);
            Grid.SetColumn(cancel, 3);
            ok.Margin = new Thickness(0, 0, 10, 0);
            cancel.Margin = default;
            var saidNo = false;
            no.Click += (_, _) => { saidNo = true; dialog.Close(false); };
            return await dialog.ShowDialogSafe<bool?>(owner) == true ? true : saidNo ? false : null;
        }
    }
}
