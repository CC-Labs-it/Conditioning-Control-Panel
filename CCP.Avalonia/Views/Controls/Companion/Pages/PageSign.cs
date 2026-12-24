using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages
{
    /// <summary>The neon sign a Companion page opens with (owner 2026-12-24), lit and still: <see cref="Sign"/> is a NeonTile key.</summary>
    public sealed class PageSign : Decorator
    {
        public static readonly StyledProperty<string> SignProperty =
            AvaloniaProperty.Register<PageSign, string>(nameof(Sign), "door.companion");

        public string Sign { get => GetValue(SignProperty); set => SetValue(SignProperty, value); }

        public PageSign() => (Width, Height, IsHitTestVisible) = (60, 60, false);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Child ??= new FeatureSign(Sign) { Lit = true };
        }
    }
}
