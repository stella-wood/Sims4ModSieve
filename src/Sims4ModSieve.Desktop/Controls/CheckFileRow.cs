using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sims4ModSieve.Desktop;

public class CheckFileRow : Control
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string FilePath { get => (string)GetValue(FilePathProperty); set => SetValue(FilePathProperty, value); }

    public static readonly DependencyProperty DisplayPathProperty = DependencyProperty.Register(
        nameof(DisplayPath), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string DisplayPath { get => (string)GetValue(DisplayPathProperty); set => SetValue(DisplayPathProperty, value); }

    public static readonly DependencyProperty MetadataProperty = DependencyProperty.Register(
        nameof(Metadata), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string Metadata { get => (string)GetValue(MetadataProperty); set => SetValue(MetadataProperty, value); }

    public static readonly DependencyProperty TagTextProperty = DependencyProperty.Register(
        nameof(TagText), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string TagText { get => (string)GetValue(TagTextProperty); set => SetValue(TagTextProperty, value); }

    public static readonly DependencyProperty AnnotationProperty = DependencyProperty.Register(
        nameof(Annotation), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string Annotation { get => (string)GetValue(AnnotationProperty); set => SetValue(AnnotationProperty, value); }

    public static readonly DependencyProperty CopiesLabelProperty = DependencyProperty.Register(
        nameof(CopiesLabel), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string CopiesLabel { get => (string)GetValue(CopiesLabelProperty); set => SetValue(CopiesLabelProperty, value); }

    public static readonly DependencyProperty IgnoreTextProperty = DependencyProperty.Register(
        nameof(IgnoreText), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string IgnoreText { get => (string)GetValue(IgnoreTextProperty); set => SetValue(IgnoreTextProperty, value); }

    public static readonly DependencyProperty DeleteTextProperty = DependencyProperty.Register(
        nameof(DeleteText), typeof(string), typeof(CheckFileRow), new PropertyMetadata(""));
    public string DeleteText { get => (string)GetValue(DeleteTextProperty); set => SetValue(DeleteTextProperty, value); }

    public static readonly DependencyProperty AnnotationTooltipProperty = DependencyProperty.Register(
        nameof(AnnotationTooltip), typeof(object), typeof(CheckFileRow), new PropertyMetadata(null));
    public object? AnnotationTooltip { get => (object?)GetValue(AnnotationTooltipProperty); set => SetValue(AnnotationTooltipProperty, value); }

    public static readonly DependencyProperty SearchQueryProperty = DependencyProperty.Register(
        nameof(SearchQuery), typeof(object), typeof(CheckFileRow), new PropertyMetadata(null));
    public object? SearchQuery { get => (object?)GetValue(SearchQueryProperty); set => SetValue(SearchQueryProperty, value); }

    public static readonly DependencyProperty DuplicateLinkProperty = DependencyProperty.Register(
        nameof(DuplicateLink), typeof(object), typeof(CheckFileRow), new PropertyMetadata(null));
    public object? DuplicateLink { get => (object?)GetValue(DuplicateLinkProperty); set => SetValue(DuplicateLinkProperty, value); }

    public static readonly DependencyProperty IsDisabledProperty = DependencyProperty.Register(
        nameof(IsDisabled), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsDisabled { get => (bool)GetValue(IsDisabledProperty); set => SetValue(IsDisabledProperty, value); }

    public static readonly DependencyProperty HasTagProperty = DependencyProperty.Register(
        nameof(HasTag), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool HasTag { get => (bool)GetValue(HasTagProperty); set => SetValue(HasTagProperty, value); }

    public static readonly DependencyProperty HasAnnotationProperty = DependencyProperty.Register(
        nameof(HasAnnotation), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool HasAnnotation { get => (bool)GetValue(HasAnnotationProperty); set => SetValue(HasAnnotationProperty, value); }

    public static readonly DependencyProperty AnnotationForegroundProperty = DependencyProperty.Register(
        nameof(AnnotationForeground), typeof(Brush), typeof(CheckFileRow));
    public Brush? AnnotationForeground { get => (Brush?)GetValue(AnnotationForegroundProperty); set => SetValue(AnnotationForegroundProperty, value); }

    public static readonly DependencyProperty AnnotationMarginProperty = DependencyProperty.Register(
        nameof(AnnotationMargin), typeof(Thickness), typeof(CheckFileRow));
    public Thickness AnnotationMargin { get => (Thickness)GetValue(AnnotationMarginProperty); set => SetValue(AnnotationMarginProperty, value); }

    public static readonly DependencyProperty IsFileIgnoredProperty = DependencyProperty.Register(
        nameof(IsFileIgnored), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsFileIgnored { get => (bool)GetValue(IsFileIgnoredProperty); set => SetValue(IsFileIgnoredProperty, value); }

    public static readonly DependencyProperty HasCopiesProperty = DependencyProperty.Register(
        nameof(HasCopies), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool HasCopies { get => (bool)GetValue(HasCopiesProperty); set => SetValue(HasCopiesProperty, value); }

    public static readonly DependencyProperty CanDeleteProperty = DependencyProperty.Register(
        nameof(CanDelete), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(true));
    public bool CanDelete { get => (bool)GetValue(CanDeleteProperty); set => SetValue(CanDeleteProperty, value); }

    public static readonly DependencyProperty CanIgnoreProperty = DependencyProperty.Register(
        nameof(CanIgnore), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(true));
    public bool CanIgnore { get => (bool)GetValue(CanIgnoreProperty); set => SetValue(CanIgnoreProperty, value); }

    public static readonly DependencyProperty IsSelectableProperty = DependencyProperty.Register(
        nameof(IsSelectable), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(true));
    public bool IsSelectable { get => (bool)GetValue(IsSelectableProperty); set => SetValue(IsSelectableProperty, value); }

    public static readonly DependencyProperty IsProblemFileProperty = DependencyProperty.Register(
        nameof(IsProblemFile), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsProblemFile { get => (bool)GetValue(IsProblemFileProperty); set => SetValue(IsProblemFileProperty, value); }

    public static readonly DependencyProperty IsBundleProperty = DependencyProperty.Register(
        nameof(IsBundle), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsBundle { get => (bool)GetValue(IsBundleProperty); set => SetValue(IsBundleProperty, value); }

    public static readonly DependencyProperty IsIgnoredProperty = DependencyProperty.Register(
        nameof(IsIgnored), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsIgnored { get => (bool)GetValue(IsIgnoredProperty); set => SetValue(IsIgnoredProperty, value); }

    public static readonly DependencyProperty IsMultiSelectProperty = DependencyProperty.Register(
        nameof(IsMultiSelect), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool IsMultiSelect { get => (bool)GetValue(IsMultiSelectProperty); set => SetValue(IsMultiSelectProperty, value); }

    public static readonly DependencyProperty HasRelationshipsProperty = DependencyProperty.Register(
        nameof(HasRelationships), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(true));
    public bool HasRelationships { get => (bool)GetValue(HasRelationshipsProperty); set => SetValue(HasRelationshipsProperty, value); }

    public static readonly DependencyProperty RelationshipsCommandProperty = DependencyProperty.Register(
        nameof(RelationshipsCommand), typeof(ICommand), typeof(CheckFileRow), new PropertyMetadata(null));
    public ICommand? RelationshipsCommand { get => (ICommand?)GetValue(RelationshipsCommandProperty); set => SetValue(RelationshipsCommandProperty, value); }

    public static readonly DependencyProperty JumpCommandProperty = DependencyProperty.Register(
        nameof(JumpCommand), typeof(ICommand), typeof(CheckFileRow), new PropertyMetadata(null));
    public ICommand? JumpCommand { get => (ICommand?)GetValue(JumpCommandProperty); set => SetValue(JumpCommandProperty, value); }

    public static readonly DependencyProperty FolderCommandProperty = DependencyProperty.Register(
        nameof(FolderCommand), typeof(ICommand), typeof(CheckFileRow), new PropertyMetadata(null));
    public ICommand? FolderCommand { get => (ICommand?)GetValue(FolderCommandProperty); set => SetValue(FolderCommandProperty, value); }

    public static readonly DependencyProperty IgnoreCommandProperty = DependencyProperty.Register(
        nameof(IgnoreCommand), typeof(ICommand), typeof(CheckFileRow), new PropertyMetadata(null));
    public ICommand? IgnoreCommand { get => (ICommand?)GetValue(IgnoreCommandProperty); set => SetValue(IgnoreCommandProperty, value); }

    public static readonly DependencyProperty DeleteCommandProperty = DependencyProperty.Register(
        nameof(DeleteCommand), typeof(ICommand), typeof(CheckFileRow), new PropertyMetadata(null));
    public ICommand? DeleteCommand { get => (ICommand?)GetValue(DeleteCommandProperty); set => SetValue(DeleteCommandProperty, value); }

    public static readonly DependencyProperty ExcludeUnselectableProperty = DependencyProperty.Register(
        nameof(ExcludeUnselectable), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(false));
    public bool ExcludeUnselectable { get => (bool)GetValue(ExcludeUnselectableProperty); set => SetValue(ExcludeUnselectableProperty, value); }

    public static readonly DependencyProperty IsSelectionEnabledProperty = DependencyProperty.Register(
        nameof(IsSelectionEnabled), typeof(bool), typeof(CheckFileRow), new PropertyMetadata(true));
    public bool IsSelectionEnabled { get => (bool)GetValue(IsSelectionEnabledProperty); set => SetValue(IsSelectionEnabledProperty, value); }

    public static readonly DependencyProperty DeleteTooltipProperty = DependencyProperty.Register(
        nameof(DeleteTooltip), typeof(string), typeof(CheckFileRow), new PropertyMetadata(UiText.CheckResults_DeleteToRecycleBin));
    public string DeleteTooltip { get => (string)GetValue(DeleteTooltipProperty); set => SetValue(DeleteTooltipProperty, value); }

    public event RoutedEventHandler? SelectionClick;
    public event MouseButtonEventHandler? FileClick;
    public event ContextMenuEventHandler? RowContextMenuOpening;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("FileSelection") is CheckBox selection)
            selection.Click += (sender, args) => SelectionClick?.Invoke(sender, args);
        if (GetTemplateChild("FileSurface") is Border surface)
        {
            surface.MouseLeftButtonUp += (sender, args) => FileClick?.Invoke(sender, args);
            surface.ContextMenuOpening += (sender, args) => RowContextMenuOpening?.Invoke(sender, args);
        }
        foreach (var name in new[] { "FileIgnoreButton", "FileDeleteButton" })
            if (GetTemplateChild(name) is Button button)
                button.RequestBringIntoView += ResultListViewport.SuppressMouseFocusScroll;
    }
}
