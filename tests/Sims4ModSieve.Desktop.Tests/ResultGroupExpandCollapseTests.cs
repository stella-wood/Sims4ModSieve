using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using static Sims4ModSieve.Desktop.Tests.ConflictPageRenderTests;
using static Sims4ModSieve.Desktop.Tests.ConflictV2SessionTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class ResultGroupExpandCollapseTests
{
    private static readonly int[] RapidDelaysMs = [50, 100, 150];

    [TestMethod]
    public Task AnimateHeightCancelPreventsStaleCompletedFromInterruptingNextExpandCollapse() => WpfTestHost.RunAsync(async () =>
    {
        var body = new Border { Width = 120, Height = 0, Background = Brushes.Transparent };
        var window = new Window { Width = 300, Height = 300, Content = body };
        WpfTestHost.ShowOffScreen(window);
        await WpfTestHost.LayoutAsync(window);

        var completed = new List<int>();
        var cancelFirst = ResultListViewport.AnimateHeight(body, 0, 240, true, 0, () => completed.Add(1));
        await Task.Delay(120);
        cancelFirst();
        var secondEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = Stopwatch.StartNew();
        ResultListViewport.AnimateHeight(body, body.Height, 0, false, 0, () =>
        {
            completed.Add(2);
            secondEnded.TrySetResult();
        });
        await secondEnded.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var secondDurationMs = sw.ElapsedMilliseconds;
        await Task.Delay(120);

        CollectionAssert.AreEqual(new[] { 2 }, completed, "已取消的旧动画不应触发 Completed");
        Assert.IsTrue(secondDurationMs >= 160, $"新收起动画不应被旧动画提前掐断，实际耗时 {secondDurationMs}ms");
        Assert.IsFalse(DependencyPropertyHelper.GetValueSource(body, FrameworkElement.HeightProperty).IsAnimated,
            "新动画正常结束后应解除高度动画时钟");
    });

    [TestMethod]
    public Task DuplicateGroupRapidExpandCollapseTakesEffectEveryClick() => WpfTestHost.RunAsync(async () =>
    {
        var report = Duplicates(@"C:\Mods\a.package", @"C:\Mods\b.package");
        report = report with
        {
            Groups = Enumerable.Range(0, 24).Select(group => Duplicates(Enumerable.Range(0, 8)
                .Select(file => $@"C:\Mods\group{group:D2}\file{file:D2}.package").ToArray()).Groups.Single() with { Sha256 = $"DUPHASH{group:D2}" }).ToArray(),
        };
        using var temp = new TempDirectory();
        var duplicateSession = new DuplicateResultSession();
        var model = new MainWindowViewModel(new DuplicateRunService(DuplicateScanner.CreateDefault()),
            new FolderPickerService(), new DuplicateSettingsStore(temp.Path), resultSession: duplicateSession);
        model.OpenDuplicateScannerCommand.Execute(null);
        var groups = duplicateSession.PrepareGroups(report.Groups);
        foreach (var group in groups) group.IsExpanded = false;
        duplicateSession.Replace(groups);

        var window = OpenWindow(model);
        await WpfTestHost.LayoutAsync(window);

        var list = Descendants<ListBox>(window).Single(element => element.Name == "DuplicateGroupsList");
        var scroll = Descendants<ScrollViewer>(list).First();
        var presenter = Descendants<ScrollContentPresenter>(scroll).First();
        var target = groups[8];
        list.ScrollIntoView(target);
        await WpfTestHost.LayoutAsync(window);
        var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target);
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + container.TranslatePoint(new Point(), presenter).Y - presenter.ActualHeight * 0.35);
        await WpfTestHost.LayoutAsync(window);

        container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target);
        var expander = Descendants<Expander>(container).Single();
        var body = (Border)expander.Template.FindName("ExpandedContent", expander);
        var headerToggle = Descendants<ToggleButton>(expander).Single(button => button.Name == "DuplicateHeaderToggle");
        var arrowToggle = Descendants<ToggleButton>(expander).Single(button => button.Name == "ExpanderArrowToggle");

        var flips = 0;
        var flipTrace = new List<string>();
        void OnGroupChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(DuplicateGroupViewModel.IsExpanded))
            {
                flips++;
                flipTrace.Add($"flip#{flips}={target.IsExpanded}");
            }
        }
        target.PropertyChanged += OnGroupChanged;

        try
        {
            var totalClicks = 0;
            foreach (var toggle in new[] { headerToggle, arrowToggle })
            {
                var fixedWindowPoint = toggle.TranslatePoint(new Point(toggle.ActualWidth / 2, toggle.ActualHeight / 2), window);
                foreach (var delayMs in RapidDelaysMs)
                {
                    for (var round = 0; round < 3; round++)
                    {
                        var captureFrames = ReferenceEquals(toggle, headerToggle) && delayMs == 100 && round == 0;
                        var expectedBefore = target.IsExpanded;
                        var flipsBefore = flips;
                        if (captureFrames) Save(window, "duplicate-01-before-expand.png");
                        ClickDuplicateToggleAtPoint(window, fixedWindowPoint, toggle, $"Duplicate {toggle.Name} delay={delayMs}ms round={round} click1");
                        totalClicks++;
                        await Task.Delay(delayMs);
                        if (captureFrames) Save(window, "duplicate-02-mid-expand-100ms.png");
                        ClickDuplicateToggleAtPoint(window, fixedWindowPoint, toggle, $"Duplicate {toggle.Name} delay={delayMs}ms round={round} click2");
                        totalClicks++;
                        if (captureFrames)
                        {
                            await Task.Delay(90);
                            Save(window, "duplicate-03-mid-collapse-90ms.png");
                            await Task.Delay(330);
                        }
                        else await Task.Delay(420);
                        await WpfTestHost.LayoutAsync(window);
                        if (captureFrames) Save(window, "duplicate-04-after-collapse.png");

                        var diag = $"Duplicate {toggle.Name} delay={delayMs}ms round={round} clicks={totalClicks} flips={flips} (delta={flips - flipsBefore}) "
                            + $"expected={expectedBefore} actual={target.IsExpanded} "
                            + $"bodyVis={body.Visibility} bodyH={body.Height} bodyActualH={body.ActualHeight} "
                            + $"headerTop={container.TranslatePoint(new Point(), presenter).Y:F1} trace=[{string.Join(",", flipTrace.TakeLast(6))}]";
                        Assert.AreEqual(totalClicks, flips, "每一次点击都应翻转展开状态；" + diag);
                        AssertDuplicateVisualConsistency(target, expander, body, arrowToggle, expectedBefore, diag);
                    }

                    var burstExpected = target.IsExpanded;
                    for (var step = 0; step < 6; step++)
                    {
                        ClickDuplicateToggleAtPoint(window, fixedWindowPoint, toggle, $"DuplicateBurst {toggle.Name} delay={delayMs}ms step={step}");
                        totalClicks++;
                        burstExpected = !burstExpected;
                        if (step < 5) await Task.Delay(delayMs);
                    }
                    await Task.Delay(420);
                    await WpfTestHost.LayoutAsync(window);

                    var burstDiag = $"DuplicateBurst {toggle.Name} delay={delayMs}ms clicks={totalClicks} flips={flips} "
                        + $"expected={burstExpected} actual={target.IsExpanded} "
                        + $"bodyVis={body.Visibility} bodyH={body.Height} bodyActualH={body.ActualHeight} "
                        + $"trace=[{string.Join(",", flipTrace.TakeLast(8))}]";
                    Assert.AreEqual(totalClicks, flips, "连续快速点击每次都应生效；" + burstDiag);
                    AssertDuplicateVisualConsistency(target, expander, body, arrowToggle, burstExpected, burstDiag);
                }
            }
        }
        finally
        {
            target.PropertyChanged -= OnGroupChanged;
        }
    });

    [TestMethod]
    public Task ConflictGroupRapidExpandCollapseTakesEffectEveryClick() => WpfTestHost.RunAsync(async () =>
    {
        var report = Duplicates(@"C:\Mods\a.package", @"C:\Mods\b.package");
        report = report with
        {
            Groups = Enumerable.Range(0, 8).Select(group => Duplicates(Enumerable.Range(0, group == 0 ? 14 : 8)
                .Select(file => $@"C:\Mods\group{group:D2}\file{file:D2}.package").ToArray()).Groups.Single() with { Sha256 = $"CONFHASH{group:D2}" }).ToArray(),
        };
        using var temp = new TempDirectory();
        var model = new MainWindowViewModel(new DuplicateRunService(DuplicateScanner.CreateDefault()),
            new FolderPickerService(), new DuplicateSettingsStore(temp.Path));
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        await SetSessionAsync(model, V2([], [], report), "all");
        model.ToggleConflictExpanded(model.ConflictRows.First(row => row.IsCardStart));
        await model.ConflictRowsRefreshTask;

        var window = OpenWindow(model);
        await WpfTestHost.LayoutAsync(window);

        var list = Descendants<ListBox>(window).Single(element => element.Name == "ConflictRowsList");
        var scroll = Descendants<ScrollViewer>(list).First();
        var presenter = Descendants<ScrollContentPresenter>(scroll).First();
        scroll.ScrollToEnd();
        await WpfTestHost.LayoutAsync(window);
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight);
        await WpfTestHost.LayoutAsync(window);

        var targetRow = model.ConflictRows.Where(row => row.IsCardStart).ElementAt(3);
        var key = targetRow.Key;

        var flips = 0;
        var lastKnownExpanded = CurrentConflictHeader(model, key).IsExpanded;
        var flipTrace = new List<string>();
        void OnModelChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(MainWindowViewModel.ConflictRows)) return;
            var current = model.ConflictRows.FirstOrDefault(row => row.Key == key);
            if (current is not null && current.IsExpanded != lastKnownExpanded)
            {
                lastKnownExpanded = current.IsExpanded;
                flips++;
                flipTrace.Add($"flip#{flips}={current.IsExpanded}");
            }
        }
        model.PropertyChanged += OnModelChanged;

        try
        {
            var totalClicks = 0;
            foreach (var buttonName in new[] { "ExpandButton", "ChevronButton" })
            {
                var initialContainer = ConflictHeaderContainer(list, key)!;
                var initialButton = Descendants<Button>(initialContainer).Single(element => element.Name == buttonName);
                var fixedWindowPoint = initialButton.TranslatePoint(new Point(initialButton.ActualWidth / 2, initialButton.ActualHeight / 2), window);

                foreach (var delayMs in RapidDelaysMs)
                {
                    for (var round = 0; round < 3; round++)
                    {
                        var expectedBefore = CurrentConflictHeader(model, key).IsExpanded;
                        var flipsBefore = flips;
                        ClickConflictButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"Conflict {buttonName} delay={delayMs}ms round={round} click1");
                        totalClicks++;
                        await Task.Delay(delayMs);
                        ClickConflictButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"Conflict {buttonName} delay={delayMs}ms round={round} click2");
                        totalClicks++;
                        await model.ConflictRowsRefreshTask;
                        await Task.Delay(420);
                        await WpfTestHost.LayoutAsync(window);

                        var diag = $"Conflict {buttonName} delay={delayMs}ms round={round} clicks={totalClicks} flips={flips} (delta={flips - flipsBefore}) "
                            + $"expected={expectedBefore} actual={CurrentConflictHeader(model, key).IsExpanded} "
                            + $"headerTop={ConflictHeaderContainer(list, key)?.TranslatePoint(new Point(), presenter).Y:F1} "
                            + $"trace=[{string.Join(",", flipTrace.TakeLast(6))}]";
                        Assert.AreEqual(totalClicks, flips, "每一次点击都应翻转展开状态；" + diag);
                        AssertConflictVisualConsistency(model, list, key, expectedBefore, diag);
                    }

                    var burstExpected = CurrentConflictHeader(model, key).IsExpanded;
                    for (var step = 0; step < 6; step++)
                    {
                        ClickConflictButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"ConflictBurst {buttonName} delay={delayMs}ms step={step}");
                        totalClicks++;
                        burstExpected = !burstExpected;
                        if (step < 5) await Task.Delay(delayMs);
                    }
                    await model.ConflictRowsRefreshTask;
                    await Task.Delay(420);
                    await WpfTestHost.LayoutAsync(window);

                    var burstDiag = $"ConflictBurst {buttonName} delay={delayMs}ms clicks={totalClicks} flips={flips} "
                        + $"expected={burstExpected} actual={CurrentConflictHeader(model, key).IsExpanded} "
                        + $"trace=[{string.Join(",", flipTrace.TakeLast(8))}]";
                    Assert.AreEqual(totalClicks, flips, "连续快速点击每次都应生效；" + burstDiag);
                    AssertConflictVisualConsistency(model, list, key, burstExpected, burstDiag);
                }
            }
        }
        finally
        {
            model.PropertyChanged -= OnModelChanged;
        }
    });

    [TestMethod]
    public Task HealthGroupRapidExpandCollapseTakesEffectEveryClick() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new HealthFixture();
        fixture.Packages.Files = Enumerable.Range(0, 12)
            .Select(index => new HealthFile(System.IO.Path.Combine(fixture.Root, "A", "B", "C", "D", "E", "F", $"deep-{index:D2}.package")))
            .Concat(Enumerable.Range(0, 12).Select(index => new HealthFile(System.IO.Path.Combine(fixture.Root, $"download-{index:D2}.part"))))
            .ToArray();
        fixture.Packages.Issues = Enumerable.Range(0, 10)
            .Select(index => new PackageConflictScanIssue(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead,
                System.IO.Path.Combine(fixture.Root, $"broken-{index:D2}.package"), ""))
            .ToArray();
        fixture.Environment = new([fixture.Root], ThumbnailCacheSize: 42);
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");

        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().First());
        await WpfTestHost.LayoutAsync(window);

        var page = Descendants<HealthPage>(window).Single();
        var list = (ListBox)page.FindName("HealthRowsList");
        var viewport = ResultListViewport.Capture(list)!;
        var target = model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Title == "文件损坏");
        var key = target.Key;
        list.ScrollIntoView(target);
        await WpfTestHost.LayoutAsync(window);
        var item = viewport.Container(target)!;
        var desiredOffset = Math.Clamp(viewport.Scroll.VerticalOffset + viewport.Top(item) - viewport.Height * 0.35, 0, viewport.Scroll.ScrollableHeight);
        viewport.Scroll.ScrollToVerticalOffset(desiredOffset);
        await WpfTestHost.LayoutAsync(window);

        var flips = 0;
        var lastKnownExpanded = CurrentHealthHeader(model, key).IsExpanded;
        var flipTrace = new List<string>();
        void OnModelChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(MainWindowViewModel.HealthRows)) return;
            var current = model.HealthRows.OfType<HealthGroupHeader>().FirstOrDefault(header => header.Key == key);
            if (current is not null && current.IsExpanded != lastKnownExpanded)
            {
                lastKnownExpanded = current.IsExpanded;
                flips++;
                flipTrace.Add($"flip#{flips}={current.IsExpanded}");
            }
        }
        model.PropertyChanged += OnModelChanged;

        try
        {
            var totalClicks = 0;
            foreach (var buttonName in new[] { "ExpandButton", "ChevronButton" })
            {
                var initialContainer = HealthHeaderContainer(list, key)!;
                var initialButton = Descendants<Button>(initialContainer).Single(element => element.Name == buttonName);
                var fixedWindowPoint = initialButton.TranslatePoint(new Point(initialButton.ActualWidth / 2, initialButton.ActualHeight / 2), window);

                foreach (var delayMs in RapidDelaysMs)
                {
                    for (var round = 0; round < 3; round++)
                    {
                        var captureFrames = buttonName == "ExpandButton" && delayMs == 100 && round == 0;
                        var expectedBefore = CurrentHealthHeader(model, key).IsExpanded;
                        var flipsBefore = flips;
                        if (captureFrames) Save(window, "health-01-before-expand.png");
                        ClickHealthButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"Health {buttonName} delay={delayMs}ms round={round} click1");
                        totalClicks++;
                        await Task.Delay(delayMs);
                        if (captureFrames) Save(window, "health-02-mid-expand-100ms.png");
                        ClickHealthButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"Health {buttonName} delay={delayMs}ms round={round} click2");
                        totalClicks++;
                        await Task.Delay(420);
                        await WpfTestHost.LayoutAsync(window);
                        if (captureFrames) Save(window, "health-03-after-collapse.png");

                        var diag = $"Health {buttonName} delay={delayMs}ms round={round} clicks={totalClicks} flips={flips} (delta={flips - flipsBefore}) "
                            + $"expected={expectedBefore} actual={CurrentHealthHeader(model, key).IsExpanded} "
                            + $"trace=[{string.Join(",", flipTrace.TakeLast(6))}]";
                        Assert.AreEqual(totalClicks, flips, "每一次点击都应翻转展开状态；" + diag);
                        AssertHealthVisualConsistency(model, list, key, expectedBefore, diag);
                    }

                    var burstExpected = CurrentHealthHeader(model, key).IsExpanded;
                    for (var step = 0; step < 6; step++)
                    {
                        ClickHealthButtonAtPoint(window, list, key, buttonName, fixedWindowPoint, $"HealthBurst {buttonName} delay={delayMs}ms step={step}");
                        totalClicks++;
                        burstExpected = !burstExpected;
                        if (step < 5) await Task.Delay(delayMs);
                    }
                    await Task.Delay(420);
                    await WpfTestHost.LayoutAsync(window);

                    var burstDiag = $"HealthBurst {buttonName} delay={delayMs}ms clicks={totalClicks} flips={flips} "
                        + $"expected={burstExpected} actual={CurrentHealthHeader(model, key).IsExpanded} "
                        + $"trace=[{string.Join(",", flipTrace.TakeLast(8))}]";
                    Assert.AreEqual(totalClicks, flips, "连续快速点击每次都应生效；" + burstDiag);
                    AssertHealthVisualConsistency(model, list, key, burstExpected, burstDiag);
                }
            }
        }
        finally
        {
            model.PropertyChanged -= OnModelChanged;
        }
    });

    private static void ToggleDuplicateClick(ToggleButton toggle)
    {
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, toggle.IsChecked != true);
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, toggle));
    }

    private static void ClickDuplicateToggleAtPoint(Window window, Point windowPoint, ToggleButton expectedToggle, string context)
    {
        window.UpdateLayout();
        var hit = window.InputHitTest(windowPoint) as DependencyObject;
        Assert.IsTrue(IsWithin(hit, expectedToggle),
            $"固定坐标命中偏移，未命中 {expectedToggle.Name}；hit={Describe(hit)}，context={context}");
        ToggleDuplicateClick(expectedToggle);
    }

    private static void ClickConflictButtonAtPoint(Window window, ListBox list, string key, string buttonName, Point windowPoint, string context)
    {
        window.UpdateLayout();
        var container = ConflictHeaderContainer(list, key);
        Assert.IsNotNull(container, $"未找到冲突组标题容器；context={context}");
        var expectedButton = Descendants<Button>(container).Single(button => button.Name == buttonName);
        var hit = window.InputHitTest(windowPoint) as DependencyObject;
        Assert.IsTrue(IsWithin(hit, expectedButton),
            $"固定坐标命中偏移，未命中 {buttonName}；hit={Describe(hit)}，context={context}");
        expectedButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, expectedButton));
    }

    private static void ClickHealthButtonAtPoint(Window window, ListBox list, string key, string buttonName, Point windowPoint, string context)
    {
        window.UpdateLayout();
        var container = HealthHeaderContainer(list, key);
        Assert.IsNotNull(container, $"未找到健康组标题容器；context={context}");
        var expectedButton = Descendants<Button>(container).Single(button => button.Name == buttonName);
        var hit = window.InputHitTest(windowPoint) as DependencyObject;
        Assert.IsTrue(IsWithin(hit, expectedButton),
            $"固定坐标命中偏移，未命中 {buttonName}；hit={Describe(hit)}，context={context}");
        expectedButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, expectedButton));
    }

    private static bool IsWithin(DependencyObject? current, DependencyObject ancestor)
    {
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static string Describe(DependencyObject? node) => node is FrameworkElement element
        ? $"{element.GetType().Name}/{element.Name} (dc={element.DataContext?.GetType().Name})"
        : node?.GetType().Name ?? "<null>";

    private static void AssertDuplicateVisualConsistency(DuplicateGroupViewModel group, Expander expander, Border body,
        ToggleButton arrowToggle, bool expectedExpanded, string diag)
    {
        Assert.AreEqual(expectedExpanded, group.IsExpanded, "模型 IsExpanded 应与预期一致；" + diag);
        Assert.AreEqual(expectedExpanded, expander.IsExpanded, "Expander.IsExpanded 应与模型一致；" + diag);
        Assert.AreEqual(expectedExpanded, arrowToggle.IsChecked == true, "箭头按钮 IsChecked 应与模型一致；" + diag);
        Assert.IsFalse(DependencyPropertyHelper.GetValueSource(body, FrameworkElement.HeightProperty).IsAnimated, "收尾后不应残留高度动画；" + diag);
        Assert.IsTrue(double.IsNaN(body.Height), "收尾后内容区 Height 应恢复自动；" + diag);
        Assert.AreEqual(expectedExpanded ? Visibility.Visible : Visibility.Collapsed, body.Visibility, "内容区可见性应与展开状态一致；" + diag);
        if (expectedExpanded) Assert.IsTrue(body.ActualHeight > 0, "展开后内容区实际高度应大于 0；" + diag);
        else Assert.AreEqual(0d, body.ActualHeight, 0.5, "收起后内容区实际高度应为 0；" + diag);

        var chevron = (System.Windows.Shapes.Path)arrowToggle.Template.FindName("Chevron", arrowToggle);
        var startY = System.Windows.Media.PathGeometry.CreateFromGeometry(chevron.Data).Figures[0].StartPoint.Y;
        Assert.AreEqual(expectedExpanded ? 5d : 1d, startY, 0.01, "箭头方向应与展开状态一致；" + diag);
    }

    private static void AssertConflictVisualConsistency(MainWindowViewModel model, ListBox list, string key, bool expectedExpanded, string diag)
    {
        var header = CurrentConflictHeader(model, key);
        Assert.AreEqual(expectedExpanded, header.IsExpanded, "冲突组模型 IsExpanded 应与预期一致；" + diag);
        Assert.IsFalse(list.Items.OfType<ListBoxItem>().Any(row => row.Tag is ConflictResultRow tag && tag.Key == key),
            "收尾后不应残留动画占位行；" + diag);

        var childRows = list.Items.OfType<ConflictResultRow>().Where(row => !row.IsCardStart && row.OwnerKey == key).ToArray();
        if (expectedExpanded)
        {
            Assert.IsTrue(childRows.Length > 0, "展开后应显示组内子行；" + diag);
            var firstChild = list.ItemContainerGenerator.ContainerFromItem(childRows[0]) as FrameworkElement;
            Assert.IsNotNull(firstChild, "展开后首个子行应已生成；" + diag);
            Assert.AreEqual(Visibility.Visible, firstChild.Visibility, "展开后首个子行应可见；" + diag);
            Assert.IsTrue(firstChild.ActualHeight > 0, "展开后首个子行高度应大于 0；" + diag);
        }
        else
        {
            Assert.AreEqual(0, childRows.Length, "收起后不应残留组内子行；" + diag);
        }

        var container = ConflictHeaderContainer(list, key);
        Assert.IsNotNull(container, "标题容器应存在；" + diag);
        AssertChevronAngle(container, expectedExpanded, diag);
    }

    private static void AssertHealthVisualConsistency(MainWindowViewModel model, ListBox list, string key, bool expectedExpanded, string diag)
    {
        var header = CurrentHealthHeader(model, key);
        Assert.AreEqual(expectedExpanded, header.IsExpanded, "健康组模型 IsExpanded 应与预期一致；" + diag);
        Assert.IsFalse(list.Items.OfType<ListBoxItem>().Any(row => row.Tag is HealthGroupHeader tag && tag.Key == key),
            "收尾后不应残留动画占位行；" + diag);

        var items = list.Items.Cast<object>().ToArray();
        var headerIndex = Array.FindIndex(items, row => row is HealthGroupHeader h && h.Key == key);
        Assert.IsTrue(headerIndex >= 0, "列表中应包含该健康组标题；" + diag);
        var childRows = items.Skip(headerIndex + 1).TakeWhile(row => row is HealthFindingRow).Cast<HealthFindingRow>().ToArray();
        if (expectedExpanded)
        {
            Assert.IsTrue(childRows.Length > 0, "展开后应显示组内子行；" + diag);
            var firstChild = list.ItemContainerGenerator.ContainerFromItem(childRows[0]) as FrameworkElement;
            Assert.IsNotNull(firstChild, "展开后首个子行应已生成；" + diag);
            Assert.AreEqual(Visibility.Visible, firstChild.Visibility, "展开后首个子行应可见；" + diag);
            Assert.IsTrue(firstChild.ActualHeight > 0, "展开后首个子行高度应大于 0；" + diag);
        }
        else
        {
            Assert.AreEqual(0, childRows.Length, "收起后不应残留组内子行；" + diag);
        }

        var container = HealthHeaderContainer(list, key);
        Assert.IsNotNull(container, "标题容器应存在；" + diag);
        AssertChevronAngle(container, expectedExpanded, diag);
    }

    private static void AssertChevronAngle(DependencyObject headerContainer, bool expectedExpanded, string diag)
    {
        var chevronButton = Descendants<Button>(headerContainer).Single(button => button.Name == "ChevronButton");
        var arrow = (System.Windows.Shapes.Path)chevronButton.Template.FindName("Arrow", chevronButton);
        var angle = (arrow.RenderTransform as RotateTransform)?.Angle ?? 0d;
        Assert.AreEqual(expectedExpanded ? 90d : 0d, angle, 0.01, "箭头方向应与展开状态一致；" + diag);
    }

    private static ConflictResultRow CurrentConflictHeader(MainWindowViewModel model, string key) =>
        model.ConflictRows.Single(row => row.Key == key);

    private static ListBoxItem? ConflictHeaderContainer(ListBox list, string key) =>
        Descendants<ListBoxItem>(list).FirstOrDefault(row => row.DataContext is ConflictResultRow data && data.Key == key);

    private static HealthGroupHeader CurrentHealthHeader(MainWindowViewModel model, string key) =>
        model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key);

    private static ListBoxItem? HealthHeaderContainer(ListBox list, string key) =>
        Descendants<ListBoxItem>(list).FirstOrDefault(row => row.DataContext is HealthGroupHeader data && data.Key == key);

    private sealed class HealthFixture : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Sims4ModSieve-HealthExpand-" + Guid.NewGuid().ToString("N"));
        public StubPackageScanner Packages { get; } = new();
        public HealthEnvironmentSnapshot Environment { get; set; } = new([]);
        public HealthFixture() => Directory.CreateDirectory(Root);

        public MainWindowViewModel CreateModel() => new(new StubDuplicates(), new StubFolderPicker(),
            new StubSettingsStore(new(Root, [])), packageConflictScanner: Packages, scriptModuleScanner: new StubScriptScanner(),
            resourceContentComparer: new StubComparer(), modDisableService: new ModDisableService(System.IO.Path.Combine(Root, "disabled")),
            readHealthEnvironment: (_, _) => Environment);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class StubPackageScanner : IPackageConflictScanner
    {
        public IReadOnlyList<HealthFile> Files { get; set; } = [];
        public IReadOnlyList<PackageConflictScanIssue> Issues { get; set; } = [];
        public Task<PackageConflictScanReport> ScanAsync(PackageConflictScanRequest request,
            IProgress<PackageConflictScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PackageConflictScanReport(DateTime.UnixEpoch, DateTime.UnixEpoch,
                request.Sources.Select(source => new ScanSourceSnapshot(source.Id, source.Path, source.Order, source.Label ?? source.Path, false, false)).ToArray(),
                0, 0, [], [], Issues)
            {
                HealthDiscovery = request.CollectHealthData ? new(Files, [], []) : null,
            });
    }

    private sealed class StubScriptScanner : IScriptModuleScanner
    {
        public Task<ScriptModuleScanReport> ScanAsync(ScriptModuleScanRequest request,
            IProgress<ScriptModuleScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScriptModuleScanReport(DateTime.UnixEpoch, DateTime.UnixEpoch, [], new(), 0, 0, [], 0, [], [], 0));
    }

    private sealed class StubComparer : IResourceContentComparer
    {
        public Task<ResourceContentComparisonReport> CompareAsync(ResourceContentComparisonRequest request,
            IProgress<ResourceContentComparisonProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ResourceContentComparisonReport(DateTime.UnixEpoch, DateTime.UnixEpoch, new(), [], [], 0));
    }

    private sealed class StubDuplicates : IDuplicateRunService
    {
        public Task<DuplicateReport> RunAsync(DuplicateRunInput input, IProgress<DuplicateScanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DuplicateReport(DateTime.UnixEpoch, DateTime.UnixEpoch, [], 0, 0, [], []));
    }

    private sealed class StubSettingsStore(DuplicateSettings value) : IDuplicateSettingsStore
    {
        public DuplicateSettings? Load() => value;
        public void Save(DuplicateSettings settings) => value = settings;
    }

    private sealed class StubFolderPicker : IFolderPickerService
    {
        public string? PickFolder(string title, string? initialDirectory = null) => null;
    }
}
