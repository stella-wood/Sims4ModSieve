using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Health;
using Sims4ModSieve.Core.Scripts;

namespace Sims4ModSieve.Core.Tests.Scripts;

[TestClass]
public sealed class PythonBytecodeRegressionTests
{
    private static byte[] Pyc(byte[] body, uint flags = 0, uint metadata = 0, uint magic = 0x0A0D0D42)
    {
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header, magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), metadata);
        return [.. header, .. body];
    }

    private static void Write(TempDirectory temp, string path, params (string Name, byte[] Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(content);
            }
        }
        temp.WriteBytes(path, memory.ToArray());
    }

    private static Task<ScriptModuleScanReport> Scan(TempDirectory temp) =>
        new ScriptModuleScanner(new PhysicalFileSystemAccess()).ScanAsync(
            new ScriptModuleScanRequest([new ScanSource("mods", temp.Path)]));

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public async Task UnsupportedFlagsUseAvailableSourceInsteadOfABytecodeHash(int flags)
    {
        using var temp = new TempDirectory();
        var invalid = Pyc("same bytecode"u8.ToArray(), (uint)flags);
        Write(temp, "a.ts4script", ("m.pyc", invalid), ("m.py", "x=1"u8.ToArray()));
        Write(temp, "b.ts4script", ("m.pyc", invalid), ("m.py", "x=2"u8.ToArray()));

        var report = await Scan(temp);

        var collision = report.Collisions.Single();
        Assert.AreEqual(ScriptModuleVerdict.Different, collision.Verdict);
        Assert.IsTrue(collision.Occurrences.All(occurrence => occurrence.Format == ScriptModuleFormat.Source));
        Assert.AreEqual(0, report.Issues.Count);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    [DataRow(15)]
    [DataRow(16)]
    public async Task TruncatedHeaderOrEmptyBytecodeBodyDoesNotProduceASuccessfulHash(int length)
    {
        using var temp = new TempDirectory();
        var invalid = Pyc([])[..length];
        Write(temp, "a.ts4script", ("m.pyc", invalid));
        Write(temp, "b.ts4script", ("m.pyc", invalid));

        var report = await Scan(temp);

        var collision = report.Collisions.Single();
        Assert.AreEqual(ScriptModuleVerdict.Incomplete, collision.Verdict);
        Assert.AreEqual(0, collision.ContentGroups.Count);
        Assert.AreEqual(2, collision.Uncompared.Count);
        Assert.IsTrue(collision.Uncompared.All(occurrence => occurrence.Issue?.Code == ScriptArchiveIssueCode.EntryCorrupt));
    }

    [TestMethod]
    public async Task StaleTimestampBytecodeUsesDifferentSourceFallbacks()
    {
        using var temp = new TempDirectory();
        var stale = Pyc("same cached body"u8.ToArray(), metadata: 1);
        Write(temp, "a.ts4script", ("m.pyc", stale), ("m.py", "x=1"u8.ToArray()));
        Write(temp, "b.ts4script", ("m.pyc", stale), ("m.py", "x=2"u8.ToArray()));

        var report = await Scan(temp);

        var collision = report.Collisions.Single();
        Assert.AreEqual(ScriptModuleVerdict.Different, collision.Verdict);
        Assert.IsTrue(collision.Occurrences.All(occurrence => occurrence.EntryName == "m.py"));
        Assert.AreEqual(0, report.Issues.Count);
    }

    [TestMethod]
    public async Task TimestampAndAcceptedHashHeadersWithTheSameBodyCompareIdentically()
    {
        using var temp = new TempDirectory();
        var body = "same body"u8.ToArray();
        Write(temp, "a.ts4script", ("m.pyc", Pyc(body, flags: 0, metadata: 1)));
        Write(temp, "b.ts4script", ("m.pyc", Pyc(body, flags: 1, metadata: 999)));

        var report = await Scan(temp);

        Assert.AreEqual(ScriptModuleVerdict.Identical, report.Collisions.Single().Verdict);
        Assert.AreEqual(0, report.Issues.Count);
    }

    [TestMethod]
    public async Task SourceBytesEqualToTheBytecodeBodyAreDifferentFormats()
    {
        using var temp = new TempDirectory();
        var body = "same bytes"u8.ToArray();
        Write(temp, "a.ts4script", ("m.pyc", Pyc(body)));
        Write(temp, "b.ts4script", ("m.py", body));

        var report = await Scan(temp);

        Assert.AreEqual(ScriptModuleVerdict.Different, report.Collisions.Single().Verdict);
        Assert.AreEqual(0, report.Issues.Count);
    }

    [TestMethod]
    public async Task AModuleAndPackageWithTheSameNameAndBytesAreDifferentKinds()
    {
        using var temp = new TempDirectory();
        var source = "x=1"u8.ToArray();
        Write(temp, "a.ts4script", ("lib.py", source));
        Write(temp, "b.ts4script", ("lib/__init__.py", source));

        var report = await Scan(temp);

        var collision = report.Collisions.Single();
        Assert.AreEqual("lib", collision.ModuleName);
        Assert.AreEqual(ScriptModuleVerdict.Different, collision.Verdict);
        Assert.AreEqual(0, report.Issues.Count);
    }

    [TestMethod]
    public async Task AnUnsupportedMagicWithoutSourceIsExcludedFromCollisions()
    {
        using var temp = new TempDirectory();
        var invalid = Pyc("same body"u8.ToArray());
        invalid[0] = 0x61;
        Write(temp, "a.ts4script", ("m.pyc", invalid));
        Write(temp, "b.ts4script", ("m.pyc", invalid));

        var report = await Scan(temp);

        Assert.AreEqual(0, report.Collisions.Count);
        Assert.IsFalse(report.Collisions.SelectMany(collision => collision.Uncompared).Any());
        Assert.AreEqual(0, report.ModuleCount);
        Assert.AreEqual(0, report.Issues.Count);
        Assert.AreEqual(0, report.IncompleteArchiveCount);
        Assert.AreEqual(2, report.AnalyzedArchiveCount);
        Assert.AreEqual(2, report.HealthIssues.Count);
        Assert.IsTrue(report.ArchiveInventories.All(inventory => inventory.ModuleNames.Count == 0));
    }

    [TestMethod]
    [DataRow(62211, "2.7")]
    [DataRow(3350, "3.5")]
    [DataRow(3351, "3.5")]
    [DataRow(3379, "3.6")]
    [DataRow(3413, "3.8")]
    [DataRow(3425, "3.9")]
    [DataRow(3439, "3.10")]
    [DataRow(3495, "3.11")]
    [DataRow(3531, "3.12")]
    [DataRow(3571, "3.13")]
    public async Task ReleaseMagicWithoutFallbackIsAConfirmedAbnormalHealthFinding(int magic, string version)
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m.pyc", Pyc("body"u8.ToArray(), magic: 0x0A0D0000 | (uint)magic)));

        var report = await Scan(temp);

        var issue = report.HealthIssues.Single();
        Assert.AreEqual(0, report.Issues.Count);
        Assert.AreEqual(ScriptArchiveIssueCode.PycPythonMismatch, issue.Code);
        Assert.AreEqual($"按 Python {version} 编译，游戏仅支持 3.7，无法加载", issue.Message);
        Assert.AreEqual("m.pyc", issue.EntryName);
        PackageConflictScanReport packages = new(DateTime.UnixEpoch, DateTime.UnixEpoch, [], 0, 0, [], [], [])
            { HealthDiscovery = new([], [], []) };
        var health = new HealthCheckService().Analyze(packages, report, temp.Path);
        var finding = health.Issues.Single();
        Assert.AreEqual(issue.Message, finding.Summary);
        Assert.AreEqual(HealthIssueSeverity.Abnormal, finding.Severity);
        Assert.AreEqual(HealthIssueCertainty.Confirmed, finding.Certainty);
        Assert.AreEqual(HealthIssueKind.ScriptNotLoadable, finding.Kind);
        Assert.IsFalse(finding.IsUnchecked);
        Assert.IsTrue(health.IsComplete);
    }

    [TestMethod]
    [DataRow(0x0A0DFFFF)]
    [DataRow(0x0A0D0DCA)] // A pre-release 3.12 magic is not a release value.
    public async Task UnknownMagicDoesNotInventAPythonVersion(int magic)
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m.pyc", Pyc("body"u8.ToArray(), magic: (uint)magic)));

        var issue = (await Scan(temp)).HealthIssues.Single();

        Assert.AreEqual(ScriptArchiveIssueCode.PycPythonMismatch, issue.Code);
        Assert.AreEqual("Python 版本不符，游戏无法加载此脚本", issue.Message);
    }

    [TestMethod]
    [DataRow(0x00000DCB)] // A known low word without CR LF is not CPython magic at all.
    [DataRow(0x61766E69)] // "inva": arbitrary bytes in a .pyc entry.
    public async Task MagicWithoutCrLfStaysUnsupportedInsteadOfVersionMismatch(int magic)
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m.pyc", Pyc("body"u8.ToArray(), magic: (uint)magic)));

        var report = await Scan(temp);

        Assert.AreEqual(0, report.HealthIssues.Count);
        Assert.AreEqual(ScriptArchiveIssueCode.PycUnsupported, report.Issues.Single().Code);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PythonMismatchUsesAvailableSourceOrCompiledFallback(bool compiled)
    {
        using var temp = new TempDirectory();
        var invalid = Pyc("body"u8.ToArray(), magic: 0x0A0D0DCB);
        var first = compiled ? "m/__init__.pyc" : "m.pyc";
        var fallback = compiled ? "m.pyc" : "m.py";
        Write(temp, "a.ts4script", (first, invalid),
            (fallback, compiled ? Pyc("body"u8.ToArray()) : "x=1"u8.ToArray()));
        Write(temp, "b.ts4script", (fallback, compiled ? Pyc("other"u8.ToArray()) : "x=2"u8.ToArray()));

        var report = await Scan(temp);

        Assert.AreEqual(0, report.Issues.Count);
        Assert.AreEqual(0, report.HealthIssues.Count);
        var collision = report.Collisions.Single();
        Assert.AreEqual(ScriptModuleVerdict.Different, collision.Verdict);
        Assert.IsTrue(collision.Occurrences.All(occurrence => occurrence.EntryName == fallback && occurrence.Sha256 is not null));
    }

    [TestMethod]
    public async Task PythonMismatchDoesNotMakeValidModuleCollisionsIncomplete()
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m.pyc", Pyc("first"u8.ToArray())));
        Write(temp, "b.ts4script", ("m.pyc", Pyc("second"u8.ToArray())));
        Write(temp, "wrong.ts4script", ("m.pyc", Pyc("body"u8.ToArray(), magic: 0x0A0D0DCB)));

        var report = await Scan(temp);

        var collision = report.Collisions.Single();
        Assert.AreEqual(ScriptModuleVerdict.Different, collision.Verdict);
        Assert.IsTrue(collision.IsComplete);
        Assert.AreEqual(2, collision.ArchiveCount);
        Assert.AreEqual(0, collision.Uncompared.Count);
        Assert.IsFalse(collision.Occurrences.Any(occurrence => occurrence.ArchivePath.EndsWith("wrong.ts4script", StringComparison.Ordinal)));
        Assert.AreEqual(0, report.Issues.Count);
        Assert.AreEqual(0, report.IncompleteArchiveCount);
        Assert.AreEqual(ScriptArchiveIssueCode.PycPythonMismatch, report.HealthIssues.Single().Code);
    }

    [TestMethod]
    public async Task PythonMismatchIsKeptWhenAllFallbackCandidatesAreRejected()
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m/__init__.pyc", Pyc("body"u8.ToArray(), magic: 0x0A0D0DCB)),
            ("m.pyc", Pyc("body"u8.ToArray(), flags: 2)));

        var issue = (await Scan(temp)).HealthIssues.Single();

        Assert.AreEqual(ScriptArchiveIssueCode.PycPythonMismatch, issue.Code);
        Assert.AreEqual("m/__init__.pyc", issue.EntryName);
    }

    [TestMethod]
    public async Task PythonMismatchDoesNotHideAnUnreadableFallback()
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m/__init__.pyc", Pyc("body"u8.ToArray(), magic: 0x0A0D0DCB)),
            ("m.pyc", new byte[8]));

        var issue = (await Scan(temp)).Issues.Single();

        Assert.AreEqual(ScriptArchiveIssueCode.EntryCorrupt, issue.Code);
        Assert.AreEqual("m.pyc", issue.EntryName);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public async Task UnsupportedFlagsWithoutFallbackRemainUnsupported(int flags)
    {
        using var temp = new TempDirectory();
        Write(temp, "a.ts4script", ("m.pyc", Pyc("body"u8.ToArray(), flags: (uint)flags)));

        Assert.AreEqual(ScriptArchiveIssueCode.PycUnsupported, (await Scan(temp)).Issues.Single().Code);
    }
}
