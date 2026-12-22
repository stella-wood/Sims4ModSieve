using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sims4ModSieve.Desktop;

public class CheckGroupHeader : Control
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(""));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(
        nameof(Note), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(null));
    public string? Note { get => (string?)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }

    public static readonly DependencyProperty GroupLabelProperty = DependencyProperty.Register(
        nameof(GroupLabel), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(""));
    public string GroupLabel { get => (string)GetValue(GroupLabelProperty); set => SetValue(GroupLabelProperty, value); }

    public static readonly DependencyProperty CountTextProperty = DependencyProperty.Register(
        nameof(CountText), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(""));
    public string CountText { get => (string)GetValue(CountTextProperty); set => SetValue(CountTextProperty, value); }

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(""));
    public string State { get => (string)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    public static readonly DependencyProperty TooltipProperty = DependencyProperty.Register(
        nameof(Tooltip), typeof(object), typeof(CheckGroupHeader), new PropertyMetadata(null));
    public object? Tooltip { get => (object?)GetValue(TooltipProperty); set => SetValue(TooltipProperty, value); }

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(CheckGroupHeader), new PropertyMetadata(null));
    public ICommand? ActionCommand { get => (ICommand?)GetValue(ActionCommandProperty); set => SetValue(ActionCommandProperty, value); }

    public static readonly DependencyProperty IsIgnoredProperty = DependencyProperty.Register(
        nameof(IsIgnored), typeof(bool), typeof(CheckGroupHeader), new PropertyMetadata(false));
    public bool IsIgnored { get => (bool)GetValue(IsIgnoredProperty); set => SetValue(IsIgnoredProperty, value); }

    public static readonly DependencyProperty ShowSelectionProperty = DependencyProperty.Register(
        nameof(ShowSelection), typeof(bool), typeof(CheckGroupHeader), new PropertyMetadata(false));
    public bool ShowSelection { get => (bool)GetValue(ShowSelectionProperty); set => SetValue(ShowSelectionProperty, value); }

    public static readonly DependencyProperty ShowGroupLabelProperty = DependencyProperty.Register(
        nameof(ShowGroupLabel), typeof(bool), typeof(CheckGroupHeader), new PropertyMetadata(true));
    public bool ShowGroupLabel { get => (bool)GetValue(ShowGroupLabelProperty); set => SetValue(ShowGroupLabelProperty, value); }

    public static readonly DependencyProperty ShowActionProperty = DependencyProperty.Register(
        nameof(ShowAction), typeof(bool), typeof(CheckGroupHeader), new PropertyMetadata(true));
    public bool ShowAction { get => (bool)GetValue(ShowActionProperty); set => SetValue(ShowActionProperty, value); }

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool?), typeof(CheckGroupHeader), new PropertyMetadata(false));
    public bool? IsSelected { get => (bool?)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public static readonly DependencyProperty FolderActionProperty = DependencyProperty.Register(
        nameof(FolderAction), typeof(bool), typeof(CheckGroupHeader), new PropertyMetadata(false));
    public bool FolderAction { get => (bool)GetValue(FolderActionProperty); set => SetValue(FolderActionProperty, value); }
    public static readonly DependencyProperty ActionTooltipProperty = DependencyProperty.Register(
        nameof(ActionTooltip), typeof(string), typeof(CheckGroupHeader), new PropertyMetadata(UiText.CheckResults_ToggleIgnoreGroup));
    public string ActionTooltip { get => (string)GetValue(ActionTooltipProperty); set => SetValue(ActionTooltipProperty, value); }

    public event RoutedEventHandler? ExpandClick;
    public event RoutedEventHandler? SelectionClick;
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        foreach (var name in new[] { "ChevronButton", "ExpandButton" })
            if (GetTemplateChild(name) is Button button)
                button.Click += (sender, args) => ExpandClick?.Invoke(sender, args);
        if (GetTemplateChild("GroupSelection") is CheckBox box)
            box.Click += (sender, args) => SelectionClick?.Invoke(sender, args);
        foreach (var name in new[] { "ChevronButton", "ExpandButton", "HeaderAction" })
            if (GetTemplateChild(name) is Button button)
                button.RequestBringIntoView += ResultListViewport.SuppressMouseFocusScroll;
    }
}
