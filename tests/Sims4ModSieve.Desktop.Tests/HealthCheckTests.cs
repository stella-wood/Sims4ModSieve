using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using static Sims4ModSieve.Desktop.Tests.ConflictPageRenderTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class HealthCheckTests
{
    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [TestMethod]
    public Task HealthScanSkipsContentComparisonAndWholeFileHashAndKeepsBasicResults() => WpfTestHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var model = fixture.CreateModel();
        model.OpenConflictCommand.Execute(null);
        model.OpenConflictSectionCommand.Execute("health");
        Assert.IsTrue(model.IsConflictHealth);
        Assert.IsFalse(model.IsConflictUnavailable);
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

        Assert.AreEqual(2, model.HealthRows.Count);
        Assert.IsTrue(model.HealthRows.All(row => row is HealthGroupHeader { IsExpanded: false, Count: 1 }));
        async Task Toggle(HealthIssueKind kind)
        {
            var button = Descendants<Button>(window).Single(candidate => candidate.Name == "HealthGroupChevron"
                && candidate.DataContext is HealthGroupHeader header && header.Kind == kind);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            await WpfTestHost.LayoutAsync(window);
        }
        string[] VisiblePaths() => Descendants<Border>(window).Where(border => border is { Name: "HealthFileSurface", IsVisible: true })
            .Select(border => ((HealthFindingRow)border.DataContext).Issue.Path).ToArray();

        await Toggle(HealthIssueKind.DamagedFile);
        CollectionAssert.AreEqual(new[] { package }, VisiblePaths());
        await Toggle(HealthIssueKind.UnextractedArchive);
        CollectionAssert.AreEquivalent(new[] { package, archive }, VisiblePaths());
        await Toggle(HealthIssueKind.DamagedFile);
        CollectionAssert.AreEqual(new[] { archive }, VisiblePaths());

        model.GoHomeCommand.Execute(null);
        model.OpenConflictCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        CollectionAssert.AreEqual(new[] { archive }, VisiblePaths());
        await model.StartHealthScanCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(model.HealthRows.All(row => row is HealthGroupHeader { IsExpanded: false }));
        Assert.AreEqual(0, VisiblePaths().Length);
        window.Close();
    });

    [TestMethod]
    public Task HealthSeverityTabsFilterNamedCardsWithoutRenumberingOrCollapsingThem() => WpfTestHost.RunAsync(async () =>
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
            var button = Descendants<Button>(window).First(candidate => candidate.Name == name);
            Assert.IsTrue(button.IsVisible && button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            await WpfTestHost.LayoutAsync(window);
        }
        CollectionAssert.AreEqual(
            new[] { "文件损坏", "脚本层级过深", "package 层级过深", "未解压压缩包", "空文件夹", "文件读取未完成" },
            Headers().Select(header => header.Title).ToArray());
        CollectionAssert.AreEqual(
            new[] { "异常", "异常", "有隐患", "有隐患", "不影响", "未分析" }, Headers().Select(header => header.SeverityLabel).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, Headers().Select(header => header.GroupIndex).ToArray());
        await Click("HealthGroupChevron");

        foreach (var (tab, indices) in new[] { ("HealthRiskSeverityFilter", new[] { 3, 4 }), ("HealthNoEffectSeverityFilter", new[] { 5 }),
            ("HealthIncompleteSeverityFilter", new[] { 6 }), ("HealthAbnormalSeverityFilter", new[] { 1, 2 }) })
        {
            await Click(tab);
            CollectionAssert.AreEqual(indices, Headers().Select(header => header.GroupIndex).ToArray());
        }
        Assert.IsTrue(Headers()[0].IsExpanded);
        await Click("HealthAllSeverityFilter");
        Assert.AreEqual(6, Headers().Length);
        Assert.IsTrue(Headers()[0].IsExpanded);
        Assert.IsTrue(model.IsAllHealthSeveritiesSelected);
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

        var unread = model.HealthRows.OfType<HealthGroupHeader>().Where(header => header.IsFileReadProblem).ToArray();
        Assert.AreEqual(2, unread.Length);
        Assert.IsTrue(unread.All(header => header.Severity == HealthIssueSeverity.Incomplete));
        Assert.AreEqual(2, unread[0].Reasons!.Count);
        CollectionAssert.AreEqual(new[] { first, second }, model.HealthRows.OfType<HealthFindingRow>()
            .Select(row => row.Issue.Path).ToArray());
        Assert.IsFalse(Descendants<Button>(window).Any(button => button.IsVisible && button.Name == "HealthGroupChevron"
            && button.DataContext is HealthGroupHeader { IsFileReadProblem: true }));
        Assert.AreEqual(2, Descendants<Border>(window).Count(border => border.IsVisible && border.Name == "HealthFileSurface"));
        foreach (var reason in unread.SelectMany(header => header.Reasons!))
            Assert.IsTrue(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == reason));

        var range = Descendants<Button>(window).Single(button => button.IsVisible && button.Name == "HealthGroupChevron"
            && button.DataContext is HealthGroupHeader { Kind: HealthIssueKind.ScanScope });
        range.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, range));
        await WpfTestHost.LayoutAsync(window);
        CollectionAssert.AreEqual(new[] { first, second, missing }, model.HealthRows.OfType<HealthFindingRow>()
            .Select(row => row.Issue.Path).ToArray());
        window.Close();
    });

    [TestMethod]
    public Task UnavailableSourceWarningsStayInScopeAndOtherScanProblemsStayInResults() => WpfTestHost.RunAsync(async () =>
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
        var visible = model.HealthRows.OfType<HealthGroupHeader>().Single();
        Assert.AreEqual(HealthIssueKind.ScanScope, visible.Kind);
        Assert.IsNotNull(model.ToggleHealthGroup(visible));
        CollectionAssert.AreEqual(new[] { child }, model.HealthRows.OfType<HealthFindingRow>().Select(row => row.Issue.Path).ToArray());

        model.ConflictSources.Remove(source);
        Assert.AreSame(report, model.HealthReport);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.IsTrue(model.HealthRows.OfType<HealthGroupHeader>().Single(header => header.GroupIndex == visible.GroupIndex).IsExpanded);

        model.ConflictSources.Add(source);
        Assert.AreEqual(1, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Directory.CreateDirectory(missing);
        model.OpenConflictCommand.Execute(null);
        Assert.IsTrue(source.IsAvailable);
        Assert.AreEqual(2, model.HealthRows.OfType<HealthGroupHeader>().Count());
        Assert.AreSame(report, model.HealthReport);

        Directory.Delete(missing);
        fixture.Packages.Issues = [sourceIssue];
        await model.StartHealthScanCommand.ExecuteAsync();
        Assert.AreEqual(0, model.HealthRows.Count);
        Assert.IsFalse(model.HealthReport!.HasNoProblems);
        Assert.AreEqual("有来源未能检查，详见左侧检查范围", model.HealthPlaceholderText);
        model.SelectHealthSeverity(HealthIssueSeverity.Incomplete);
        Assert.AreEqual("有来源未能检查，详见左侧检查范围", model.HealthPlaceholderText);
    });

    [TestMethod]
    public Task HealthPageRendersThreeGroupsAndContextMenuOnlyCopiesOrOpensTarget() => WpfTestHost.RunAsync(async () =>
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
            CollectionAssert.AreEqual(new[] { "文件损坏", "未解压压缩包", "空文件夹" }, model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Title).ToArray());
            Assert.IsFalse(Descendants<ListBox>(window).Single(box => box.Name == "ConflictRowsList").IsVisible);
        }

        WpfTestHost.PlaceOnScreen(window);
        await WpfTestHost.LayoutAsync(window);
        var chevron = Descendants<Button>(window).Single(button => button.Name == "HealthGroupChevron"
            && button.DataContext is HealthGroupHeader { Kind: HealthIssueKind.DamagedFile });
        chevron.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, chevron));
        await WpfTestHost.LayoutAsync(window);
        var surface = Descendants<Border>(window).First(border => border.Name == "HealthFileSurface"
            && border.DataContext is HealthFindingRow row && row.Issue.Path == path);
        Assert.AreEqual(path, surface.ToolTip);
        await WpfTestHost.MoveMouseAsync(surface);
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(200);
        var menu = surface.ContextMenu;
        Assert.IsTrue(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().ToArray();
        CollectionAssert.AreEqual(new[] { "复制完整路径", "打开所在文件夹" }, items.Select(item => item.Header.ToString()).ToArray());
        Assert.AreSame(model.CopyHealthPathCommand, items[0].Command);
        Assert.AreSame(model.OpenHealthFolderCommand, items[1].Command);
        Assert.IsTrue(items.All(item => ReferenceEquals(((HealthFindingRow)surface.DataContext).Issue, item.CommandParameter)));
        await WpfTestHost.MoveMouseAsync(items[0]);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(150);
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

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-Health-" + Guid.NewGuid().ToString("N"));
        public PackageScanner Packages { get; } = new();
        public ScriptScanner Scripts { get; } = new();
        public CountingComparer Comparer { get; } = new();
        public CountingDuplicates Duplicates { get; } = new();
        public Fixture() => Directory.CreateDirectory(Root);
        public MainWindowViewModel CreateModel(Action<string>? copy = null) => new(Duplicates, new FolderPicker(),
            new SettingsStore(new(Root, [])), packageConflictScanner: Packages, scriptModuleScanner: Scripts,
            resourceContentComparer: Comparer, conflictDetailsCopy: copy);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class PackageScanner : IPackageConflictScanner
    {
        public int Calls { get; private set; }
        public PackageConflictScanRequest? Request { get; private set; }
        public IReadOnlyList<HealthFile> Files { get; set; } = [];
        public IReadOnlyList<PackageConflictScanIssue> Issues { get; set; } = [];
        public string? EmptyDirectory { get; set; }
        public bool Fail { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Gate { get; set; }
        public async Task<PackageConflictScanReport> ScanAsync(PackageConflictScanRequest request,
            IProgress<PackageConflictScanProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Request = request;
            Started.TrySetResult();
            if (Gate is not null) await Gate.Task;
            if (Fail) throw new IOException("test read failure");
            return new(DateTime.UnixEpoch, DateTime.UnixEpoch,
                request.Sources.Select(source => new ScanSourceSnapshot(source.Id, source.Path, source.Order, source.Label ?? source.Path, false, false)).ToArray(),
                0, 0, [], [], Issues)
            {
                HealthDiscovery = request.CollectHealthData
                    ? new(Files, EmptyDirectory is { } empty ? [new(empty, [])] : [], []) : null,
            };
        }
    }

    private sealed class ScriptScanner : IScriptModuleScanner
    {
        public int Calls { get; private set; }
        public ScriptModuleScanRequest? Request { get; private set; }
        public Task<ScriptModuleScanReport> ScanAsync(ScriptModuleScanRequest request,
            IProgress<ScriptModuleScanProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Request = request;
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
