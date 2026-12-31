using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c33 item 8. WPF ExclusivesTabView.xaml.cs:152-160: in Settings &gt; Account &amp; Plans the copy is
/// lifted out of the view's own ScrollViewer, so the Settings page's scroller is the only one around it (wheel,
/// bring-into-view). The wheel itself is pinned by AccountPlansVaultTests.</summary>
public sealed class ExclusivesPlansScrollTests
{
    [Fact]
    public Task Plans_mode_lifts_its_copy_out_of_the_inner_scroller() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ExclusivesCardFaceTests.EnsureAvalonia();
        var plans = new ExclusivesTabView { PlansMode = true };
        var outer = new ScrollViewer { Content = new StackPanel { Children = { plans, new Border { Height = 3000 } } } };
        var host = new Window { Width = 900, Height = 600, Content = outer };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var title = plans.FindControl<TextBlock>("TxtVaultTitle")!;
            Assert.Same(outer, title.FindAncestorOfType<ScrollViewer>());
            Assert.DoesNotContain(plans.GetVisualDescendants().OfType<ScrollViewer>(), s => s.Name == "ContentScroll");
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });
}
