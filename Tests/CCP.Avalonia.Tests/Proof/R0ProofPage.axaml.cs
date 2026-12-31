using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace CCP.Avalonia.Tests.Proof;

/// <summary>Lane R0 proof page (test-only): the WPF row and preview names written in Avalonia XAML.</summary>
public partial class R0ProofPage : UserControl
{
    public R0ProofPage() => AvaloniaXamlLoader.Load(this);
}
