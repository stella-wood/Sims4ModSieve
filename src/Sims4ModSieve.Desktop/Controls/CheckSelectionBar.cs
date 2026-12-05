using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sims4ModSieve.Desktop;

public class CheckSelectionBar : ContentControl
{
    public static readonly DependencyProperty IsMultiSelectProperty = DependencyProperty.Register(
        nameof(IsMultiSelect), typeof(bool), typeof(CheckSelectionBar), new PropertyMetadata(false));
    public bool IsMultiSelect { get => (bool)GetValue(IsMultiSelectProperty); set => SetValue(IsMultiSelectProperty, value); }

    public static readonly DependencyProperty ShowIgnoreProperty = DependencyProperty.Register(
        nameof(ShowIgnore), typeof(bool), typeof(CheckSelectionBar), new PropertyMetadata(false));
    public bool ShowIgnore { get => (bool)GetValue(ShowIgnoreProperty); set => SetValue(ShowIgnoreProperty, value); }

    public static readonly DependencyProperty DeleteCommandProperty = DependencyProperty.Register(
        nameof(DeleteCommand), typeof(ICommand), typeof(CheckSelectionBar), new PropertyMetadata(null));
    public ICommand? DeleteCommand { get => (ICommand?)GetValue(DeleteCommandProperty); set => SetValue(DeleteCommandProperty, value); }

    public static readonly DependencyProperty DisableCommandProperty = DependencyProperty.Register(
        nameof(DisableCommand), typeof(ICommand), typeof(CheckSelectionBar), new PropertyMetadata(null));
    public ICommand? DisableCommand { get => (ICommand?)GetValue(DisableCommandProperty); set => SetValue(DisableCommandProperty, value); }

    public static readonly DependencyProperty IgnoreCommandProperty = DependencyProperty.Register(
        nameof(IgnoreCommand), typeof(ICommand), typeof(CheckSelectionBar), new PropertyMetadata(null));
    public ICommand? IgnoreCommand { get => (ICommand?)GetValue(IgnoreCommandProperty); set => SetValue(IgnoreCommandProperty, value); }

    public string? DeleteButtonName { get; set; }
    public string? DisableButtonName { get; set; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (DeleteButtonName is { } deleteName && GetTemplateChild("DeleteButton") is Button delete)
            delete.Name = deleteName;
        if (DisableButtonName is { } disableName && GetTemplateChild("DisableButton") is Button disable)
            disable.Name = disableName;
    }
}
