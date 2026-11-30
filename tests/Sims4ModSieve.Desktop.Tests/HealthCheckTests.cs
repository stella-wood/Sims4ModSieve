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
            CollectionAssert.AreEqual(new[] { "读取状态", "文件结构", "未完成项" }, model.HealthRows.OfType<HealthGroupHeader>().Select(header => header.Title).ToArray());
            Assert.IsFalse(Descendants<ListBox>(window).Single(box => box.Name == "ConflictRowsList").IsVisible);
        }

        WpfTestHost.PlaceOnScreen(window);
        await WpfTestHost.LayoutAsync(window);
        var surface = Descendants<Border>(window).First(border => border.Name == "HealthFileSurface"
            && border.DataContext is HealthIssue issue && issue.Path == path);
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
        Assert.IsTrue(items.All(item => ReferenceEquals(surface.DataContext, item.CommandParameter)));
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
