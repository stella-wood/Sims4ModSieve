using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;
using Sims4ModSieve.Core.Tray;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using Sims4ModSieve.Packages;
using static Sims4ModSieve.Desktop.Tests.ConflictPageRenderTests;
using static Sims4ModSieve.Desktop.Tests.SettingsViewModelTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class HealthCheckTests
{
    [TestMethod]
    public Task GameSettingsStatusOpensContainingFolder() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        temp.WriteFile("Options.ini", "[options]\nmodsdisabled=1");
        fixture.Packages.OnlineOnlyPaths = [@"Mods\Sample.package", @"Mods\Sample.ts4script"];
        fixture.Environment = MainWindowViewModel.ReadHealthEnvironment([new("mods", mods)], mods);
        string? opened = null;
        var model = fixture.CreateModel(support: new(openTarget: path => opened = path));
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            Assert.AreEqual("环境", model.HealthRows.OfType<HealthSectionHeader>().Single().Title);
            var header = model.HealthRows.OfType<HealthGroupHeader>().Single();
            Assert.AreEqual("云端文件", header.Title);
            model.ToggleHealthGroup(header);
            await WpfTestHost.LayoutAsync(window);
            var files = model.HealthRows.OfType<HealthFindingRow>().ToArray();
            Assert.HasCount(2, files);
            Assert.IsTrue(files.All(file => !file.IsSelectableFile && !file.CanOfferDelete));
            foreach (var file in files)
            {
                var row = Descendants<CheckFileRow>(page).Single(control => ReferenceEquals(control.DataContext, file));
                Assert.AreEqual(file.AnnotationText, AutomationProperties.GetName(row));
            }
            var button = Descendants<Button>(page).Single(b => b.DataContext is HealthStatusRow { Kind: HealthIssueKind.ModEnablement });
            var status = (HealthStatusRow)button.DataContext;
            Assert.AreEqual(status.Issue.Summary, status.Text);
            Assert.IsTrue(button.IsEnabled);
            Assert.IsNotNull(button.InputHitTest(new Point(1, 1)));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(Path.GetDirectoryName(fixture.Root), opened);
            var missing = Descendants<Button>(page).Single(b => b.DataContext is HealthStatusRow { Kind: HealthIssueKind.ResourceConfig });
            var config = (HealthStatusRow)missing.DataContext;
            Assert.AreEqual(config.Issue.Summary, config.Text);
            Assert.IsTrue(missing.IsEnabled);
            Assert.IsNotNull(missing.InputHitTest(new Point(1, 1)));
            missing.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(fixture.Root, opened);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public void ScriptNotLoadableHasItsOwnHealthGroupAfterDamageBeforeRisk()
    {
        const string summary = "按 Python 3.12 编译，游戏仅支持 3.7，无法加载";
        var session = new HealthResultSession();
        session.ReplaceReport(new([
            new(HealthIssueGroup.Unfinished, "health-download-residue", @"C:\Mods\download.part", "下载残留")
                { Kind = HealthIssueKind.DownloadResidue, Severity = HealthIssueSeverity.Risk },
            new(HealthIssueGroup.ReadStatus, ScriptArchiveIssueCode.PycPythonMismatch, @"C:\Mods\script.ts4script", summary)
                { Kind = HealthIssueKind.ScriptNotLoadable, Severity = HealthIssueSeverity.Abnormal },
            new(HealthIssueGroup.ReadStatus, PackageReadIssueCode.MagicMismatch, @"C:\Mods\broken.package", "文件损坏")
                { Kind = HealthIssueKind.DamagedFile, Severity = HealthIssueSeverity.Abnormal },
        ], true), new HashSet<string>());

        var headers = session.Rows.OfType<HealthGroupHeader>().ToArray();
        CollectionAssert.AreEqual(new[] { "文件损坏", "无法加载", "下载残留" }, headers.Select(header => header.Title).ToArray());
        var header = headers.Single(item => item.Kind == HealthIssueKind.ScriptNotLoadable);
        Assert.AreEqual(HealthIssueSeverity.Abnormal, header.Severity);
        session.ToggleExpanded(header);
        var finding = session.Rows.OfType<HealthFindingRow>().Single();
        Assert.AreEqual(summary, finding.AnnotationText);
        Assert.AreEqual(HealthIssueCertainty.Confirmed, finding.Issue.Certainty);
    }

    [TestMethod]
    public Task HealthSectionNavigationScrollsWithoutFilteringAndFollowsViewport() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = Enumerable.Range(0, 60).Select(index => new HealthFile(Path.Combine(fixture.Root, $"download-{index}.part"))).ToArray();
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead,
            Path.Combine(fixture.Root, "broken.package"), "")];
        fixture.Environment = new([fixture.Root], ThumbnailCacheSize: 42);
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        window.Height = 460;
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            foreach (var key in model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
                model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var nav = (ListBox)page.FindName("HealthSectionNav");
            var list = (ListBox)page.FindName("HealthRowsList");
            var before = model.HealthRows;
            var button = Descendants<Button>(nav).Single(item => item.DataContext is HealthSectionLink { Title: "下载与压缩包" });
            foreach (var point in new[] { new Point(1, 1), new Point(button.ActualWidth - 1, button.ActualHeight - 1) })
                Assert.IsTrue(button.InputHitTest(point) is DependencyObject hit && (ReferenceEquals(hit, button) || button.IsAncestorOf(hit)));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WpfTestHost.LayoutAsync(window);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreSame(before, model.HealthRows);
            Assert.IsTrue(model.IncludeAllHealthSeverities);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);
            var viewport = ResultListViewport.Capture(list)!;
            Assert.IsTrue(viewport.Scroll.VerticalOffset > 0);
            viewport.Scroll.ScrollToEnd();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(model.HealthRows.OfType<HealthSectionHeader>().Last().Title, ((HealthSectionLink)nav.SelectedItem).Title);
            viewport.Scroll.ScrollToTop();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(model.HealthRows.OfType<HealthSectionHeader>().First().Title, ((HealthSectionLink)nav.SelectedItem).Title);
            Assert.IsFalse(Descendants<Button>(nav).Single(item => item.DataContext is HealthSectionLink { Title: "Tray 检测" }).IsEnabled);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthGroupExpandAndCollapseReuseAnimationPathAndKeepHeaderPosition() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = Enumerable.Range(0, 16)
            .Select(index => new HealthFile(Path.Combine(fixture.Root, "A", "B", "C", "D", "E", "F", $"deep-{index:D2}.package")))
            .Concat(Enumerable.Range(0, 16).Select(index => new HealthFile(Path.Combine(fixture.Root, $"download-{index:D2}.part"))))
            .ToArray();
        fixture.Packages.Issues = Enumerable.Range(0, 12)
            .Select(index => new PackageConflictScanIssue(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead,
                Path.Combine(fixture.Root, $"broken-{index:D2}.package"), ""))
            .ToArray();
        fixture.Environment = new([fixture.Root], ThumbnailCacheSize: 42);
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        window.Height = 520;
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            // 先展开第一组，让后续组标题位于可视区中下部，验证展开/收起期间标题位置不跳动。
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().First());
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var list = (ListBox)page.FindName("HealthRowsList");
            var viewport = ResultListViewport.Capture(list)!;
            var target = model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Title == "文件损坏");
            list.ScrollIntoView(target);
            await WpfTestHost.LayoutAsync(window);
            var item = viewport.Container(target)!;
            var desiredOffset = Math.Clamp(viewport.Scroll.VerticalOffset + viewport.Top(item) - viewport.Height * 0.45, 0, viewport.Scroll.ScrollableHeight);
            viewport.Scroll.ScrollToVerticalOffset(desiredOffset);
            await WpfTestHost.LayoutAsync(window);

            item = viewport.Container(target)!;
            var initialTop = viewport.Top(item);
            var key = target.Key;

            ListBoxItem? CurrentHeader() => Descendants<ListBoxItem>(list)
                .FirstOrDefault(row => row.DataContext is HealthGroupHeader data && data.Key == key);

            var expandFrames = new List<(TimeSpan Time, double HeaderTop)>();
            void Record(List<(TimeSpan Time, double HeaderTop)> bucket, EventArgs e)
            {
                var body = list.Items.OfType<ListBoxItem>()
                    .FirstOrDefault(row => row.Tag is HealthGroupHeader tag && tag.Key == key)?.Content as Border;
                if (body is not { Height: > 0 } || !DependencyPropertyHelper.GetValueSource(body, FrameworkElement.HeightProperty).IsAnimated) return;
                if (CurrentHeader() is { } current) bucket.Add((((RenderingEventArgs)e).RenderingTime, viewport.Top(current)));
            }

            EventHandler expandHandler = (_, e) => Record(expandFrames, e);
            CompositionTarget.Rendering += expandHandler;
            try
            {
                Descendants<Button>(item).Single(button => button.Name == "ExpandButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(420);
                await WpfTestHost.LayoutAsync(window);
            }
            finally { CompositionTarget.Rendering -= expandHandler; }

            if (SystemParameters.ClientAreaAnimation)
            {
                Assert.IsTrue(expandFrames.Select(frame => frame.Time).Distinct().Count() > 1, "展开应走与基础排查一致的多帧高度动画");
                Assert.IsTrue(expandFrames.All(frame => Math.Abs(frame.HeaderTop - initialTop) <= 1.5),
                    $"展开动画期间标题应留在原位: initialTop={initialTop:F2}, frames=[{string.Join(", ", expandFrames.Select(f => f.HeaderTop.ToString("F2")))}]");
            }
            else Assert.IsEmpty(expandFrames);
            Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key).IsExpanded);
            var expandedHeader = CurrentHeader();
            Assert.IsNotNull(expandedHeader);
            Assert.AreEqual(initialTop, viewport.Top(expandedHeader), 1.5, "展开结束后标题应留在原位");

            var collapseFrames = new List<(TimeSpan Time, double HeaderTop)>();
            EventHandler collapseHandler = (_, e) => Record(collapseFrames, e);
            CompositionTarget.Rendering += collapseHandler;
            try
            {
                Descendants<Button>(expandedHeader).Single(button => button.Name == "ExpandButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(340);
                await WpfTestHost.LayoutAsync(window);
            }
            finally { CompositionTarget.Rendering -= collapseHandler; }

            if (SystemParameters.ClientAreaAnimation)
                Assert.IsTrue(collapseFrames.All(frame => Math.Abs(frame.HeaderTop - initialTop) <= 1.5), "收起动画期间标题应留在原位");
            else Assert.IsEmpty(collapseFrames);
            Assert.IsFalse(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key).IsExpanded);
            var collapsedHeader = CurrentHeader();
            Assert.IsNotNull(collapsedHeader);
            Assert.AreEqual(initialTop, viewport.Top(collapsedHeader), 1.5, "收起结束后标题应留在原位");
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthSectionSidebarClickPositionsSectionHeaderAtTopOfViewport() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = Enumerable.Range(0, 18)
            .Select(index => new HealthFile(Path.Combine(fixture.Root, "A", "B", "C", "D", "E", "F", $"deep-{index:D2}.package")))
            .Concat(Enumerable.Range(0, 24).Select(index => new HealthFile(Path.Combine(fixture.Root, $"download-{index:D2}.part"))))
            .ToArray();
        fixture.Packages.Issues = Enumerable.Range(0, 14)
            .Select(index => new PackageConflictScanIssue(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead,
                Path.Combine(fixture.Root, $"broken-{index:D2}.package"), ""))
            .ToArray();
        fixture.Environment = new([fixture.Root], ThumbnailCacheSize: 42);
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        window.Height = 460;
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            foreach (var key in model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
                model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var nav = (ListBox)page.FindName("HealthSectionNav");
            var list = (ListBox)page.FindName("HealthRowsList");
            var viewport = ResultListViewport.Capture(list)!;
            var targetSection = model.HealthRows.OfType<HealthSectionHeader>().Single(header => header.Title == "下载与压缩包");

            var button = Descendants<Button>(nav).Single(item => item.DataContext is HealthSectionLink { Title: "下载与压缩包" });
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(550);
            await WpfTestHost.LayoutAsync(window);

            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);
            var container = viewport.Container(targetSection);
            Assert.IsNotNull(container, "目标板块标题应已进入视口");
            Assert.AreEqual(0d, viewport.Top(container), 1.5, "点击侧栏后目标板块标题应位于结果区可视区域顶部");

            // 空板块/不存在的板块按钮不可用，触发点击不改变滚动位置与选中态。
            var offsetBefore = viewport.Scroll.VerticalOffset;
            var missingButton = Descendants<Button>(nav).Single(item => item.DataContext is HealthSectionLink { Title: "Tray 检测" });
            Assert.IsFalse(missingButton.IsEnabled);
            missingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(offsetBefore, viewport.Scroll.VerticalOffset, 0.5);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthStartAndRescanFollowSessionLifecycle() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var start = (Button)page.FindName("HealthStartButton");
            var rescan = (Button)page.FindName("HealthRescanButton");
            Assert.IsTrue(start.IsVisible);
            Assert.IsFalse(rescan.IsVisible);
            Assert.IsFalse(Descendants<Button>(page).Any(button => button.Command == model.AddSourceCommand));
            fixture.Packages.Fail = true;
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(start.IsVisible);
            Assert.IsFalse(rescan.IsVisible);
            fixture.Packages.Fail = false;
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(start.IsVisible);
            Assert.IsTrue(rescan.IsVisible);
            fixture.Packages.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var scan = model.StartHealthScanCommand.ExecuteAsync();
            try
            {
                await WpfTestHost.LayoutAsync(window);
                Assert.IsTrue(model.IsHealthScanning);
                var bar = Descendants<ProgressBar>(page).Single();
                Assert.IsTrue(bar.IsVisible);
                Assert.IsTrue(bar.IsIndeterminate);
                Assert.IsFalse(start.IsVisible);
                Assert.IsFalse(rescan.IsVisible);
            }
            finally { fixture.Packages.Gate.TrySetResult(); await scan; }
            fixture.Packages.Fail = true;
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(rescan.IsVisible);
            Assert.IsFalse(start.IsVisible);
            Assert.AreEqual("", model.ConflictWorkPhase);
            Assert.AreEqual("", model.ConflictWorkProgressText);
            Assert.IsFalse(Descendants<ProgressBar>(page).Single().IsVisible);
            model.ConflictSources.Clear();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(start.IsVisible);
            Assert.IsFalse(rescan.IsVisible);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthScopeUsesSharedCardAndRemovalStaysInDraftUntilConfirm() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var extraDir = new TempDirectory();
        var extraPath = extraDir.CreateDirectory("Extra");
        var model = fixture.CreateModel();
        var original = model.ModsRoot;
        model.ConflictSources.Add(new(extraPath, true));
        var dialog = new HealthScopeDialog(model);
        dialog.Show();
        try
        {
            await WpfTestHost.LayoutAsync(dialog);
            var card = Descendants<CheckScopeCard>(dialog).Single();
            Assert.IsTrue(card.CanChangePaths);
            var draft = (HealthScopeDraft)dialog.DataContext;
            Assert.AreSame(draft.Sources, card.Sources);
            var mods = draft.Sources.Single(source => source.Kind == "Mods");
            var tray = draft.Sources.Single(source => source.Kind == "Tray");
            var extra = draft.Sources.Single(source => source.Kind == "其他文件夹");
            Assert.IsFalse(mods.CanToggle);
            Assert.IsFalse(mods.CanRemove);
            Assert.IsFalse(tray.CanToggle);
            Assert.IsFalse(tray.CanRemove);
            draft.RemoveCommand.Execute(mods);
            Assert.AreEqual(original, mods.Path);
            Assert.IsTrue(extra.CanToggle);
            Assert.IsTrue(extra.CanRemove);
            draft.RemoveCommand.Execute(extra);
            Assert.IsFalse(draft.Sources.Contains(extra));
            Assert.IsTrue(model.ConflictSources.Any(source => source.Path == extraPath));
            Assert.AreEqual(original, model.ModsRoot);
            Assert.IsTrue(Directory.Exists(original));
        }
        finally { dialog.Close(); }
        Assert.AreEqual(original, model.ModsRoot);
        Assert.IsTrue(model.ConflictSources.Any(source => source.Path == extraPath));
    });

    [TestMethod]
    public Task ConflictOverviewOpenEntriesShareUnifiedActionStyleAndLabel() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        var window = OpenWindow(model);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var sharedStyle = Application.Current.FindResource("ConflictOverviewActionStyle");
            var basic = Descendants<Button>(window).Single(button => button.IsVisible
                && ReferenceEquals(button.Command, model.OpenConflictSectionCommand) && Equals(button.CommandParameter, "basic"));
            var health = Descendants<Button>(window).Single(button => button.IsVisible
                && ReferenceEquals(button.Command, model.OpenConflictSectionCommand) && Equals(button.CommandParameter, "health"));
            Assert.AreSame(sharedStyle, basic.Style);
            Assert.AreSame(sharedStyle, health.Style);
            Assert.AreEqual("进入排查 →", basic.Content);
            Assert.AreEqual("进入排查 →", health.Content);
            Assert.AreEqual("进入健康性检查", AutomationProperties.GetName(health));
            Save(window, "after-01-overview.png");
            ((IInvokeProvider)new ButtonAutomationPeer(health).GetPattern(PatternInterface.Invoke)!).Invoke();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.IsConflictHealth);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task HealthSidebarStaysOnTrayWhenInteractingWithTrayRowsAndResumesOnScroll(bool animations) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var missing = Enumerable.Range(1, 2).Select(index => new TrayReference(TrayReferenceKind.Clothing, 0x8000000000000000UL + (ulong)index, 1, false)).ToArray();
        var entries = Enumerable.Range(1, 4)
            .Select(index => new TrayEntry((ulong)index, $"027{index}", TrayEntryType.Household, missing, TrayReadStatus.Complete, null))
            .ToArray();
        var tray = TrayCcCheck.Compare("Tray", entries, new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var cacheIssue = new HealthIssue(HealthIssueGroup.Structure, "health-thumbnail-cache",
            Path.Combine(fixture.Root, "localthumbcache.package"), "缩略图缓存偏大")
        {
            Kind = HealthIssueKind.ThumbnailCache, Severity = HealthIssueSeverity.NoEffect,
            TargetKind = HealthTargetKind.File, Size = 26 * 1024 * 1024,
        };
        var archiveIssues = Enumerable.Range(0, 4).Select(index => new HealthIssue(HealthIssueGroup.Structure,
            "health-unextracted-archive", Path.Combine(fixture.Root, $"archive_{index:D2}.zip"), "未解压压缩包")
        {
            Kind = HealthIssueKind.UnextractedArchive, Severity = HealthIssueSeverity.Risk,
            TargetKind = HealthTargetKind.File,
        });
        var deepIssues = Enumerable.Range(0, 12).Select(index => new HealthIssue(HealthIssueGroup.Structure,
            "health-package-too-deep", Path.Combine(fixture.Root, "人物", "美化人物", "拉杆合集", "滑块模组", $"slider_sample_{index:D2}.package"), "超出 1 层")
        {
            Kind = HealthIssueKind.ExcessiveDepth, Severity = HealthIssueSeverity.Risk,
            TargetKind = HealthTargetKind.File, Depth = HealthCheckService.MaxPackageDepth + 1 + (index == 0 ? 3 : 0),
        });
        var session = new HealthResultSession { State = HealthRunState.Complete, HasCompletedScan = true };
        session.ReplaceReport(new(deepIssues.Concat(archiveIssues).Append(cacheIssue).ToArray(), true) { Tray = tray }, new HashSet<string>());
        session.ToggleExpanded(session.Rows.OfType<HealthGroupHeader>().First());
        SetField(model, "healthSession", session);
        var window = OpenWindow(model);
        window.Height = 680;
        try
        {
            await WpfTestHost.LayoutAsync(window);
            Save(window, "after-02-file-rows.png");
            var page = Descendants<HealthPage>(window).Single();
            page.UseAnimationsOverride = animations;
            var nav = (ListBox)page.FindName("HealthSectionNav");
            var list = (ListBox)page.FindName("HealthRowsList");
            var viewport = ResultListViewport.Capture(list)!;

            // 非 Tray 板块通用验证：视口顶部仍在「文件结构」时展开「下载与压缩包」组，侧栏应停在「下载与压缩包」。
            var deepRow = model.HealthRows.OfType<HealthFindingRow>().Skip(7).First();
            viewport.Restore(deepRow, 0);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("文件结构", ((HealthSectionLink)nav.SelectedItem).Title);
            var archiveHeader = Descendants<CheckGroupHeader>(list).Single(header => header.DataContext is HealthGroupHeader { Title: "未解压压缩包" });
            var expandArchive = Descendants<Button>(archiveHeader).Single(button => button.Name == "ExpandButton");
            expandArchive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expandArchive));
            await Task.Delay(400);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);

            // Tray 板块验证：先滚到底部展开 Tray 组，再让视口顶部露出「游戏缓存」并展开 Tray 条目，侧栏仍应停在「Tray 检测」。
            viewport.Scroll.ScrollToEnd();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("Tray 检测", ((HealthSectionLink)nav.SelectedItem).Title);

            var trayHeader = Descendants<CheckGroupHeader>(list).Single(header => header.DataContext is HealthTrayHeader);
            var expandTray = Descendants<Button>(trayHeader).Single(button => button.Name == "ExpandButton");
            expandTray.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expandTray));
            await Task.Delay(400);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("Tray 检测", ((HealthSectionLink)nav.SelectedItem).Title);

            var cacheSection = model.HealthRows.OfType<HealthSectionHeader>().Single(header => header.Title == "游戏缓存");
            viewport.Restore(cacheSection, 0);
            await WpfTestHost.LayoutAsync(window);
            var entryTitle = Descendants<Button>(list).First(button => button.Name == "TrayEntryTitle");
            entryTitle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, entryTitle));
            await Task.Delay(400);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("Tray 检测", ((HealthSectionLink)nav.SelectedItem).Title);
            Save(window, "after-03-tray-sidebar.png");

            // 用户滚动回顶部后应恢复按视口跟随。
            viewport.Scroll.ScrollToTop();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("文件结构", ((HealthSectionLink)nav.SelectedItem).Title);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthSidebarUnpinsWhenResultsAreReplacedByRescanOrFilter() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = Enumerable.Range(0, 14)
            .Select(index => new HealthFile(Path.Combine(fixture.Root, "A", "B", "C", "D", "E", "F", $"deep-{index:D2}.package")))
            .Concat(Enumerable.Range(0, 6).Select(index => new HealthFile(Path.Combine(fixture.Root, $"archive-{index:D2}.zip"))))
            .ToArray();
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead,
            Path.Combine(fixture.Root, "broken.package"), "")];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        window.Height = 460;
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            page.UseAnimationsOverride = false;
            var nav = (ListBox)page.FindName("HealthSectionNav");
            var list = (ListBox)page.FindName("HealthRowsList");
            var viewport = ResultListViewport.Capture(list)!;

            // 先展开「下载与压缩包」把侧栏钉住，而视口顶部仍在「文件结构」。
            var archiveHeader = Descendants<CheckGroupHeader>(list).Single(header => header.DataContext is HealthGroupHeader { Title: "未解压压缩包" });
            var expandArchive = Descendants<Button>(archiveHeader).Single(button => button.Name == "ExpandButton");
            expandArchive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expandArchive));
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);

            // 整份结果因重新扫描被替换后，侧栏钉子应自动松开，回到视口顶部板块。
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("文件结构", ((HealthSectionLink)nav.SelectedItem).Title);

            // 再次钉住「下载与压缩包」，然后通过切换「显示已忽略」和评级筛选整份替换结果，侧栏钉子同样应松开。
            archiveHeader = Descendants<CheckGroupHeader>(list).Single(header => header.DataContext is HealthGroupHeader { Title: "未解压压缩包" });
            expandArchive = Descendants<Button>(archiveHeader).Single(button => button.Name == "ExpandButton");
            expandArchive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expandArchive));
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);

            model.ToggleShowIgnoredHealthCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("文件结构", ((HealthSectionLink)nav.SelectedItem).Title);

            archiveHeader = Descendants<CheckGroupHeader>(list).Single(header => header.DataContext is HealthGroupHeader { Title: "未解压压缩包" });
            expandArchive = Descendants<Button>(archiveHeader).Single(button => button.Name == "ExpandButton");
            expandArchive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expandArchive));
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("下载与压缩包", ((HealthSectionLink)nav.SelectedItem).Title);

            model.SelectHealthSeverity(HealthIssueSeverity.Abnormal);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("无法读取", ((HealthSectionLink)nav.SelectedItem).Title);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthScopeDialogProvidesAddChangeRemoveConfirmAndCancelActions() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var tray = Path.Combine(fixture.Root, "Tray");
        Directory.CreateDirectory(tray);
        var model = new MainWindowViewModel(fixture.Duplicates, new FolderPicker(),
            new SettingsStore(new(fixture.Root, []) { TrayRoot = tray }),
            packageConflictScanner: fixture.Packages, scriptModuleScanner: fixture.Scripts,
            resourceContentComparer: fixture.Comparer, modDisableService: fixture.Disabled);
        var dialog = new HealthScopeDialog(model);
        dialog.Show();
        try
        {
            await WpfTestHost.LayoutAsync(dialog);
            Assert.AreEqual(WindowStyle.SingleBorderWindow, dialog.WindowStyle);
            Assert.AreEqual("检查范围", dialog.Title);
            var addButton = Descendants<Button>(dialog).Single(button => button.IsVisible && AutomationProperties.GetName(button) == "添加检查文件夹");
            var changeButtons = Descendants<Button>(dialog).Where(button => button.IsVisible && AutomationProperties.GetName(button) == "更改路径").ToArray();
            var removeButtons = Descendants<Button>(dialog).Where(button => button.IsVisible && AutomationProperties.GetName(button) == "移除检查文件夹").ToArray();
            var visibleChecks = Descendants<CheckBox>(dialog).Where(box => box.IsVisible).ToArray();
            var cancelButton = Descendants<Button>(dialog).Single(button => button.IsVisible && button.IsCancel);
            var confirmButton = Descendants<Button>(dialog).Single(button => button.IsVisible && button.IsDefault);
            Assert.AreEqual(2, changeButtons.Length);
            Assert.AreEqual(0, removeButtons.Length, "固定的 Mods 与 Tray 不应显示移除按钮");
            Assert.AreEqual(0, visibleChecks.Length, "固定的 Mods 与 Tray 不应显示勾选框");
            // Mods 与 Tray 应贴靠列表卡片上方，下方留出空白再衔接底部按钮。
            var items = Descendants<ListBoxItem>(dialog).Where(item => item.IsVisible).ToArray();
            Assert.AreEqual(2, items.Length);
            var lastItemBottom = items[^1].TranslatePoint(new Point(0, items[^1].ActualHeight), dialog).Y;
            var footerTop = addButton.TranslatePoint(new Point(0, 0), dialog).Y;
            Assert.IsTrue(footerTop - lastItemBottom > 40, "Mods 与 Tray 下方应留出空白再衔接底部操作按钮");
            Save(dialog, "after-04-scope-dialog.png");

            // 新添加的其他文件夹仍保留勾选框、更改与移除按钮。
            using var extra = new TempDirectory();
            ((HealthScopeDraft)dialog.DataContext).Sources.Add(new("其他文件夹", extra.CreateDirectory("Extra"), true));
            await WpfTestHost.LayoutAsync(dialog);
            changeButtons = Descendants<Button>(dialog).Where(button => button.IsVisible && AutomationProperties.GetName(button) == "更改路径").ToArray();
            removeButtons = Descendants<Button>(dialog).Where(button => button.IsVisible && AutomationProperties.GetName(button) == "移除检查文件夹").ToArray();
            visibleChecks = Descendants<CheckBox>(dialog).Where(box => box.IsVisible).ToArray();
            Assert.AreEqual(3, changeButtons.Length);
            Assert.AreEqual(1, removeButtons.Length);
            Assert.AreEqual(1, visibleChecks.Length);
            foreach (var button in new[] { addButton, cancelButton, confirmButton }.Concat(changeButtons).Concat(removeButtons))
            {
                foreach (var point in new[] { new Point(1, 1), new Point(button.ActualWidth - 1, button.ActualHeight - 1) })
                    Assert.IsTrue(button.InputHitTest(point) is DependencyObject hit && (ReferenceEquals(hit, button) || button.IsAncestorOf(hit)));
            }
            Assert.IsTrue(removeButtons.SelectMany(Descendants<System.Windows.Shapes.Path>).All(path => !path.IsHitTestVisible));
            Save(dialog, "after-04-scope-dialog-with-extra.png");
            cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WpfTestHost.LayoutAsync(dialog);
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [TestMethod]
    public Task HealthScopeDialogShowsTitleScrollsByPixelAndUsesLeafFolderName() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var extraRoot = new TempDirectory();
        var tray = Path.Combine(fixture.Root, "Tray");
        Directory.CreateDirectory(tray);
        var model = new MainWindowViewModel(fixture.Duplicates, new FolderPicker(),
            new SettingsStore(new(fixture.Root, []) { TrayRoot = tray }),
            packageConflictScanner: fixture.Packages, scriptModuleScanner: fixture.Scripts,
            resourceContentComparer: fixture.Comparer, modDisableService: fixture.Disabled);
        var dialog = new HealthScopeDialog(model);
        dialog.Show();
        try
        {
            await WpfTestHost.LayoutAsync(dialog);
            var title = Descendants<TextBlock>(dialog).Single(block => block.Name == "ScopeTitle");
            Assert.IsTrue(title.IsVisible);
            Assert.AreEqual("检查范围", title.Text);

            var list = Descendants<ListBox>(dialog).Single(control => control.Name == "ConflictSourcesList");
            Assert.AreEqual(ScrollUnit.Pixel, VirtualizingPanel.GetScrollUnit(list));
            Assert.IsTrue(title.TranslatePoint(new Point(0, title.ActualHeight), dialog).Y <= list.TranslatePoint(new Point(0, 0), dialog).Y + 1,
                "「检查范围」标题应位于来源列表上方");

            var draft = (HealthScopeDraft)dialog.DataContext;
            var mods = draft.Sources.Single(source => source.Kind == "Mods");
            var traySource = draft.Sources.Single(source => source.Kind == "Tray");
            Assert.AreEqual("Mods", mods.Name);
            Assert.AreEqual("Tray", traySource.Name);

            var renamedTarget = extraRoot.CreateDirectory(Path.Combine("分层目录", "换名后的皮肤"));
            var firstExtraPath = extraRoot.CreateDirectory(Path.Combine("分类A", "头发合集")) + Path.DirectorySeparatorChar;
            var firstExtra = new HealthScopeSource("其他文件夹", firstExtraPath, true);
            draft.Sources.Add(firstExtra);
            for (var index = 1; index <= 14; index++)
                draft.Sources.Add(new("其他文件夹", extraRoot.CreateDirectory(Path.Combine("测试分组", $"额外目录-{index:D2}")), true));
            await WpfTestHost.LayoutAsync(dialog);

            Assert.AreEqual("头发合集", firstExtra.Name);
            Assert.IsTrue(Descendants<TextBlock>(list).Any(block => block.Text == "头发合集"), "添加的其他文件夹应显示最后一层文件夹名");
            Assert.IsFalse(Descendants<TextBlock>(list).Any(block => block.Text == "其他文件夹"), "不应再显示固定文案“其他文件夹”");

            firstExtra.Path = renamedTarget;
            await WpfTestHost.LayoutAsync(dialog);
            Assert.AreEqual("换名后的皮肤", firstExtra.Name);
            Assert.IsTrue(Descendants<TextBlock>(list).Any(block => block.Text == "换名后的皮肤"), "更改其他文件夹路径后应刷新显示名称");

            var viewer = Descendants<ScrollViewer>(list).Single();
            Assert.IsTrue(viewer.ScrollableHeight > 0, "来源较多时应出现纵向滚动");
            var firstItem = Descendants<ListBoxItem>(list).First();
            var partialPixelOffset = Math.Min(12d, firstItem.ActualHeight / 3d);
            viewer.ScrollToVerticalOffset(partialPixelOffset);
            await WpfTestHost.LayoutAsync(dialog);
            Assert.AreEqual(partialPixelOffset, viewer.VerticalOffset, 1.5, "按像素滚动应支持小于单行高度的偏移量");
            Assert.IsTrue(title.IsVisible, "列表滚动时标题应固定可见");
            Save(dialog, "after-04-scope-dialog-scrollable.png");
        }
        finally { if (dialog.IsVisible) dialog.Close(); }
    });

    [TestMethod]
    public Task HealthSelectionBarKeepsFixedHeightAcrossMultiSelectAndPlacesToggleAtBottomLeft() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = Enumerable.Range(0, 6)
            .Select(index => new HealthFile(Path.Combine(fixture.Root, "A", "B", "C", "D", "E", "F", $"deep-{index:D2}.package")))
            .ToArray();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        window.Height = 560;
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().First());
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var list = (ListBox)page.FindName("HealthRowsList");
            var bar = (CheckSelectionBar)page.FindName("HealthSelectionBar");
            var toggle = (System.Windows.Controls.Primitives.ToggleButton)page.FindName("HealthMultiSelectButton");

            Assert.IsTrue(bar.IsVisible);
            Assert.IsTrue(toggle.IsVisible);
            Assert.IsTrue(bar.IsAncestorOf(toggle));
            var barHeightBefore = bar.ActualHeight;
            var listHeightBefore = list.ActualHeight;
            var toggleTopLeft = toggle.TranslatePoint(new Point(0, 0), page);
            var listBottomLeft = list.TranslatePoint(new Point(0, list.ActualHeight), page);
            Assert.IsTrue(toggleTopLeft.Y >= listBottomLeft.Y - 1, "多选按钮应位于结果区底部");
            Assert.IsTrue(toggleTopLeft.X < page.ActualWidth / 2, "多选按钮应位于结果区左下角");
            Save(window, "after-05-bottom-bar-normal.png");

            ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.IsHealthMultiSelect);
            Assert.AreEqual(barHeightBefore, bar.ActualHeight, 0.5, "切换多选时底栏高度不应跳动");
            Assert.AreEqual(listHeightBefore, list.ActualHeight, 0.5, "切换多选时列表高度不应跳动");
            Save(window, "after-05-bottom-bar-multiselect.png");

            ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(model.IsHealthMultiSelect);
            Assert.AreEqual(barHeightBefore, bar.ActualHeight, 0.5, "退出多选时底栏高度不应跳动");
            Assert.AreEqual(listHeightBefore, list.ActualHeight, 0.5, "退出多选时列表高度不应跳动");
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthBulkToggleButtonSitsLeftOfMultiSelectAndTogglesVisibleGroups() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var broken = Path.Combine(fixture.Root, "broken.package");
        var archive = Path.Combine(fixture.Root, "archive.zip");
        var cache = Path.Combine(fixture.Root, "localthumbcache.package");
        var missing = new[] { new TrayReference(TrayReferenceKind.Clothing, 0x8000000000000001UL, 1, false) };
        var entries = new[] { new TrayEntry(1UL, "0271", TrayEntryType.Household, missing, TrayReadStatus.Complete, null) };
        var tray = TrayCcCheck.Compare("Tray", entries, new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var issues = new[]
        {
            new HealthIssue(HealthIssueGroup.ReadStatus, PackageReadIssueCode.MagicMismatch, broken, "文件损坏")
            { Kind = HealthIssueKind.DamagedFile, Severity = HealthIssueSeverity.Abnormal, TargetKind = HealthTargetKind.File },
            new HealthIssue(HealthIssueGroup.Structure, "health-unextracted-archive", archive, "未解压压缩包")
            { Kind = HealthIssueKind.UnextractedArchive, Severity = HealthIssueSeverity.Risk, TargetKind = HealthTargetKind.File },
            new HealthIssue(HealthIssueGroup.Structure, "health-thumbnail-cache", cache, "缩略图缓存")
            { Kind = HealthIssueKind.ThumbnailCache, Severity = HealthIssueSeverity.NoEffect, TargetKind = HealthTargetKind.Environment, Size = 42 },
        };
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var session = new HealthResultSession { State = HealthRunState.Complete, HasCompletedScan = true };
        session.ReplaceReport(new(issues, true) { Tray = tray }, new HashSet<string>());
        SetField(model, "healthSession", session);
        typeof(MainWindowViewModel).GetMethod("RefreshHealthResults", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(model, null);

        var window = OpenWindow(model);
        window.Height = 560;
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var sidebar = (Border)page.FindName("HealthSidebar");
            var bar = (CheckSelectionBar)page.FindName("HealthSelectionBar");
            var toggleAll = (Button)page.FindName("ToggleAllHealthGroupsButton");
            var multiSelect = (System.Windows.Controls.Primitives.ToggleButton)page.FindName("HealthMultiSelectButton");

            Assert.IsTrue(bar.IsVisible);
            Assert.IsTrue(toggleAll.IsVisible);
            Assert.IsTrue(toggleAll.IsEnabled);
            Assert.IsTrue(sidebar.IsAncestorOf(toggleAll), "全部展开／收起按钮应位于左侧栏内");
            Assert.IsFalse(bar.IsAncestorOf(toggleAll));
            Assert.AreEqual("一键展开", model.HealthExpandCollapseToolTip);
            Assert.AreEqual("一键展开", AutomationProperties.GetName(toggleAll));
            Assert.IsTrue(model.ShowExpandAllHealthIcon);
            Assert.IsFalse(model.ShowCollapseAllHealthIcon);

            var toggleAllBounds = toggleAll.TransformToVisual(page).TransformBounds(new Rect(toggleAll.RenderSize));
            var barBounds = bar.TransformToVisual(page).TransformBounds(new Rect(bar.RenderSize));
            var multiSelectBounds = multiSelect.TransformToVisual(page).TransformBounds(new Rect(multiSelect.RenderSize));
            Assert.IsTrue(toggleAllBounds.Right < barBounds.Left, "全部展开／收起按钮应位于底栏左侧的侧栏内");
            Assert.IsTrue(toggleAllBounds.Top >= barBounds.Top && toggleAllBounds.Bottom <= barBounds.Bottom, "全部展开／收起按钮应与底栏垂直对齐");
            Assert.IsTrue(multiSelectBounds.Left >= barBounds.Left && multiSelectBounds.Left < barBounds.Left + 30, "多选按钮应保持在底栏左下角原位");
            foreach (var point in new[]
            {
                new Point(toggleAll.ActualWidth / 2, toggleAll.ActualHeight / 2),
                new Point(1, 1),
                new Point(toggleAll.ActualWidth - 1, 1),
                new Point(1, toggleAll.ActualHeight - 1),
                new Point(toggleAll.ActualWidth - 1, toggleAll.ActualHeight - 1),
            })
            {
                var hit = toggleAll.InputHitTest(point) as DependencyObject;
                Assert.IsNotNull(hit, $"命中测试失败: {point}");
                Assert.IsTrue(ReferenceEquals(hit, toggleAll) || toggleAll.IsAncestorOf(hit), $"点击未命中按钮: {point}");
            }
            var barHeight = bar.ActualHeight;
            Save(window, "health-bulk-toggle-collapsed.png");

            ((IInvokeProvider)new ButtonAutomationPeer(toggleAll).GetPattern(PatternInterface.Invoke)!).Invoke();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().All(header => header.IsExpanded));
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayHeader>().Single().IsExpanded);
            Assert.IsTrue(model.ShowCollapseAllHealthIcon);
            Assert.AreEqual("一键收起", model.HealthExpandCollapseToolTip);
            Assert.AreEqual("一键收起", AutomationProperties.GetName(toggleAll));
            Assert.AreEqual(barHeight, bar.ActualHeight, 0.5);
            Save(window, "health-bulk-toggle-expanded.png");

            var trayEntry = model.HealthRows.OfType<HealthTrayEntryRow>().Single();
            model.SetHealthTrayEntryExpanded(trayEntry, true);
            model.IsHealthMultiSelect = true;
            model.SetHealthFileSelected(model.HealthRows.OfType<HealthFindingRow>().Single(row => row.Issue.Path == broken), true);
            await WpfTestHost.LayoutAsync(window);
            Save(window, "health-bulk-toggle-multiselect.png");

            model.SelectHealthSeverity(HealthIssueSeverity.Abnormal);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.ShowCollapseAllHealthIcon);
            ((IInvokeProvider)new ButtonAutomationPeer(toggleAll).GetPattern(PatternInterface.Invoke)!).Invoke();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(model.HealthRows.OfType<HealthGroupHeader>().Single().IsExpanded);
            Assert.AreEqual(1, model.HealthSelectedCount);

            model.SelectHealthSeverity(null);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.ShowExpandAllHealthIcon);
            Assert.IsFalse(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.DamagedFile).IsExpanded);
            Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.UnextractedArchive).IsExpanded);
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayHeader>().Single().IsExpanded);
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayEntryRow>().Single().IsExpanded);

            model.SelectHealthSeverity(HealthIssueSeverity.NoEffect);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(toggleAll.IsEnabled);
            Assert.AreEqual("一键展开", model.HealthExpandCollapseToolTip);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthFilterPopupExpandsDownRightAndAppliesDualDimensionLogic() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var broken = Path.Combine(fixture.Root, "bad.package");
        var archive = Path.Combine(fixture.Root, "archive.zip");
        var unsupported = Path.Combine(fixture.Root, "unsupported.package");
        var deepScript = Path.Combine(fixture.Root, "a", "b", "deep.ts4script");
        var deepPackage = Path.Combine(fixture.Root, "a", "b", "c", "d", "e", "f", "deep.package");
        var missing = new[] { new TrayReference(TrayReferenceKind.Clothing, 0x8000000000000001UL, 1, false) };
        var entries = new[] { new TrayEntry(1UL, "0271", TrayEntryType.Household, missing, TrayReadStatus.Complete, null) };
        var tray = TrayCcCheck.Compare("Tray", entries, new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true),
            new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var issues = new[]
        {
            new HealthIssue(HealthIssueGroup.Structure, "health-script-too-deep", deepScript, "超出 1 层")
            { Kind = HealthIssueKind.ExcessiveDepth, Severity = HealthIssueSeverity.Abnormal, TargetKind = HealthTargetKind.File, Depth = 2 },
            new HealthIssue(HealthIssueGroup.Structure, "health-package-too-deep", deepPackage, "超出 1 层")
            { Kind = HealthIssueKind.ExcessiveDepth, Severity = HealthIssueSeverity.Risk, TargetKind = HealthTargetKind.File, Depth = 6 },
            new HealthIssue(HealthIssueGroup.ReadStatus, "magic-mismatch", broken, "文件损坏")
            { Kind = HealthIssueKind.DamagedFile, Severity = HealthIssueSeverity.Abnormal, TargetKind = HealthTargetKind.File },
            new HealthIssue(HealthIssueGroup.ReadStatus, "unsupported-version", unsupported, "版本不支持")
            { Kind = HealthIssueKind.ReadIncomplete, Severity = HealthIssueSeverity.Incomplete, TargetKind = HealthTargetKind.File },
            new HealthIssue(HealthIssueGroup.Structure, "health-unextracted-archive", archive, "未解压压缩包")
            { Kind = HealthIssueKind.UnextractedArchive, Severity = HealthIssueSeverity.Risk, TargetKind = HealthTargetKind.File },
            new HealthIssue(HealthIssueGroup.Structure, "health-thumbnail-cache", Path.Combine(fixture.Root, "localthumbcache.package"), "缓存偏大")
            { Kind = HealthIssueKind.ThumbnailCache, Severity = HealthIssueSeverity.NoEffect, TargetKind = HealthTargetKind.File, Size = 26 * 1024 * 1024 },
        };
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var session = new HealthResultSession { State = HealthRunState.Complete, HasCompletedScan = true };
        session.ReplaceReport(new(issues, true) { Tray = tray }, new HashSet<string>());
        SetField(model, "healthSession", session);
        var window = OpenWindow(model);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var popup = (CheckFilterPopup)page.FindName("HealthFilterPopup");
            Assert.IsTrue(popup.ExpandRight, "健康检查筛选弹层应向右下展开");
            var placements = popup.CustomPopupPlacementCallback!(new Size(260, 180), new Size(24, 24), new Point());
            Assert.AreEqual(0d, placements[0].Point.X, 0.01);
            Assert.AreEqual(24d, placements[0].Point.Y, 0.01);

            popup.IsOpen = true;
            await WpfTestHost.LayoutAsync(window);
            if (popup.Child is FrameworkElement popupSurface) Save(window, "after-06-filter-popup.png", popupSurface);

            async Task ToggleChoice(string name)
            {
                popup.IsOpen = true;
                await WpfTestHost.LayoutAsync(window);
                var box = Descendants<CheckBox>(popup.Child).Single(candidate => candidate.Name == name);
                ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();
                await WpfTestHost.LayoutAsync(window);
            }

            string[] SectionTitles() => model.HealthRows.OfType<HealthSectionHeader>().Select(section => section.Title).ToArray();
            string[] GroupTitles() => model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Title).ToArray();

            Assert.IsTrue(model.IncludeAllHealthSeverities);
            Assert.IsTrue(model.IncludeAllHealthSections);
            Assert.IsFalse(model.HasActiveHealthFilter);
            CollectionAssert.AreEqual(new[] { "文件结构", "无法读取", "下载与压缩包", "游戏缓存", "Tray 检测" }, SectionTitles());

            // 选中「下载与压缩包」中的一个文件，验证按板块隐藏后会自动取消勾选。
            model.IsHealthMultiSelect = true;
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Title == "未解压压缩包"));
            model.SetHealthFileSelected(model.HealthRows.OfType<HealthFindingRow>().Single(row => row.Issue.Path == archive), true);
            Assert.AreEqual(1, model.HealthSelectedCount);

            // 取消「全部板块」应清空结果，单独勾选「文件结构」只保留文件结构板块。
            await ToggleChoice("HealthAllSectionFilter");
            Assert.IsFalse(model.IncludeAllHealthSections);
            Assert.IsTrue(model.HasActiveHealthFilter);
            Assert.AreEqual(0, model.HealthRows.Count);
            Assert.AreEqual(0, model.HealthSelectedCount);

            await ToggleChoice("HealthStructureSectionFilter");
            CollectionAssert.AreEqual(new[] { "文件结构" }, SectionTitles());
            CollectionAssert.AreEqual(new[] { "脚本层级过深", "package 层级过深" }, GroupTitles());
            Assert.IsTrue(model.HealthSections.Single(link => link.Title == "文件结构").IsAvailable);
            Assert.IsFalse(model.HealthSections.Single(link => link.Title == "无法读取").IsAvailable);

            // 评级与板块取交集：仅勾选「异常」+「文件结构」，只留「脚本层级过深」。
            await ToggleChoice("HealthAllSeverityFilter");
            Assert.AreEqual(0, model.HealthRows.Count);
            await ToggleChoice("HealthAbnormalSeverityFilter");
            CollectionAssert.AreEqual(new[] { "文件结构" }, SectionTitles());
            CollectionAssert.AreEqual(new[] { "脚本层级过深" }, GroupTitles());

            // 同类内取并集 + Tray 与评级取交集：加上「Tray 检测」但在仅「异常」下 Tray 不出现；加上「有隐患」后两者同时出现。
            await ToggleChoice("HealthTraySectionFilter");
            CollectionAssert.AreEqual(new[] { "文件结构" }, SectionTitles());
            await ToggleChoice("HealthRiskSeverityFilter");
            CollectionAssert.AreEqual(new[] { "文件结构", "Tray 检测" }, SectionTitles());
            CollectionAssert.AreEqual(new[] { "脚本层级过深", "package 层级过深" }, GroupTitles());
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayHeader>().Any());

            // 全部恢复后「全部」复选框自动勾选且活跃筛选标志清除。
            await ToggleChoice("HealthAllSeverityFilter");
            await ToggleChoice("HealthAllSectionFilter");
            Assert.IsTrue(model.IncludeAllHealthSeverities);
            Assert.IsTrue(model.IncludeAllHealthSections);
            Assert.IsFalse(model.HasActiveHealthFilter);
            CollectionAssert.AreEqual(new[] { "文件结构", "无法读取", "下载与压缩包", "游戏缓存", "Tray 检测" }, SectionTitles());
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthSubpageBackAndFilterKeepSession() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = [new(Path.Combine(fixture.Root, "download.part"))];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(Descendants<HealthPage>(window).Single().IsVisible);
            Assert.IsFalse(Descendants<ListBox>(window).Single(list => list.Name == "ConflictSourcesList").IsVisible);
            var report = model.HealthReport;
            model.SelectHealthSeverity(HealthIssueSeverity.Risk);
            Descendants<Button>(window).Single(button => button.IsVisible && AutomationProperties.GetName(button) == "返回冲突检测").Command.Execute(null);
            Assert.IsTrue(model.IsConflictOverview);
            model.OpenConflictSectionCommand.Execute("health");
            Assert.AreSame(report, model.HealthReport);
            Assert.IsFalse(model.IncludeAllHealthSeverities);
            Assert.IsFalse(model.IncludeHealthAbnormal);
            Assert.IsTrue(model.IncludeHealthRisk);
            Assert.IsFalse(model.IncludeHealthNoEffect);
            Assert.IsFalse(model.IncludeHealthIncomplete);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task ScopeDraftCancelsWithoutChangesAndAppliesModsAsEnabledSource() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var temp = new TempDirectory();
        var model = fixture.CreateModel();
        var oldPath = model.ModsRoot;
        var draft = model.CreateHealthScopeDraft();
        var next = temp.CreateDirectory("Mods");
        draft.Sources.Single(source => source.Kind == "Mods").Path = next;
        draft.Sources.Single(source => source.Kind == "Tray").IsEnabled = false;
        Assert.AreEqual(oldPath, model.ModsRoot);
        Assert.IsTrue(model.CheckTrayInHealth);
        Assert.IsTrue(await model.ApplyHealthScopeAsync(draft));
        Assert.AreEqual(next, model.ModsRoot);
        Assert.IsTrue(model.ConflictSources.Any(source => source.Path == next && source.IsEnabled));
        Assert.IsTrue(model.ConflictSources.Any(source => source.Path == oldPath));
        Assert.IsFalse(model.CheckTrayInHealth);
    });

    [TestMethod]
    public Task HealthFilterPopupClosesOnEscapeOutsideClickAndLeavingPage() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            var popup = (System.Windows.Controls.Primitives.Popup)page.FindName("HealthFilterPopup");
            popup.IsOpen = true;
            await WpfTestHost.LayoutAsync(window);
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            popup.Child.RaiseEvent(key);
            Assert.IsFalse(popup.IsOpen);
            popup.IsOpen = true;
            window.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
            Assert.IsFalse(popup.IsOpen);
            popup.IsOpen = true;
            model.ConflictBackCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(popup.IsOpen);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthRowActionIconsHitAcrossTheirButtonArea() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "broken.package");
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "")];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
            await WpfTestHost.LayoutAsync(window);
            var surface = Descendants<Border>(window).Single(border => border.Name == "FileSurface");
            var buttons = Descendants<Button>(surface).Where(button => button.IsVisible).ToArray();
            CollectionAssert.AreEqual(new[] { "打开文件夹", "忽略", "删除" }, buttons.Select(AutomationProperties.GetName).ToArray());
            foreach (var button in buttons)
            {
                foreach (var point in new[] { new Point(1, 1), new Point(button.ActualWidth - 1, 1),
                    new Point(1, button.ActualHeight - 1), new Point(button.ActualWidth - 1, button.ActualHeight - 1) })
                {
                    Assert.IsTrue(button.InputHitTest(point) is DependencyObject hit && (ReferenceEquals(hit, button) || button.IsAncestorOf(hit)));
                }
                Assert.IsTrue(Descendants<System.Windows.Shapes.Path>(button).All(icon => !icon.IsHitTestVisible));
            }
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthMultiSelectIsIndependentAndClearsOnFilterAndNewScan() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "bad.package");
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "")];
        var model = fixture.CreateModel();
        await model.StartHealthScanCommand.ExecuteAsync();
        model.IsHealthMultiSelect = true;
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        model.SetHealthFileSelected(model.HealthRows.OfType<HealthFindingRow>().Single(), true);
        Assert.AreEqual(1, model.HealthSelectedCount);
        Assert.AreEqual(0, model.ConflictSelectedCount);
        Assert.IsTrue(model.CanRunHealthSelectionAction);
        model.SelectHealthSeverity(HealthIssueSeverity.Risk);
        Assert.AreEqual(0, model.HealthSelectedCount);
        Assert.IsFalse(model.DeleteSelectedHealthFilesCommand.CanExecute(null));
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsFalse(model.IsHealthMultiSelect);
        Assert.AreEqual(0, model.HealthSelectedCount);
    });

    [TestMethod]
    public Task HealthBatchDeleteKeepsChangedFileSelectedAndUndoRestoresOnlySuccessfulFiles() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var first = Path.Combine(fixture.Root, "one.zip");
        var second = Path.Combine(fixture.Root, "two.zip");
        File.WriteAllText(first, "original");
        File.WriteAllText(second, "original");
        fixture.Packages.Files = [new(first), new(second)];
        var bin = new HealthRecycleBin();
        var dialogs = new HealthDialogs();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess(),
            new FileManagementStore(Path.Combine(fixture.Root, "history"))), dialogs: dialogs);
        await model.StartHealthScanCommand.ExecuteAsync();
        model.IsHealthMultiSelect = true;
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        foreach (var row in model.HealthRows.OfType<HealthFindingRow>()) model.SetHealthFileSelected(row, true);
        File.WriteAllText(second, "changed after scan and larger");
        await model.DeleteSelectedHealthFilesCommand.ExecuteAsync();
        CollectionAssert.AreEqual(new[] { first }, bin.Deleted);
        Assert.IsFalse(File.Exists(first));
        Assert.IsTrue(File.Exists(second));
        Assert.AreEqual(1, model.HealthSelectedCount);
        StringAssert.Contains(model.HealthActionErrorText, "发生变化");
        Assert.IsTrue(model.CanUndoHealthDelete);
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.IsTrue(File.Exists(first));
        Assert.AreEqual(1, model.HealthSelectedCount);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthFindingRow>().Count());
    });

    [TestMethod]
    public Task HealthBatchDisableExplainsArchiveAndMissingIdentityAndOnlyRenamesValidMod() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var package = Path.Combine(fixture.Root, "mod.package");
        var archive = Path.Combine(fixture.Root, "archive.zip");
        var missing = Path.Combine(fixture.Root, "missing.package");
        File.WriteAllText(package, "temporary invalid package");
        File.WriteAllText(archive, "temporary archive");
        fixture.Packages.Files = [new(archive)];
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, package, ""),
            new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, missing, "")];
        var model = fixture.CreateModel(dialogs: new HealthDialogs());
        await model.StartHealthScanCommand.ExecuteAsync();
        model.IsHealthMultiSelect = true;
        foreach (var key in model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
        foreach (var row in model.HealthRows.OfType<HealthFindingRow>()) model.SetHealthFileSelected(row, true);
        Assert.IsTrue(model.DisableSelectedHealthFilesCommand.CanExecute(null));
        await model.DisableSelectedHealthFilesCommand.ExecuteAsync();
        Assert.AreEqual("已禁用 1 个文件，可删除 localthumbcache.package", model.HealthFileActionStatusText);
        Assert.IsTrue(File.Exists(package + ".off"));
        Assert.IsTrue(File.Exists(archive));
        Assert.AreEqual(2, model.HealthSelectedCount);
        StringAssert.Contains(model.HealthActionErrorText, "只有 package 和 ts4script");
        StringAssert.Contains(model.HealthActionErrorText, "可靠的文件身份");
    });

    [TestMethod]
    public Task HealthBatchIgnorePersistsAndUnignoreUsesIndependentSelection() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var paths = new[] { Path.Combine(fixture.Root, "one.zip"), Path.Combine(fixture.Root, "two.zip") };
        fixture.Packages.Files = paths.Select(path => new HealthFile(path)).ToArray();
        var store = new FileManagementStore(Path.Combine(fixture.Root, "management"));
        var model = fixture.CreateModel(dialogs: new HealthDialogs(), management: store);
        await model.StartHealthScanCommand.ExecuteAsync();
        model.IsHealthMultiSelect = true;
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        foreach (var row in model.HealthRows.OfType<HealthFindingRow>()) model.SetHealthFileSelected(row, true);
        model.IgnoreHealthCommand.Execute(model.HealthRows.OfType<HealthFindingRow>().First(row => row.Selection.IsSelected == true));
        CollectionAssert.AreEquivalent(paths, store.Load().Ignored.Select(record => record.Path).ToArray());
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.AreEqual(0, model.HealthSelectedCount);
        model.ToggleShowIgnoredHealthCommand.Execute(null);
        foreach (var row in model.HealthRows.OfType<HealthFindingRow>()) model.SetHealthFileSelected(row, true);
        model.IgnoreHealthCommand.Execute(model.HealthRows.OfType<HealthFindingRow>().First(row => row.Selection.IsSelected == true));
        Assert.AreEqual(0, store.Load().Ignored.Count);
        Assert.AreEqual(0, model.HealthSelectedCount);
        Assert.AreEqual(0, model.ConflictSelectedCount);
    });

    [TestMethod]
    public Task HealthMultiSelectClicksToggleOnceAndExcludeEmptyDirectories() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = [new(Path.Combine(fixture.Root, "archive.zip"))];
        fixture.Packages.EmptyDirectory = Path.Combine(fixture.Root, "empty");
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            foreach (var key in model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
                model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
            WpfTestHost.PlaceOnScreen(window);
            await WpfTestHost.LayoutAsync(window);
            var toggle = Descendants<System.Windows.Controls.Primitives.ToggleButton>(window).Single(button => button.Name == "HealthMultiSelectButton");
            await WpfTestHost.ClickAsync(toggle);
            Assert.IsTrue(model.IsHealthMultiSelect);
            var boxes = Descendants<CheckBox>(window).Where(box => box.Name == "FileSelection" && box.IsVisible).ToArray();
            Assert.AreEqual(1, boxes.Length);
            Assert.AreEqual(HealthIssueKind.UnextractedArchive, ((HealthFindingRow)boxes[0].DataContext).Issue.Kind);
            await WpfTestHost.ClickAsync(boxes[0]);
            Assert.AreEqual(1, model.HealthSelectedCount);
            var surface = Descendants<Border>(window).Single(border => border.Name == "FileSurface"
                && border.DataContext is HealthFindingRow { Issue.Kind: HealthIssueKind.UnextractedArchive });
            var title = Descendants<TextBlock>(surface).Single(text => text.Name == "Title");
            await WpfTestHost.ClickAsync(surface, title.TranslatePoint(new Point(title.ActualWidth / 2, title.ActualHeight / 2), surface));
            Assert.AreEqual(0, model.HealthSelectedCount);
            await WpfTestHost.ClickAsync(boxes[0]);
            await WpfTestHost.ClickAsync(toggle);
            Assert.IsFalse(model.IsHealthMultiSelect);
            Assert.AreEqual(0, model.HealthSelectedCount);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthBatchDeleteCancelPreservesAllFilesAndSelection() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "archive.zip");
        File.WriteAllText(path, "keep on cancel");
        fixture.Packages.Files = [new(path)];
        var bin = new HealthRecycleBin();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess(),
            new FileManagementStore(Path.Combine(fixture.Root, "history"))), dialogs: new HealthDialogs { Confirm = false });
        await model.StartHealthScanCommand.ExecuteAsync();
        model.IsHealthMultiSelect = true;
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        model.SetHealthFileSelected(model.HealthRows.OfType<HealthFindingRow>().Single(), true);
        await model.DeleteSelectedHealthFilesCommand.ExecuteAsync();
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(0, bin.Deleted.Count);
        Assert.AreEqual(1, model.HealthSelectedCount);
        Assert.IsFalse(model.CanUndoHealthDelete);
    });

    [TestMethod]
    public Task ScopeDraftCanUncheckNewModsAfterChoosingPath() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var temp = new TempDirectory();
        var model = fixture.CreateModel();
        var draft = model.CreateHealthScopeDraft();
        var mods = draft.Sources.Single(source => source.Kind == "Mods");
        mods.IsEnabled = false;
        mods.Path = temp.CreateDirectory("new-mods");
        Assert.IsTrue(mods.IsEnabled);
        mods.IsEnabled = false;
        Assert.IsTrue(await model.ApplyHealthScopeAsync(draft));
        Assert.IsFalse(model.ConflictSources.Single(source => source.Path == mods.Path).IsEnabled);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task HealthBuildsGameIndexFromSavedOrDiscoveredFolderAndReusesIt(bool discoverFolder) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture(saveGameRoot: !discoverFolder);
        var reader = new GameIndexReader();
        var model = fixture.OpenHealth(reader, defaultFolder: fixture.Game);

        await model.StartHealthScanCommand.ExecuteAsync();

        Assert.AreEqual(fixture.Game, fixture.Files.Store.Load()!.GameRoot);
        Assert.AreEqual(discoverFolder ? 1 : 0, fixture.DefaultFolderSearches);
        CollectionAssert.AreEqual(new[] { fixture.Package }, reader.Paths);
        Assert.AreEqual(TrayGameInfo.Available, model.HealthReport!.Tray!.GameInfo);
        Assert.AreEqual(0, model.HealthReport.Tray.PossiblyMissingEntryCount);
        StringAssert.Contains(model.GameIndexStatusText, "读取于");

        await model.StartHealthScanCommand.ExecuteAsync();

        Assert.HasCount(1, reader.Paths);
        Assert.AreEqual(discoverFolder ? 1 : 0, fixture.DefaultFolderSearches);
        Assert.AreEqual(TrayGameInfo.Available, model.HealthReport!.Tray!.GameInfo);
    });

    [TestMethod]
    public Task HealthDoesNotReadGameIndexWhenTrayIsNotChecked() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture();
        var reader = new GameIndexReader();
        var model = fixture.OpenHealth(reader);
        model.CheckTrayInHealth = false;

        await model.StartHealthScanCommand.ExecuteAsync();

        Assert.IsTrue(model.IsHealthComplete);
        Assert.IsEmpty(reader.Paths);
        Assert.AreEqual(0, fixture.DefaultFolderSearches);
        Assert.IsNull(model.HealthReport!.Tray);
        Assert.IsNull(fixture.Index.Inspect(fixture.Game).Snapshot);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task HealthSkipsGameIndexAndShowsSettingsLinkWhenDisabledOrNoFolderFound(bool enabled) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture(saveGameRoot: !enabled, useGameBaseInfo: enabled);
        var reader = new GameIndexReader();
        var model = fixture.OpenHealth(reader);
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);

            Assert.IsEmpty(reader.Paths);
            Assert.AreEqual(enabled ? 1 : 0, fixture.DefaultFolderSearches);
            Assert.AreEqual(enabled ? null : fixture.Game, fixture.Files.Store.Load()!.GameRoot);
            Assert.AreEqual(enabled ? TrayGameInfo.Unavailable : TrayGameInfo.Disabled, model.HealthReport!.Tray!.GameInfo);
            var settingsLink = Descendants<Button>(window).Single(button => button.IsVisible && button.Name == "TrayGoToSettingsButton");
            Assert.AreEqual("去设置", AutomationProperties.GetName(settingsLink));
            ((IInvokeProvider)new ButtonAutomationPeer(settingsLink).GetPattern(PatternInterface.Invoke)!).Invoke();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.IsSettingsVisible && model.IsFoldersSettings);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task HealthRechecksChangedGameVersionAndDoesNotUseOldSnapshotAfterFailure(bool fail) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture();
        var original = await fixture.Index.RefreshAsync(fixture.Game, LlamaLogicPackageIndexReader.CreateDefault());
        var executable = Path.Combine(fixture.Files.Folder("Game", "Game", "Bin"), "TS4_x64.exe");
        File.Copy(typeof(HealthCheckTests).Assembly.Location, executable);
        var version = GamePackageInventory.ReadVersion(fixture.Game).Version;
        Assert.IsNotNull(version);
        Assert.AreNotEqual(original.Snapshot.GameVersion, version);
        var reader = new GameIndexReader(fail ? (_, _) => throw new IOException("测试读取失败") : null);
        var model = fixture.OpenHealth(reader);
        var progress = new List<string>();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.HealthStatus)) progress.Add(model.HealthStatus);
        };
        File.WriteAllText(Path.Combine(fixture.Mods, "download.part"), "partial");

        await model.StartHealthScanCommand.ExecuteAsync();

        CollectionAssert.AreEqual(new[] { fixture.Package }, reader.Paths);
        CollectionAssert.Contains(progress, "正在检查游戏本体…");
        Assert.IsTrue(model.IsHealthComplete);
        Assert.IsTrue(model.HealthReport!.Issues.Any(issue => issue.Path.EndsWith("download.part", StringComparison.Ordinal)));
        Assert.AreEqual(fail ? TrayGameInfo.Unavailable : TrayGameInfo.Available, model.HealthReport.Tray!.GameInfo);
        Assert.AreEqual(fail ? original.Snapshot.GameVersion : version, fixture.Index.Inspect(fixture.Game).Snapshot!.GameVersion);
        if (fail) StringAssert.Contains(model.GameIndexFeedback, "测试读取失败");
        else StringAssert.Contains(model.GameIndexStatusText, $"版本 {version}");
    });

    [TestMethod]
    public Task HealthRechecksOnlyUnreadPackagesInAnUnchangedIncompleteGameIndex() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture();
        var unread = Path.Combine(Path.GetDirectoryName(fixture.Package)!, "locked.package");
        File.Copy(fixture.Package, unread);
        var reader = new GameIndexReader((path, token) => path == unread
            ? Task.FromResult(PackageReadResult.Failure(new(PackageReadIssueCode.IndexReadFailed, PackageReadStage.Access, path, "测试文件无法读取")))
            : LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path, token));
        var model = fixture.OpenHealth(reader);

        await model.StartHealthScanCommand.ExecuteAsync();

        Assert.AreEqual(TrayGameInfo.Incomplete, model.HealthReport!.Tray!.GameInfo);
        StringAssert.Contains(model.GameIndexFeedback, "测试文件无法读取");
        CollectionAssert.AreEquivalent(new[] { fixture.Package, unread }, reader.Paths);
        reader.Paths.Clear();

        await model.StartHealthScanCommand.ExecuteAsync();

        CollectionAssert.AreEqual(new[] { unread }, reader.Paths);
        Assert.AreEqual(TrayGameInfo.Incomplete, model.HealthReport!.Tray!.GameInfo);
    });

    [TestMethod]
    public Task CancellingHealthStopsGameIndexReadAndDoesNotPublishAPartialBuild() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new GameIndexFixture();
        File.Copy(fixture.Package, Path.Combine(Path.GetDirectoryName(fixture.Package)!, "second.package"));
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new GameIndexReader(async (path, token) =>
        {
            if (path != fixture.Package)
            {
                started.TrySetResult(token);
                await release.Task.WaitAsync(token);
            }
            return await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path, token);
        });
        var model = fixture.OpenHealth(reader);
        var scan = model.StartHealthScanCommand.ExecuteAsync();
        try
        {
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual("第一次读取游戏本体信息，请耐心等待…", model.HealthStatus);
            Assert.IsTrue(model.CancelHealthScanCommand.CanExecute(null));
            model.CancelHealthScanCommand.Execute(null);
            Assert.IsTrue(token.IsCancellationRequested);
        }
        finally
        {
            release.TrySetResult();
            await scan.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.IsNull(model.HealthReport);
        Assert.IsNull(fixture.Index.Inspect(fixture.Game).Snapshot);
        Assert.AreEqual("检查已取消，本次检查未完成", model.HealthStatus);
        Assert.IsFalse(model.IsBusy);
    });

    [TestMethod]
    public Task CheckedTrayUsesUnselectedModsAndRendersReadOnlyMissingDetails() => WpfTestHost.RunAsync(async () =>
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var selected = temp.CreateDirectory("Mods", "selected");
        var tray = temp.CreateDirectory("Tray");
        var settings = new DuplicateSettingsStore(temp.CreateDirectory("settings"));
        var game = temp.CreateDirectory("game");
        settings.Save(new(mods, [], tray) { GameRoot = game });
        var mod = temp.WriteBytes("Mods/other/skin.package",
            new DbpfFixtureBuilder().AddResource(type: 0x0354796A, instanceLo: 42).Build());
        temp.WriteBytes("game/Data/base.package",
            new DbpfFixtureBuilder().AddResource(type: 0x0354796A, instanceLo: 100).Build());
        // 一条家庭记录，SimData.field_10 的肤色编号为 42。
        var household = temp.WriteBytes("Tray/0x0!0x12.householdbinary", [1, 0, 0, 0, 6, 0, 0, 0, 10, 4, 50, 2, 80, 42]);
        await new GameResourceIndex(settings.DataDirectory).RefreshAsync(game, LlamaLogicPackageIndexReader.CreateDefault());
        using var fixture = new Fixture();
        string? openedFolder = null;
        string? copied = null;
        var model = new MainWindowViewModel(fixture.Duplicates, new FolderPicker(), settings,
            conflictDetailsCopy: text => copied = text,
            settingsSupport: new(openTarget: path => openedFolder = path),
            readHealthEnvironment: (_, _) => new([]));
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        model.ConflictSources[0].IsEnabled = false;
        model.ConflictSources.Add(new(selected));
        var window = OpenWindow(model);
        try
        {
            await model.StartHealthScanCommand.ExecuteAsync();
            var trayReport = model.HealthReport!.Tray!;
            Assert.AreEqual(0, trayReport.PossiblyMissingEntryCount);
            Assert.AreEqual(mod, trayReport.Entries.Single().References.Single().Match.ModPackages.Single());
            Assert.IsFalse(model.HealthRows.OfType<HealthTrayHeader>().Any());

            model.ConflictSources[1].IsEnabled = false;
            Assert.IsTrue(model.StartHealthScanCommand.CanExecute(null));
            await model.StartHealthScanCommand.ExecuteAsync();
            Assert.AreEqual(mod, model.HealthReport!.Tray!.Entries.Single().References.Single().Match.ModPackages.Single());

            File.Move(mod, mod + ".off");
            model.ConflictSources[1].IsEnabled = true;
            await model.StartHealthScanCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(1, model.HealthReport!.Tray!.PossiblyMissingEntryCount);
            Assert.IsFalse(model.HealthReport.HasNoProblems);
            Assert.IsFalse(model.HealthRows.OfType<HealthTrayEntryRow>().Any());
            model.ToggleHealthTray();
            await WpfTestHost.LayoutAsync(window);
            var row = model.HealthRows.OfType<HealthTrayEntryRow>().Single();
            Assert.AreEqual(TrayEntryType.Household, row.CheckedEntry.Entry.Type);
            var list = (ListBox)Descendants<HealthPage>(window).Single().FindName("HealthRowsList");
            Expander CurrentExpander() => Descendants<Expander>(list).Single(control => control.DataContext is HealthTrayEntryRow entry && entry.Key == row.Key);
            var expander = CurrentExpander();
            Assert.IsNull(expander.ContextMenu);
            var titleButton = Descendants<Button>(expander).Single(button => button.Name == "TrayEntryTitle");
            var title = Descendants<TextBlock>(titleButton).Single(text => text.Text == row.Name);
            var titleCenter = title.TranslatePoint(new Point(title.ActualWidth / 2, title.ActualHeight / 2), expander);
            Assert.IsTrue(expander.InputHitTest(titleCenter) is DependencyObject hit &&
                (ReferenceEquals(hit, titleButton) || titleButton.IsAncestorOf(hit)));
            var animated = false;
            void TrackTrayAnimation(object? sender, EventArgs args)
            {
                var body = list.Items.OfType<ListBoxItem>().SingleOrDefault(item => item.Tag is HealthTrayEntryRow)?.Content as Border;
                if (body is { Height: > 0 } && DependencyPropertyHelper.GetValueSource(body, FrameworkElement.HeightProperty).IsAnimated)
                    animated = true;
            }
            CompositionTarget.Rendering += TrackTrayAnimation;
            try
            {
                titleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, titleButton));
                if (SystemParameters.ClientAreaAnimation) await Task.Delay(330);
            }
            finally { CompositionTarget.Rendering -= TrackTrayAnimation; }
            Assert.AreEqual(SystemParameters.ClientAreaAnimation, animated);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayEntryRow>().Single().IsExpanded);
            Assert.IsTrue(Descendants<TextBlock>(list).Any(text => text.IsVisible && text.Text == "肤色 · 0x000000000000002A · 用了 1 次"));
            var copyButton = Descendants<Button>(list).Single(button => button.IsVisible && AutomationProperties.GetName(button) == "复制编号");
            copyButton.Command.Execute(copyButton.CommandParameter);
            Assert.AreEqual("0x000000000000002A", copied);
            Assert.AreEqual("编号已复制", model.HealthFileActionStatusText);
            titleButton = Descendants<Button>(CurrentExpander()).Single(button => button.Name == "TrayEntryTitle");
            titleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, titleButton));
            await WpfTestHost.LayoutAsync(window);
            var collapsed = model.HealthRows.OfType<HealthTrayEntryRow>().Single();
            Assert.IsFalse(collapsed.IsExpanded);
            Assert.IsFalse(model.HealthRows.OfType<HealthTrayReferenceRow>().Any());
            var expand = (IExpandCollapseProvider)new ExpanderAutomationPeer(CurrentExpander()).GetPattern(PatternInterface.ExpandCollapse)!;
            expand.Expand();
            Assert.IsTrue(model.HealthRows.OfType<HealthTrayEntryRow>().Single().IsExpanded);
            var openFolder = Descendants<Button>(window).Single(button => button.IsVisible
                && AutomationProperties.GetName(button) == "打开 Tray 文件夹");
            openFolder.Command.Execute(openFolder.CommandParameter);
            Assert.AreEqual(tray, openedFolder);

            var dialog = new HealthScopeDialog(model) { Owner = window };
            dialog.Show();
            await WpfTestHost.LayoutAsync(dialog);
            var checkbox = Descendants<CheckBox>(dialog).Single(control => AutomationProperties.GetName(control) == "Tray");
            Assert.IsFalse(checkbox.IsVisible);
            dialog.Close();
            model.CheckTrayInHealth = false;
            await model.StartHealthScanCommand.ExecuteAsync();
            Assert.IsNull(model.HealthReport!.Tray);
            Assert.IsTrue(File.Exists(household) && File.Exists(mod + ".off"));
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task HealthExpansionWithoutAnimationKeepsPositionAndKeyboardFocus() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        TrayReference missing = new(TrayReferenceKind.Object, 42, 1, false);
        var tray = TrayCcCheck.Compare("Tray",
            [new(1, "家庭样本", TrayEntryType.Household, [missing], TrayReadStatus.Complete, null)],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true), new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = new HealthResultSession { State = HealthRunState.Complete };
        session.ReplaceReport(new([
            new(HealthIssueGroup.ReadStatus, PackageReadIssueCode.MagicMismatch, Path.Combine(fixture.Root, "broken.package"), "文件损坏")
                { Kind = HealthIssueKind.DamagedFile, Severity = HealthIssueSeverity.Abnormal }
        ], true) { Tray = tray }, new HashSet<string>());
        SetField(model, "healthSession", session);
        var window = OpenWindow(model);
        try
        {
            window.Activate();
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<HealthPage>(window).Single();
            page.UseAnimationsOverride = false;
            var list = (ListBox)page.FindName("HealthRowsList");
            var viewport = ResultListViewport.Capture(list)!;
            async Task Toggle<T>(Func<T, bool> expanded) where T : class
            {
                var row = model.HealthRows.OfType<T>().Single();
                var item = viewport.Container(row)!;
                var button = Descendants<Button>(item).Single(b => b.Name == "ChevronButton");
                Assert.IsTrue(button.Focus(), typeof(T).Name);
                var top = viewport.Top(item);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
                await WpfTestHost.LayoutAsync(window);
                var updated = model.HealthRows.OfType<T>().Single();
                Assert.AreNotEqual(expanded(row), expanded(updated));
                var restored = viewport.Container(updated)!;
                Assert.AreEqual(top, viewport.Top(restored), 1.5, typeof(T).Name);
                Assert.IsTrue(restored.IsKeyboardFocusWithin, typeof(T).Name);
            }
            await Toggle<HealthGroupHeader>(row => row.IsExpanded);
            await Toggle<HealthGroupHeader>(row => row.IsExpanded);
            await Toggle<HealthTrayHeader>(row => row.IsExpanded);
            await Toggle<HealthTrayEntryRow>(row => row.IsExpanded);
            await Toggle<HealthTrayEntryRow>(row => row.IsExpanded);
            await Toggle<HealthTrayHeader>(row => row.IsExpanded);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task TrayEntryRendersTypeIconsAndOnlyMissingReferenceDetails() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        TrayReference missing = new(TrayReferenceKind.Object, 0x80A86BF6AC9427B1, 8, false);
        TrayReference unconfirmed = new(TrayReferenceKind.Object, 43, 1, true);
        var tray = TrayCcCheck.Compare("Tray",
            [new(1, "家庭样本", TrayEntryType.Household, [missing], TrayReadStatus.Complete, null),
             new(2, "地块样本", TrayEntryType.Lot, [missing, unconfirmed], TrayReadStatus.Complete, null),
             new(3, "房间样本", TrayEntryType.Room, [missing], TrayReadStatus.Complete, null)],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), true), new HashSet<ResourceInstanceQuery>(), TrayGameInfo.Available);
        var session = new HealthResultSession { State = HealthRunState.Complete };
        session.ReplaceReport(new([], true) { Tray = tray }, new HashSet<string>());
        session.ToggleTrayExpanded();
        session.SetTrayEntryExpanded(session.Rows.OfType<HealthTrayEntryRow>().Single(entry => entry.EntryType == TrayEntryType.Lot), true);
        SetField(model, "healthSession", session);
        var window = OpenWindow(model);
        try
        {
            await WpfTestHost.LayoutAsync(window);
            var list = (ListBox)Descendants<HealthPage>(window).Single().FindName("HealthRowsList");
            foreach (var (type, key) in new[]
            {
                (TrayEntryType.Household, "HealthTrayHouseholdIcon"),
                (TrayEntryType.Lot, "HealthTrayLotIcon"),
                (TrayEntryType.Room, "HealthTrayRoomIcon"),
            })
            {
                var entry = Descendants<Expander>(list).Single(control => control.DataContext is HealthTrayEntryRow row && row.EntryType == type);
                var paths = Descendants<System.Windows.Shapes.Path>(entry);
                var outline = paths.Single(path => path.Name == "TrayTypeOutline");
                Assert.AreEqual(((Geometry)list.FindResource(key)).ToString(), outline.Data.ToString());
                var floor = paths.Single(path => path.Name == "TrayRoomFloor");
                Assert.AreEqual(type == TrayEntryType.Room, floor.IsVisible);
                if (floor.IsVisible)
                    Assert.AreEqual(((Geometry)list.FindResource("HealthTrayRoomFloor")).ToString(), floor.Data.ToString());
            }

            var texts = Descendants<TextBlock>(list).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
            CollectionAssert.Contains(texts, "物品 · 0x80A86BF6AC9427B1 · 用了 8 次");
            CollectionAssert.Contains(texts, "墙纸、地板等建筑材质暂不检查");
            Assert.IsFalse(texts.Any(text => text.Contains("字段尚未确认", StringComparison.Ordinal)));
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task BasicScanSaysTrayIsUncheckedUntilAnEmptyTrayHasBeenScanned() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var temp = new TempDirectory();
        var tray = temp.CreateDirectory("Tray");
        var model = new MainWindowViewModel(fixture.Duplicates, new FolderPicker(),
            new SettingsStore(new(fixture.Root, [], tray)), packageConflictScanner: fixture.Packages,
            scriptModuleScanner: fixture.Scripts, resourceContentComparer: fixture.Comparer, readHealthEnvironment: (_, _) => new([]));
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        var window = OpenWindow(model);
        try
        {
            await model.StartConflictScanCommand.ExecuteAsync();
            model.OpenConflictSectionCommand.Execute("health");
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.CheckTrayInHealth);
            Assert.IsNull(model.HealthReport!.Tray);
            Assert.AreEqual("尚未检查Tray", model.HealthStatus);
            StringAssert.Contains(model.HealthPlaceholderText, "点击开始扫描");
            Assert.IsTrue(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == model.HealthPlaceholderText));
            Assert.IsFalse(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == "没有发现问题"));

            model.CheckTrayInHealth = false;
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("没有发现问题", model.HealthPlaceholderText);
            model.CheckTrayInHealth = true;
            Assert.AreEqual("尚未检查Tray", model.HealthStatus);

            await model.StartHealthScanCommand.ExecuteAsync();
            Assert.IsNotNull(model.HealthReport!.Tray);
            Assert.IsEmpty(model.HealthReport.Tray.Entries);
            Assert.AreEqual("没有发现问题", model.HealthPlaceholderText);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task OnlyStandaloneHealthScanSkipsPackageConflictCandidates() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsTrue(fixture.Packages.Request!.SkipConflictCandidates);
        await model.StartConflictScanCommand.ExecuteAsync();
        Assert.IsTrue(fixture.Packages.Request!.CollectHealthData);
        Assert.IsFalse(fixture.Packages.Request.SkipConflictCandidates);
    });

    [TestMethod]
    public Task HealthScanSkipsContentComparisonAndWholeFileHashAndKeepsBasicResults() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        Assert.IsTrue(model.IsConflictHealth);
        Assert.AreSame(model.StartHealthScanCommand, model.StartConflictWorkScanCommand);
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.AreEqual(1, fixture.Packages.Calls);
        Assert.AreEqual(1, fixture.Scripts.Calls);
        Assert.IsTrue(fixture.Packages.Request!.CollectHealthData);
        Assert.AreEqual(0, fixture.Comparer.Calls);
        Assert.AreEqual(0, fixture.Duplicates.Calls);
        Assert.IsTrue(model.IsHealthComplete);
        Assert.AreEqual("没有发现问题", model.HealthPlaceholderText);
        Assert.AreEqual("initial", model.ConflictRunState);

        await model.StartConflictScanCommand.ExecuteAsync();
        var basicRows = model.ConflictRows;
        Assert.AreEqual("complete", model.ConflictRunState);
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.AreSame(basicRows, model.ConflictRows);
        Assert.AreEqual("complete", model.ConflictRunState);
        Assert.AreEqual(1, fixture.Comparer.Calls);
        Assert.AreEqual(1, fixture.Duplicates.Calls);
    });

    [TestMethod]
    public Task RealReadersReportBrokenPackagesScriptsAndDownloadResiduesWithoutChangingFiles() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var package = Path.Combine(fixture.Root, "坏文件.package");
        var script = Path.Combine(fixture.Root, "坏脚本.ts4script");
        var residue = Path.Combine(fixture.Root, "download.crdownload");
        var archive = Path.Combine(fixture.Root, "archive.7z");
        var empty = Path.Combine(fixture.Root, "空文件夹");
        foreach (var path in new[] { package, script, residue, archive }) await File.WriteAllTextAsync(path, "incomplete");
        Directory.CreateDirectory(empty);
        var model = new MainWindowViewModel(fixture.Duplicates, new FolderPicker(), new SettingsStore(new(fixture.Root, [])),
            resourceContentComparer: fixture.Comparer);
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsTrue(model.IsHealthComplete);
        var issues = model.HealthReport!.Issues;
        Assert.IsTrue(issues.Any(issue => issue.Path == package && issue.Code == PackageReadIssueCode.TooSmallForHeader));
        Assert.IsTrue(issues.Any(issue => issue.Path == script && issue.Code == ScriptArchiveIssueCode.NotZip));
        Assert.IsTrue(issues.Any(issue => issue.Path == residue && issue.Code == "health-download-residue"));
        Assert.IsTrue(issues.Any(issue => issue.Path == archive && issue.Code == "health-unextracted-archive"));
        Assert.IsTrue(issues.Any(issue => issue.Path == empty && issue.Code == "health-empty-directory"));
        Assert.IsFalse(model.HealthReport.HasNoProblems);
        Assert.AreEqual(0, fixture.Comparer.Calls);
        Assert.AreEqual(0, fixture.Duplicates.Calls);
        foreach (var path in new[] { package, script, residue, archive }) Assert.AreEqual("incomplete", await File.ReadAllTextAsync(path));
        Assert.IsTrue(Directory.Exists(empty));
    });

    [TestMethod]
    public Task BasicScanProducesHealthReportAndNavigationPreservesItUntilSourcesClear() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = [new(Path.Combine(fixture.Root, "download.part"))];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("basic");
        await model.StartConflictScanCommand.ExecuteAsync();
        Assert.IsTrue(model.IsHealthComplete);
        Assert.AreEqual(1, fixture.Packages.Calls);
        Assert.AreEqual(1, fixture.Scripts.Calls);
        Assert.AreEqual("health-download-residue", model.HealthReport!.Issues.Single().Code);
        var report = model.HealthReport;
        model.OpenConflictSectionCommand.Execute("health");
        model.GoHomeCommand.Execute(null);
        model.OpenConflictCommand.Execute(null);
        Assert.IsTrue(model.IsConflictHealth);
        Assert.AreSame(report, model.HealthReport);
        Assert.AreEqual(1, fixture.Packages.Calls);
        Assert.AreEqual(1, fixture.Scripts.Calls);
        model.ConflictSources.Add(new ScanSourceViewModel(Path.Combine(fixture.Root, "additional")));
        model.ConflictSources[0].IsEnabled = false;
        Assert.AreSame(report, model.HealthReport);
        model.ConflictSources.Clear();
        Assert.IsNull(model.HealthReport);
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.AreEqual("尚未检查", model.HealthPlaceholderText);
    });

    [TestMethod]
    public Task HealthScanUsesOnlyEnabledConflictSourcesAndDoesNotChangeDuplicateSession() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.ConflictSources[0].IsEnabled = false;
        var selected = Path.Combine(fixture.Root, "selected");
        Directory.CreateDirectory(selected);
        model.ConflictSources.Add(new(selected));
        var groups = model.Groups;
        await model.StartHealthScanCommand.ExecuteAsync();
        CollectionAssert.AreEqual(new[] { selected }, fixture.Packages.Request!.Sources.Select(source => source.Path).ToArray());
        CollectionAssert.AreEqual(new[] { selected }, fixture.Scripts.Request!.Sources.Select(source => source.Path).ToArray());
        Assert.AreSame(groups, model.Groups);
        Assert.IsTrue(model.Sources[0].IsEnabled);
        Assert.AreEqual(0, fixture.Duplicates.Calls);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task CancellationAndSourceClearRejectLateHealthReports(bool clearSources) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Packages.Gate = gate;
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var scan = model.StartHealthScanCommand.ExecuteAsync();
        try
        {
            await fixture.Packages.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(model.CanEditSources);
            Assert.IsFalse(model.StartConflictScanCommand.CanExecute(null));
            Assert.IsFalse(model.StartHealthScanCommand.CanExecute(null));
            if (clearSources) model.ConflictSources.Clear();
            else model.CancelHealthScanCommand.Execute(null);
        }
        finally
        {
            gate.TrySetResult();
            await scan.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.IsNull(model.HealthReport);
        Assert.IsFalse(model.IsHealthComplete);
        Assert.IsFalse(model.IsBusy);
        Assert.AreEqual(0, fixture.Scripts.Calls);
        Assert.AreEqual(clearSources ? "尚未检查" : "检查已取消，本次检查未完成", model.HealthPlaceholderText);
    });

    [TestMethod]
    public Task FailedOrUncheckedHealthScanNeverShowsNoProblemsAndCanRetry() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Fail = true;
        var model = fixture.CreateModel();
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsFalse(model.IsHealthComplete);
        Assert.IsNull(model.HealthReport);
        Assert.AreEqual("健康检查没有完成，请重试", model.HealthPlaceholderText);
        fixture.Packages.Fail = false;
        fixture.Packages.Issues = [new(PackageReadIssueCode.UnsupportedVersion, PackageConflictScanIssueStage.IndexRead,
            Path.Combine(fixture.Root, "a.package"), "raw detail")];
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsTrue(model.IsHealthComplete);
        Assert.IsFalse(model.HealthReport!.IsComplete);
        Assert.IsFalse(model.HealthReport.HasNoProblems);
        Assert.AreNotEqual("没有发现问题", model.HealthStatus);
        fixture.Packages.Issues = [];
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsTrue(model.HealthReport!.HasNoProblems);
    });

    [TestMethod]
    public Task FailedBasicScanDoesNotPublishHealthyResult() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Fail = true;
        var model = fixture.CreateModel();
        await model.StartConflictScanCommand.ExecuteAsync();
        Assert.AreEqual("failed", model.ConflictRunState);
        Assert.IsFalse(model.IsHealthComplete);
        Assert.IsNull(model.HealthReport);
        Assert.AreEqual("健康检查没有完成，请重试", model.HealthStatus);
    });

    [TestMethod]
    public Task HealthCardsExpandIndependentlyAndResetOnRescan() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var package = Path.Combine(fixture.Root, "灯具.package");
        var archive = Path.Combine(fixture.Root, "家具.zip");
        fixture.Packages.Files = [new(package), new(archive)];
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, package, "raw")];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);

        Assert.AreEqual(2, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().All(row => !row.IsExpanded && row.Count == 1));
        async Task Toggle(HealthIssueKind kind)
        {
            var button = Descendants<Button>(window).Single(candidate => candidate.Name == "ChevronButton"
                && candidate.DataContext is HealthGroupHeader header && header.Kind == kind);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            await WpfTestHost.LayoutAsync(window);
        }
        string[] VisiblePaths() => Descendants<Border>(window).Where(border => border is { Name: "FileSurface", IsVisible: true })
            .Select(border => ((HealthFindingRow)border.DataContext).Issue.Path).ToArray();

        await Toggle(HealthIssueKind.DamagedFile);
        CollectionAssert.AreEqual(new[] { package }, VisiblePaths());
        await Toggle(HealthIssueKind.UnextractedArchive);
        CollectionAssert.AreEquivalent(new[] { package, archive }, VisiblePaths());
        await Toggle(HealthIssueKind.DamagedFile);
        if (SystemParameters.ClientAreaAnimation) await Task.Delay(300);
        await WpfTestHost.LayoutAsync(window);
        CollectionAssert.AreEqual(new[] { archive }, VisiblePaths());

        model.GoHomeCommand.Execute(null);
        model.OpenConflictCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        CollectionAssert.AreEqual(new[] { archive }, VisiblePaths());
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().All(row => !row.IsExpanded));
        Assert.AreEqual(0, VisiblePaths().Length);
        window.Close();
    });

    [TestMethod]
    public Task HealthSeverityPopupFiltersNamedCardsWithoutRenumberingOrCollapsingThem() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var broken = Path.Combine(fixture.Root, "bad.package");
        var archive = Path.Combine(fixture.Root, "archive.zip");
        var unsupported = Path.Combine(fixture.Root, "unsupported.package");
        var deepScript = Path.Combine(fixture.Root, "a", "b", "deep.ts4script");
        var deepPackage = Path.Combine(fixture.Root, "a", "b", "c", "d", "e", "f", "deep.package");
        fixture.Packages.Files = [new(broken), new(archive), new(unsupported), new(deepScript), new(deepPackage)];
        fixture.Packages.EmptyDirectory = Path.Combine(fixture.Root, "空文件夹");
        fixture.Packages.Issues = [
            new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, broken, ""),
            new(PackageReadIssueCode.UnsupportedVersion, PackageConflictScanIssueStage.IndexRead, unsupported, "")];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);

        HealthGroupHeader[] Headers() => model.HealthRows.OfType<HealthGroupHeader>().ToArray();
        async Task Click(string name)
        {
            if (name.EndsWith("SeverityFilter", StringComparison.Ordinal))
            {
                var page = Descendants<HealthPage>(window).Single();
                var popup = (System.Windows.Controls.Primitives.Popup)page.FindName("HealthFilterPopup");
                popup.IsOpen = true;
                await WpfTestHost.LayoutAsync(window);
                var box = Descendants<CheckBox>(popup.Child).Single(candidate => candidate.Name == name);
                Assert.IsTrue(box.IsVisible && box.IsEnabled);
                ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();
                await WpfTestHost.LayoutAsync(window);
                return;
            }
            var button = Descendants<Button>(window).First(candidate => candidate.Name == name
                && candidate.DataContext is HealthGroupHeader);
            Assert.IsTrue(button.IsVisible && button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
            await WpfTestHost.LayoutAsync(window);
        }
        CollectionAssert.AreEqual(
            new[] { "脚本层级过深", "package 层级过深", "空文件夹", "文件损坏", "文件读取未完成", "未解压压缩包" },
            Headers().Select(header => header.Title).ToArray());
        CollectionAssert.AreEqual(
            new[] { "异常", "有隐患", "不影响", "异常", "未分析", "有隐患" }, Headers().Select(header => header.SeverityLabel).ToArray());
        CollectionAssert.AreEqual(new[] { 2, 3, 5, 1, 6, 4 }, Headers().Select(header => header.GroupIndex).ToArray());
        await Click("ChevronButton");

        foreach (var (tab, indices) in new[] { ("HealthRiskSeverityFilter", new[] { 3, 4 }), ("HealthNoEffectSeverityFilter", new[] { 5 }),
            ("HealthIncompleteSeverityFilter", new[] { 6 }), ("HealthAbnormalSeverityFilter", new[] { 2, 1 }) })
        {
            model.IncludeAllHealthSeverities = false;
            await WpfTestHost.LayoutAsync(window);
            await Click(tab);
            CollectionAssert.AreEqual(indices, Headers().Select(header => header.GroupIndex).ToArray());
        }
        Assert.IsTrue(Headers()[0].IsExpanded);
        await Click("HealthAllSeverityFilter");
        Assert.AreEqual(6, Headers().Length);
        Assert.IsTrue(Headers()[0].IsExpanded);
        Assert.IsTrue(model.IncludeAllHealthSeverities);
        window.Close();
    });

    [TestMethod]
    public Task UnreadHealthFilesShowTheirReasonsAndFileRowsWithoutExpansion() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var first = Path.Combine(fixture.Root, "A.package");
        var second = Path.Combine(fixture.Root, "B.package");
        var missing = Path.Combine(fixture.Root, "Missing");
        fixture.Packages.Issues = [
            new(PackageReadIssueCode.UnsupportedVersion, PackageConflictScanIssueStage.IndexRead, first, ""),
            new(PackageReadIssueCode.TooLarge, PackageConflictScanIssueStage.IndexRead, first, ""),
            new(PackageReadIssueCode.IndexReadFailed, PackageConflictScanIssueStage.IndexRead, second, ""),
            new("source-not-found", PackageConflictScanIssueStage.SourceValidation, missing, "")];
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);

        var unread = model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Kind == HealthIssueKind.ReadIncomplete);
        Assert.AreEqual("文件读取未完成", unread.Title);
        Assert.AreEqual(HealthIssueSeverity.Incomplete, unread.Severity);
        Assert.AreEqual(2, unread.Count);
        Assert.IsFalse(model.HealthRows.OfType<HealthFindingRow>().Any());

        model.ToggleHealthGroup(unread);
        await WpfTestHost.LayoutAsync(window);
        var rows = model.HealthRows.OfType<HealthFindingRow>().ToArray();
        Assert.AreEqual(3, rows.Length);
        CollectionAssert.AreEqual(new[] { first, first, second }, rows.Select(row => row.Issue.Path).ToArray());
        foreach (var summary in rows.Select(row => row.AnnotationText).Distinct())
            Assert.IsTrue(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == summary));

        var missingStatus = model.HealthRows.OfType<HealthStatusRow>().Single();
        Assert.AreEqual(missing, missingStatus.Issue.Path);
        Assert.AreEqual("检查范围内的文件夹不存在", missingStatus.Text);
        Assert.AreEqual("更改", missingStatus.ActionText);
        window.Close();
    });

    [TestMethod]
    public Task ScanPublishesAvailabilityOnDispatcherWhileSourcesAreLocked() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        await model.AvailabilityRefresh;
        var missing = new ScanSourceViewModel(Path.Combine(fixture.Root, "Missing"));
        model.ConflictSources.Add(missing);
        var uiThread = Environment.CurrentManagedThreadId;
        bool? locked = null;
        int? notificationThread = null;
        missing.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(missing.IsAvailable)) return;
            locked = model.IsBusy && !model.CanEditSources;
            notificationThread = Environment.CurrentManagedThreadId;
        };

        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsTrue(locked);
        Assert.AreEqual(uiThread, notificationThread);
        Assert.IsFalse(missing.IsAvailable);
        Assert.IsTrue(model.CanEditSources);
    });

    [TestMethod]
    public Task UnavailableSourceWarningsAndOtherScanProblemsStayInResults() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var missing = Path.Combine(fixture.Root, "Missing");
        var child = Path.Combine(fixture.Root, "SkippedChild");
        var source = new ScanSourceViewModel(missing);
        var sourceIssue = new PackageConflictScanIssue("source-not-found", PackageConflictScanIssueStage.SourceValidation, missing, "");
        var childIssue = new PackageConflictScanIssue("directory-enumeration-failed", PackageConflictScanIssueStage.Discovery, child, "");
        fixture.Packages.Issues = [sourceIssue, childIssue];
        var model = fixture.CreateModel();
        model.ConflictSources.Add(source);
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        await model.StartHealthScanCommand.ExecuteAsync();
        var report = model.HealthReport!;

        Assert.IsTrue(source.HasAvailabilityWarning);
        Assert.AreEqual(2, report.Issues.Count);
        Assert.IsFalse(report.IsComplete);
        Assert.IsTrue(model.HealthRows.OfType<HealthStatusRow>().All(status => status.Kind == HealthIssueKind.ScanScope));
        CollectionAssert.AreEquivalent(new[] { child, missing }, model.HealthRows.OfType<HealthStatusRow>().Select(row => row.Issue.Path).ToArray());

        model.ConflictSources.Remove(source);
        Assert.AreSame(report, model.HealthReport);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthStatusRow>().Count());

        model.ConflictSources.Add(source);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthStatusRow>().Count());
        Directory.CreateDirectory(missing);
        model.OpenConflictCommand.Execute(null);
        await model.AvailabilityRefresh;
        Assert.IsTrue(source.IsAvailable);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthStatusRow>().Count());
        Assert.AreSame(report, model.HealthReport);

        Directory.Delete(missing);
        fixture.Packages.Issues = [sourceIssue];
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.AreEqual(missing, model.HealthRows.OfType<HealthStatusRow>().Single().Issue.Path);
        Assert.IsFalse(model.HealthReport!.HasNoProblems);
        model.SelectHealthSeverity(HealthIssueSeverity.Incomplete);
        Assert.AreEqual(missing, model.HealthRows.OfType<HealthStatusRow>().Single().Issue.Path);
    });

    [TestMethod]
    public Task HealthPageRendersGroupsAndContextMenuUsesFileActions() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "中文文件.package");
        fixture.Packages.Files = [new(path), new(Path.Combine(fixture.Root, "archive.zip"))];
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        fixture.Packages.EmptyDirectory = Path.Combine(fixture.Root, "空文件夹");
        string? copied = null;
        var model = fixture.CreateModel(value => copied = value);
        model.OpenConflictCommand.Execute(null);
        var window = OpenWindow(model);
        var entrance = Descendants<Button>(window).Single(button => button.CommandParameter is "health");
        Assert.IsTrue(entrance.IsVisible);
        entrance.Command.Execute("health");
        await model.StartHealthScanCommand.ExecuteAsync();
        foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
        {
            window.Width = width;
            window.Height = height;
            await WpfTestHost.LayoutAsync(window);
            var list = Descendants<ListBox>(window).Single(box => box.Name == "HealthRowsList");
            Assert.IsTrue(list.IsVisible);
            CollectionAssert.AreEqual(new[] { "空文件夹", "文件损坏", "未解压压缩包" }, model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Title).ToArray());
            Assert.IsFalse(Descendants<ListBox>(window).Single(box => box.Name == "ConflictRowsList").IsVisible);
        }

        WpfTestHost.PlaceOnScreen(window);
        await WpfTestHost.LayoutAsync(window);
        var chevron = Descendants<Button>(window).Single(button => button.Name == "ChevronButton"
            && button.DataContext is HealthGroupHeader { Kind: HealthIssueKind.DamagedFile });
        // 展开动画的预览也有 FileSurface，但不参与命中，动画结束后会被正式文件行替换。
        var results = Descendants<ListBox>(window).Single(box => box.Name == "HealthRowsList");
        var ready = new TaskCompletionSource<ListBoxItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLayoutUpdated(object? sender, EventArgs args)
        {
            var finding = results.Items.OfType<HealthFindingRow>().SingleOrDefault(row => row.Issue.Path == path);
            if (finding is not null && results.ItemContainerGenerator.ContainerFromItem(finding) is ListBoxItem item)
                ready.TrySetResult(item);
        }

        results.LayoutUpdated += OnLayoutUpdated;
        ListBoxItem container;
        try
        {
            chevron.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, chevron));
            await WpfTestHost.LayoutAsync(window);
            container = await ready.Task.WaitAsync(TimeSpan.FromSeconds(1));
        }
        finally { results.LayoutUpdated -= OnLayoutUpdated; }
        var surface = Descendants<Border>(container).Single(border => border.Name == "FileSurface"
            && border.DataContext is HealthFindingRow row && row.Issue.Path == path);
        Assert.IsTrue(Descendants<Grid>(surface).Any(grid => Equals(grid.ToolTip, path)));
        await WpfTestHost.MoveMouseAsync(surface);
        await WpfTestHost.RightClickAsync();
        await Task.Delay(200);
        var menu = surface.ContextMenu;
        Assert.IsTrue(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().ToArray();
        CollectionAssert.AreEqual(new[] { "打开文件夹", "复制路径", "禁用", "删除", "忽略" }, items.Select(item => item.Header.ToString()).ToArray());
        Assert.AreSame(model.OpenHealthFolderCommand, items[0].Command);
        Assert.AreSame(model.CopyHealthPathCommand, items[1].Command);
        Assert.IsTrue(items.All(item => item.IsEnabled), "缺少文件身份不能把应有菜单项置灰");
        Assert.IsTrue(items.All(item => ReferenceEquals(((HealthFindingRow)surface.DataContext).Issue, item.CommandParameter)));
        await WpfTestHost.MoveMouseAsync(items[1]);
        await WpfTestHost.LeftClickAsync();
        // 菜单项的命令在松开鼠标之后才另行排队执行
        await WpfTestHost.WaitForAsync(() => copied is not null, "点击「复制路径」后应执行复制");
        Assert.AreEqual(path, copied);
        Assert.IsFalse(menu.IsOpen);
        surface.Focus();
        Assert.IsTrue(surface.IsKeyboardFocused);
        menu.IsOpen = true;
        model.ConflictBackCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsFalse(menu.IsOpen);
        window.Close();
    });

    [TestMethod]
    public Task CleanHealthPageAndSourceResetRenderWithoutHealthyPlaceholderLeaking() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == "没有发现问题"));
        model.ConflictSources.Clear();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsFalse(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == "没有发现问题"));
        Assert.IsFalse(model.StartConflictWorkScanCommand.CanExecute(null));
        window.Close();
    });

    [TestMethod]
    [DataRow(".package")]
    [DataRow(".ts4script")]
    [DataRow(".zip")]
    [DataRow(".part")]
    [DataRow(".crdownload")]
    [DataRow(".tmp")]
    public Task HealthDeletionUsesSharedServiceAndUndoRestoresOnlyCurrentSession(string extension) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "待处理" + extension);
        File.WriteAllText(path, "temporary test data");
        fixture.Packages.Files = [new(path)];
        if (extension is ".package" or ".ts4script")
            fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        var bin = new HealthRecycleBin();
        var store = new FileManagementStore();
        var dialogs = new HealthDialogs();
        var actions = new FileActionService(bin, new PhysicalFileMetadataAccess(), store);
        var model = fixture.CreateModel(actions: actions, dialogs: dialogs, management: store);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        Assert.IsNotNull(issue.Stamp?.Identity);
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        CollectionAssert.AreEqual(new[] { path }, bin.Deleted.ToArray());
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.AreEqual(1, dialogs.Confirmations);
        Assert.AreEqual(1, store.Load().Deleted.Count);
        Assert.IsTrue(model.CanUndoHealthDelete);
        Assert.IsFalse(model.CanUndoLastDelete);
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.IsFalse(model.CanUndoHealthDelete);
        Assert.AreEqual(0, store.Load().Deleted.Count);

        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        fixture.Packages.Files = [];
        fixture.Packages.Issues = [];
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.IsFalse(model.CanUndoHealthDelete);
        await model.RestoreManagedFilesAsync(store.Load().Deleted.Select(record => record.Id).ToArray());
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(0, model.HealthRows.Count, "旧历史恢复不能回填新扫描");
    });

    [TestMethod]
    public Task FileRowActionReportsHealthRefreshFailureOnceAndCanRetry() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "download.part");
        File.WriteAllText(path, "temporary");
        fixture.Packages.Files = [new(path)];
        var bin = new HealthRecycleBin();
        var dialogs = new HealthDialogs { Confirm = false };
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess()), dialogs: dialogs);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        var errors = 0;
        var fail = true;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.HealthActionErrorText) && model.HealthActionErrorText.Length > 0) errors++;
            if (fail && dialogs.Confirmations == 1 && args.PropertyName == nameof(model.HealthRows))
            {
                fail = false;
                throw new InvalidOperationException("health refresh");
            }
        };

        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;

        Assert.AreEqual(1, errors);
        Assert.IsFalse(model.IsBusy);
        Assert.IsTrue(model.DeleteHealthFileCommand.CanExecute(issue));
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;

        Assert.AreEqual(1, errors);
        Assert.AreEqual(2, dialogs.Confirmations);
        Assert.IsFalse(model.IsBusy);
        Assert.IsEmpty(bin.Deleted);
        Assert.IsTrue(File.Exists(path));
    });

    [TestMethod]
    public Task HealthActionFailuresRemainExecutableAndProduceToastWithoutFileChanges() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "download.part");
        File.WriteAllText(path, "initial");
        fixture.Packages.Files = [new(path)];
        var bin = new HealthRecycleBin();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess()), dialogs: new HealthDialogs());
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        File.WriteAllText(path, "changed after scan, much longer");
        Assert.IsTrue(model.DeleteHealthFileCommand.CanExecute(issue));
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        StringAssert.Contains(model.HealthActionErrorText, "发生变化");
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(Descendants<Border>(window).Single(border => border.Name == "HealthActionToast").IsVisible);
        Assert.AreEqual(0, bin.Deleted.Count);
        Assert.IsTrue(File.Exists(path));
        model.ToggleHealthFileEnabledCommand.Execute(issue);
        await model.HealthFileActionTask;
        StringAssert.Contains(model.HealthActionErrorText, "只有 package 和 ts4script");
        model.ConflictSources.Clear();
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        StringAssert.Contains(model.HealthActionErrorText, "过期");
        Assert.AreEqual(0, bin.Deleted.Count);
        window.Close();
    });

    [TestMethod]
    public Task HealthFileIgnorePersistsAndSettingsRemovalRestoresBothViews() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "ignored.package");
        File.WriteAllText(path, "temporary package");
        fixture.Packages.Files = [new(path)];
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        var store = new FileManagementStore(Path.Combine(fixture.Root, "settings"));
        var model = fixture.CreateModel(management: store);
        await model.StartConflictScanCommand.ExecuteAsync();
        model.IgnoreHealthCommand.Execute(model.HealthReport!.Issues.Single());
        await model.ConflictRowsRefreshTask;
        Assert.AreEqual(path, store.Load().Ignored.Single().Path);
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.IsTrue(model.ConflictRows.All(row => row.File?.Path != path));
        var restarted = fixture.CreateModel(management: new FileManagementStore(Path.Combine(fixture.Root, "settings")));
        await restarted.StartConflictScanCommand.ExecuteAsync();
        Assert.AreEqual(0, restarted.HealthRows.Count);
        Assert.IsTrue(restarted.ConflictRows.All(row => row.File?.Path != path));
        restarted.ToggleShowIgnoredHealthCommand.Execute(null);
        Assert.AreEqual(1, restarted.HealthRows.OfType<HealthGroupHeader>().Count());
        restarted.RemoveIgnoredFiles([path]);
        await restarted.ConflictRowsRefreshTask;
        Assert.AreEqual(0, store.Load().Ignored.Count);
        Assert.AreEqual(1, restarted.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.IsFalse(restarted.HealthRows.OfType<HealthGroupHeader>().Single().IsIgnored);
        Assert.IsTrue(restarted.ConflictRows.Any(row => row.File?.Path == path));
    });

    [TestMethod]
    public Task HealthDisableAndEnableKeepOriginalFactsAndCopyActualPath() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "mod.package");
        File.WriteAllText(path, "temporary invalid package");
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        string? copied = null;
        var model = fixture.CreateModel(copy: text => copied = text, dialogs: new HealthDialogs());
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        model.ToggleHealthFileEnabledCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.IsFalse(File.Exists(path));
        Assert.IsTrue(File.Exists(path + ".off"));
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        Assert.IsTrue(model.HealthRows.OfType<HealthFindingRow>().Single().IsDisabled);
        model.CopyHealthPathCommand.Execute(issue);
        Assert.AreEqual(path + ".off", copied);
        Assert.IsFalse(model.CanUndoHealthDelete);
        model.ToggleHealthFileEnabledCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.IsTrue(File.Exists(path));
        Assert.IsFalse(model.HealthRows.OfType<HealthFindingRow>().Single().IsDisabled);
        Assert.AreSame(issue, model.HealthReport!.Issues.Single());
    });

    [TestMethod]
    public Task HealthArchiveDirectoryAndEnvironmentMenusRespectScope() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.Packages.Files = [new(Path.Combine(fixture.Root, "archive.zip")), new(Path.Combine(fixture.Root, "download.part"))];
        fixture.Packages.EmptyDirectory = Path.Combine(fixture.Root, "empty");
        fixture.Packages.Issues = [new("directory-enumeration-failed", PackageConflictScanIssueStage.Discovery,
            Path.Combine(fixture.Root, "unread-directory.package"), "test directory read failure")];
        fixture.Environment = new([fixture.Root], ThumbnailCacheSize: 42);
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        foreach (var key in model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Key).ToArray())
            model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.Key == key));
        await WpfTestHost.LayoutAsync(window);
        var page = Descendants<HealthPage>(window).Single();
        var opening = typeof(HealthPage).GetMethod("HealthContextMenu_Opening", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var list = Descendants<ListBox>(window).Single(box => box.Name == "HealthRowsList");
        foreach (var finding in model.HealthRows.OfType<HealthFindingRow>().ToArray())
        {
            list.ScrollIntoView(finding);
            await WpfTestHost.LayoutAsync(window);
            var surface = Descendants<Border>(window).Single(border =>
                (border.Name == "FileSurface" || border.Name == "EmptyDirectoryRow") && border.IsVisible && ReferenceEquals(border.DataContext, finding));
            var row = (HealthFindingRow)surface.DataContext;
            opening.Invoke(page, [surface, null]);
            var items = surface.ContextMenu.Items.OfType<MenuItem>().ToArray();
            var expected = row.Issue.TargetKind switch
            {
                HealthTargetKind.Directory when row.Issue.Kind == HealthIssueKind.EmptyDirectory => new[] { "打开文件夹", "复制路径", "删除" },
                HealthTargetKind.Directory => new[] { "打开文件夹", "复制路径" },
                HealthTargetKind.Environment => new[] { "打开文件夹", "复制路径", "忽略" },
                _ => new[] { "打开文件夹", "复制路径", "删除", "忽略" },
            };
            CollectionAssert.AreEqual(expected, items.Select(item => item.Header.ToString()).ToArray());
            Assert.IsTrue(items.All(item => item.IsEnabled));
        }
        window.Close();
    });

    [TestMethod]
    public void CacheProbeReadsOnlySelectedModsParentAndLeavesCacheUntouched()
    {
        using var fixture = new Fixture();
        var mods = Directory.CreateDirectory(Path.Combine(fixture.Root, "The Sims 4", "Mods")).FullName;
        var cache = Path.Combine(Path.GetDirectoryName(mods)!, "localthumbcache.package");
        File.WriteAllText(cache, "cache test");
        var original = File.ReadAllBytes(cache);
        var selected = MainWindowViewModel.ReadHealthEnvironment([new("mods", mods)], mods);
        Assert.AreEqual((long)original.Length, selected.ThumbnailCacheSize);
        var child = MainWindowViewModel.ReadHealthEnvironment([new("child", Path.Combine(mods, "child"))], mods);
        Assert.IsNull(child.ThumbnailCacheSize);
        Assert.IsFalse(child.ThumbnailCacheUnavailable);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(cache));
        File.Delete(cache);
        Directory.CreateDirectory(cache);
        Assert.IsTrue(MainWindowViewModel.ReadHealthEnvironment([new("mods", mods)], mods).ThumbnailCacheUnavailable);
    }

    [TestMethod]
    public Task BasicAndHealthDeletionSynchronizeBothSessionsAndKeepUndoOwner() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "broken.package");
        File.WriteAllText(path, "temporary package");
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        var bin = new HealthRecycleBin();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess()), dialogs: new HealthDialogs());
        await model.StartConflictScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.IsTrue(model.ConflictRows.All(row => row.File?.Path != path));
        Assert.IsTrue(model.CanUndoHealthDelete);
        Assert.IsFalse(model.CanUndoConflictDelete);
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.IsTrue(model.ConflictRows.Any(row => row.File?.Path == path));
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
        await model.DeleteConflictFileAsync(model.ConflictRows.First(row => row.File?.Path == path));
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.IsTrue(model.CanUndoConflictDelete);
        Assert.IsFalse(model.CanUndoHealthDelete);
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
    });

    [TestMethod]
    public Task HealthDisabledDeletionUndoKeepsOffNameAndCollisionKeepsHistory() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "disabled.package");
        File.WriteAllText(path, "temporary package");
        fixture.Packages.Issues = [new(PackageReadIssueCode.MagicMismatch, PackageConflictScanIssueStage.IndexRead, path, "raw")];
        var store = new FileManagementStore();
        var bin = new HealthRecycleBin();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess(), store, fixture.Disabled),
            dialogs: new HealthDialogs(), management: store);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        model.ToggleHealthFileEnabledCommand.Execute(issue);
        await model.HealthFileActionTask;
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.AreEqual(path + ".off", bin.Deleted.Single());
        Assert.AreEqual(0, model.HealthRows.Count);
        File.WriteAllText(path + ".off", "occupied");
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.AreEqual("occupied", File.ReadAllText(path + ".off"));
        Assert.AreEqual(1, store.Load().Deleted.Count);
        Assert.IsTrue(model.CanUndoHealthDelete);
        Assert.IsTrue(model.HealthActionErrorText.Length > 0);
        File.Delete(path + ".off");
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.IsTrue(File.Exists(path + ".off"));
        Assert.IsFalse(File.Exists(path));
        model.ToggleHealthGroup(model.HealthRows.OfType<HealthGroupHeader>().Single());
        Assert.IsTrue(model.HealthRows.OfType<HealthFindingRow>().Single().IsDisabled);
        Assert.AreEqual(0, store.Load().Deleted.Count);
    });

    [TestMethod]
    public Task EmptyDirectoryDeleteCancelUndoAndHistoryRestoreStayInMatchingHealthSession() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "空文件夹");
        Directory.CreateDirectory(Path.Combine(path, "里面", "仍为空"));
        fixture.Packages.EmptyDirectory = path;
        fixture.Packages.EmptyDirectoryIdentity = PhysicalFileIdentity.ReadDirectory(path);
        var bin = new HealthRecycleBin();
        var store = new FileManagementStore();
        var dialogs = new HealthDialogs { Confirm = false };
        var actions = new FileActionService(bin, new PhysicalFileMetadataAccess(), store);
        var model = fixture.CreateModel(actions: actions, dialogs: dialogs, management: store);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.IsTrue(Directory.Exists(path));
        Assert.AreEqual(0, bin.Deleted.Count);
        dialogs.Confirm = true;
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        Assert.IsFalse(Directory.Exists(path));
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.IsTrue(model.CanUndoHealthDelete);
        await model.RefreshFileManagementAsync();
        Assert.AreEqual("—", model.RecentDeletedFiles.Files.Single().SizeText);
        await model.UndoLastDeleteCommand.ExecuteAsync();
        Assert.IsTrue(Directory.Exists(Path.Combine(path, "里面", "仍为空")));
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.IsFalse(model.CanUndoHealthDelete);
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        var id = store.Load().Deleted.Single().Id;
        await model.RestoreManagedFilesAsync([id]);
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        id = store.Load().Deleted.Single().Id;
        fixture.Packages.EmptyDirectory = null;
        await model.StartHealthScanCommand.ExecuteAsync();
        await model.RestoreManagedFilesAsync([id]);
        Assert.IsTrue(Directory.Exists(path));
        Assert.AreEqual(0, model.HealthRows.Count, "旧目录历史不能回填新健康会话");
    });

    [TestMethod]
    [DataRow("identity", "身份")]
    [DataRow("contents", "多了文件")]
    [DataRow("replacement", "不是扫描时")]
    public Task EmptyDirectoryActionFailuresShowToastWhileDeleteRemainsExecutable(string problem, string expected) => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "empty");
        Directory.CreateDirectory(path);
        fixture.Packages.EmptyDirectory = path;
        fixture.Packages.EmptyDirectoryIdentity = problem == "identity" ? null : PhysicalFileIdentity.ReadDirectory(path);
        var bin = new HealthRecycleBin();
        var model = fixture.CreateModel(actions: new FileActionService(bin, new PhysicalFileMetadataAccess()), dialogs: new HealthDialogs());
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var window = OpenWindow(model);
        await model.StartHealthScanCommand.ExecuteAsync();
        var issue = model.HealthReport!.Issues.Single();
        if (problem == "contents") File.WriteAllText(Path.Combine(path, "new-file.txt"), "keep");
        if (problem == "replacement") { Directory.Move(path, path + ".original"); Directory.CreateDirectory(path); }
        Assert.IsTrue(model.DeleteHealthFileCommand.CanExecute(issue));
        model.DeleteHealthFileCommand.Execute(issue);
        await model.HealthFileActionTask;
        StringAssert.Contains(model.HealthActionErrorText, expected);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(Descendants<Border>(window).Single(border => border.Name == "HealthActionToast").IsVisible);
        Assert.IsTrue(Directory.Exists(path));
        Assert.AreEqual(0, bin.Deleted.Count);
        window.Close();
    });

    private sealed class HealthDialogs : IFileActionDialogService
    {
        public int Confirmations { get; private set; }
        public bool Confirm { get; set; } = true;
        public bool ConfirmDeletion(FileDeletionPreflight preflight) { Confirmations++; return Confirm; }
        public bool ConfirmFiles(string title, string message) => true;
        public void ShowProblems(string title, IReadOnlyList<FileActionFailure> failures) => Assert.Fail(title + ": " + string.Join("; ", failures.Select(failure => failure.Message)));
    }

    private sealed class HealthRecycleBin : IRecycleBinAdapter
    {
        public List<string> Deleted { get; } = [];
        public bool CanRecycle(string path) => true;
        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
        {
            var items = paths.Select(path =>
            {
                var recycled = path + ".test-recycled";
                File.Move(path, recycled);
                Deleted.Add(path);
                return new RecycleBinItem(path, [0, 0], recycled);
            }).ToArray();
            return Task.FromResult(new RecycleBinDeleteResult(items, []));
        }
        public Task<RecycleBinPresence> QueryAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecycleBinPresence(items.Where(item => File.Exists(item.RecycledPath) || Directory.Exists(item.RecycledPath)).ToArray(),
                items.Where(item => !File.Exists(item.RecycledPath) && !Directory.Exists(item.RecycledPath)).ToArray(), []));
        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(IReadOnlyList<FileDeletionCandidate> candidates,
            Action<FileDeletionCandidate> verifyBeforeRecycle, CancellationToken cancellationToken = default)
        {
            var items = new List<RecycleBinItem>();
            foreach (var candidate in candidates)
            {
                verifyBeforeRecycle(candidate);
                var recycled = candidate.Path + ".test-recycled";
                Directory.Move(candidate.Path, recycled);
                Deleted.Add(candidate.Path);
                items.Add(new(candidate.Path, [4, 0, (byte)Deleted.Count, 0, 0, 0], recycled,
                    candidate.TargetKind, candidate.ExpectedIdentity));
            }
            return Task.FromResult(new RecycleBinDeleteResult(items, []));
        }
        public Task<FileActionBatchResult> RestoreAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default)
        {
            if (items.Any(item => File.Exists(item.OriginalPath) || Directory.Exists(item.OriginalPath)))
                return Task.FromResult(new FileActionBatchResult([], [new(items[0].OriginalPath, "原位置已有同名文件或文件夹，未覆盖")], true));
            foreach (var item in items)
                if (item.TargetKind == FileActionTargetKind.EmptyDirectory) Directory.Move(item.RecycledPath!, item.OriginalPath);
                else File.Move(item.RecycledPath!, item.OriginalPath);
            return Task.FromResult(new FileActionBatchResult(items.Select(item => item.OriginalPath).ToArray(), [], false));
        }
    }

    private sealed class GameIndexFixture : IDisposable
    {
        public Scenario Files { get; } = new();
        public string Game { get; }
        public string Mods { get; }
        public string Package { get; }
        public GameResourceIndex Index { get; }
        public int DefaultFolderSearches { get; private set; }

        public GameIndexFixture(bool saveGameRoot = true, bool useGameBaseInfo = true)
        {
            Game = Files.Folder("Game");
            Mods = Files.Folder("Mods");
            var tray = Files.Folder("Tray");
            Package = Path.Combine(Files.Folder("Game", "Data"), "base.package");
            File.WriteAllBytes(Package, new DbpfFixtureBuilder().AddResource(type: 0x0354796A, instanceLo: 42).Build());
            File.WriteAllBytes(Path.Combine(tray, "0x0!0x12.householdbinary"), [1, 0, 0, 0, 6, 0, 0, 0, 10, 4, 50, 2, 80, 42]);
            Files.Store.Save(new(Mods, [], tray) { GameRoot = saveGameRoot ? Game : null, UseGameBaseInfo = useGameBaseInfo });
            Index = new(Files.Store.DataDirectory);
        }

        public MainWindowViewModel OpenHealth(GameIndexReader reader, string? defaultFolder = null)
        {
            var support = new SettingsSupportService(Files.Root, Files.Folder("Documents"), findDefaultGameFolder: () =>
            {
                DefaultFolderSearches++;
                return defaultFolder;
            });
            var model = Files.Model(support: support, gameIndexReader: reader);
            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("health");
            return model;
        }

        public void Dispose() => Files.Dispose();
    }

    private sealed class GameIndexReader(Func<string, CancellationToken, Task<PackageReadResult>>? read = null) : IPackageIndexReader
    {
        public List<string> Paths { get; } = [];

        public Task<PackageReadResult> ReadIndexAsync(string packagePath, CancellationToken cancellationToken = default)
        {
            Paths.Add(packagePath);
            return read?.Invoke(packagePath, cancellationToken)
                ?? LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(packagePath, cancellationToken);
        }
    }

    [TestMethod]
    public Task HealthProgressRejectsLateAndReversedCounts() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        var gate = fixture.Packages.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = model.StartHealthScanCommand.ExecuteAsync();
        await fixture.Packages.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var old = fixture.Packages.Progress!;
        try
        {
            old.Report(new(PackageConflictScanPhase.Discovering, ""));
            await Task.Yield();
            Assert.IsTrue(model.ConflictWorkIndeterminate);
            old.Report(new(PackageConflictScanPhase.ReadingIndexes, "", 4, 10));
            old.Report(new(PackageConflictScanPhase.ReadingIndexes, "", 2, 10));
            await Task.Yield();
            Assert.AreEqual("（4/10）…", model.ConflictWorkProgressText);
            Assert.AreEqual(4, model.ConflictWorkCompleted);
            Assert.AreEqual(10, model.ConflictWorkMaximum);
            Assert.IsFalse(model.ConflictWorkIndeterminate);
            Assert.AreEqual("正在读取资源索引…", model.ConflictWorkPhase);
            model.CancelHealthScanCommand.Execute(null);
        }
        finally { gate.TrySetResult(); await scan; }
        Assert.AreEqual("", model.ConflictWorkPhase);
        Assert.AreEqual("", model.ConflictWorkProgressText);

        var counts = new List<string>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.ConflictWorkProgressText)) counts.Add(model.ConflictWorkProgressText);
        };
        fixture.Scripts.OnScan = progress =>
        {
            old.Report(new(PackageConflictScanPhase.ReadingIndexes, "", 9, 10));
            progress!.Report(new(ScriptModuleScanPhase.ReadingArchives, "", 1, 3));
        };
        await model.StartHealthScanCommand.ExecuteAsync();
        CollectionAssert.DoesNotContain(counts, "（9/10）…");
        CollectionAssert.Contains(counts, "（1/3）…");
        Assert.AreEqual("", model.ConflictWorkProgressText);
        Assert.AreEqual(0, model.ConflictWorkCompleted);
        Assert.AreEqual("", model.ConflictWorkPhase);
    });

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-Health-" + Guid.NewGuid().ToString("N"));
        public PackageScanner Packages { get; } = new();
        public ScriptScanner Scripts { get; } = new();
        public CountingComparer Comparer { get; } = new();
        public CountingDuplicates Duplicates { get; } = new();
        public ModDisableService Disabled { get; }
        public Fixture() { Directory.CreateDirectory(Root); Disabled = new(Path.Combine(Root, "disabled")); }
        public HealthEnvironmentSnapshot Environment { get; set; } = new([]);
        public MainWindowViewModel CreateModel(Action<string>? copy = null, IFileActionService? actions = null,
            IFileActionDialogService? dialogs = null, FileManagementStore? management = null,
            SettingsSupportService? support = null) => new(Duplicates, new FolderPicker(),
            new SettingsStore(new(Root, [])), packageConflictScanner: Packages, scriptModuleScanner: Scripts,
            resourceContentComparer: Comparer, conflictDetailsCopy: copy, fileActionService: actions,
            fileActionDialogs: dialogs, fileManagementStore: management, modDisableService: Disabled, settingsSupport: support, readHealthEnvironment: (_, _) => Environment);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class PackageScanner : IPackageConflictScanner
    {
        public int Calls { get; private set; }
        public IProgress<PackageConflictScanProgress>? Progress { get; private set; }
        public PackageConflictScanRequest? Request { get; private set; }
        public IReadOnlyList<string> OnlineOnlyPaths { get; set; } = [];
        public IReadOnlyList<HealthFile> Files { get; set; } = [];
        public IReadOnlyList<PackageConflictScanIssue> Issues { get; set; } = [];
        public string? EmptyDirectory { get; set; }
        public FileIdentity? EmptyDirectoryIdentity { get; set; }
        public bool Fail { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Gate { get; set; }
        public async Task<PackageConflictScanReport> ScanAsync(PackageConflictScanRequest request,
            IProgress<PackageConflictScanProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Request = request;
            Progress = progress;
            Started.TrySetResult();
            if (Gate is not null) await Gate.Task;
            if (Fail) throw new IOException("test read failure");
            return new(DateTime.UnixEpoch, DateTime.UnixEpoch,
                request.Sources.Select(source => new ScanSourceSnapshot(source.Id, source.Path, source.Order, source.Label ?? source.Path, false, false)).ToArray(),
                0, 0, [], [], Issues)
            {
                HealthDiscovery = request.CollectHealthData
                    ? new(Files, EmptyDirectory is { } empty ? [new(empty, [], EmptyDirectoryIdentity)] : [], []) { OnlineOnlyPaths = OnlineOnlyPaths } : null,
            };
        }
    }

    private sealed class ScriptScanner : IScriptModuleScanner
    {
        public Action<IProgress<ScriptModuleScanProgress>?>? OnScan { get; set; }
        public int Calls { get; private set; }
        public ScriptModuleScanRequest? Request { get; private set; }
        public Task<ScriptModuleScanReport> ScanAsync(ScriptModuleScanRequest request,
            IProgress<ScriptModuleScanProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Request = request;
            OnScan?.Invoke(progress);
            return Task.FromResult(new ScriptModuleScanReport(DateTime.UnixEpoch, DateTime.UnixEpoch, [], new(), 0, 0, [], 0, [], [], 0));
        }
    }

    private sealed class CountingComparer : IResourceContentComparer
    {
        public int Calls { get; private set; }
        public Task<ResourceContentComparisonReport> CompareAsync(ResourceContentComparisonRequest request,
            IProgress<ResourceContentComparisonProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ResourceContentComparisonReport(DateTime.UnixEpoch, DateTime.UnixEpoch, new(), [], [], 0));
        }
    }

    private sealed class CountingDuplicates : IDuplicateRunService
    {
        public int Calls { get; private set; }
        public Task<DuplicateReport> RunAsync(DuplicateRunInput input, IProgress<DuplicateScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new DuplicateReport(DateTime.UnixEpoch, DateTime.UnixEpoch, [], 0, 0, [], []));
        }
    }

    private sealed class SettingsStore(DuplicateSettings value) : IDuplicateSettingsStore
    {
        public DuplicateSettings? Load() => value;
        public void Save(DuplicateSettings settings) => value = settings;
    }

    private sealed class FolderPicker : IFolderPickerService
    {
        public string? PickFolder(string title, string? initialDirectory = null) => null;
    }
}
