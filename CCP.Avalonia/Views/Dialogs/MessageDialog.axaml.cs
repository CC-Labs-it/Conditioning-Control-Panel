using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>
    /// The head's message box, standing in for the WPF head's <c>MessageBox.Show</c>. A title, a
    /// message, the twin's <c>MessageBoxImage</c> (<see cref="MessageIcon"/>), and the twin's button
    /// set in the native box's order: OK, OK/Cancel, Yes/No (<see cref="AskYesNoAsync"/>) or
    /// Yes/No/Cancel. A caller wanting the checkbox-gated double confirm still uses <see cref="WarningDialog"/>.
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

        /// <summary>The WPF <c>MessageBoxImage</c> this box carries (None when the WPF twin passed none).</summary>
        internal MessageIcon Icon { get; }

        public MessageDialog(string title, string message, bool showCancel, bool defaultToCancel = false,
                             string? okText = null, string? cancelText = null,
                             MessageIcon icon = MessageIcon.None)
        {
            InitializeComponent();

            Title = title;
            this.FindControl<TextBlock>("TxtTitle")!.Text = title;
            this.FindControl<TextBlock>("TxtMessage")!.Text = message;

            Icon = icon;
            if (icon != MessageIcon.None)
            {
                this.FindControl<Panel>("IconHost")!.IsVisible = true;
                this.FindControl<Panel>("Icon" + icon)!.IsVisible = true;
                // The native box sounds its icon's system event as it opens (MB_ICONASTERISK and
                // friends through MessageBeep); the same alert here, on Windows, in a real launch only.
                Opened += (_, _) => Chime(icon);
            }

            var ok = this.FindControl<Button>("BtnOk")!;
            var cancel = this.FindControl<Button>("BtnCancel")!;
            cancel.IsVisible = showCancel;
            if (!showCancel) ok.Margin = default;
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

            // The native OK/Cancel box answers Escape with Cancel (IDCANCEL). Its Yes/No box has no cancel
            // answer, and a relabelled (styled) box assigns none, so only the plain OK/Cancel set takes it.
            if (showCancel && okText == null && cancelText == null) cancel.IsCancel = true;
            // The native OK-only box closes on Escape with OK (IDOK); an OK-only box asks nothing.
            if (!showCancel && okText == null) ok.IsCancel = true;
        }

        /// <summary>A consent ask (webcam, microphone, remote media, Autonomy) or a deletion / reset confirm:
        /// the twin's Yes/No box and icon, guarded. No is the default and the cancel button, so Enter, Escape,
        /// the X and a lost owner all answer No; only a click on Yes consents. Where WPF's box defaulted to Yes
        /// this is stricter on purpose (docs/avalonia-decisions.html, "Consent and deletion asks default to No").</summary>
        internal static MessageDialog BuildConsent(string title, string message, MessageIcon icon)
        {
            var dialog = new MessageDialog(title, message, showCancel: true, defaultToCancel: true,
                okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"), icon: icon);
            dialog.FindControl<Button>("BtnCancel")!.IsCancel = true;
            return dialog;
        }

        /// <summary><see cref="BuildConsent"/>, shown. True only on a click on Yes. A null or hidden owner is
        /// swapped by <see cref="OwnedDialog.ShowDialogSafe{T}"/>, never read as consent.</summary>
        public static async Task<bool> AskConsentAsync(Window? owner, string title, string message, MessageIcon icon)
            => await BuildConsent(title, message, icon).ShowDialogSafe<bool?>(owner) == true;

        // WPF ShowStyledDialog places Yes before No (the box's own order) and assigns neither default.
        internal void UseStyledYesNoOrder()
        {
            this.FindControl<Button>("BtnOk")!.IsDefault = false;
            this.FindControl<Button>("BtnCancel")!.IsDefault = false;
        }

        private static void Chime(MessageIcon icon)
        {
            if (!SystemSound.IsWindows() || SystemSound.Beep is not { } beep) return;
            try
            {
                beep(icon switch
                {
                    MessageIcon.Information => SystemSound.Kind.Asterisk,
                    MessageIcon.Warning => SystemSound.Kind.Exclamation,
                    MessageIcon.Error => SystemSound.Kind.Hand,
                    _ => SystemSound.Kind.Question,
                });
            }
            catch (System.Exception ex) { Serilog.Log.Debug("Message box chime failed: {E}", ex.Message); }
        }

        /// <summary>Tells the user something. One OK button, so the result is true unless they
        /// dismissed the window with the X; a caller of this form normally ignores it.</summary>
        /// <param name="icon">The twin WPF box's <c>MessageBoxImage</c>.</param>
        public static async Task<bool> ShowAsync(Window owner, string title, string message,
                                                 MessageIcon icon = MessageIcon.None)
            => await new MessageDialog(title, message, showCancel: false, icon: icon).ShowDialogSafe<bool?>(owner) == true;

        /// <summary>WPF <c>MessageBoxButton.YesNo</c>: Yes then No, labelled by <c>btn_yes</c> / <c>btn_no</c>.
        /// True only on Yes. <paramref name="defaultNo"/> is the twin's <c>MessageBoxResult.No</c> default.</summary>
        public static Task<bool> AskYesNoAsync(Window owner, string title, string message,
                                               MessageIcon icon = MessageIcon.None, bool defaultNo = false)
            => ConfirmAsync(owner, title, message, defaultToCancel: defaultNo,
                okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"), icon: icon);

        /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt's failure half (Helpers/BrowserLauncher.cs:62-82):
        /// copy <paramref name="url"/> (a locked clipboard never suppresses the prompt), then say where it went.</summary>
        public static async Task ShowLinkCopiedAsync(Window owner, string url, string? purpose = null)
        {
            try { if (owner.Clipboard is { } c) await c.SetTextAsync(url); } catch { /* clipboard may be locked */ }
            var lead = string.IsNullOrEmpty(purpose)
                ? Loc.Get("msg_browser_no_default")
                : Loc.GetF("msg_browser_no_default_for", purpose);
            await ShowAsync(owner, Loc.Get("title_open_link_in_browser"),
                lead + Loc.GetF("msg_browser_link_copied", url), MessageIcon.Information);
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
                                                    string? cancelText = null, MessageIcon icon = MessageIcon.None)
            => await new MessageDialog(title, message, showCancel: true, defaultToCancel, okText, cancelText, icon)
                .ShowDialogSafe<bool?>(owner) == true;

        /// <summary>WPF <c>MessageBoxButton.YesNoCancel</c>, in WPF's Yes/No/Cancel order.
        /// True = Yes, false = No, null = Cancel or the X. The buttons can say what they do instead.</summary>
        public static async Task<bool?> AskYesNoCancelAsync(Window owner, string title, string message,
                                                            MessageIcon icon = MessageIcon.None,
                                                            string? yesText = null, string? noText = null, string? cancelText = null)
        {
            var dialog = new MessageDialog(title, message, showCancel: true,
                okText: yesText ?? Loc.Get("btn_yes"), cancelText: cancelText, icon: icon);
            var no = dialog.FindControl<Button>("BtnNo")!;
            no.IsVisible = true;
            if (noText != null) no.Content = new TextBlock { Text = noText };
            var saidNo = false;
            no.Click += (_, _) => { saidNo = true; dialog.Close(false); };
            return await dialog.ShowDialogSafe<bool?>(owner) == true ? true : saidNo ? false : null;
        }
    }

    /// <summary>WPF <c>MessageBoxImage</c> as the native box draws it: Asterisk = Information,
    /// Exclamation = Warning, Hand and Stop = Error.</summary>
    public enum MessageIcon
    {
        None,
        Information,
        Warning,
        Error,
        Question,
    }
}
