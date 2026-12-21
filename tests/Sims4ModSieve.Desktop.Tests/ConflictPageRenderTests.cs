using Sims4ModSieve.Core.Settings;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using static Sims4ModSieve.Desktop.Tests.ConflictResultSessionTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class ConflictPageRenderTests
{
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [TestMethod]
    public Task FileContextMenuTargetsRowAndCopiesFullPathWithoutIcons() => WpfTestHost.RunAsync(async () =>
    {
        string? copied = null;
        var model = CreateModel(value => copied = value);
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var session = ConflictV2SessionTests.VersionSession();
        session.ToggleExpanded(session.Cards.Single().Key);
        await SetSessionAsync(model, session, "all");
        var window = OpenWindow(model);
        WpfTestHost.PlaceOnScreen(window);
        await WpfTestHost.LayoutAsync(window);
        var row = model.ConflictRows.First(row => row.File is not null);
        var surface = Descendants<Border>(window).Single(border => border.Name == "FileSurface" && ReferenceEquals(border.DataContext, row));
        // 完整路径的悬停提示挂在文件名那一列，不挂整行，免得提示框盖住右侧按钮
        Assert.IsNull(surface.ToolTip);
        Assert.IsTrue(Descendants<FrameworkElement>(surface).Any(element => element is not Button && Equals(element.ToolTip, row.FilePath)));
        var actions = Descendants<Button>(surface).Where(button => button.Command == model.OpenConflictFolderCommand
            || button.Command == model.IgnoreConflictCommand || button.Command == model.DeleteConflictFileCommand).ToArray();
        Assert.AreEqual(3, actions.Length);
        foreach (var action in actions)
        {
            Assert.IsTrue(action.IsVisible);
            Assert.AreSame(row, action.CommandParameter);
            foreach (var fraction in new[] { .1, .5, .9 })
                Assert.IsTrue(IsInside(action.InputHitTest(new Point(action.ActualWidth * fraction, action.ActualHeight * fraction)) as DependencyObject, action));
        }
        await WpfTestHost.MoveMouseAsync(surface);
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(200);
        var menu = surface.ContextMenu;
        Assert.IsTrue(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().ToArray();
        CollectionAssert.AreEqual(new[] { "打开文件夹", "复制路径", "禁用", "删除", "查看文件关系", "忽略该文件" },
            items.Select(item => item.Header.ToString()).ToArray());
        Assert.IsTrue(items.All(item => item.Icon is null && ReferenceEquals(item.CommandParameter, row)));
        Assert.AreEqual(0, Descendants<System.Windows.Shapes.Path>(menu).Count());
        await WpfTestHost.MoveMouseAsync(items[1]);
        Assert.IsTrue(menu.IsOpen);
        Assert.AreEqual(2, menu.Items.OfType<Separator>().Count());
        Assert.IsFalse(surface.IsMouseOver);
        Save(window, "file-context-menu.png", menu);
        Save(window, "file-context-menu-source.png");
        await WpfTestHost.MoveMouseAsync(items[1], new Point(items[1].ActualWidth * .05, items[1].ActualHeight / 2));
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(50);
        Assert.IsTrue(menu.IsOpen);
        Assert.IsFalse(surface.IsMouseOver);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        // CI 机器偶尔慢，点击要过一会儿才执行；等到复制完成，最多 5 秒
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (copied is null && waited.Elapsed.TotalSeconds < 5) await Task.Delay(50);
        Assert.AreEqual(row.File!.Path, copied);
        Assert.IsFalse(menu.IsOpen);
        Assert.IsFalse(model.ConflictRows.Any(item => item.IsIgnored));
        await WpfTestHost.MoveMouseAsync(surface);
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(200);
        Assert.IsTrue(menu.IsOpen);
        model.GoHomeCommand.Execute(null);
        Assert.IsFalse(menu.IsOpen);
        window.Close();
    });

    [TestMethod]
    public Task LatestAndCollectionTagsPrecedeAnnotations() => WpfTestHost.RunAsync(async () =>
    {
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        foreach (var session in new[] { ConflictV2SessionTests.VersionSession(), ConflictV2SessionTests.ContainmentSession() })
        {
            var card = session.Cards.Single(card => card.Type is "suspected" or "collection");
            session.ToggleExpanded(card.Key);
            await SetSessionAsync(model, session, "all");
            foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
            {
                window.Width = width;
                window.Height = height;
                await WpfTestHost.LayoutAsync(window);
                var row = model.ConflictRows.First(row => row.OwnerKey == card.Key && row.Kind == ConflictRowKind.File);
                Assert.AreEqual(card.Type == "suspected" ? "最新" : "合集", row.Tag);
                var title = Descendants<TextBlock>(window).Single(text => ReferenceEquals(text.DataContext, row) && text.Name == "Title");
                var tag = Descendants<Border>(window).Single(border => ReferenceEquals(border.DataContext, row) && border.Name == "FileTag");
                var annotation = Descendants<Border>(window).Single(border => ReferenceEquals(border.DataContext, row) && border.Name == "AnnotationSurface");
                var panel = (Panel)VisualTreeHelper.GetParent(title);
                Assert.IsTrue(panel.Children.IndexOf(title) < panel.Children.IndexOf(tag));
                Assert.IsTrue(panel.Children.IndexOf(tag) < panel.Children.IndexOf(annotation));
                Assert.IsTrue(tag.IsVisible);
                var titleOrigin = title.TranslatePoint(new Point(), window);
                var tagOrigin = tag.TranslatePoint(new Point(), window);
                var annotationOrigin = annotation.TranslatePoint(new Point(), window);
                Assert.IsTrue(titleOrigin.X + title.ActualWidth <= tagOrigin.X);
                Assert.IsTrue(tagOrigin.X + tag.ActualWidth <= annotationOrigin.X);
                var details = Descendants<Button>(window).Single(button => ReferenceEquals(button.DataContext, row) && button.Name == "FileDetailsButton");
                Assert.IsTrue(IsInside(window.InputHitTest(details.TranslatePoint(new Point(details.ActualWidth / 2, details.ActualHeight / 2), window)) as DependencyObject, details));
                Assert.IsFalse(IsInside(window.InputHitTest(annotation.TranslatePoint(new Point(annotation.ActualWidth / 2, annotation.ActualHeight / 2), window)) as DependencyObject, details));
                Save(window, $"{card.Type}-tags-before-counts-{width}x{height}.png");
            }
        }
    });

    [TestMethod]
    public Task IncompleteReasonsSitBesideGroupNumbersAboveFilesAndSupportActions() => WpfTestHost.RunAsync(async () =>
    {
        var package = @"C:\Mods\人物（男）\0274\妆容皮肤\brovi_cheta_s_sima_kotika_packageHQ.package";
        var script = @"C:\Mods\未完成脚本.ts4script";
        var session = Session([Resource(1, (package, null))], [(package, 1)],
            Scripts(issues: [new(ScriptArchiveIssueCode.NotZip, ScriptArchiveIssueStage.Structure, script, "ignored")]));
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        await SetSessionAsync(model, session, "all");
        foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
        {
            window.Width = width;
            window.Height = height;
            await WpfTestHost.LayoutAsync(window);
            var list = Descendants<ListBox>(window).Single(list => list.Name == "ConflictRowsList");
            var headers = model.ConflictRows.Where(row => row.IsCardStart).ToArray();
            Assert.AreEqual(2, headers.Length);
            Assert.IsFalse(Descendants<Button>(list).Any(button => button.Name == "ExpandButton" && button.IsVisible));
            foreach (var header in headers)
            {
                Assert.IsFalse(header.IsExpandable);
                var file = model.ConflictRows.Single(row => row.OwnerKey == header.Key && row.Kind == ConflictRowKind.File);
                var title = Descendants<TextBlock>(list).Single(text => ReferenceEquals(text.DataContext, file) && text.Name == "Title");
                var number = Descendants<TextBlock>(list).Single(text => ReferenceEquals(text.DataContext, header) && text.Name == "GroupLabel");
                var reason = Descendants<TextBlock>(list).Single(text => ReferenceEquals(text.DataContext, header) && text.Name == "ProblemReason");
                Assert.IsTrue(number.IsVisible);
                Assert.AreEqual(header.GroupLabel, number.Text);
                Assert.AreEqual(header.Annotation, reason.Text);
                var numberOrigin = number.TranslatePoint(new Point(), window);
                var reasonOrigin = reason.TranslatePoint(new Point(), window);
                Assert.IsTrue(numberOrigin.X + number.ActualWidth <= reasonOrigin.X, "原因应在组号右侧");
                Assert.IsTrue(numberOrigin.Y < reasonOrigin.Y + reason.ActualHeight && reasonOrigin.Y < numberOrigin.Y + number.ActualHeight,
                    "组号与原因应位于同一行");
                Assert.IsTrue(reasonOrigin.Y + reason.ActualHeight <= title.TranslatePoint(new Point(), window).Y, "文件应在原因下方");
                Assert.AreEqual(1, Descendants<TextBlock>(list).Count(text => text.IsVisible && text.Text == header.Annotation));
                Assert.AreEqual(1, Descendants<TextBlock>(list).Count(text => text.IsVisible && text.Text == file.Title));
                foreach (var action in Descendants<Button>(list).Where(button => ReferenceEquals(button.DataContext, file) && button.IsVisible && button.IsEnabled))
                    foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
                        Assert.IsTrue(IsInside(action.InputHitTest(new Point(action.ActualWidth * fraction, action.ActualHeight * fraction)) as DependencyObject, action));
            }
            AssertNoTechnicalValues(window);
            Save(window, $"incomplete-reasons-above-files-{width}x{height}.png");
            var detailRow = model.ConflictRows.First(row => row.IsTechnicalToggle);
            var details = Descendants<Button>(list).Single(button => ReferenceEquals(button.DataContext, detailRow));
            for (var click = 0; click < 2; click++)
            {
                ((IInvokeProvider)new ButtonAutomationPeer(details).GetPattern(PatternInterface.Invoke)!).Invoke();
                await WpfTestHost.LayoutAsync(window);
                await model.ConflictRowsRefreshTask;
                await WpfTestHost.LayoutAsync(window);
                Assert.AreEqual(click == 0, model.ConflictRows.Single(row => row.Key == detailRow.Key).IsExpanded);
                Assert.AreEqual(click == 0, model.ConflictRows.Any(row => row.Kind == ConflictRowKind.Technical && !row.IsExpandable));
                if (click == 0) Save(window, $"incomplete-files-technical-{width}x{height}.png");
                details = Descendants<Button>(list).Single(button => button.DataContext is ConflictResultRow row && row.Key == detailRow.Key);
            }
        }
        var target = model.ConflictRows.First(row => row.IsCardStart);
        var ignore = Descendants<Button>(window).Single(button => button.DataContext is ConflictResultRow row
            && row.OwnerKey == target.Key && button.Name == "FileIgnoreButton");
        ((IInvokeProvider)new ButtonAutomationPeer(ignore).GetPattern(PatternInterface.Invoke)!).Invoke();
        await WpfTestHost.LayoutAsync(window);
        await model.ConflictRowsRefreshTask;
        Assert.IsFalse(model.ConflictRows.Any(row => row.OwnerKey == target.Key));
        model.ShowIgnoredConflicts = true;
        await model.ConflictRowsRefreshTask;
        var restored = model.ConflictRows.Single(row => row.Key == target.Key);
        Assert.IsTrue(restored.IsIgnored);
        Assert.AreEqual(target.GroupIndex, restored.GroupIndex);
        model.IgnoreConflictCommand.Execute(model.ConflictRows.Single(row => row.OwnerKey == target.Key && row.File is not null));
        await model.ConflictRowsRefreshTask;
        Assert.IsFalse(model.ConflictRows.Single(row => row.Key == target.Key).IsIgnored);
    });

    [TestMethod]
    public Task ResourceAnnotationHoverShowsCountsWithoutOpeningFileRelationships() => WpfTestHost.RunAsync(async () =>
    {
        var session = ConflictV2SessionTests.V2([Resource(1, (A, "one"), (B, "one")),
            Resource(2, (A, "two"), (B, "two")), Resource(3, (A, "three"), (B, "changed"))], [(A, 4), (B, 5)]);
        var card = session.Cards.Single();
        session.ToggleExpanded(card.Key);
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        WpfTestHost.PlaceOnScreen(window);
        await SetSessionAsync(model, session, "all");
        await WpfTestHost.LayoutAsync(window);
        var row = model.ConflictRows.Single(row => row.File?.Path == A);
        var annotation = Descendants<Border>(window).Single(border => border.Name == "AnnotationSurface" && ReferenceEquals(border.DataContext, row));
        Assert.AreEqual("撞 1 样 · 独有 1 样", row.Annotation);
        Assert.AreEqual("相同TGI编号3个，其中2个内容相同，独有编号1个", annotation.ToolTip);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        annotation.ToolTipOpening += (_, _) => opened.TrySetResult();
        ToolTipService.SetInitialShowDelay(annotation, 0);
        var point = new Point(annotation.ActualWidth / 2, annotation.ActualHeight / 2);
        Assert.AreSame(annotation, window.InputHitTest(annotation.TranslatePoint(point, window)));
        Assert.IsTrue(GetCursorPos(out var previous));
        try
        {
            var screen = annotation.PointToScreen(point);
            Assert.IsTrue(SetCursorPos((int)screen.X, (int)screen.Y));
            Mouse.Synchronize();
            Assert.AreSame(opened.Task, await Task.WhenAny(opened.Task, Task.Delay(3000)), "鼠标悬停应打开计数说明");
            await Task.Delay(100);
            var tooltip = PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Select(source => source.RootVisual).OfType<DependencyObject>().SelectMany(Descendants<ToolTip>)
                .Single(tooltip => tooltip.IsOpen && Equals(tooltip.Content, row.AnnotationTooltip));
            Assert.IsNull(model.ConflictRelationships);
            Save(window, "annotation-counts.png");
            Save(window, "annotation-counts-tooltip.png", tooltip);
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    });

    [TestMethod]
    public Task CollectionExplanationAndAnnotationsDoNotOpenEmptyTooltips() => WpfTestHost.RunAsync(async () =>
    {
        var session = ConflictV2SessionTests.V2([
            Resource(1, (A, "one"), (B, "one")), Resource(2, (A, "two"), (B, "two")), Resource(3, (A, "three"), (B, "three")),
            Resource(4, (B, "four"), (C, "four")), Resource(5, (B, "five"), (C, "five")), Resource(6, (B, "six"), (C, "changed"))],
            [(A, 3), (B, 10), (C, 3)]);
        var card = session.Cards.Single();
        session.ToggleExpanded(card.Key);
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        WpfTestHost.PlaceOnScreen(window);
        await SetSessionAsync(model, session, "all");
        await WpfTestHost.LayoutAsync(window);
        var explanation = model.ConflictRows.Single(row => row.Kind == ConflictRowKind.Explanation);
        Assert.AreEqual("合集里包含 2 个另外单独放着的文件，1 个已被包含，1 个存在不同。还有 4 样资源只在合集里有", explanation.Title);
        var text = Descendants<TextBlock>(window).Single(text => ReferenceEquals(text.DataContext, explanation) && text.Name == "Title");
        var annotations = Descendants<Border>(window).Where(border => border.Name == "AnnotationSurface" && border.IsVisible).ToArray();
        Assert.AreEqual(3, annotations.Length);
        Assert.IsTrue(annotations.All(annotation => !ToolTipService.GetIsEnabled(annotation)));
        var opened = 0;
        Assert.IsTrue(GetCursorPos(out var previous));
        try
        {
            foreach (var target in annotations.Cast<FrameworkElement>().Prepend(text))
            {
                Assert.IsNull(target.ToolTip);
                target.ToolTipOpening += (_, _) => opened++;
                ToolTipService.SetInitialShowDelay(target, 0);
                var point = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
                Assert.IsTrue(SetCursorPos((int)point.X, (int)point.Y));
                Mouse.Synchronize();
                await Task.Delay(200);
            }
            Assert.AreEqual(0, opened, "合集说明和注释不应弹出空悬停框");
            Save(window, "collection-explanation-and-annotations.png");
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    });

    [TestMethod]
    public Task DuplicateExplanationLinkStaysInlineAndNavigates() => WpfTestHost.RunAsync(async () =>
    {
        var session = ConflictV2SessionTests.V2([], [], ConflictV2SessionTests.Duplicates(A, B));
        session.ToggleExpanded(session.Cards.Single().Key);
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        await SetSessionAsync(model, session, "all");
        foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
        {
            window.Width = width;
            window.Height = height;
            await WpfTestHost.LayoutAsync(window);
            var explanation = model.ConflictRows.Single(row => row.IsDuplicateExplanation);
            Assert.IsFalse(Descendants<Border>(window).Any(border => border.Name == "FileTag" && border.IsVisible));
            var title = Descendants<TextBlock>(window).Single(text => ReferenceEquals(text.DataContext, explanation) && text.Name == "Title");
            var link = Descendants<Button>(window).Single(button => ReferenceEquals(button.DataContext, explanation) && button.Name == "DuplicateNavigation");
            var titleOrigin = title.TranslatePoint(new Point(), window);
            var linkOrigin = link.TranslatePoint(new Point(), window);
            Assert.IsTrue(titleOrigin.Y < linkOrigin.Y + link.ActualHeight && linkOrigin.Y < titleOrigin.Y + title.ActualHeight,
                "重复组说明与处理链接应位于同一行");
            Assert.IsTrue(IsInside(window.InputHitTest(link.TranslatePoint(new Point(link.ActualWidth / 2, link.ActualHeight / 2), window)) as DependencyObject, link));
            link.Focus();
            Assert.IsTrue(link.IsKeyboardFocused);
            Save(window, $"duplicate-explanation-inline-{width}x{height}.png");
        }
        var navigation = Descendants<Button>(window).Single(button => button.Name == "DuplicateNavigation" && button.IsVisible);
        var source = PresentationSource.FromVisual(navigation)!;
        navigation.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
        Assert.IsTrue(navigation.IsPressed);
        Save(window, "duplicate-navigation-pressed.png");
        navigation.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(model.IsScannerVisible);
    });

    [TestMethod]
    public Task AllConflictFilterTracksSelectionAndSupportsHoverAndKeyboard() => WpfTestHost.RunAsync(async () =>
    {
        var model = CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        WpfTestHost.PlaceOnScreen(window);
        await SetSessionAsync(model, ConflictV2SessionTests.ContainmentSession(), "all");
        model.IncludeConflictScripts = false;
        await model.ConflictRowsRefreshTask;
        await WpfTestHost.LayoutAsync(window);
        var all = Descendants<Button>(window).Single(button => button.Name == "ConflictAllFilter");
        var different = Descendants<Button>(window).Single(button => button.Name == "ConflictNeedsReviewFilter");
        var bar = Descendants<Border>(window).Single(border => border.Name == "ConflictQuickFilterBar");
        Assert.AreEqual(true, all.Tag);
        Assert.IsTrue(GetCursorPos(out var previous));
        try
        {
            foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
            {
                window.Width = width;
                window.Height = height;
                model.SelectConflictFilterCommand.Execute("different");
                await model.ConflictRowsRefreshTask;
                await WpfTestHost.LayoutAsync(window);
                Assert.AreEqual(false, all.Tag);
                Assert.AreEqual(true, different.Tag);
                different.Focus();
                var center = new Point(all.ActualWidth / 2, all.ActualHeight / 2);
                Assert.IsTrue(IsInside(window.InputHitTest(all.TranslatePoint(center, window)) as DependencyObject, all));
                var screen = all.PointToScreen(center);
                Assert.IsTrue(SetCursorPos((int)screen.X, (int)screen.Y));
                Mouse.Synchronize();
                await Task.Delay(200);
                Assert.IsTrue(all.IsMouseOver);
                Save(window, $"all-filter-hover-{width}x{height}.png");
                all.Focus();
                Assert.IsTrue(all.IsKeyboardFocused);
                var source = PresentationSource.FromVisual(all)!;
                all.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
                Assert.IsTrue(all.IsPressed);
                all.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
                await model.ConflictRowsRefreshTask;
                await WpfTestHost.LayoutAsync(window);
                Assert.AreEqual(true, all.Tag);
                Assert.AreEqual(false, different.Tag);
                Assert.IsTrue(model.IncludeAllConflictStates);
                Assert.IsFalse(model.IncludeConflictScripts);
                Assert.IsTrue(model.IncludeConflictResources);
                Keyboard.ClearFocus();
                screen = bar.PointToScreen(new Point(bar.ActualWidth / 2, bar.ActualHeight + 10));
                Assert.IsTrue(SetCursorPos((int)screen.X, (int)screen.Y));
                Mouse.Synchronize();
                await Task.Delay(200);
                Assert.IsFalse(all.IsMouseOver);
                Save(window, $"all-filter-selected-{width}x{height}.png");
                model.IncludeConflictIncomplete = false;
                await model.ConflictRowsRefreshTask;
                Assert.AreEqual(false, all.Tag);
                model.IncludeConflictIncomplete = true;
                await model.ConflictRowsRefreshTask;
                Assert.AreEqual(true, all.Tag);
            }
        }
        finally { SetCursorPos(previous.X, previous.Y); }
    });

    [TestMethod]
    public Task ResourceCardsAndFilterPopupSupportKeyboardAndNarrowWindows() => WpfTestHost.RunAsync(async () =>
    {
        var model = CreateModel();
        var window = OpenWindow(model);
        model.OpenConflictCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        Save(window, "overview-1180x780.png");
        model.OpenConflictSectionCommand.Execute("basic");
        var first = @"C:\Mods\【装扮】长发连衣裙合集 版本 2.6 最终修订 作者小葵.package";
        var second = @"C:\Mods\【功能】更好的园艺与种植体验 版本 1.8 汉化修订版.package";
        var session = Session([Resource(1, (first, "a"), (second, "b")), Resource(2, (A, "same"), (B, "same")),
            Resource(3, (@"C:\Mods\未完成.package", null))], [(A, 1), (B, 1)],
            Scripts([Collision("garden.tools", (first + ".ts4script", "a"), (second + ".ts4script", "b"))]));
        await SetSessionAsync(model, session, "all");
        foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
        {
            window.Width = width;
            window.Height = height;
            await WpfTestHost.LayoutAsync(window);
            var list = Descendants<ListBox>(window).Single(list => list.Name == "ConflictRowsList");
            Assert.AreEqual(1, Descendants<TextBlock>(window).Count(text => text.IsVisible && text.Text == "扫描完成"));
            AssertNoTechnicalValues(window);
            var quickBar = Descendants<Border>(window).Single(border => border.Name == "ConflictQuickFilterBar");
            foreach (var quickFilter in Descendants<Button>(quickBar))
            {
                foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
                    Assert.IsTrue(IsInside(quickFilter.InputHitTest(new Point(quickFilter.ActualWidth * fraction, quickFilter.ActualHeight * fraction)) as DependencyObject, quickFilter));
                quickFilter.Focus();
                Assert.IsTrue(quickFilter.IsKeyboardFocused);
            }
            Save(window, $"basic-cards-{width}x{height}.png");
            var button = Descendants<Button>(list).First(button => button.IsVisible && button.DataContext is ConflictResultRow { Kind: ConflictRowKind.Resource });
            var expandedKey = ((ConflictResultRow)button.DataContext).Key;
            foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
                Assert.IsTrue(IsInside(button.InputHitTest(new Point(button.ActualWidth * fraction, button.ActualHeight * fraction)) as DependencyObject, button));
            button.Focus();
            Assert.IsTrue(button.IsKeyboardFocused);
            var source = PresentationSource.FromVisual(button)!;
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
            await model.ConflictRowsRefreshTask;
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.ConflictRows.Single(row => row.Key == expandedKey).IsExpanded);
            AssertNoTechnicalValues(window);
            Save(window, $"basic-resource-{width}x{height}.png");
            var filter = Descendants<System.Windows.Controls.Primitives.ToggleButton>(window).Single(button => button.Name == "ConflictFilterButton");
            foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
                Assert.IsTrue(IsInside(filter.InputHitTest(new Point(filter.ActualWidth * fraction, filter.ActualHeight * fraction)) as DependencyObject, filter));
            filter.Focus();
            Assert.IsTrue(filter.IsKeyboardFocused);
            var filterSource = PresentationSource.FromVisual(filter)!;
            filter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, filterSource, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
            filter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, filterSource, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
            await WpfTestHost.LayoutAsync(window);
            var popup = Descendants<System.Windows.Controls.Primitives.Popup>(window).Single(element => element.Name == "ConflictFilterPopup");
            Assert.IsTrue(popup.IsOpen);
            foreach (var choice in Descendants<CheckBox>(popup.Child))
                foreach (var fraction in new[] { 0.1, 0.5, 0.9 })
                    Assert.IsTrue(IsInside(choice.InputHitTest(new Point(choice.ActualWidth * fraction, choice.ActualHeight * fraction)) as DependencyObject, choice));
            Save(window, $"v2-filter-{width}x{height}.png", (FrameworkElement)popup.Child);
            AssertNoTechnicalValues(window);
            filter.IsChecked = false;
            foreach (var row in model.ConflictRows.Where(row => row.Depth == 0 && row.IsExpanded).ToArray()) model.ToggleConflictExpandedCommand.Execute(row);
            await model.ConflictRowsRefreshTask;
        }
    });

    internal static MainWindowViewModel CreateModel(Action<string>? copy = null) => new(new DuplicateRunService(DuplicateScanner.CreateDefault()),
        new NoFolderPicker(), new InMemorySettings(new DuplicateSettings(Path.GetTempPath(), [])), conflictDetailsCopy: copy);

    internal static MainWindow OpenWindow(MainWindowViewModel model)
    {
        // 与正式应用一样加载 Assets/Sims4ModSieve.ico，标题栏图标才有证据。
        var window = new MainWindow(model)
        {
            Icon = BitmapFrame.Create(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Sims4ModSieve.ico"))),
        };
        return Show(window);
    }
    private static MainWindow Show(MainWindow window) { WpfTestHost.ShowOffScreen(window); return window; }

    internal static async Task SetSessionAsync(MainWindowViewModel model, ConflictResultSession session, string view = "resources")
    {
        SetField(model, "conflictSession", session);
        SetField(model, "conflictRunState", "complete");
        SetField(model, "conflictStatus", "扫描完成");
        Refresh(model);
        model.SelectConflictViewCommand.Execute(view);
        await model.ConflictRowsRefreshTask;
    }
    internal static void SetField(MainWindowViewModel model, string name, object value) =>
        typeof(MainWindowViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, value);
    internal static void Refresh(MainWindowViewModel model) =>
        typeof(MainWindowViewModel).GetMethod("RefreshConflictResults", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);

    internal static async Task ExpandAsync(MainWindowViewModel model, ConflictRowKind kind)
    {
        foreach (var row in model.ConflictRows.Where(row => row.Kind == kind && row.IsExpandable && !row.IsExpanded).ToArray())
        {
            model.ToggleConflictExpandedCommand.Execute(row);
            await model.ConflictRowsRefreshTask;
        }
    }
    internal static void AssertNoTechnicalValues(Window window)
    {
        foreach (var text in Descendants<TextBlock>(window).Where(text => text.Visibility == Visibility.Visible))
        {
            Assert.IsFalse(TechnicalText.IsMatch(text.Text), text.Text);
            Assert.IsFalse(TechnicalText.IsMatch(text.ToolTip?.ToString() ?? ""), text.ToolTip?.ToString());
        }
    }
    internal static void Save(Window window, string name, FrameworkElement? target = null)
    {
        var output = Environment.GetEnvironmentVariable("SIMS4_CONFLICT_REVIEW_DIR");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        window.UpdateLayout();
        var content = target ?? (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name));
        encoder.Save(stream);
    }
    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static bool IsInside(DependencyObject? child, DependencyObject ancestor)
    {
        while (child is not null)
        {
            if (ReferenceEquals(child, ancestor)) return true;
            child = VisualTreeHelper.GetParent(child);
        }
        return false;
    }
    private sealed class NoFolderPicker : IFolderPickerService
    {
        public string? PickFolder(string title, string? initialDirectory = null) => null;
    }
    private sealed class InMemorySettings(DuplicateSettings settings) : IDuplicateSettingsStore
    {
        public DuplicateSettings? Load() => settings;
        public void Save(DuplicateSettings value) { }
    }
}
