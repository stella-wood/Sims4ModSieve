using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Sims4ModSieve.Desktop;

public class CheckFilterPopup : Popup
{
    public static readonly DependencyProperty ExpandRightProperty = DependencyProperty.Register(
        nameof(ExpandRight), typeof(bool), typeof(CheckFilterPopup), new PropertyMetadata(false));

    public bool ExpandRight
    {
        get => (bool)GetValue(ExpandRightProperty);
        set => SetValue(ExpandRightProperty, value);
    }

    private Window? owner;
    private UIElement? target;

    public CheckFilterPopup()
    {
        Placement = PlacementMode.Custom;
        StaysOpen = true;
        AllowsTransparency = true;
        CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            [new CustomPopupPlacement(new Point(ExpandRight ? 0 : targetSize.Width - popupSize.Width, targetSize.Height), PopupPrimaryAxis.Horizontal)];
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs args)
    {
        target = PlacementTarget;
        owner = target is null ? null : Window.GetWindow(target);
        if (target is not null) target.IsVisibleChanged += TargetVisibilityChanged;
        if (Child is not null) Child.PreviewKeyDown += PreviewKey;
        if (owner is null) return;
        owner.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(PreviewMouse), true);
        owner.PreviewKeyDown += PreviewKey;
        owner.LocationChanged += ClosePopup;
        owner.Deactivated += ClosePopup;
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (target is not null) target.IsVisibleChanged -= TargetVisibilityChanged;
        if (Child is not null) Child.PreviewKeyDown -= PreviewKey;
        if (owner is not null)
        {
            owner.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(PreviewMouse));
            owner.PreviewKeyDown -= PreviewKey;
            owner.LocationChanged -= ClosePopup;
            owner.Deactivated -= ClosePopup;
        }
        target = null;
        owner = null;
    }

    private void PreviewMouse(object sender, MouseButtonEventArgs args)
    {
        if (PlacementTarget?.IsMouseOver != true && Child?.IsMouseOver != true) IsOpen = false;
    }

    private void PreviewKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape) IsOpen = false;
    }

    private void TargetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is false) IsOpen = false;
    }

    private void ClosePopup(object? sender, EventArgs args) => IsOpen = false;
}
