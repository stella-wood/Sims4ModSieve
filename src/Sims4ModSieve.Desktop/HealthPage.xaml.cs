using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Data;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop;

public partial class HealthPage : UserControl
{
    private ContextMenu? fileMenu;
    private Action? finishGroupAnimation;
    private bool sectionScrollActive;
    private bool internalScrollUpdate;
    private bool internalLayoutSettling;
    private int internalScrollGeneration;
    private double lastInternalScrollOffset = double.NaN;
    private TimeSpan? sectionScrollFrame;
    private double sectionScrollRemaining;
    private double sectionScrollVelocity;
    private HealthSectionHeader? sectionScrollTarget;
    private MainWindowViewModel? sectionScrollModel;
    private MainWindowViewModel? observedModel;
    private HealthCheckReport? observedReport;
    private int observedResultRevision;
    private string? pinnedSectionTitle;
    private readonly DispatcherTimer healthToastTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(4) };
    internal bool? UseAnimationsOverride { get; set; }
    private bool UseAnimations => UseAnimationsOverride ?? SystemParameters.ClientAreaAnimation;

    public HealthPage()
    {
        InitializeComponent();
        HealthRowsList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(HealthResults_ScrollChanged));
        HealthRowsList.LayoutUpdated += (_, _) => UpdateCurrentSection();
        HealthRowsList.PreviewMouseWheel += (_, _) => CancelUserSectionScroll();
        HealthRowsList.PreviewMouseDown += HealthResults_PreviewMouseDown;
        HealthRowsList.PreviewKeyDown += HealthResults_PreviewKeyDown;
        healthToastTimer.Tick += (_, _) => HideHealthActionToast();
        ((INotifyCollectionChanged)HealthRowsList.Items).CollectionChanged += (_, _) => CloseFileMenu();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseTransientContent(); };
        Loaded += (_, _) => AttachObservedModel(DataContext as MainWindowViewModel);
        Unloaded += (_, _) => { DetachObservedModel(); CloseTransientContent(); };
        DataContextChanged += (_, _) =>
        {
            AttachObservedModel(DataContext as MainWindowViewModel);
            FinishGroupAnimation();
            CancelUserSectionScroll();
        };
    }

    private void AttachObservedModel(MainWindowViewModel? model)
    {
        if (ReferenceEquals(observedModel, model)) return;
        DetachObservedModel();
        observedModel = model;
        if (observedModel is null) return;
        observedReport = observedModel.HealthReport;
        observedResultRevision = observedModel.HealthResultRevision;
        observedModel.PropertyChanged += ObservedModel_PropertyChanged;
        observedModel.HealthBulkToggleViewportRequested += CaptureBulkGroupViewport;
    }

    private void DetachObservedModel()
    {
        if (observedModel is not null)
        {
            observedModel.PropertyChanged -= ObservedModel_PropertyChanged;
            observedModel.HealthBulkToggleViewportRequested -= CaptureBulkGroupViewport;
        }
        observedModel = null;
        observedReport = null;
        observedResultRevision = 0;
    }

    private void ObservedModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (observedModel is null || e.PropertyName is not (nameof(MainWindowViewModel.HealthResultRevision) or nameof(MainWindowViewModel.HealthReport) or nameof(MainWindowViewModel.HealthRows)))
            return;
        if (observedModel.HealthResultRevision == observedResultRevision && ReferenceEquals(observedModel.HealthReport, observedReport))
            return;
        observedResultRevision = observedModel.HealthResultRevision;
        observedReport = observedModel.HealthReport;
        FinishGroupAnimation();
        CancelUserSectionScroll();
        UpdateCurrentSection();
    }

    private void HealthSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HealthSectionLink { IsAvailable: true } link }
            || DataContext is not MainWindowViewModel model
            || model.HealthRows.OfType<HealthSectionHeader>().FirstOrDefault(header => header.Title == link.Title) is not { } section) return;
        FinishGroupAnimation();
        StopSectionScroll();
        if (ResultListViewport.Capture(HealthRowsList) is not { } viewport) return;
        pinnedSectionTitle = link.Title;
        HealthSectionNav.SelectedItem = link;
        if (!UseAnimations)
        {
            RestoreSection(viewport, section);
            HealthRowsList.Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && ReferenceEquals(DataContext, model) && model.HealthRows.Contains(section) && pinnedSectionTitle == link.Title)
                    RestoreSection(viewport, section);
            }, DispatcherPriority.Loaded);
            return;
        }
        StartSectionScroll(viewport, section, model);
    }

    private void RestoreSection(ResultListViewport viewport, HealthSectionHeader section) => RestoreViewport(viewport, section, 0);

    private void RestoreViewport(ResultListViewport viewport, object item, double top)
    {
        internalScrollUpdate = true;
        try
        {
            viewport.Restore(item, top);
            lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
        }
        finally { internalScrollUpdate = false; }
        MarkInternalLayoutSettling();
    }

    private void MarkInternalLayoutSettling()
    {
        // 像素虚拟化在集合变动或滚动定位后的异步布局周期中会重测容器高度并修正偏移，
        // 直到 ContextIdle 安定前这些偏移修正都不属于用户滚动。
        internalLayoutSettling = true;
        var token = ++internalScrollGeneration;
        HealthRowsList.Dispatcher.BeginInvoke(() =>
        {
            if (internalScrollGeneration != token) return;
            internalLayoutSettling = false;
            if (ResultListViewport.Capture(HealthRowsList) is { } viewport)
                lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
        }, DispatcherPriority.ContextIdle);
    }

    private void StartSectionScroll(ResultListViewport viewport, HealthSectionHeader section, MainWindowViewModel model)
    {
        var scroll = viewport.Scroll;
        var startOffset = scroll.VerticalOffset;
        double targetOffset;
        if (viewport.Container(section) is { } existing)
        {
            targetOffset = Math.Clamp(startOffset + viewport.Top(existing), 0, scroll.ScrollableHeight);
        }
        else
        {
            var index = HealthRowsList.Items.IndexOf(section);
            var count = Math.Max(1, HealthRowsList.Items.Count);
            targetOffset = index < 0 ? startOffset : Math.Clamp(scroll.ExtentHeight * index / count, 0, scroll.ScrollableHeight);
        }
        var remaining = targetOffset - startOffset;
        if (Math.Abs(remaining) < 0.5)
        {
            RestoreSection(viewport, section);
            return;
        }
        sectionScrollTarget = section;
        sectionScrollModel = model;
        sectionScrollRemaining = remaining;
        sectionScrollVelocity = 0;
        sectionScrollFrame = null;
        lastInternalScrollOffset = startOffset;
        sectionScrollActive = true;
        CompositionTarget.Rendering += SectionScroll_Rendering;
    }

    private void SectionScroll_Rendering(object? sender, EventArgs e)
    {
        if (!IsVisible || sectionScrollTarget is not { } target || !ReferenceEquals(DataContext, sectionScrollModel)
            || ResultListViewport.Capture(HealthRowsList) is not { } viewport)
        {
            StopSectionScroll();
            return;
        }
        var frame = ((RenderingEventArgs)e).RenderingTime;
        if (sectionScrollFrame is not { } previous)
        {
            sectionScrollFrame = frame;
            AdvanceSectionScroll(viewport, target, 1d / 60d);
            return;
        }
        if (frame <= previous) return;
        sectionScrollFrame = frame;
        AdvanceSectionScroll(viewport, target, Math.Min((frame - previous).TotalSeconds, 0.05));
    }

    private void AdvanceSectionScroll(ResultListViewport viewport, HealthSectionHeader target, double elapsed)
    {
        var scroll = viewport.Scroll;
        // 目标板块实例化后按实时视口位置重算剩余距离，抵消虚拟化行高重估。
        if (viewport.Container(target) is { } container)
        {
            var exactTarget = Math.Clamp(scroll.VerticalOffset + viewport.Top(container), 0, scroll.ScrollableHeight);
            sectionScrollRemaining = exactTarget - scroll.VerticalOffset;
        }
        const double rate = 40;
        var remaining = sectionScrollRemaining;
        var motion = (sectionScrollVelocity - rate * remaining) * elapsed;
        var decay = Math.Exp(-rate * elapsed);
        sectionScrollRemaining = (remaining - motion) * decay;
        sectionScrollVelocity = (sectionScrollVelocity - rate * motion) * decay;
        var step = remaining - sectionScrollRemaining;
        var next = Math.Clamp(scroll.VerticalOffset + step, 0, scroll.ScrollableHeight);
        var finished = (Math.Abs(sectionScrollRemaining) < 0.5 && Math.Abs(sectionScrollVelocity) < 5)
            || Math.Abs(next - scroll.VerticalOffset) < 0.01;
        if (finished)
        {
            StopSectionScroll();
            RestoreSection(viewport, target);
        }
        else
        {
            internalScrollUpdate = true;
            try
            {
                scroll.ScrollToVerticalOffset(next);
                scroll.UpdateLayout();
                lastInternalScrollOffset = scroll.VerticalOffset;
            }
            finally { internalScrollUpdate = false; }
        }
    }

    private void StopSectionScroll()
    {
        CompositionTarget.Rendering -= SectionScroll_Rendering;
        sectionScrollActive = false;
        sectionScrollFrame = null;
        sectionScrollRemaining = 0;
        sectionScrollVelocity = 0;
        sectionScrollTarget = null;
        sectionScrollModel = null;
    }

    private void CancelUserSectionScroll()
    {
        StopSectionScroll();
        internalLayoutSettling = false;
        internalScrollGeneration++;
        pinnedSectionTitle = null;
        lastInternalScrollOffset = double.NaN;
    }

    private void PinSection(string? title)
    {
        if (string.IsNullOrEmpty(title)) return;
        pinnedSectionTitle = title;
        if (ResultListViewport.Capture(HealthRowsList) is { } viewport)
            lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
        UpdateCurrentSection();
    }

    private void HealthResults_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        StopSectionScroll();
        if (IsInsideScrollBar(e.OriginalSource as DependencyObject))
        {
            CancelUserSectionScroll();
            return;
        }
        if (SectionTitleForSource(e.OriginalSource) is { } title)
            PinSection(title);
    }

    private void HealthResults_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            CancelUserSectionScroll();
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        for (var current = source; current is not null; current = ParentOf(current))
            if (current is ScrollBar) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node) => node is Visual or System.Windows.Media.Media3D.Visual3D
        ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
        : LogicalTreeHelper.GetParent(node);

    private string? SectionTitleForSource(object? source)
    {
        for (var current = source as DependencyObject; current is not null && !ReferenceEquals(current, HealthRowsList); current = ParentOf(current))
            if (current is ListBoxItem item) return SectionTitleForRow(item.DataContext);
        return null;
    }

    private string? SectionTitleForRow(object? row)
    {
        if (row is null) return null;
        if (row is HealthSectionHeader header) return header.Title;
        if (FindSectionTitle(HealthRowsList.Items, row) is { } title) return title;
        return DataContext is MainWindowViewModel model && model.HealthRows is IList rows
            ? FindSectionTitle(rows, row)
            : null;
    }

    private static string? FindSectionTitle(IList items, object row)
    {
        var index = items.IndexOf(row);
        if (index < 0) return null;
        for (var current = index; current >= 0; current--)
            if (items[current] is HealthSectionHeader section) return section.Title;
        return null;
    }

    private void HealthResults_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (internalScrollUpdate) return;
        if (sectionScrollActive)
        {
            if (e.OriginalSource is ScrollViewer scroll && !double.IsNaN(lastInternalScrollOffset)
                && (scroll.ScrollableHeight > 0 && e.VerticalOffset >= scroll.ScrollableHeight - 0.5 && lastInternalScrollOffset < scroll.ScrollableHeight - 10
                    || e.VerticalOffset <= 0.5 && lastInternalScrollOffset > 10))
            {
                CancelUserSectionScroll();
                UpdateCurrentSection();
            }
            return;
        }
        if (internalLayoutSettling || (finishGroupAnimation is not null && Math.Abs(e.ExtentHeightChange) > 0))
        {
            lastInternalScrollOffset = e.VerticalOffset;
            return;
        }
        if (pinnedSectionTitle is not null && Math.Abs(e.VerticalChange) > 0
            && (double.IsNaN(lastInternalScrollOffset) || Math.Abs(e.VerticalOffset - lastInternalScrollOffset) > Math.Abs(e.ExtentHeightChange) + 2.0))
        {
            pinnedSectionTitle = null;
            lastInternalScrollOffset = double.NaN;
        }
        UpdateCurrentSection();
    }

    private void UpdateCurrentSection()
    {
        if (!IsVisible || sectionScrollActive || DataContext is not MainWindowViewModel model
            || ResultListViewport.Capture(HealthRowsList) is not { } viewport) return;
        if (pinnedSectionTitle is not null)
        {
            var pinned = model.HealthSections.FirstOrDefault(link => link.IsAvailable && link.Title == pinnedSectionTitle);
            if (pinned is not null)
            {
                HealthSectionNav.SelectedItem = pinned;
                return;
            }
            pinnedSectionTitle = null;
        }
        var first = viewport.VisibleItems.FirstOrDefault(item => viewport.Top(item) + item.ActualHeight > 1)
            ?? viewport.VisibleItems.FirstOrDefault();
        var index = first is null ? -1 : HealthRowsList.ItemContainerGenerator.IndexFromContainer(first);
        var title = index < 0 ? null : HealthRowsList.Items.Cast<object>().Take(index + 1).OfType<HealthSectionHeader>().LastOrDefault()?.Title;
        if (viewport.Scroll.ScrollableHeight > 0 && viewport.Scroll.VerticalOffset >= viewport.Scroll.ScrollableHeight - 0.5)
            title = HealthRowsList.Items.OfType<HealthSectionHeader>().LastOrDefault()?.Title;
        HealthSectionNav.SelectedItem = model.HealthSections.FirstOrDefault(link => link.IsAvailable && link.Title == title);
    }

    private void CloseTransientContent()
    {
        HealthFilterPopup.IsOpen = false;
        CloseFileMenu();
        HideHealthActionToast();
        FinishGroupAnimation();
        CancelUserSectionScroll();
    }

    private void CloseFileMenu()
    {
        if (fileMenu is not null) fileMenu.IsOpen = false;
        fileMenu = null;
    }

    private void ChangeScope_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel model || !model.CanEditSources) return;
        var dialog = new HealthScopeDialog(model) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

    private void HealthStatusAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HealthStatusRow status } || DataContext is not MainWindowViewModel model) return;
        PinSection(SectionTitleForRow(status));
        switch (status.Action)
        {
            case HealthStatusAction.OpenFolder:
                model.OpenHealthFolderCommand.Execute(status);
                break;
            case HealthStatusAction.ChangeScope:
                ChangeScope_Click(sender, e);
                break;
            case HealthStatusAction.Rescan:
                if (model.StartHealthScanCommand.CanExecute(null)) model.StartHealthScanCommand.Execute(null);
                break;
        }
    }

    private void ResultAction_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void HealthFileSelection_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel model && sender is CheckBox { DataContext: HealthFindingRow row } box)
            model.SetHealthFileSelected(row, box.IsChecked == true);
    }

    private void HealthFileSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { IsHealthMultiSelect: true, IsBusy: false } model
            || sender is not Border { DataContext: HealthFindingRow { IsSelectableFile: true } row }) return;
        model.SetHealthFileSelected(row, row.Selection.IsSelected != true);
        e.Handled = true;
    }

    private void HealthGroupContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not StackPanel { DataContext: HealthGroupHeader header, ContextMenu: { } menu }
            || DataContext is not MainWindowViewModel model) { e.Handled = true; return; }
        PinSection(SectionTitleForRow(header));
        CloseFileMenu();
        fileMenu = menu;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = header.IgnoreMenuText, Command = model.IgnoreHealthCommand,
            CommandParameter = header, Style = (Style)FindResource("FileMenuItemStyle") });
    }

    private void HealthContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Border { DataContext: HealthFindingRow row, ContextMenu: { } menu }
            || DataContext is not MainWindowViewModel model) { e.Handled = true; return; }
        PinSection(SectionTitleForRow(row));
        CloseFileMenu();
        fileMenu = menu;
        menu.Items.Clear();
        void Add(string text, ICommand command) => menu.Items.Add(new MenuItem
            { Header = text, Command = command, CommandParameter = row.Issue, Style = (Style)FindResource("FileMenuItemStyle") });
        Add(UiText.Common_OpenFolder, model.OpenHealthFolderCommand);
        Add(UiText.Health_CopyPath, model.CopyHealthPathCommand);
        var batch = model.HealthActionAppliesToSelection(row);
        if (row.CanOfferDelete)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("FileMenuSeparatorStyle") });
            if (batch || row.CanOfferFileActions && System.IO.Path.GetExtension(row.Issue.Path).ToLowerInvariant() is not (".zip" or ".rar" or ".7z" or ".part" or ".crdownload" or ".tmp" or ".download"))
                Add(batch ? UiText.Health_DisableSelected : row.DisableMenuText, model.ToggleHealthFileEnabledCommand);
            Add(batch ? UiText.Health_DeleteSelected : UiText.Common_Delete, model.DeleteHealthFileCommand);
        }
        if (row.Issue.TargetKind != HealthTargetKind.Directory)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("FileMenuSeparatorStyle") });
            Add(batch ? UiText.Health_IgnoreSelected : row.IgnoreMenuText, model.IgnoreHealthCommand);
        }
    }

    private void HealthActionToast_TargetUpdated(object sender, DataTransferEventArgs e)
    {
        HideHealthActionToast();
        if (!IsLoaded || !HealthRowsList.IsVisible || ((TextBlock)sender).Text.Length == 0) return;
        HealthActionToast.Visibility = Visibility.Visible;
        healthToastTimer.Start();
    }

    private void HideHealthActionToast()
    {
        healthToastTimer.Stop();
        HealthActionToast.Visibility = Visibility.Collapsed;
    }

    private void HealthExpandToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HealthGroupHeader header } button
            || DataContext is not MainWindowViewModel model) return;
        ChangeExpansion(model, header, button.IsKeyboardFocused, () => model.ToggleHealthGroup(header),
            row => row.IsExpanded, row => row is HealthFindingRow);
    }

    private void HealthTrayGroup_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel model) return;
        if (sender is not Button { DataContext: HealthTrayHeader header } button)
        {
            BeginExpansion((sender as FrameworkElement)?.DataContext);
            ToggleWithoutViewport(model.ToggleHealthTray);
            return;
        }

        ChangeExpansion(model, header, button.IsKeyboardFocused, () =>
        {
            model.ToggleHealthTray();
            return model.HealthRows.OfType<HealthTrayHeader>().FirstOrDefault();
        }, row => row.IsExpanded, row => row is HealthTrayEntryRow or HealthTrayReferenceRow or HealthTrayMaterialNote);
    }

    private void HealthTrayEntry_ExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { DataContext: HealthTrayEntryRow entry } expander
            || expander.IsExpanded == entry.IsExpanded || DataContext is not MainWindowViewModel model) return;
        var isExpanded = expander.IsExpanded;
        ChangeExpansion(model, entry, expander.IsKeyboardFocusWithin, () => model.SetHealthTrayEntryExpanded(entry, isExpanded),
            row => row.IsExpanded, row => row is HealthTrayReferenceRow or HealthTrayMaterialNote, alwaysAnimate: true);
    }

    private Action? CaptureBulkGroupViewport()
    {
        var viewport = ResultListViewport.Capture(HealthRowsList);
        var center = viewport is not null && viewport.Scroll.VerticalOffset > 0.5 ? viewport.CenterItem() : null;
        var middle = center?.DataContext ?? center?.Tag;
        var anchor = BulkToggleAnchorFor(middle);
        var anchorRow = anchor is null || viewport is null ? null
            : viewport.RealizedItems.FirstOrDefault(item => MatchesBulkToggleAnchor(item.DataContext, anchor));
        var top = anchorRow is null || viewport is null ? 0 : viewport.Top(anchorRow);
        FinishGroupAnimation();
        StopSectionScroll();
        pinnedSectionTitle = null;
        if (DataContext is not MainWindowViewModel model || viewport is null)
            return () => UpdateCurrentSection();
        return () =>
        {
            if (anchor is not null && HealthRowsList.IsVisible && ReferenceEquals(DataContext, model))
            {
                var updated = model.HealthRows.FirstOrDefault(row => MatchesBulkToggleAnchor(row, anchor));
                if (updated is not null)
                    RestoreViewport(viewport, updated, top);
            }
            UpdateCurrentSection();
        };
    }

    private string? BulkToggleAnchorFor(object? row)
    {
        if (row is null) return null;
        if (row is HealthGroupHeader header) return header.Key;
        if (row is HealthTrayHeader tray) return tray.Key;
        if (row is HealthTrayEntryRow or HealthTrayReferenceRow or HealthTrayMaterialNote) return "health/tray";
        if (row is HealthSectionHeader section) return "section:" + section.Title;
        if (row is HealthFindingRow)
        {
            var key = FindPrecedingGroupKey(HealthRowsList.Items, row)
                ?? (DataContext is MainWindowViewModel model && model.HealthRows is IList rows ? FindPrecedingGroupKey(rows, row) : null);
            if (key is not null) return key;
        }
        return SectionTitleForRow(row) is { } title ? "section:" + title : null;
    }

    private static string? FindPrecedingGroupKey(IList items, object row)
    {
        var index = items.IndexOf(row);
        if (index < 0) return null;
        for (var current = index; current >= 0; current--)
            if (items[current] is HealthGroupHeader group) return group.Key;
        return null;
    }

    private static bool MatchesBulkToggleAnchor(object? row, string anchor) => row switch
    {
        HealthGroupHeader header => header.Key == anchor,
        HealthTrayHeader tray => tray.Key == anchor,
        HealthSectionHeader section => "section:" + section.Title == anchor,
        _ => false,
    };

    private void BeginExpansion(object? row)
    {
        var sectionTitle = SectionTitleForRow(row);
        StopSectionScroll();
        PinSection(sectionTitle);
    }

    private void ToggleWithoutViewport(Action toggle)
    {
        FinishGroupAnimation();
        internalScrollUpdate = true;
        try { toggle(); }
        finally { internalScrollUpdate = false; }
        MarkInternalLayoutSettling();
        UpdateCurrentSection();
    }

    private void ChangeExpansion<T>(MainWindowViewModel model, T header, bool restoreFocus, Func<T?> toggle,
        Func<T, bool> isExpanded, Func<object, bool> isChild, bool alwaysAnimate = false) where T : class
    {
        BeginExpansion(header);
        var viewport = ResultListViewport.Capture(HealthRowsList);
        if (viewport?.Container(header) is not { } item)
        {
            ToggleWithoutViewport(() => toggle());
            return;
        }

        var top = viewport.Top(item);
        var itemWidth = item.ActualWidth;
        FinishGroupAnimation();
        var original = model.HealthRows;
        T? updated;
        internalScrollUpdate = true;
        try { updated = toggle(); }
        finally { internalScrollUpdate = false; }
        if (updated is null) return;
        var replacement = model.HealthRows;
        bool IsCurrent() => HealthRowsList.IsVisible && ReferenceEquals(DataContext, model)
            && ReferenceEquals(model.HealthRows, replacement);
        if (UseAnimations && (alwaysAnimate || isExpanded(updated) != isExpanded(header)))
        {
            AnimateGroup(viewport, updated, isExpanded(header) ? original : replacement, replacement, top, itemWidth, IsCurrent,
                isChild, isExpanded(updated), restoreFocus);
        }
        else
        {
            RestoreViewport(viewport, updated, top);
            if (restoreFocus && viewport.Container(updated) is { } restored)
                ResultListViewport.FindChild<Button>(restored)?.Focus();
        }
        UpdateCurrentSection();
    }


    private void AnimateGroup(ResultListViewport viewport, object header, IReadOnlyList<object> expandedRows,
        IReadOnlyList<object> replacement, double top, double itemWidth, Func<bool> isCurrent, Func<object, bool> isChild, bool isExpanded, bool restoreFocus)
    {
        var headerKey = GroupKey(header);
        var group = expandedRows.SkipWhile(row => GroupKey(row) != headerKey);
        var children = group.Skip(1).TakeWhile(isChild).ToArray();
        if (children.Length == 0)
        {
            RestoreViewport(viewport, header, top);
            if (restoreFocus && viewport.Container(header) is { } restored)
                ResultListViewport.FindChild<Button>(restored)?.Focus();
            return;
        }

        var content = new StackPanel();
        var measureWidth = itemWidth > 0 ? itemWidth : HealthRowsList.ActualWidth;
        var height = 0d;
        foreach (var row in children)
        {
            var template = TryFindResource(new DataTemplateKey(row.GetType())) as DataTemplate;
            var contentRow = new ContentPresenter { Content = row, ContentTemplate = template };
            content.Children.Add(contentRow);
            contentRow.Measure(new Size(measureWidth, double.PositiveInfinity));
            height += contentRow.DesiredSize.Height;
            if (height >= viewport.Height) break;
        }
        // 收起时初始高度必须保持为展开高度，避免替换数据源后先闪缩到 0 再跳回。
        var body = new Border { Child = content, ClipToBounds = true, Height = isExpanded ? 0 : height, IsHitTestVisible = false };
        var animationItem = new ListBoxItem { Content = body, Tag = header, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var preview = new ObservableCollection<object>();
        var headerIndex = 0;
        var skippingChildren = false;
        foreach (var row in replacement)
        {
            if (GroupKey(row) == headerKey)
            {
                headerIndex = preview.Count;
                preview.Add(header);
                preview.Add(animationItem);
                skippingChildren = true;
            }
            else if (skippingChildren && isChild(row))
            {
                continue;
            }
            else
            {
                skippingChildren = false;
                preview.Add(row);
            }
        }

        internalScrollUpdate = true;
        try
        {
            HealthRowsList.SetCurrentValue(ItemsControl.ItemsSourceProperty, preview);
            viewport.Restore(header, top);
            lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
        }
        finally { internalScrollUpdate = false; }
        MarkInternalLayoutSettling();
        if (restoreFocus && viewport.Container(header) is { } focused)
            ResultListViewport.FindChild<Button>(focused)?.Focus();
        var title = viewport.Container(header);

        var anchorHeader = true;
        var restoringAnchor = false;
        void StopHeaderAnchor(object? s, RoutedEventArgs args) => anchorHeader = false;
        void StopHeaderAnchorOnScrollBar(object? s, MouseButtonEventArgs args)
        {
            if (IsInsideScrollBar(args.OriginalSource as DependencyObject)) anchorHeader = false;
        }
        void KeepHeaderAnchored(object? s, ScrollChangedEventArgs args)
        {
            if (!anchorHeader || restoringAnchor || !ReferenceEquals(args.OriginalSource, viewport.Scroll)
                || args.ExtentHeightChange == 0 || !ReferenceEquals(HealthRowsList.ItemsSource, preview)) return;
            if (viewport.Container(header) is not { } current) return;
            var delta = viewport.Top(current) - top;
            if (Math.Abs(delta) < 0.5) return;
            var target = Math.Clamp(viewport.Scroll.VerticalOffset + delta, 0, viewport.Scroll.ScrollableHeight);
            if (Math.Abs(target - viewport.Scroll.VerticalOffset) < 0.5) return;
            restoringAnchor = true;
            internalScrollUpdate = true;
            try
            {
                viewport.Scroll.ScrollToVerticalOffset(target);
                lastInternalScrollOffset = target;
            }
            finally
            {
                internalScrollUpdate = false;
                restoringAnchor = false;
            }
        }
        viewport.Scroll.ScrollChanged += KeepHeaderAnchored;
        HealthRowsList.PreviewMouseWheel += StopHeaderAnchor;
        HealthRowsList.PreviewMouseDown += StopHeaderAnchorOnScrollBar;
        HealthRowsList.PreviewKeyDown += StopHeaderAnchor;

        Action? cancelAnimation = null;
        Action finish = null!;
        finish = () =>
        {
            viewport.Scroll.ScrollChanged -= KeepHeaderAnchored;
            HealthRowsList.PreviewMouseWheel -= StopHeaderAnchor;
            HealthRowsList.PreviewMouseDown -= StopHeaderAnchorOnScrollBar;
            HealthRowsList.PreviewKeyDown -= StopHeaderAnchor;
            cancelAnimation?.Invoke();
            body.ClearValue(HeightProperty);
            if (!ReferenceEquals(HealthRowsList.ItemsSource, preview)) return;
            var currentItem = viewport.Container(header);
            var position = currentItem is null ? top : anchorHeader ? top : viewport.Top(currentItem);
            internalScrollUpdate = true;
            try
            {
                if (isExpanded && content.Children.Count < children.Length)
                {
                    // 大组一次发布剩下的虚拟行，避免逐条更新列表。
                    HealthRowsList.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                    if (isCurrent()) viewport.Restore(header, position);
                    lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
                    return;
                }
                // 保留标题控件，动画结束时仍可接住紧接的一次点击。
                preview.RemoveAt(headerIndex + 1);
                if (isExpanded)
                    for (var index = 0; index < children.Length; index++) preview.Insert(headerIndex + 1 + index, children[index]);
                if (isCurrent()) viewport.Restore(header, position);
                else HealthRowsList.UpdateLayout();
                lastInternalScrollOffset = viewport.Scroll.VerticalOffset;
            }
            finally { internalScrollUpdate = false; }
            MarkInternalLayoutSettling();
            UpdateCurrentSection();
        };
        finishGroupAnimation = finish;
        var visibleHeight = title is null ? 0 : viewport.VisibleExpansionHeight(title, height);
        cancelAnimation = ResultListViewport.AnimateHeight(body, isExpanded ? 0 : height, isExpanded ? height : 0, isExpanded, visibleHeight,
            () => FinishGroupAnimation(finish));
    }

    private void FinishGroupAnimation(Action? expected = null)
    {
        if (expected is not null && !ReferenceEquals(finishGroupAnimation, expected)) return;
        var finish = finishGroupAnimation;
        finishGroupAnimation = null;
        finish?.Invoke();
    }

    private static string? GroupKey(object row) => row switch
    {
        HealthGroupHeader header => header.Key,
        HealthTrayHeader tray => tray.Key,
        HealthTrayEntryRow entry => entry.Key,
        _ => null,
    };

    private void HealthTrayTitle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Expander expander })
            expander.SetCurrentValue(Expander.IsExpandedProperty, !expander.IsExpanded);
    }

    private void HealthFilterChoice_Click(object sender, RoutedEventArgs e)
    {
        FinishGroupAnimation();
        CancelUserSectionScroll();
        ResultListViewport.FindChild<ScrollViewer>(HealthRowsList)?.ScrollToTop();
    }

}
