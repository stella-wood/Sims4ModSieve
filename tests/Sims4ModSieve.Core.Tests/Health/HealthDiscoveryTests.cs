using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Tests.Conflicts;

namespace Sims4ModSieve.Core.Tests.Health;

[TestClass]
public sealed class HealthDiscoveryTests
{
    [TestMethod]
    public async Task OnlineOnlyUsesDiscoveryAttributesBeforeSkippingLinks()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("external");
        var package = temp.WriteFile("external/a.package", "test");
        var script = temp.WriteFile("external/b.TS4SCRIPT", "test");
        var offline = temp.WriteFile("external/c.ts4script", "test");
        var other = temp.WriteFile("external/d.zip", "test");
        var folder = temp.CreateDirectory("external", "folder.package");
        var fileSystem = new ObservedFileSystem();
        fileSystem.Attributes[package] = (FileAttributes)0x400000;
        fileSystem.Attributes[script] = (FileAttributes)0x40000 | FileAttributes.ReparsePoint;
        fileSystem.Attributes[offline] = FileAttributes.Offline;
        fileSystem.Attributes[other] = (FileAttributes)0x40000;
        fileSystem.Attributes[folder] = FileAttributes.Directory | (FileAttributes)0x40000;
        var reader = new FakePackageIndexReader().WithIndex("a.package", new ResourceKey(1, 2, 3));
        var report = await new PackageConflictScanner(fileSystem, reader).ScanAsync(
            new([new("external", source)]) { CollectHealthData = true });
        fileSystem.Attributes.Clear();
        var health = Analyze(report, temp.CreateDirectory("Mods"));
        var online = health.Issues.Where(issue => issue.Kind == HealthIssueKind.OnlineOnlyFile).ToArray();
        CollectionAssert.AreEquivalent(new[] { package, script }, online.Select(issue => issue.Path).ToArray());
        Assert.IsTrue(online.All(issue => issue.Severity == HealthIssueSeverity.Risk
            && issue.Group == HealthIssueGroup.Environment && issue.TargetKind == HealthTargetKind.Environment));
        Assert.IsTrue(report.HealthDiscovery!.SkippedPaths.Contains(script));
        Assert.AreEqual(1, fileSystem.AttributeReads[package]);
        Assert.AreEqual(1, fileSystem.AttributeReads[script]);
        Assert.AreEqual(0, fileSystem.ContentReads);
    }

    [TestMethod]
    public async Task HealthDataCollectionKeepsCandidatesInventoriesFailuresAndTray()
    {
        var report = await ScanHealthDataAsync(skipCandidates: false);
        Assert.AreEqual(1, report.Candidates.Count);
    }

    [TestMethod]
    public async Task StandaloneHealthSkipsCandidatesButKeepsInventoriesFailuresAndTray()
    {
        var report = await ScanHealthDataAsync(skipCandidates: true);
        Assert.IsEmpty(report.Candidates);
    }

    private static async Task<PackageConflictScanReport> ScanHealthDataAsync(bool skipCandidates)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var first = temp.WriteFile("Mods/first.package", "first");
        var second = temp.WriteFile("Mods/second.package", "second");
        var broken = temp.WriteFile("Mods/broken.package", "broken");
        var key = new ResourceKey(0x034AEECB, 0, 0x229C);
        var reader = new FakePackageIndexReader().WithIndex("first.package", key, key with { Instance = 2 })
            .WithIndex("second.package", key).WithFailure("broken.package");
        var request = new PackageConflictScanRequest([new("mods", mods)])
        {
            CollectHealthData = true,
            TrayMods = (mods, new HashSet<ulong> { key.Instance }),
        };
        if (skipCandidates) request = request with { SkipConflictCandidates = true };
        var report = await new PackageConflictScanner(new ObservedFileSystem(), reader).ScanAsync(request);

        CollectionAssert.AreEquivalent(new[] { first, second, broken },
            report.HealthDiscovery!.Files.Select(file => file.Path).ToArray());
        Assert.AreEqual(broken, report.Issues.Single().Path);
        Assert.AreEqual(broken, report.IncompletePackagePaths.Single());
        Assert.AreEqual(2, report.ResourceInventories.Count);
        foreach (var item in report.ResourceInventories)
        {
            Assert.AreEqual(new FileStamp(1, DateTime.UnixEpoch), item.ScannedStamp);
            Assert.AreEqual(item.Path == first ? 2 : 1, item.ResourceCount);
            Assert.AreEqual(item.ResourceCount, item.ResourceTypeCounts![key.Type]);
        }
        Assert.IsFalse(report.TrayMods!.IsComplete);
        CollectionAssert.AreEquivalent(new[] { first, second },
            report.TrayMods.Resources[key.Instance].Select(resource => resource.PackagePath).ToArray());
        return report;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TrayReadsEntireModsOnceWithoutExtendingTheHealthFindings(bool fullModsSelected)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var selected = temp.CreateDirectory("Mods", "selected");
        var first = temp.WriteFile("Mods/selected/first.package", "index fixture");
        var extra = temp.WriteFile("Mods/other/extra.package", "index fixture");
        var disabled = temp.WriteFile("Mods/other/disabled.package.off", "index fixture");
        var outside = temp.WriteFile("download/outside.package", "index fixture");
        var key = new ResourceKey(0x034AEECB, 0, 0x229C);
        var reader = new FakePackageIndexReader().WithIndex("first.package", key)
            .WithIndex("extra.package", key with { Group = 2 }).WithIndex("outside.package", key);
        var fileSystem = new ObservedFileSystem();

        var report = await new PackageConflictScanner(fileSystem, reader).ScanAsync(
            new([new("selection", fullModsSelected ? mods : selected), new("downloads", Path.GetDirectoryName(outside)!)])
            {
                CollectHealthData = true,
                TrayMods = (mods, new HashSet<ulong> { key.Instance }),
            });

        Assert.IsTrue(report.TrayMods!.IsComplete);
        CollectionAssert.AreEquivalent(new[] { first, extra },
            report.TrayMods.Resources[key.Instance].Select(resource => resource.PackagePath).ToArray());
        Assert.AreEqual(1, reader.ReadCounts[first]);
        Assert.AreEqual(1, reader.ReadCounts[extra]);
        Assert.IsFalse(reader.ReadCounts.ContainsKey(disabled));
        Assert.AreEqual(fullModsSelected, report.ResourceInventories.Any(item => item.Path == extra));
        if (fullModsSelected) Assert.IsTrue(fileSystem.Visits.Values.All(count => count == 1));
    }

    [TestMethod]
    public async Task AFailedPackageInTheSupplementalModsScopeLeavesTheTrayIndexIncomplete()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        temp.WriteFile("Mods/unreadable.package", "damaged");
        var reader = new FakePackageIndexReader().WithFailure("unreadable.package");
        var report = await new PackageConflictScanner(new ObservedFileSystem(), reader).ScanAsync(new([])
        {
            CollectHealthData = true,
            TrayMods = (mods, new HashSet<ulong> { 1 }),
        });
        Assert.IsFalse(report.TrayMods!.IsComplete);
        Assert.IsEmpty(report.Issues);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TrayModsIsIncompleteWhenProgramDirectoriesAreSkipped(bool selectMods)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var app = temp.CreateDirectory("Mods", "Sims4ModSieve");
        var skipped = temp.CreateDirectory("Mods", "Sims4ModSieve", "Assets");
        var first = temp.WriteFile("Mods/visible.package", "index fixture");
        var hidden = temp.WriteFile("Mods/Sims4ModSieve/Assets/skipped.package", "index fixture");
        var key = new ResourceKey(0x034AEECB, 0, 1);
        var reader = new FakePackageIndexReader().WithIndex("visible.package", key).WithIndex("skipped.package", key);
        var report = await new PackageConflictScanner(new ObservedFileSystem(), reader, app)
            .ScanAsync(new(selectMods ? [new("mods", mods)] : [])
            {
                CollectHealthData = true,
                TrayMods = (mods, new HashSet<ulong> { key.Instance }),
            });

        Assert.IsFalse(report.TrayMods!.IsComplete);
        Assert.AreEqual(first, report.TrayMods.Resources[key.Instance].Single().PackagePath);
        Assert.IsFalse(reader.ReadCounts.ContainsKey(hidden));
        Assert.AreEqual(selectMods, report.HealthDiscovery!.SkippedPaths.Contains(skipped));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("invalid\0Mods")]
    public async Task InvalidTrayModsRootLeavesTrayIndexIncompleteWithoutInterruptingOtherSources(string? root)
    {
        using var temp = new TempDirectory();
        var path = temp.WriteFile("selected/visible.package", "index fixture");
        var key = new ResourceKey(0x034AEECB, 0, 1);
        var reader = new FakePackageIndexReader().WithIndex("visible.package", key);
        var report = await new PackageConflictScanner(new ObservedFileSystem(), reader)
            .ScanAsync(new([new("selected", Path.GetDirectoryName(path)!)])
            {
                CollectHealthData = true,
                TrayMods = (root, new HashSet<ulong> { key.Instance }),
            });

        Assert.IsFalse(report.TrayMods!.IsComplete);
        Assert.IsEmpty(report.TrayMods.Resources);
        Assert.AreEqual(path, report.ResourceInventories.Single().Path);
        Assert.IsEmpty(report.Issues);
    }

    [TestMethod]
    public async Task CollectionKeepsNonModFilesWithoutExtraEnumerationOrContentReads()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var empty = temp.CreateDirectory("Mods", "empty", "inner");
        var paths = new[] { "a.package", "b.ts4script", "archive.ZIP", "download.part", ".hidden", "mod.package.off" }
            .Select(name => temp.WriteFile(Path.Combine("Mods", name), "not parsed by discovery")).ToArray();
        var fileSystem = new ObservedFileSystem();
        var reader = new FakePackageIndexReader();
        var scanner = new PackageConflictScanner(fileSystem, reader);
        var baseline = await scanner.ScanAsync(new([new("mods", mods)]));
        var baselineVisits = fileSystem.Visits.ToDictionary(pair => pair.Key, pair => pair.Value);
        fileSystem.Visits.Clear();
        var report = await scanner.ScanAsync(new([new("mods", mods)]) { CollectHealthData = true });

        Assert.IsNull(baseline.HealthDiscovery);
        Assert.IsNotNull(report.HealthDiscovery);
        CollectionAssert.AreEquivalent(paths, report.HealthDiscovery.Files.Select(file => file.Path).ToArray());
        Assert.IsTrue(report.HealthDiscovery.Directories.Any(directory => directory.Path == empty && directory.Entries.Count == 0));
        Assert.AreEqual(baseline.DiscoveredPackageCount, report.DiscoveredPackageCount);
        Assert.AreEqual(baseline.AnalyzedPackageCount, report.AnalyzedPackageCount);
        Assert.AreEqual(baseline.Issues.Count, report.Issues.Count);
        Assert.AreEqual(baselineVisits.Count, fileSystem.Visits.Count);
        foreach (var (path, count) in baselineVisits) Assert.AreEqual(count, fileSystem.Visits[path], path);
        Assert.IsTrue(fileSystem.Visits.Values.All(count => count == 1));
        Assert.AreEqual(0, fileSystem.ContentReads);
        Assert.AreEqual(2, reader.ReadCounts.Values.Sum());
        Assert.IsNotNull(report.HealthDiscovery.Files.Single(file => file.Path.EndsWith("a.package", StringComparison.Ordinal)).Stamp);
    }

    [TestMethod]
    public async Task OverlappingSourcesVisitDirectoriesOnceAndProtectEachSourceRoot()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var source = temp.CreateDirectory("Mods", "child");
        var leaf = temp.CreateDirectory("Mods", "child", "leaf");
        var fileSystem = new ObservedFileSystem();
        var report = await new PackageConflictScanner(fileSystem, new FakePackageIndexReader()).ScanAsync(
            new([new("mods", mods), new("child", source)]) { CollectHealthData = true });
        var health = Analyze(report, mods);
        CollectionAssert.AreEqual(new[] { leaf }, health.Issues.Where(issue => issue.Code == "health-empty-directory").Select(issue => issue.Path).ToArray());
        Assert.IsTrue(fileSystem.Visits.Values.All(count => count == 1));
    }

    [TestMethod]
    [DataRow("directory")]
    [DataRow("metadata")]
    [DataRow("link")]
    [DataRow("program")]
    public async Task FailedOrSkippedChildrenCannotMakeParentEmpty(string kind)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var outer = temp.CreateDirectory("Mods", "outer");
        var child = temp.CreateDirectory("Mods", "outer", kind == "program" ? "Assets" : "child");
        var fileSystem = new ObservedFileSystem
        {
            DeniedDirectory = kind == "directory" ? child : null,
            DeniedMetadata = kind == "metadata" ? child : null,
            Link = kind == "link" ? child : null,
        };
        var report = await new PackageConflictScanner(fileSystem, new FakePackageIndexReader(),
            kind == "program" ? outer : null).ScanAsync(new([new("mods", mods)]) { CollectHealthData = true });
        var health = Analyze(report, mods);
        Assert.IsFalse(health.Issues.Any(issue => issue.Code == "health-empty-directory"));
        Assert.IsFalse(health.HasNoProblems);
        Assert.IsFalse(health.IsComplete);
    }

    [TestMethod]
    public async Task AnalysisUsesSnapshotWithoutReadingDirectoriesAgain()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var empty = temp.CreateDirectory("Mods", "empty");
        var fileSystem = new ObservedFileSystem();
        var report = await new PackageConflictScanner(fileSystem, new FakePackageIndexReader())
            .ScanAsync(new([new("mods", mods)]) { CollectHealthData = true });
        var visits = fileSystem.Visits.Values.Sum();
        File.WriteAllText(Path.Combine(empty, "created-after-scan.txt"), "new file");
        var health = Analyze(report, mods);
        Assert.AreEqual(empty, health.Issues.Single().Path);
        Assert.AreEqual(visits, fileSystem.Visits.Values.Sum());
        Assert.AreEqual(0, fileSystem.ContentReads);
    }

    [TestMethod]
    public async Task MissingSourceIsUncheckedRatherThanHealthy()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "missing");
        var packages = await new PackageConflictScanner(new PhysicalFileSystemAccess(), new FakePackageIndexReader())
            .ScanAsync(new([new("missing", missing)]) { CollectHealthData = true });
        var report = Analyze(packages, missing);
        Assert.IsFalse(report.IsComplete);
        Assert.IsFalse(report.HasNoProblems);
        Assert.AreEqual("source-not-found", report.Issues.Single().Code);
    }

    [TestMethod]
    public async Task DirectoryIdentityIsCapturedDuringEnumerationWithoutExtraTraversal()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var empty = temp.CreateDirectory("Mods", "empty");
        var identity = new FileIdentity(1, 2, 3);
        var reads = new Dictionary<string, int>();
        var fileSystem = new ObservedFileSystem { ReadDirectoryIdentity = path =>
        {
            reads[path] = reads.GetValueOrDefault(path) + 1;
            return identity;
        } };
        var packages = await new PackageConflictScanner(fileSystem, new FakePackageIndexReader())
            .ScanAsync(new([new("mods", mods)]) { CollectHealthData = true });
        var finding = Analyze(packages, mods).Issues.Single();
        Assert.AreEqual(empty, finding.Path);
        Assert.AreEqual(identity, finding.DirectoryIdentity);
        Assert.IsTrue(fileSystem.Visits.Values.All(count => count == 1));
        Assert.IsTrue(reads.Values.All(count => count == 2));
        Assert.AreEqual(0, fileSystem.ContentReads);
    }

    [TestMethod]
    [DataRow("unsupported")]
    [DataRow("denied")]
    [DataRow("io")]
    [DataRow("replaced")]
    public async Task UnreliableDirectoryIdentityKeepsFindingWithoutInventingEvidence(string failure)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var empty = temp.CreateDirectory("Mods", "empty");
        var reads = new Dictionary<string, int>();
        var fileSystem = new ObservedFileSystem { ReadDirectoryIdentity = path =>
        {
            reads[path] = reads.GetValueOrDefault(path) + 1;
            return failure switch
            {
                "unsupported" => null,
                "denied" => throw new UnauthorizedAccessException("test denied"),
                "io" => throw new IOException("test io"),
                _ => new FileIdentity(1, (ulong)reads[path], 3),
            };
        } };
        var packages = await new PackageConflictScanner(fileSystem, new FakePackageIndexReader())
            .ScanAsync(new([new("mods", mods)]) { CollectHealthData = true });
        var finding = Analyze(packages, mods).Issues.Single();
        Assert.AreEqual(empty, finding.Path);
        Assert.IsNull(finding.DirectoryIdentity);
        Assert.IsTrue(fileSystem.Visits.Values.All(count => count == 1));
    }

    private static HealthCheckReport Analyze(PackageConflictScanReport packages, string mods) =>
        new HealthCheckService().Analyze(packages,
            new(DateTime.UnixEpoch, DateTime.UnixEpoch, [], ScriptModuleLimits.Default, 0, 0, [], 0, [], [], 0), mods);

    private sealed class ObservedFileSystem : IFileSystemAccess
    {
        private readonly PhysicalFileSystemAccess physical = new();
        public Dictionary<string, int> Visits { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FileAttributes> Attributes { get; } = [];
        public Dictionary<string, int> AttributeReads { get; } = [];
        public int ContentReads { get; private set; }
        public string? DeniedDirectory { get; init; }
        public string? DeniedMetadata { get; init; }
        public string? Link { get; init; }
        public Func<string, FileIdentity?>? ReadDirectoryIdentity { get; init; }
        public FileIdentity? GetDirectoryIdentity(string path) => ReadDirectoryIdentity?.Invoke(path);
        public bool DirectoryExists(string path) => physical.DirectoryExists(path);
        public IReadOnlyList<string> EnumerateFileSystemEntries(string directory)
        {
            Visits[directory] = Visits.GetValueOrDefault(directory) + 1;
            if (directory == DeniedDirectory) throw new UnauthorizedAccessException("test denied directory");
            return physical.EnumerateFileSystemEntries(directory);
        }
        public FileAttributes GetAttributes(string path)
        {
            AttributeReads[path] = AttributeReads.GetValueOrDefault(path) + 1;
            if (Attributes.TryGetValue(path, out var attributes)) return attributes;
            if (path == DeniedMetadata) throw new UnauthorizedAccessException("test denied metadata");
            return path == Link ? FileAttributes.Directory | FileAttributes.ReparsePoint : physical.GetAttributes(path);
        }
        public FileStamp GetFileStamp(string path) => physical.GetFileStamp(path);
        public Stream OpenRead(string path) { ContentReads++; throw new InvalidOperationException("Discovery must not parse file content"); }
    }
}
