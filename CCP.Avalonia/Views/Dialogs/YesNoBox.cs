using System.Threading.Tasks;
using Avalonia.Controls;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs
{
    /// <summary>WPF <c>MessageBox.Show(..., MessageBoxButton.YesNo)</c> on this head's <see cref="MessageDialog"/>:
    /// Yes then No, Yes the default button, true only on Yes (No and the window X answer false).</summary>
    internal static class YesNoBox
    {
        internal static MessageDialog Build(string title, string message)
        {
            var dialog = new MessageDialog(title, message, showCancel: true,
                okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"));
            dialog.UseStyledYesNoOrder();
            dialog.FindControl<Button>("BtnOk")!.IsDefault = true;   // MessageBox's default is the first button
            return dialog;
        }

        internal static async Task<bool> AskAsync(Window owner, string title, string message)
            => await Build(title, message).ShowDialogSafe<bool?>(owner) == true;
    }
}
