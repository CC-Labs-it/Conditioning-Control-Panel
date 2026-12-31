using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.V2;
using ConditioningControlPanel.Avalonia.Views.Windows;

namespace CCP.Avalonia.Tests;

/// <summary>The Companion pages open from the doors on the Companion page; the top strip has no chip for them since
/// 24 December 2026 (seven were too many).</summary>
internal static class CompanionDoors
{
    internal static SignButton Door(this MainShellWindow shell, string page) =>
        shell.GetLogicalDescendants().OfType<ConversationPage>().Single()
            .FindControl<Panel>("Doors")!.Children.OfType<SignButton>().Single(d => d.Tag is string kind && ConversationPage.PageFor(kind) == page);

    internal static void OpenDoor(this MainShellWindow shell, string page)
    {
        // The door asks its window for the page, so the Companion page must be laid out first.
        Dispatcher.UIThread.RunJobs();
        shell.UpdateLayout();
        shell.Door(page).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
