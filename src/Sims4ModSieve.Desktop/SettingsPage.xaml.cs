using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop;

public partial class SettingsPage : UserControl
{
    private void CommitPackageDepth(object sender, KeyboardFocusChangedEventArgs e) => ApplyPackageDepth(0);

    private void StepPackageDepth(object sender, RoutedEventArgs e) =>
        ApplyPackageDepth(sender == IncreasePackageDepth ? 1 : -1);

    private void PackageDepthKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Enter)) return;
        e.Handled = true;
        ApplyPackageDepth(e.Key == Key.Up ? 1 : e.Key == Key.Down ? -1 : 0);
        PackageDepthInput.SelectAll();
    }

    private void ApplyPackageDepth(int step)
    {
        if (DataContext is not MainWindowViewModel model) return;
        if (!int.TryParse(PackageDepthInput.Text, out var value) || value < 0) value = model.PackageDepth;
        model.PackageDepth = Math.Min(value, HealthCheckService.PackageDepthUpperBound) + step;
        PackageDepthInput.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private void Skeleton_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var row = (Grid)sender;
        if (row.OpacityMask is LinearGradientBrush old)
            foreach (var stop in old.GradientStops) stop.BeginAnimation(GradientStop.OffsetProperty, null);
        row.OpacityMask = null;
        if (!row.IsVisible || !SystemParameters.ClientAreaAnimation) return;

        var mask = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
        foreach (var offset in new[] { -0.2, 0, 0.2 })
        {
            var stop = new GradientStop(offset == 0 ? Color.FromScRgb(0.42f, 0, 0, 0) : Colors.Black, offset);
            mask.GradientStops.Add(stop);
            stop.BeginAnimation(GradientStop.OffsetProperty,
                new DoubleAnimation(offset - 0.2, offset + 1.2, TimeSpan.FromSeconds(1.5))
                { RepeatBehavior = RepeatBehavior.Forever });
        }
        row.OpacityMask = mask;
    }

    private static readonly TimeSpan UpdateFailureToastFadeDuration = TimeSpan.FromMilliseconds(150);
    private readonly DispatcherTimer updateFailureToastTimer = new(DispatcherPriority.Normal)
    {
        Interval = TimeSpan.FromSeconds(2),
    };

    public SettingsPage()
    {
        InitializeComponent();
        updateFailureToastTimer.Tick += (_, _) => HideAboutUpdateFailureToast();
        var popupGap = (double)FindResource("AboutUpdatePopupGap");
        AboutUpdatePopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            [new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, -popupSize.Height - popupGap), PopupPrimaryAxis.Horizontal)];
        DataContextChanged += SettingsPage_DataContextChanged;
    }

    private void SettingsPage_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainWindowViewModel oldModel) oldModel.GameInfoSettingsRequested -= ScrollToGameInfo;
        if (e.NewValue is MainWindowViewModel newModel) newModel.GameInfoSettingsRequested += ScrollToGameInfo;
    }

    private void ScrollToGameInfo() =>
        Dispatcher.BeginInvoke(() => GameIndexGroup.BringIntoView(), DispatcherPriority.Loaded);

    private void AboutContent_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded || ((UIElement)sender).IsVisible) return;
        HideAboutUpdateFailureToast();
        AboutUpdatePopup.SetCurrentValue(Popup.IsOpenProperty, false);
        if (DataContext is MainWindowViewModel model) model.ResetManualUpdateCheck();
    }

    private void AboutUpdateFailureToast_TargetUpdated(object sender, DataTransferEventArgs e)
    {
        if (!IsLoaded) return;
        HideAboutUpdateFailureToast();
        if (!AboutContent.IsVisible || ((TextBlock)sender).Text.Length == 0) return;
        AboutUpdateFailureToast.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
        {
            var fade = new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                    new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(UpdateFailureToastFadeDuration)),
                    new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(updateFailureToastTimer.Interval - UpdateFailureToastFadeDuration)),
                    new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(updateFailureToastTimer.Interval)),
                },
            };
            AboutUpdateFailureToast.BeginAnimation(OpacityProperty, fade);
        }
        updateFailureToastTimer.Start();
    }

    private void HideAboutUpdateFailureToast()
    {
        updateFailureToastTimer.Stop();
        AboutUpdateFailureToast.Visibility = Visibility.Collapsed;
        AboutUpdateFailureToast.BeginAnimation(OpacityProperty, null);
    }

    private void AboutUpdatePopup_Opened(object? sender, EventArgs e) =>
        (AboutUpdateDownloadButton.IsVisible ? AboutUpdateDownloadButton :
            AboutUpdateRestartButton.IsVisible ? AboutUpdateRestartButton : AboutUpdateCancelButton).Focus();

    private void AboutUpdatePopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        AboutUpdatePopup.SetCurrentValue(Popup.IsOpenProperty, false);
        CheckUpdateButton.Focus();
        e.Handled = true;
    }

    private void CacheClearContent_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var content = (UIElement)sender;
        if (content.IsVisible && SystemParameters.ClientAreaAnimation)
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            { FillBehavior = FillBehavior.Stop });
    }

    private void SettingsSpinner_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var spinner = (UIElement)sender;
        var rotation = (RotateTransform)spinner.RenderTransform;
        if (rotation.IsFrozen)
            spinner.RenderTransform = rotation = rotation.Clone();
        var animation = spinner.IsVisible && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700)) { RepeatBehavior = RepeatBehavior.Forever }
            : null;
        rotation.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    private void ManagementList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ListBox list && ResultListViewport.FindChild<ScrollViewer>(list) is { } scroll)
        {
            if (e.Delta > 0) scroll.LineUp(); else scroll.LineDown();
            e.Handled = true;
        }
    }
}
