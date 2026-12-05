using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Data;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop;

public partial class HealthPage : UserControl
{
    private ContextMenu? fileMenu;
    private readonly DispatcherTimer healthToastTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(4) };

    public HealthPage()
    {
        InitializeComponent();
        HealthRowsList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(HealthResults_ScrollChanged));
        HealthRowsList.LayoutUpdated += (_, _) => UpdateCurrentSection();
        healthToastTimer.Tick += (_, _) => HideHealthActionToast();
        ((INotifyCollectionChanged)HealthRowsList.Items).CollectionChanged += (_, _) => CloseFileMenu();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseTransientContent(); };
        Unloaded += (_, _) => CloseTransientContent();
    }

    private void HealthSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HealthSectionLink { IsAvailable: true } link }
            || DataContext is not MainWindowViewModel model
            || model.HealthRows.OfType<HealthSectionHeader>().FirstOrDefault(header => header.Title == link.Title) is not { } section
            || ResultListViewport.Capture(HealthRowsList) is not { } viewport) return;
        HealthSectionNav.SelectedItem = link;
        viewport.RestoreAfterLayout(section, 0,
            () => IsVisible && ReferenceEquals(DataContext, model) && model.HealthRows.Contains(section));
    }

    private void HealthResults_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateCurrentSection();

    private void UpdateCurrentSection()
    {
        if (!IsVisible || DataContext is not MainWindowViewModel model
            || ResultListViewport.Capture(HealthRowsList) is not { } viewport) return;
        var first = viewport.VisibleItems.FirstOrDefault();
        var index = first is null ? -1 : HealthRowsList.ItemContainerGenerator.IndexFromContainer(first);
        var title = index < 0 ? null : model.HealthRows.Take(index + 1).OfType<HealthSectionHeader>().LastOrDefault()?.Title;
        if (viewport.Scroll.ScrollableHeight > 0 && viewport.Scroll.VerticalOffset >= viewport.Scroll.ScrollableHeight - 0.5)
            title = model.HealthRows.OfType<HealthSectionHeader>().LastOrDefault()?.Title;
        HealthSectionNav.SelectedItem = model.HealthSections.FirstOrDefault(link => link.IsAvailable && link.Title == title);
    }

    private void CloseTransientContent()
    {
        HealthFilterPopup.IsOpen = false;
        CloseFileMenu();
        HideHealthActionToast();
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
        CloseFileMenu();
        fileMenu = menu;
        menu.Items.Clear();
        void Add(string text, ICommand command) => menu.Items.Add(new MenuItem
            { Header = text, Command = command, CommandParameter = row.Issue, Style = (Style)FindResource("FileMenuItemStyle") });
        Add("打开文件夹", model.OpenHealthFolderCommand);
        Add("复制路径", model.CopyHealthPathCommand);
        var batch = model.HealthActionAppliesToSelection(row);
        if (row.CanOfferDelete)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("FileMenuSeparatorStyle") });
            if (batch || row.CanOfferFileActions && System.IO.Path.GetExtension(row.Issue.Path).ToLowerInvariant() is not (".zip" or ".rar" or ".7z" or ".part" or ".crdownload" or ".tmp" or ".download"))
                Add(batch ? "禁用所选" : row.DisableMenuText, model.ToggleHealthFileEnabledCommand);
            Add(batch ? "删除所选" : "删除", model.DeleteHealthFileCommand);
        }
        if (row.Issue.TargetKind != HealthTargetKind.Directory)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("FileMenuSeparatorStyle") });
            Add(batch ? "忽略所选" : row.IgnoreMenuText, model.IgnoreHealthCommand);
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
        var viewport = ResultListViewport.Capture(HealthRowsList);
        var top = viewport?.Container(header) is { } container ? viewport.Top(container) : 0;
        var restoreFocus = button.IsKeyboardFocused;
        if (model.ToggleHealthGroup(header) is not { } updated || viewport is null) return;
        viewport.Restore(updated, top);
        if (restoreFocus && viewport.Container(updated) is { } item)
            ResultListViewport.FindChild<Button>(item)?.Focus();
    }

    private void HealthTrayGroup_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel model) model.ToggleHealthTray();
    }

    private void HealthTrayTitle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Expander expander })
            expander.SetCurrentValue(Expander.IsExpandedProperty, !expander.IsExpanded);
    }

    private void HealthSeverityFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.ButtonBase button && DataContext is MainWindowViewModel model
            && model.SelectHealthSeverity(button.CommandParameter as HealthIssueSeverity?))
            ResultListViewport.FindChild<ScrollViewer>(HealthRowsList)?.ScrollToTop();
    }

}
