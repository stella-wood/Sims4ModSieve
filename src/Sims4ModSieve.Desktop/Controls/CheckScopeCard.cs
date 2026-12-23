using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sims4ModSieve.Desktop;

public class CheckScopeCard : Control
{
    public static readonly DependencyProperty RootPathProperty = DependencyProperty.Register(
        nameof(RootPath), typeof(string), typeof(CheckScopeCard), new PropertyMetadata(""));
    public string RootPath { get => (string)GetValue(RootPathProperty); set => SetValue(RootPathProperty, value); }

    public static readonly DependencyProperty RootWarningProperty = DependencyProperty.Register(
        nameof(RootWarning), typeof(bool), typeof(CheckScopeCard), new PropertyMetadata(false));
    public bool RootWarning { get => (bool)GetValue(RootWarningProperty); set => SetValue(RootWarningProperty, value); }

    public static readonly DependencyProperty RootActionTextProperty = DependencyProperty.Register(
        nameof(RootActionText), typeof(string), typeof(CheckScopeCard), new PropertyMetadata(UiText.Common_Change));
    public string RootActionText { get => (string)GetValue(RootActionTextProperty); set => SetValue(RootActionTextProperty, value); }

    public static readonly DependencyProperty SourcesProperty = DependencyProperty.Register(
        nameof(Sources), typeof(object), typeof(CheckScopeCard), new PropertyMetadata(null));
    public object? Sources { get => (object?)GetValue(SourcesProperty); set => SetValue(SourcesProperty, value); }

    public static readonly DependencyProperty CanEditSourcesProperty = DependencyProperty.Register(
        nameof(CanEditSources), typeof(bool), typeof(CheckScopeCard), new PropertyMetadata(true));
    public bool CanEditSources { get => (bool)GetValue(CanEditSourcesProperty); set => SetValue(CanEditSourcesProperty, value); }

    public static readonly DependencyProperty CanChangePathsProperty = DependencyProperty.Register(
        nameof(CanChangePaths), typeof(bool), typeof(CheckScopeCard), new PropertyMetadata(false));
    public bool CanChangePaths { get => (bool)GetValue(CanChangePathsProperty); set => SetValue(CanChangePathsProperty, value); }

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(object), typeof(CheckScopeCard), new PropertyMetadata(null));
    public object? Footer { get => (object?)GetValue(FooterProperty); set => SetValue(FooterProperty, value); }

    public static readonly DependencyProperty ChangeRootCommandProperty = DependencyProperty.Register(
        nameof(ChangeRootCommand), typeof(ICommand), typeof(CheckScopeCard), new PropertyMetadata(null));
    public ICommand? ChangeRootCommand { get => (ICommand?)GetValue(ChangeRootCommandProperty); set => SetValue(ChangeRootCommandProperty, value); }

    public static readonly DependencyProperty AddCommandProperty = DependencyProperty.Register(
        nameof(AddCommand), typeof(ICommand), typeof(CheckScopeCard), new PropertyMetadata(null));
    public ICommand? AddCommand { get => (ICommand?)GetValue(AddCommandProperty); set => SetValue(AddCommandProperty, value); }

    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(
        nameof(RemoveCommand), typeof(ICommand), typeof(CheckScopeCard), new PropertyMetadata(null));
    public ICommand? RemoveCommand { get => (ICommand?)GetValue(RemoveCommandProperty); set => SetValue(RemoveCommandProperty, value); }

    public static readonly DependencyProperty ChangePathCommandProperty = DependencyProperty.Register(
        nameof(ChangePathCommand), typeof(ICommand), typeof(CheckScopeCard), new PropertyMetadata(null));
    public ICommand? ChangePathCommand { get => (ICommand?)GetValue(ChangePathCommandProperty); set => SetValue(ChangePathCommandProperty, value); }

}
