using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Tests.Conflicts;

namespace Sims4ModSieve.Core.Tests;

[TestClass]
public sealed class ScanDiscoveryTests
{
    [TestMethod]
    public async Task InPlaceResizeUsesCurrentLengthEvenWithoutDirectoryChanges()
    {
        using var temp = new TempDirectory();
        var first = temp.WriteFile("a.package", "a");
        temp.WriteFile("b.package", "same");
        ScanSource[] sources = [new("root", temp.Path)];
        using var discovery = new ScanDiscovery();
        await new PackageConflictScanner(new PhysicalFileSystemAccess(), new FakePackageIndexReader())
            .ScanAsync(new(sources) { Discovery = discovery });
        File.WriteAllText(first, "same");
        var report = await DuplicateScanner.CreateDefault().ScanAsync(new(sources) { Discovery = discovery });
        Assert.AreEqual(1, report.Groups.Count);
    }

    [TestMethod]
    public async Task UnchangedOverlappingSourcesEnumerateOnceAcrossThreeStages()
    {
        using var temp = new TempDirectory();
        var nested = temp.CreateDirectory("mods");
        temp.WriteFile("mods/a.package", "a");
        temp.WriteFile("mods/b.ts4script", "bb");
        ScanSource[] sources = [new("parent", temp.Path), new("child", nested)];
        using var discovery = new ScanDiscovery();
        var packages = await new PackageConflictScanner(new PhysicalFileSystemAccess(), new FakePackageIndexReader())
            .ScanAsync(new(sources) { Discovery = discovery, CollectHealthData = true });
        var scripts = await new ScriptModuleScanner(new PhysicalFileSystemAccess())
            .ScanAsync(new(sources) { Discovery = discovery });
        var duplicates = await DuplicateScanner.CreateDefault().ScanAsync(new(sources) { Discovery = discovery });

        Assert.AreEqual(2, packages.HealthDiscovery!.Directories.Count);
        Assert.AreEqual(1, scripts.DiscoveredArchiveCount);
        Assert.AreEqual(2, duplicates.DiscoveredFileCount);
        if (OperatingSystem.IsWindows() && new DriveInfo(temp.Path) is { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
        {
            Assert.IsTrue(packages.HealthDiscovery.Directories.All(directory => directory.Identity is not null));
            Assert.AreEqual(2, discovery.EnumerationCount);
        }
    }

    [TestMethod]
    public async Task LaterStagesSeeNewScriptsReplacementAndDisabledFiles()
    {
        using var temp = new TempDirectory();
        var old = temp.WriteFile("old.ts4script", "x");
        var first = temp.WriteFile("a.package", "a");
        temp.WriteFile("b.package", "same");
        ScanSource[] sources = [new("root", temp.Path)];
        using var discovery = new ScanDiscovery();
        await new PackageConflictScanner(new PhysicalFileSystemAccess(), new FakePackageIndexReader())
            .ScanAsync(new(sources) { Discovery = discovery });
        File.Delete(old);
        var added = temp.WriteFile("new.ts4script", "new");
        var observed = new List<string>();
        await new ScriptModuleScanner(new PhysicalFileSystemAccess())
            .ScanAsync(new(sources) { Discovery = discovery, ObserveFile = observed.Add });
        Assert.IsTrue(observed.Contains(added));
        Assert.IsFalse(observed.Contains(old));

        File.Delete(first);
        temp.WriteFile("a.package", "same");
        var disabled = temp.WriteFile("extra.package.off", "same");
        var coverage = new ScanCoverage();
        observed.Clear();
        var duplicates = await DuplicateScanner.CreateDefault().ScanAsync(
            new(sources, null, [".package", ".ts4script"])
            { Discovery = discovery, Coverage = coverage, ObserveFile = observed.Add });
        Assert.IsTrue(observed.Contains(disabled));
        Assert.IsTrue(coverage.ProvesMissing(old));
        Assert.IsFalse(coverage.ProvesMissing(added));
        Assert.IsFalse(coverage.ProvesMissing(disabled));
        Assert.AreEqual(1, duplicates.Groups.Count);
        Assert.AreEqual(2, duplicates.Groups.Single().Files.Count);
    }
}
