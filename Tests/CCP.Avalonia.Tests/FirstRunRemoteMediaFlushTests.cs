using System.Reflection;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF FirstRunWizard.Run's tail (FirstRunWizard.xaml.cs:511-526) opens the folder picker and the first-launch quiet
/// window, and flushes no parked "media without the download" offer. This head's tail flushed one, ahead of the
/// startup ladder's own flush, which is the one that stands down when panic closed the modal.
/// </summary>
public class FirstRunRemoteMediaFlushTests
{
    private static readonly FieldInfo Pending = typeof(RemoteMediaOffer).GetField("_pending", BindingFlags.Static | BindingFlags.NonPublic)!;

    [Fact]
    public Task TheWizardsTailLeavesAParkedOfferToTheLadder() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var show = RemoteMediaOffer.ShowCard;
        int shown = 0;
        RemoteMediaOffer.ResetForTests();
        StartupLadder.ResetForTests();
        RemoteMediaOffer.ShowCard = _ => shown++;
        try
        {
            RemoteMediaOffer.Park("earlier");
            await FirstRunWizard.AfterAccepted(null!, pickFolder: false);
            Assert.NotNull(Pending.GetValue(null));
            Assert.Equal(0, shown);
        }
        finally
        {
            RemoteMediaOffer.ShowCard = show;
            RemoteMediaOffer.ResetForTests();
            StartupLadder.ResetForTests();
        }
    });
}
