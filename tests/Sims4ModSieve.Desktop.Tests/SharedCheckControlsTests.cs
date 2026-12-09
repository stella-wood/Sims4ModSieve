using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Desktop.Infrastructure;
using Sims4ModSieve.Desktop.ViewModels;
using static Sims4ModSieve.Desktop.Tests.ConflictPageRenderTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class SharedCheckControlsTests
{
    [TestMethod]
    public Task SharedFileRowKeepsCommandTargetAndSelectionSender() => WpfTestHost.RunAsync(async () =>
    {
        var target = new { Selection = new ConflictSelectionCell(), IsIgnored = false };
        object? invoked = null;
        var command = new RelayCommand(value => invoked = value);
        var row = new CheckFileRow { DataContext = target, Title = "sample.package", FilePath = "sample.package",
            DisplayPath = "sample.package", HasRelationships = false, IsMultiSelect = true, FolderCommand = command };
        var window = new Window { Content = row, Width = 600, Height = 200 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(row.Focusable);
            var button = Descendants<Button>(row).Single(item => item.Command == command);
            button.Command.Execute(button.CommandParameter);
            Assert.AreSame(target, invoked);
            object? selectionSender = null;
            row.SelectionClick += (sender, _) => selectionSender = sender;
            var checkbox = Descendants<CheckBox>(row).Single();
            checkbox.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.AreSame(checkbox, selectionSender);
            Assert.AreSame(target, checkbox.DataContext);
            row.IsSelectionEnabled = false;
            Assert.IsFalse(checkbox.IsEnabled);
            Assert.IsFalse(Descendants<Button>(row).Single(item => item.Name == "FileDetailsButton").IsVisible);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task SharedFileRowCollapsesEmptyMetadataAndKeepsNonEmptyMetadataVisible() => WpfTestHost.RunAsync(async () =>
    {
        var target = new { Selection = new ConflictSelectionCell(), IsIgnored = false };
        var row = new CheckFileRow { DataContext = target, Title = "deep.package", FilePath = @"C:\Mods\deep.package",
            DisplayPath = @"C:\Mods\deep.package", Metadata = "", HasRelationships = false };
        var window = new Window { Content = row, Width = 600, Height = 200 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var metadata = Descendants<TextBlock>(row).Single(text => text.Name == "MetadataText");
            Assert.AreEqual(Visibility.Collapsed, metadata.Visibility);
            row.Metadata = "2026-12-08 · 12 KB";
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(Visibility.Visible, metadata.Visibility);
            Assert.AreEqual("2026-12-08 · 12 KB", metadata.Text);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task SharedGroupHeaderKeepsExpandAndSelectionSenders() => WpfTestHost.RunAsync(async () =>
    {
        var target = new { Selection = new ConflictSelectionCell(), IsExpanded = false, ExpandName = "展开测试组", Key = "test", IsIgnored = false };
        var header = new CheckGroupHeader { DataContext = target, Title = "测试组", ShowSelection = true };
        var window = new Window { Content = header, Width = 600, Height = 200 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var clicks = 0;
            header.ExpandClick += (sender, _) => { Assert.AreSame(target, ((Button)sender).DataContext); clicks++; };
            foreach (var button in Descendants<Button>(header).Where(item => item.Name is "ChevronButton" or "ExpandButton"))
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.AreEqual(2, clicks);
            var selections = 0;
            header.SelectionClick += (_, _) => selections++;
            Descendants<CheckBox>(header).Single().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.AreEqual(1, selections);
        }
        finally { window.Close(); }
    });
    [TestMethod]
    public Task SharedFileRowKeepsUnavailableActionsVisible() => WpfTestHost.RunAsync(async () =>
    {
        var row = new CheckFileRow { DataContext = new { Selection = new ConflictSelectionCell(), IsIgnored = false },
            HasRelationships = false, CanIgnore = false, CanDelete = false, IgnoreText = "忽略", DeleteText = "删除" };
        var window = new Window { Content = row, Width = 600, Height = 200 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var actions = Descendants<Button>(row).Where(button => button.IsVisible).ToArray();
            Assert.AreEqual(3, actions.Length);
            Assert.IsTrue(actions[0].IsEnabled);
            Assert.IsFalse(actions[1].IsEnabled);
            Assert.IsFalse(actions[2].IsEnabled);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task SharedSelectionBarShowsHealthActionsOnlyInMultiSelect() => WpfTestHost.RunAsync(async () =>
    {
        var delete = new RelayCommand(_ => { });
        var disable = new RelayCommand(_ => { });
        var ignore = new RelayCommand(_ => { });
        var bar = new CheckSelectionBar { ShowIgnore = true, DeleteCommand = delete, DisableCommand = disable, IgnoreCommand = ignore };
        var window = new Window { Content = bar, Width = 700, Height = 200 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(Descendants<Button>(bar).Any(button => button.IsVisible));
            bar.IsMultiSelect = true;
            await WpfTestHost.LayoutAsync(window);
            CollectionAssert.AreEqual(new object[] { delete, disable, ignore },
                Descendants<Button>(bar).Where(button => button.IsVisible).Select(button => (object)button.Command).ToArray());
        }
        finally { window.Close(); }
    });
    [TestMethod]
    public Task ToolbarPathKeepsTailAndFullTooltipWhenWindowNarrows() => WpfTestHost.RunAsync(async () =>
    {
        const string path = @"C:\Users\Player\Documents\Electronic Arts\The Sims 4\Mods";
        var text = new TailPathText { FullPath = path };
        var window = new Window { Content = text, Width = 220, Height = 100 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            Assert.StartsWith("...", text.Text);
            Assert.EndsWith(@"\Mods", text.Text);
            Assert.AreEqual(path, text.ToolTip);
            window.Width = 1200;
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(path, text.Text);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task FilterPopupPlacementRespectsExpandRight() => WpfTestHost.RunAsync(() =>
    {
        var popup = new CheckFilterPopup();
        var defaultPlacement = popup.CustomPopupPlacementCallback!(new Size(220, 140), new Size(24, 24), new Point());
        Assert.AreEqual(-196d, defaultPlacement[0].Point.X, 0.01);
        Assert.AreEqual(24d, defaultPlacement[0].Point.Y, 0.01);
        popup.ExpandRight = true;
        var rightPlacement = popup.CustomPopupPlacementCallback!(new Size(220, 140), new Size(24, 24), new Point());
        Assert.AreEqual(0d, rightPlacement[0].Point.X, 0.01);
        Assert.AreEqual(24d, rightPlacement[0].Point.Y, 0.01);
        return Task.CompletedTask;
    });
}
