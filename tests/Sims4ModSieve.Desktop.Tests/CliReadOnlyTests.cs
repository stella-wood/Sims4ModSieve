using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class CliReadOnlyTests
{
    [TestMethod]
    public async Task HealthSettingsMatchDesktopAndCli()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        temp.WriteFile("Options.ini", "[options]\nmodsdisabled=1");
        var scan = await Run(new DuplicateSettingsStore(Path.Combine(temp.Path, "data")),
            "check-health", "--mods-root", mods, "--json", "-");
        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var issues = json.RootElement.GetProperty("sections").EnumerateArray().Single(section => Read(section, "id") == "environment")
            .GetProperty("issues").EnumerateArray().ToArray();
        var desktop = MainWindowViewModel.ReadHealthEnvironment([new("mods", mods)], mods);
        var report = new Core.Health.HealthCheckService().Analyze(
            new(DateTime.UnixEpoch, DateTime.UnixEpoch, [new("mods", mods, 0, "Mods", false, false)], 0, 0, [], [], [])
                { HealthDiscovery = new([], [], []) },
            new(DateTime.UnixEpoch, DateTime.UnixEpoch, [], new(), 0, 0, [], 0, [], [], 0), mods, environment: desktop);
        foreach (var issue in report.Issues)
        {
            var match = issues.Single(item => Read(item, "code") == issue.Code);
            Assert.AreEqual(issue.Summary, Read(match, "message"));
            Assert.AreEqual(issue.Severity.ToString().ToLowerInvariant(), Read(match, "severity"));
            StringAssert.Contains(scan.Error, issue.Summary);
        }
        CollectionAssert.AreEquivalent(new[] { "mod_enablement", "resource_config" },
            issues.Select(item => Read(item, "kind")).ToArray());
        Assert.HasCount(2, report.Issues);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HealthTrayMatchesModsAndLeavesMissesUnknownWithoutGameIndex(bool savedTray)
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        var mod = temp.WriteBytes("Mods/cas.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x034AEECB, instanceLo: 17).Build());
        var present = WriteHealthTrayHousehold(temp, 1, 17);
        var missing = WriteHealthTrayHousehold(temp, 2, 18);
        var trayRoot = Path.GetDirectoryName(present)!;
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        if (savedTray) settings.Save(new(Path.GetDirectoryName(mod), [], trayRoot));
        var before = Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        var args = new[] { "check-health", "--mods-root", Path.GetDirectoryName(mod)!, "--tray", "--json", "-" };

        var scan = await Run(settings, savedTray ? args : [.. args, "--tray-root", trayRoot]);

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var root = json.RootElement;
        Assert.AreEqual(0, root.GetProperty("issueCount").GetInt32());
        Assert.IsFalse(root.GetProperty("checkComplete").GetBoolean());
        var tray = root.GetProperty("tray");
        Assert.AreEqual(trayRoot, Read(tray, "trayRoot"));
        Assert.AreEqual("unavailable", Read(tray, "gameInfo"));
        Assert.IsTrue(tray.GetProperty("modsComplete").GetBoolean());
        Assert.AreEqual(2, tray.GetProperty("entryCount").GetInt32());
        Assert.AreEqual(0, tray.GetProperty("possiblyMissingEntryCount").GetInt32());
        Assert.AreEqual(1, tray.GetProperty("unknownEntryCount").GetInt32());
        var entries = tray.GetProperty("entries").EnumerateArray().ToArray();
        var supplied = entries.Single(entry => Read(entry, "id") == "0x0000000000000001");
        Assert.AreEqual("complete", Read(supplied, "status"));
        Assert.AreEqual(0, supplied.GetProperty("possiblyMissingReferenceCount").GetInt32());
        Assert.AreEqual(0, supplied.GetProperty("unknownReferenceCount").GetInt32());
        Assert.AreEqual(present, supplied.GetProperty("files").EnumerateArray().Single().GetString());
        var reference = supplied.GetProperty("references").EnumerateArray().Single();
        Assert.AreEqual("mod", Read(reference, "supply"));
        Assert.AreEqual("clothing", Read(reference, "kind"));
        Assert.AreEqual("0x0000000000000011", Read(reference, "instance"));
        Assert.IsFalse(reference.GetProperty("overridesGame").GetBoolean());
        Assert.AreEqual(mod, reference.GetProperty("modPackages").EnumerateArray().Single().GetString());
        var unresolved = entries.Single(entry => Read(entry, "id") == "0x0000000000000002");
        Assert.AreEqual(missing, unresolved.GetProperty("files").EnumerateArray().Single().GetString());
        Assert.AreEqual(1, unresolved.GetProperty("unknownReferenceCount").GetInt32());
        Assert.AreEqual("unknown", Read(unresolved.GetProperty("references").EnumerateArray().Single(), "supply"));
        StringAssert.Contains(scan.Error, "检查 2 个 Tray 条目 · 可能缺 CC 0 条 · 无法确认 1 条");
        StringAssert.Contains(scan.Error, "0x0000000000000002 · 可能缺失 0 个引用 · 无法确认 1 个引用");
        StringAssert.Contains(scan.Error, "本体索引不可用，部分引用无法确认");
        StringAssert.Contains(scan.Error, "game-index build");
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
        foreach (var (path, hash) in before)
            CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(path)), path);
    }

    [TestMethod]
    public async Task HealthWithoutTrayDoesNotReadLockedTrayOrGameIndex()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        var mods = temp.CreateDirectory("Mods");
        temp.WriteBytes("Mods/normal.package", new DbpfFixtureBuilder().AddResource().Build());
        var file = WriteHealthTrayHousehold(temp, 1, 17);
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        var index = temp.WriteFile(Path.Combine(settings.DataDirectory, "cache", "game-index.sqlite3"), "not a database");
        settings.Save(new(mods, [], Path.GetDirectoryName(file)));
        using var trayLock = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var indexLock = File.Open(index, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var scan = await Run(settings, "check-health", "--mods-root", mods, "--json", "-");

        Assert.AreEqual(0, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        Assert.IsFalse(json.RootElement.TryGetProperty("tray", out _));
        Assert.IsTrue(json.RootElement.GetProperty("checkComplete").GetBoolean());
        Assert.IsFalse(scan.Error.Contains("Tray", StringComparison.Ordinal));
        Assert.IsFalse(scan.Error.Contains("本体", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("unsaved")]
    [DataRow("without-switch")]
    public async Task HealthTrayRejectsMissingRootOrRootWithoutSwitch(string scenario)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var args = new[] { "check-health", "--mods-root", mods };
        if (scenario != "without-switch") args = [.. args, "--tray"];
        if (scenario != "unsaved") args = [.. args, "--tray-root", Path.Combine(temp.Path, "missing")];

        var scan = await Run(new DuplicateSettingsStore(Path.Combine(temp.Path, "data")), args);

        Assert.AreEqual(2, scan.ExitCode, scan.Error);
        Assert.AreEqual(string.Empty, scan.Output);
        StringAssert.Contains(scan.Error, scenario == "without-switch" ? "需要与 --tray 一起使用" : "没有可用的 Tray 文件夹");
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "data")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HealthTrayOutputFiltersPreserveCountsAndExitCode(bool summaryOnly)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        temp.WriteBytes("Mods/cas.package", new DbpfFixtureBuilder().AddResource(type: 0x034AEECB, instanceLo: 17).Build());
        var file = WriteHealthTrayHousehold(temp, 1, 17);
        WriteHealthTrayHousehold(temp, 2, 18);
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        var args = new[] { "check-health", "--mods-root", mods, "--tray", "--tray-root", Path.GetDirectoryName(file)!, "--json", "-" };
        var scan = await Run(settings, summaryOnly ? [.. args, "--summary-only"] : [.. args, "--limit", "1"]);

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var tray = json.RootElement.GetProperty("tray");
        Assert.AreEqual(2, tray.GetProperty("entryCount").GetInt32());
        Assert.AreEqual(1, tray.GetProperty("unknownEntryCount").GetInt32());
        Assert.AreEqual(summaryOnly ? 2 : 1, tray.GetProperty("omittedEntryCount").GetInt32());
        var visible = tray.GetProperty("entries").EnumerateArray().ToArray();
        Assert.HasCount(summaryOnly ? 0 : 1, visible);
        if (!summaryOnly) Assert.AreEqual("0x0000000000000002", Read(visible.Single(), "id"));
        Assert.IsFalse(json.RootElement.GetProperty("complete").GetBoolean());
        StringAssert.Contains(scan.Error, "检查 2 个 Tray 条目");
    }

    private static string WriteHealthTrayHousehold(TempDirectory temp, int id, ulong instance)
    {
        // 与 TrayReaderTests 的家庭样本相同：Sim → outfits → outfit → CAS 部件编号。
        byte[] sim = [170, 1, 14, 10, 12, 42, 10, 10, 8, .. BitConverter.GetBytes(instance)];
        return temp.WriteBytes($"Tray/0x0!0x{id:X}.householdbinary",
            [1, 0, 0, 0, 21, 0, 0, 0, 10, 19, 50, 17, .. sim, 1, 0, 0, 0, 0]);
    }

    [TestMethod]
    [DataRow("complete", "available", "possibly_missing")]
    [DataRow("incomplete", "incomplete", "unknown")]
    [DataRow("corrupt", "unavailable", "unknown")]
    [DataRow("disabled", "disabled", "unknown")]
    public async Task HealthTrayUsesExistingSnapshotWithoutBuildingOrSaving(string scenario, string expectedGameInfo, string expectedSupply)
    {
        using var temp = new TempDirectory();
        var mod = temp.WriteBytes("Mods/cas.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x034AEECB, instanceLo: 17).Build());
        var game = temp.CreateDirectory("game");
        temp.WriteBytes("game/Data/base.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x034AEECB, instanceLo: 17).AddResource(type: 0x034AEECB, instanceLo: 19).Build());
        if (scenario == "incomplete") temp.WriteFile("game/Data/broken.package", "broken");
        var present = WriteHealthTrayHousehold(temp, 1, 17);
        WriteHealthTrayHousehold(temp, 2, 18);
        WriteHealthTrayHousehold(temp, 3, 19);
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        settings.Save(new(Path.GetDirectoryName(mod), [], Path.GetDirectoryName(present))
        {
            GameRoot = game, UseGameBaseInfo = scenario != "disabled",
        });
        await new GameResourceIndex(settings.DataDirectory).RefreshAsync(game, LlamaLogicPackageIndexReader.CreateDefault());
        if (scenario == "corrupt") File.WriteAllText(Path.Combine(settings.DataDirectory, "cache", "game-index.sqlite3"), "broken");
        var before = Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));

        var scan = await Run(settings, "check-health", "--tray", "--json", "-");

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var tray = json.RootElement.GetProperty("tray");
        Assert.AreEqual(expectedGameInfo, Read(tray, "gameInfo"));
        var entries = tray.GetProperty("entries").EnumerateArray().ToArray();
        var supplied = entries.Single(entry => Read(entry, "id") == "0x0000000000000001").GetProperty("references").EnumerateArray().Single();
        Assert.AreEqual("mod", Read(supplied, "supply"));
        Assert.AreEqual(scenario is "complete" or "incomplete", supplied.GetProperty("overridesGame").GetBoolean());
        var missing = entries.Single(entry => Read(entry, "id") == "0x0000000000000002").GetProperty("references").EnumerateArray().Single();
        Assert.AreEqual(expectedSupply, Read(missing, "supply"));
        var gameOnly = entries.Single(entry => Read(entry, "id") == "0x0000000000000003").GetProperty("references").EnumerateArray().Single();
        Assert.AreEqual(scenario is "complete" or "incomplete" ? "game" : "unknown", Read(gameOnly, "supply"));
        Assert.AreEqual(scenario == "complete", json.RootElement.GetProperty("checkComplete").GetBoolean());
        Assert.AreEqual(scenario == "complete" ? 1 : 0, tray.GetProperty("possiblyMissingEntryCount").GetInt32());
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
        foreach (var (path, hash) in before)
            CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(path)), path);
    }

    [TestMethod]
    [DataRow("scan-scripts", false)]
    [DataRow("scan-conflicts", false)]
    [DataRow("scan-duplicates", false)]
    [DataRow("check-health", false)]
    [DataRow("scan-scripts", true)]
    [DataRow("scan-conflicts", true)]
    [DataRow("scan-duplicates", true)]
    [DataRow("check-health", true)]
    public async Task PythonMismatchIsOnlyReportedByHealthCommand(string command, bool unknown)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        using (var zip = ZipFile.Open(Path.Combine(mods, "a.ts4script"), ZipArchiveMode.Create))
        {
            var bytes = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, unknown ? 0x0A0DFFFFu : 0x0A0D0DCBu);
            using var entry = zip.CreateEntry("m.pyc").Open();
            entry.Write(bytes);
        }
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));

        var scan = await Run(settings, command, command == "check-health" ? "--mods-root" : "--source", mods, "--json", "-");

        Assert.AreEqual(command == "check-health" ? 1 : 0, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var root = json.RootElement;
        if (command != "check-health")
        {
            Assert.AreEqual(0, root.GetProperty("groups").GetArrayLength());
            Assert.AreEqual(0, root.GetProperty("issues").GetArrayLength());
            Assert.AreEqual(0, root.GetProperty("issueCount").GetInt32());
            Assert.AreEqual(0, root.GetProperty("incompleteCount").GetInt32());
            Assert.IsFalse(scan.Output.Contains("script-pyc-python-mismatch", StringComparison.Ordinal));
            return;
        }
        var section = root.GetProperty("sections").EnumerateArray().Single(section => Read(section, "id") == "read_status");
        Assert.AreEqual("无法读取", Read(section, "title"));
        var issue = section.GetProperty("issues").EnumerateArray().Single();
        Assert.AreEqual("script-pyc-python-mismatch", Read(issue, "code"));
        Assert.AreEqual(unknown ? "Python 版本不符，游戏无法加载此脚本" : "按 Python 3.12 编译，游戏仅支持 3.7，无法加载", Read(issue, "message"));
        Assert.AreEqual("script_not_loadable", Read(issue, "kind"));
        Assert.AreEqual("abnormal", Read(issue, "severity"));
        Assert.AreEqual("confirmed", Read(issue, "certainty"));
        Assert.IsFalse(issue.TryGetProperty("pythonVersion", out _));
    }

    [TestMethod]
    public async Task HealthPythonMismatchSortsAfterDamageBeforeRisk()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        temp.WriteFile("Mods/z-broken.package", "broken");
        temp.WriteFile("Mods/a-download.part", "pending");
        using (var zip = ZipFile.Open(Path.Combine(mods, "m.ts4script"), ZipArchiveMode.Create))
        {
            var bytes = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x0A0D0DCBu);
            using var entry = zip.CreateEntry("m.pyc").Open();
            entry.Write(bytes);
        }
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));

        var scan = await Run(settings, "check-health", "--mods-root", mods, "--json", "-", "--limit", "2");

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var json = JsonDocument.Parse(scan.Output);
        var issues = json.RootElement.GetProperty("sections").EnumerateArray()
            .SelectMany(section => section.GetProperty("issues").EnumerateArray()).ToArray();
        CollectionAssert.AreEqual(new[] { "damaged_file", "script_not_loadable" }, issues.Select(issue => Read(issue, "kind")).ToArray());
        StringAssert.Contains(scan.Error, "无法读取 2 项");
    }

    [TestMethod]
    public async Task HealthCommandReportsEmptyAndDamagedPackagesWithoutChangingFiles()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        var empty = temp.WriteBytes("Mods/empty.package", new DbpfFixtureBuilder().Build());
        var damaged = temp.WriteBytes("Mods/damaged.package", new DbpfFixtureBuilder().WithMagic("NOPE").AddResource().Build());
        var normal = temp.WriteBytes("Mods/normal.package", new DbpfFixtureBuilder().AddResource().Build());
        temp.WriteBytes("Mods/disabled.package.off", new DbpfFixtureBuilder().AddResource().Build());
        var before = Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => (Bytes: File.ReadAllBytes(path), Modified: File.GetLastWriteTimeUtc(path)));
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        var mods = Path.GetDirectoryName(empty)!;

        var scan = await Run(settings, "check-health", "--mods-root", mods, "--json", "-");

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var document = JsonDocument.Parse(scan.Output);
        var root = document.RootElement;
        Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.IsFalse(string.IsNullOrWhiteSpace(Read(root, "version")));
        Assert.AreEqual("check-health", Read(root, "command"));
        Assert.AreEqual("argument", Read(root, "sourceOrigin"));
        Assert.AreEqual(mods, Read(root, "modsRoot"));
        Assert.IsTrue(root.GetProperty("startedAtUtc").GetDateTime() <= root.GetProperty("completedAtUtc").GetDateTime());
        Assert.IsTrue(root.GetProperty("complete").GetBoolean());
        Assert.IsTrue(root.GetProperty("checkComplete").GetBoolean());
        Assert.AreEqual(2, root.GetProperty("issueCount").GetInt32());
        Assert.AreEqual(2, root.GetProperty("visibleIssueCount").GetInt32());
        var sections = root.GetProperty("sections").EnumerateArray().ToArray();
        var emptyIssue = sections.Single(section => Read(section, "id") == "structure").GetProperty("issues").EnumerateArray().Single();
        Assert.AreEqual(empty, Read(emptyIssue, "path"));
        Assert.AreEqual("empty_package", Read(emptyIssue, "kind"));
        Assert.AreEqual("risk", Read(emptyIssue, "severity"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(Read(emptyIssue, "message")));
        var damagedIssue = sections.Single(section => Read(section, "id") == "read_status").GetProperty("issues").EnumerateArray().Single();
        Assert.AreEqual(damaged, Read(damagedIssue, "path"));
        Assert.AreEqual("damaged_file", Read(damagedIssue, "kind"));
        Assert.AreEqual("abnormal", Read(damagedIssue, "severity"));
        Assert.IsFalse(sections.SelectMany(section => section.GetProperty("issues").EnumerateArray()).Any(issue => Read(issue, "path") == normal));
        StringAssert.Contains(scan.Error, "文件结构 1 项");
        StringAssert.Contains(scan.Error, "无法读取 1 项");
        Assert.IsTrue(scan.Error.IndexOf(damaged, StringComparison.Ordinal) < scan.Error.IndexOf(empty, StringComparison.Ordinal));
        CollectionAssert.AreEquivalent(before.Keys.ToArray(), Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
        foreach (var (path, snapshot) in before)
        {
            CollectionAssert.AreEqual(snapshot.Bytes, File.ReadAllBytes(path), path);
            Assert.AreEqual(snapshot.Modified, File.GetLastWriteTimeUtc(path), path);
        }
        Assert.IsFalse(Directory.Exists(settings.DataDirectory), "健康检查不应创建缓存、禁用账本或其他数据文件。");
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(false, 1)]
    [DataRow(true, 10)]
    public async Task HealthOutputFiltersKeepFullCountsAndExitCode(bool summaryOnly, int limit)
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Mods/Resource.cfg", "PackedFile *.package");
        var mods = temp.CreateDirectory("Mods");
        temp.WriteBytes("Mods/empty.package", new DbpfFixtureBuilder().Build());
        temp.WriteFile("Mods/damaged.package", "broken");
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        var args = new[] { "check-health", "--mods-root", mods, "--json", "-" };
        var full = await Run(settings, args);
        var filtered = await Run(settings, summaryOnly ? [.. args, "--summary-only"] : [.. args, "--limit", limit.ToString()]);

        Assert.AreEqual(1, filtered.ExitCode, filtered.Error);
        using var fullJson = JsonDocument.Parse(full.Output);
        using var filteredJson = JsonDocument.Parse(filtered.Output);
        var root = filteredJson.RootElement;
        foreach (var field in new[] { "issueCount", "abnormalCount", "incompleteCount", "severityCounts", "checkComplete" })
            Assert.AreEqual(fullJson.RootElement.GetProperty(field).GetRawText(), root.GetProperty(field).GetRawText(), field);
        var visible = root.GetProperty("sections").EnumerateArray().SelectMany(section => section.GetProperty("issues").EnumerateArray()).ToArray();
        Assert.HasCount(summaryOnly ? 0 : limit, visible);
        Assert.IsFalse(root.GetProperty("complete").GetBoolean());
        Assert.AreEqual(2 - visible.Length, root.GetProperty("omittedIssueCount").GetInt32());
        Assert.AreEqual(summaryOnly, root.GetProperty("filters").GetProperty("summaryOnly").GetBoolean());
        Assert.AreEqual(summaryOnly ? (int?)null : limit, root.GetProperty("filters").GetProperty("limit").Deserialize<int?>());
        if (visible.Length > 0) Assert.AreEqual("damaged_file", Read(visible.Single(), "kind"));
        Assert.AreEqual(2, root.GetProperty("sections").EnumerateArray().Sum(section => section.GetProperty("issueCount").GetInt32()));
    }

    [TestMethod]
    [DataRow("argument")]
    [DataRow("settings")]
    [DataRow("documents")]
    public async Task HealthCommandUsesExplicitSavedOrDiscoveredModsWithoutSavingSettings(string origin)
    {
        using var temp = new TempDirectory();
        var documents = temp.CreateDirectory("Documents");
        var fallback = temp.CreateDirectory("Documents", "Electronic Arts", "The Sims 4", "Mods");
        var selected = origin == "documents" ? fallback : temp.CreateDirectory("SelectedMods");
        File.WriteAllText(Path.Combine(selected, "Resource.cfg"), "PackedFile *.package");
        File.WriteAllBytes(Path.Combine(selected, "normal.package"), new DbpfFixtureBuilder().AddResource().Build());
        temp.WriteFile("Tray/unread.trayitem", "not a valid Tray entry");
        temp.WriteFile("OtherMods/broken.package", "broken");
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        if (origin != "documents")
            settings.Save(new(origin == "argument" ? Path.Combine(temp.Path, "OtherMods") : selected,
                [new(Path.Combine(temp.Path, "OtherMods"), true)], Path.Combine(temp.Path, "Tray")));
        var settingsPath = Path.Combine(settings.DataDirectory, "duplicate-settings.json");
        var before = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
        var args = new[] { "check-health", "--json", "-" };
        var scan = await RunWithDocuments(settings, documents, origin == "argument" ? [.. args, "--mods-root", selected] : args);

        Assert.AreEqual(0, scan.ExitCode, scan.Error);
        using var document = JsonDocument.Parse(scan.Output);
        var root = document.RootElement;
        Assert.AreEqual(selected, Read(root, "modsRoot"));
        Assert.AreEqual(origin == "argument" ? "argument" : "settings", Read(root, "sourceOrigin"));
        Assert.AreEqual(selected, Read(root.GetProperty("sources").EnumerateArray().Single(), "path"));
        Assert.AreEqual(0, root.GetProperty("issueCount").GetInt32());
        Assert.AreEqual(before, File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null);
        if (origin != "argument") StringAssert.Contains(scan.Error, CliCommands.SettingsNotice);
    }

    [TestMethod]
    [DataRow("settings", 0, true)]
    [DataRow("argument", 0, true)]
    [DataRow("settings", 1, false)]
    [DataRow("other-folder", 0, false)]
    public async Task HealthCommandUsesManualPackageDepthForSavedModsFolderOnly(string origin, int depth, bool tooDeep)
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Mods/Resource.cfg", "PackedFile */*.package");
        var package = temp.WriteBytes("Mods/One/normal.package", new DbpfFixtureBuilder().AddResource().Build());
        var mods = Path.Combine(temp.Path, "Mods");
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        settings.Save(new(origin == "other-folder" ? temp.CreateDirectory("OtherMods") : mods, []) { PackageDepthOverride = depth });

        string[] args = ["check-health", "--json", "-"];
        var scan = await Run(settings, origin == "settings" ? args : [.. args, "--mods-root", mods]);

        using var document = JsonDocument.Parse(scan.Output);
        var deep = document.RootElement.GetProperty("sections").EnumerateArray()
            .SelectMany(section => section.GetProperty("issues").EnumerateArray())
            .Where(issue => Read(issue, "code") == "health-package-too-deep").Select(issue => Read(issue, "path")).ToArray();
        CollectionAssert.AreEqual(tooDeep ? [package] : Array.Empty<string>(), deep, scan.Output);
    }

    [TestMethod]
    public async Task HealthCommandPrintsSummaryAndWritesOnlyExplicitNewReport()
    {
        using var temp = new TempDirectory();
        var damaged = temp.WriteFile("Mods/damaged.package", "broken");
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        var args = new[] { "check-health", "--mods-root", Path.GetDirectoryName(damaged)! };
        var summary = await Run(settings, args);

        Assert.AreEqual(1, summary.ExitCode, summary.Error);
        StringAssert.Contains(summary.Output, "无法读取 1 项");
        StringAssert.Contains(summary.Output, damaged);
        Assert.HasCount(1, Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories));
        var reportPath = Path.Combine(temp.Path, "reports", "health.json");
        var written = await Run(settings, [.. args, "--json", reportPath]);
        Assert.AreEqual(1, written.ExitCode, written.Error);
        Assert.AreEqual(string.Empty, written.Output);
        StringAssert.Contains(written.Error, $"JSON：{reportPath}");
        using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
        Assert.AreEqual(1, report.RootElement.GetProperty("abnormalCount").GetInt32());
        var before = File.ReadAllText(reportPath);
        Assert.AreEqual(2, (await Run(settings, [.. args, "--json", reportPath])).ExitCode);
        Assert.AreEqual(before, File.ReadAllText(reportPath));
        Assert.AreEqual(2, (await Run(settings, [.. args, "--json", damaged])).ExitCode);
        Assert.AreEqual("broken", File.ReadAllText(damaged));
        Assert.AreEqual(2, (await RunWithDocuments(settings, temp.CreateDirectory("NoModsDocuments"), "check-health")).ExitCode);
        Assert.AreEqual(2, (await Run(settings, "check-health", "--mods-root", Path.Combine(temp.Path, "missing"))).ExitCode);
        Assert.IsFalse(Directory.Exists(settings.DataDirectory));
    }

    [TestMethod]
    [DataRow("--limit", "-1")]
    [DataRow("--limit", "invalid")]
    [DataRow("--limit", "2147483648")]
    [DataRow("--limit", null)]
    [DataRow("--mods-root", null)]
    [DataRow("--json", null)]
    [DataRow("--no-cache", null)]
    [DataRow("--tray", null)]
    public async Task HealthCommandRejectsInvalidOrUnsupportedOptions(string option, string? value)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var args = new[] { "check-health", "--mods-root", mods, option };
        var scan = await Run(new DuplicateSettingsStore(temp.Path), value is null ? args : [.. args, value]);
        Assert.AreEqual(2, scan.ExitCode, scan.Error);
        Assert.AreEqual(string.Empty, scan.Output);
        Assert.IsFalse(string.IsNullOrWhiteSpace(scan.Error));
    }

    [TestMethod]
    [DataRow("scan-duplicates")]
    [DataRow("scan-conflicts")]
    public async Task HardLinkedPathsDoNotProduceWholeFileDuplicateCards(string command)
    {
        using var temp = new TempDirectory();
        var original = temp.WriteBytes("Mods/a.package", new DbpfFixtureBuilder().AddContent([1, 2], instanceLo: 1).Build());
        var alias = Path.Combine(temp.Path, "Mods", "b.package");
        Assert.IsTrue(CreateHardLink(alias, original, IntPtr.Zero),
            $"CreateHardLink failed: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        Assert.AreEqual(PhysicalFileIdentity.Read(original), PhysicalFileIdentity.Read(alias));
        var source = Path.GetDirectoryName(original)!;
        var desktop = await new DuplicateRunService(DuplicateScanner.CreateDefault()).RunAsync(new([new(source, "Mods")]));
        Assert.IsEmpty(desktop.Groups);

        var scan = await Run(new DuplicateSettingsStore(Path.Combine(temp.Path, "data")), command,
            "--source", source, "--json", "-", "--no-cache");

        Assert.AreNotEqual(2, scan.ExitCode, scan.Error);
        using var document = JsonDocument.Parse(scan.Output);
        Assert.IsFalse(document.RootElement.GetProperty("groups").EnumerateArray().Any(group => Read(group, "kind") == "duplicate"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string path, string existing, IntPtr securityAttributes);

    [TestMethod]
    [DataRow("scan-duplicates", "saved")]
    [DataRow("scan-conflicts", "saved")]
    [DataRow("scan-duplicates", "explicit")]
    [DataRow("scan-conflicts", "explicit")]
    [DataRow("scan-duplicates", "missing")]
    [DataRow("scan-conflicts", "missing")]
    public async Task MultipleSourcesUseSavedModsPriorityUnlessOverriddenOrMissing(string command, string rootCase)
    {
        using var temp = new TempDirectory();
        var content = new DbpfFixtureBuilder().AddContent([1, 2], instanceLo: 1).Build();
        var modsFile = temp.WriteBytes("Mods/a.package", content);
        var backupFile = temp.WriteBytes("Backup/deeper/copy/a.package", content);
        var mods = Path.GetDirectoryName(modsFile)!;
        var backup = Path.Combine(temp.Path, "Backup");
        var settings = new DuplicateSettingsStore(Path.Combine(temp.Path, "data"));
        settings.Update(current => current with { ModsRoot = rootCase == "missing" ? Path.Combine(temp.Path, "missing") : mods });
        var args = new[] { command, "--source", mods, "--source", backup, "--json", "-", "--no-cache" };

        var scan = await Run(settings, rootCase == "explicit" ? [.. args, "--mods-root", backup] : args);

        Assert.AreEqual(1, scan.ExitCode, scan.Error);
        using var document = JsonDocument.Parse(scan.Output);
        var group = document.RootElement.GetProperty("groups").EnumerateArray().Single(group => Read(group, "kind") == "duplicate");
        var kept = rootCase == "saved" ? modsFile : backupFile;
        Assert.AreEqual(kept, Read(group, "suggestedKeepPath"));
        CollectionAssert.AreEqual(new[] { rootCase == "saved" ? backupFile : modsFile },
            group.GetProperty("suggestedDeletePaths").EnumerateArray().Select(path => path.GetString()).ToArray());
        Assert.AreEqual(rootCase == "missing" ? Path.Combine(temp.Path, "missing") : mods, settings.Load()!.ModsRoot);
    }

    [TestMethod]
    [DataRow("scan-duplicates", "重复文件检测")]
    [DataRow("scan-conflicts", "冲突检测")]
    [DataRow("scan-scripts", "脚本检测")]
    [DataRow("check-health", "健康检查")]
    public async Task CanceledScanReturnsOneWithoutPublishingReports(string command, string operation)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var settings = new DuplicateSettingsStore(temp.Path);
        var json = Path.Combine(temp.Path, "report.json");
        var html = Path.Combine(temp.Path, "report.html");
        string[] args = [command, command == "check-health" ? "--mods-root" : "--source", mods, "--json", json];
        if (command == "scan-duplicates") args = [.. args, "--html", html];
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exit = await CliCommands.RunAsync(args, settings, output, error, cancellationToken: cancellation.Token);

        Assert.AreEqual(1, exit, error.ToString());
        StringAssert.Contains(error.ToString(), operation + "已取消");
        Assert.IsFalse(error.ToString().Contains("扫描目录", StringComparison.Ordinal));
        Assert.AreEqual("", output.ToString());
        Assert.IsFalse(File.Exists(json));
        Assert.IsFalse(File.Exists(html));
    }

    [TestMethod]
    public async Task CancellationDuringConflictGroupingDiscardsStagedHashesAndStdout()
    {
        using var temp = new TempDirectory();
        var mods = CreateFilterFixture(temp);
        var settings = new DuplicateSettingsStore(temp.Path);
        using var output = new StringWriter();
        using var cancellation = new CancellationTokenSource();
        using var error = new CancelOnGroupingWriter(cancellation);

        var exit = await CliCommands.RunAsync(["scan-conflicts", "--source", mods, "--json", "-"],
            settings, output, error, cancellationToken: cancellation.Token);

        Assert.IsTrue(cancellation.IsCancellationRequested);
        Assert.AreEqual(1, exit);
        Assert.AreEqual("", output.ToString());
        StringAssert.Contains(error.ToString(), "冲突检测已取消");
        Assert.IsFalse(error.ToString().Contains("组结果", StringComparison.Ordinal));
        var cache = new SqliteSha256Cache(SqliteSha256Cache.DatabasePath(settings.DataDirectory));
        var first = Path.Combine(mods, "a.package");
        Assert.IsNull(cache.GetSha256(first, new PhysicalFileSystemAccess().GetFileStamp(first)));
    }

    private sealed class CancelOnGroupingWriter(CancellationTokenSource cancellation) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.StartsWith("冲突分组规模", StringComparison.Ordinal) == true) cancellation.Cancel();
        }
    }

    [TestMethod]
    public async Task DuplicateCommandBypassesCacheOnRequestAndFallsBackForBadDatabase()
    {
        using var temp = new TempDirectory();
        var first = temp.WriteFile("Mods/a.package", "same");
        temp.WriteFile("Mods/b.package", "same");
        var settings = new DuplicateSettingsStore(temp.Path);
        var args = new[] { "scan-duplicates", "--source", Path.GetDirectoryName(first)!, "--json", "-" };
        var database = Path.Combine(settings.DataDirectory, "cache", "sha256.sqlite3");
        Assert.AreEqual(1, (await Run(settings, [.. args, "--no-cache"])).ExitCode);
        Assert.IsFalse(File.Exists(database));

        Assert.AreEqual(1, (await Run(settings, args)).ExitCode);
        var fileSystem = new PhysicalFileSystemAccess();
        var stamp = fileSystem.GetFileStamp(first);
        var cache = new SqliteSha256Cache(database);
        Assert.IsNotNull(cache.GetSha256(first, stamp));
        File.WriteAllText(first, "diff");
        File.SetLastWriteTimeUtc(first, stamp.LastWriteTimeUtc);
        Assert.AreEqual(stamp, fileSystem.GetFileStamp(first));
        Assert.AreEqual(1, (await Run(settings, args)).ExitCode);
        var uncached = await Run(settings, [.. args, "--no-cache"]);
        Assert.AreEqual(0, uncached.ExitCode);

        File.WriteAllText(database, "corrupt");
        var fallback = await Run(settings, args);
        Assert.AreEqual(uncached.ExitCode, fallback.ExitCode);
        Assert.AreEqual(uncached.Error, fallback.Error);
        var expected = JsonNode.Parse(uncached.Output)!.AsObject();
        var actual = JsonNode.Parse(fallback.Output)!.AsObject();
        foreach (var key in new[] { "startedAtUtc", "completedAtUtc" })
        {
            expected.Remove(key);
            actual.Remove(key);
        }
        Assert.IsTrue(JsonNode.DeepEquals(expected, actual));
        Assert.AreEqual("corrupt", File.ReadAllText(database));
    }

    [TestMethod]
    public async Task DuplicateCommandCommitsSuccessfulHashesDespiteSourceIssue()
    {
        using var temp = new TempDirectory();
        var first = temp.WriteFile("Mods/a.package", "same");
        temp.WriteFile("Mods/b.package", "same");
        var settings = new DuplicateSettingsStore(temp.Path);

        var scan = await Run(settings, "scan-duplicates", "--source", Path.GetDirectoryName(first)!,
            "--source", Path.Combine(temp.Path, "missing"), "--json", "-");

        using var json = JsonDocument.Parse(scan.Output);
        Assert.AreEqual(1, scan.ExitCode);
        Assert.AreEqual(1, json.RootElement.GetProperty("groupCount").GetInt32());
        Assert.IsTrue(json.RootElement.GetProperty("issueCount").GetInt32() > 0);
        var cache = new SqliteSha256Cache(Path.Combine(settings.DataDirectory, "cache", "sha256.sqlite3"));
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(first))),
            cache.GetSha256(first, new PhysicalFileSystemAccess().GetFileStamp(first)));
    }

    [TestMethod]
    [DataRow("stable", 1)]
    [DataRow("replaced", 2)]
    [DataRow("wrong-stamp", 2)]
    [DataRow("hash-failed", 2)]
    public async Task ConflictReportReusesOnlyCurrentSuccessfulWholeFileHashes(string scenario, int expectedReads)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var first = temp.WriteBytes("Mods/a.package", new DbpfFixtureBuilder().AddContent([1]).Build());
        var second = temp.WriteBytes("Mods/b.package", new DbpfFixtureBuilder().AddContent([2]).Build());
        var hasher = new CountingConflictHasher(first, scenario);
        var report = new CliScanReport("scan-conflicts", "argument", null, new HashSet<string>(),
            new([], [], null, "-", null, false, [], [], null, false, false, true),
            sizeObserved: _ =>
            {
                if (scenario != "replaced") return;
                var modified = File.GetLastWriteTimeUtc(first);
                File.Move(first, first + ".old");
                File.WriteAllBytes(first, new DbpfFixtureBuilder().AddContent([3]).Build());
                File.SetLastWriteTimeUtc(first, modified);
            }, fileHasher: hasher);
        await report.RunAsync([new("mods", mods)], null, []);
        using var json = JsonDocument.Parse(report.ToJson());
        var root = json.RootElement;
        Assert.AreEqual(1, report.ExitCode);
        Assert.AreEqual(scenario == "hash-failed" ? 1 : 2, root.GetProperty("hashedFileCount").GetInt32());
        var files = root.GetProperty("groups")[0].GetProperty("files").EnumerateArray()
            .ToDictionary(file => file.GetProperty("path").GetString()!, file => file.GetProperty("sha256").GetString());
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(second))), files[second]);
        if (scenario == "replaced")
        {
            Assert.IsNull(files[first]);
            Assert.AreEqual("report-file-version-changed", root.GetProperty("issues")[0].GetProperty("code").GetString());
        }
        else
        {
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(first))), files[first]);
            Assert.AreEqual(scenario == "hash-failed" ? 1 : 0, root.GetProperty("issueCount").GetInt32());
        }
        Assert.AreEqual(expectedReads, hasher.Calls[first]);
        Assert.AreEqual(1, hasher.Calls[second]);
    }

    private sealed class CountingConflictHasher(string first, string scenario) : IStableFileHasher
    {
        private readonly StableFileHasher hasher = new(new PhysicalFileSystemAccess());
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> Calls { get; } = new();

        public async Task<StableFileHash> HashAsync(string path, CancellationToken cancellationToken = default)
        {
            var count = Calls.AddOrUpdate(path, 1, (_, current) => current + 1);
            if (path == first && count == 1 && scenario == "hash-failed") throw new IOException("hash failed");
            var hash = await hasher.HashAsync(path, cancellationToken);
            return path == first && count == 1 && scenario == "wrong-stamp"
                ? new StableFileHash("stale", hash.Stamp with { Identity = null })
                : hash;
        }
    }

    [TestMethod]
    public async Task ConflictAndScriptCommandsMatchDesktopCardsAndListWholeFileHashes()
    {
        using var temp = new TempDirectory();
        var packagesRoot = temp.CreateDirectory("Mods", "Packages");
        var scriptsRoot = temp.CreateDirectory("Mods", "Scripts");
        var a = new DbpfFixtureBuilder().AddContent([1, 2], instanceLo: 1).AddContent([3], instanceLo: 2).Build();
        var b = new DbpfFixtureBuilder().AddContent([3, 4], instanceLo: 1)
            .AddContent([5, 6], instanceLo: 3).AddContent([7], instanceLo: 4).Build();
        var packagePath = temp.WriteBytes(@"Mods\Packages\a.package", a);
        var copyPath = temp.WriteBytes(@"Mods\Packages\a-copy.package", a);
        temp.WriteBytes(@"Mods\Packages\b.package", b);
        WriteScript(Path.Combine(scriptsRoot, "a.ts4script"), "x = 1");
        WriteScript(Path.Combine(scriptsRoot, "b.ts4script"), "x = 2");

        var settings = new DuplicateSettingsStore(temp.Path);
        var sources = new[] { new ScanSource("packages", packagesRoot), new ScanSource("scripts", scriptsRoot, Order: 1) };
        var physical = new PhysicalFileSystemAccess();
        var packages = await new PackageConflictScanner(physical, LlamaLogicPackageIndexReader.CreateDefault()).ScanAsync(new(sources));
        var contents = await new ResourceContentComparer(DbpfResourceContentHasher.CreateDefault()).CompareAsync(new(packages.Candidates));
        var scripts = await new ScriptModuleScanner(physical).ScanAsync(new(sources));
        var duplicates = await new DuplicateRunService(DuplicateScanner.CreateDefault())
            .RunAsync(new(sources.Select(source => new DuplicateRunSource(source.Path, source.Id)).ToArray()));
        var desktop = new ConflictResultSession();
        desktop.Replace(packages, contents, scripts, duplicates: duplicates);

        var conflicts = await Run(settings, "scan-conflicts", "--source", packagesRoot, "--source", scriptsRoot, "--json", "-");
        Assert.AreEqual(1, conflicts.ExitCode);
        StringAssert.Contains(conflicts.Error, "--source");
        using var conflictJson = JsonDocument.Parse(conflicts.Output);
        var root = conflictJson.RootElement;
        Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.IsFalse(string.IsNullOrEmpty(root.GetProperty("version").GetString()));
        Assert.AreEqual("argument", root.GetProperty("sourceOrigin").GetString());
        Assert.HasCount(2, root.GetProperty("sources").EnumerateArray().ToArray());
        CollectionAssert.AreEquivalent(desktop.Cards.Select(CardKey).ToArray(), root.GetProperty("groups").EnumerateArray().Select(GroupKey).ToArray());
        var resource = root.GetProperty("groups").EnumerateArray().Single(group => Read(group, "kind") == "resource_conflict");
        var resourceFiles = resource.GetProperty("files").EnumerateArray().ToArray();
        Assert.IsTrue(resourceFiles.Any(file => Read(file, "path") == packagePath));
        Assert.IsTrue(resourceFiles.Any(file => Read(file, "path") == copyPath));
        Assert.AreEqual(2, resourceFiles.Count(file => Read(file, "duplicateSha256") is not null));
        foreach (var file in root.GetProperty("groups").EnumerateArray().SelectMany(group => group.GetProperty("files").EnumerateArray()))
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Read(file, "path")!))), Read(file, "sha256"));

        var scriptScan = await Run(settings, "scan-scripts", "--source", scriptsRoot, "--json", "-");
        Assert.AreEqual(1, scriptScan.ExitCode);
        StringAssert.Contains(scriptScan.Error, "1 项异常");
        using var scriptJson = JsonDocument.Parse(scriptScan.Output);
        var scriptGroups = scriptJson.RootElement.GetProperty("groups").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(desktop.Cards.Where(card => card.Modules is not null).Select(CardKey).ToArray(),
            scriptGroups.Select(GroupKey).ToArray());
        CollectionAssert.AreEqual(new[] { "lib.other", "lib.shared" },
            scriptGroups.Single().GetProperty("modules").EnumerateArray().Select(module => Read(module, "moduleName")).ToArray());
    }

    [TestMethod]
    public async Task DuplicateCommandKeepsFixtureResultsAndReadsDesktopIgnoredFiles()
    {
        using var temp = new TempDirectory();
        var mods = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Duplicates", "Mods");
        var downloads = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Duplicates", "Downloads");
        var ignoredPath = Path.Combine(downloads, "椅子-copy.package");
        var settings = new DuplicateSettingsStore(temp.Path);
        new FileManagementStore(settings.DataDirectory).Update(data => data with { Ignored = [new(ignoredPath, 0, DateTime.UtcNow)] });
        var args = new[] { "scan-duplicates", "--source", mods, "--source", downloads, "--mods-root", mods,
            "--extension", ".package", "--json", "-" };

        foreach (var hide in new[] { false, true })
        {
            var scan = await Run(settings, hide ? [.. args, "--hide-ignored"] : args);
            Assert.AreEqual(1, scan.ExitCode);
            using var document = JsonDocument.Parse(scan.Output);
            var root = document.RootElement;
            Assert.AreEqual(!hide, root.GetProperty("complete").GetBoolean());
            Assert.AreEqual(0, root.GetProperty("omittedGroupCount").GetInt32());
            Assert.AreEqual(1, root.GetProperty("ignoredCount").GetInt32());
            Assert.AreEqual(3, root.GetProperty("discoveredFileCount").GetInt32());
            var group = root.GetProperty("groups").EnumerateArray().Single();
            Assert.AreEqual("risk", Read(group, "severity"));
            var files = group.GetProperty("files").EnumerateArray().ToArray();
            Assert.HasCount(hide ? 1 : 2, files);
            Assert.AreEqual(hide ? 0 : 1, files.Count(file => file.GetProperty("ignored").GetBoolean()));
            Assert.AreEqual(hide ? 0 : 1, group.GetProperty("suggestedDeletePaths").GetArrayLength());
            Assert.IsTrue(files.All(file => Read(file, "sha256")?.Length == 64));
        }

        var jsonPath = Path.Combine(temp.Path, "report.json");
        var htmlPath = Path.Combine(temp.Path, "report.html");
        var fileArgs = args[..^2].Concat(["--json", jsonPath, "--html", htmlPath]).ToArray();
        var report = await Run(settings, fileArgs);
        Assert.AreEqual(1, report.ExitCode);
        using var writtenJson = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.AreEqual(1, writtenJson.RootElement.GetProperty("groupCount").GetInt32());
        StringAssert.Contains(File.ReadAllText(htmlPath), "<!doctype html>");
        Assert.IsNull(settings.Load());
    }

    [TestMethod]
    public async Task ConfigAndFindModsUseDesktopRulesAndPreserveEditsFromAnOpenWindow()
    {
        using var temp = new SettingsViewModelTests.Scenario();
        var documents = temp.Folder("Documents");
        var fallback = temp.Folder("Documents", "Electronic Arts", "The Sims 4", "Mods");
        var next = temp.Folder("新 Mods");
        var tray = temp.Folder("Tray");
        var missing = Path.Combine(temp.Root, "missing");
        var initial = await RunWithDocuments(temp.Store, documents, "find-mods");
        Assert.AreEqual(0, initial.ExitCode);
        StringAssert.Contains(initial.Output, fallback);

        temp.Store.Save(new(fallback, [new(tray, false), new(missing, true)]));
        var model = temp.Model(new SettingsViewModelTests.Picker(tray));
        var settingsPath = Path.Combine(temp.Store.DataDirectory, "duplicate-settings.json");
        var before = File.ReadAllText(settingsPath);
        Assert.AreEqual(2, (await Run(temp.Store, "config", "set-mods", missing)).ExitCode);
        Assert.AreEqual(before, File.ReadAllText(settingsPath));
        var show = await Run(temp.Store, "config", "show");
        StringAssert.Contains(show.Output, $"停用 · {tray}（存在）");
        StringAssert.Contains(show.Output, $"启用 · {missing}（不存在或不可访问）");

        Assert.AreEqual(0, (await Run(temp.Store, "config", "set-mods", next)).ExitCode);
        Assert.HasCount(2, temp.Store.Load()!.Sources);
        var found = await RunWithDocuments(temp.Store, documents, "find-mods");
        StringAssert.Contains(found.Output, $"设置中的 Mods：{next}");
        Assert.AreEqual(fallback, model.ModsRoot);
        model.ChangeTrayRootCommand.Execute(null);
        Assert.AreEqual(next, model.ModsRoot);
        Assert.AreEqual(next, temp.Store.Load()!.ModsRoot);
        Assert.AreEqual(tray, temp.Store.Load()!.TrayRoot);
        Assert.AreEqual(fallback, model.Sources.Single().Path);
        Assert.AreEqual(fallback, model.ConflictSources.Single().Path);
        Assert.AreEqual(0, (await Run(temp.Store, "config", "set-mods", fallback)).ExitCode);
        model.RefreshSavedFolders();
        Assert.AreEqual(fallback, model.ModsRoot);
        Assert.AreEqual(0, (await Run(temp.Store, "config", "set-mods", next)).ExitCode);

        var scan = await RunWithDocuments(temp.Store, documents, "scan-duplicates", "--json", "-");
        Assert.AreEqual(0, scan.ExitCode);
        using var document = JsonDocument.Parse(scan.Output);
        Assert.AreEqual("settings", Read(document.RootElement, "sourceOrigin"));
        StringAssert.Contains(Read(document.RootElement, "notice")!, "来自已保存的设置");
        Assert.AreEqual(next, Read(document.RootElement.GetProperty("sources").EnumerateArray().Single(), "path"));
        var saved = File.ReadAllText(settingsPath);
        Assert.AreEqual(0, (await Run(temp.Store, "scan-scripts", "--source", tray, "--json", "-")).ExitCode);
        Assert.AreEqual(saved, File.ReadAllText(settingsPath));
    }

    [TestMethod]
    [DataRow("Sims4ModSieve")]
    [DataRow("Sim4ModSieve")]
    [DataRow("Sims4ModDoctor")]
    public async Task ChangingDefaultModsPreservesSavedHashConcurrency(string settingsDirectory)
    {
        using var temp = new SettingsViewModelTests.Scenario();
        var mods = temp.Folder("Mods");
        var settingsFile = Path.Combine(temp.Folder(settingsDirectory), "duplicate-settings.json");
        const string savedJson = """{"ModsRoot":null,"Sources":[],"HashConcurrency":4}""";
        File.WriteAllText(settingsFile, savedJson);

        var model = temp.Model();
        Assert.AreEqual(DuplicateHashConcurrency.Four, model.DuplicateHashConcurrency);
        Assert.AreEqual(0, (await Run(temp.Store, "config", "set-mods", mods)).ExitCode);

        var saved = temp.Store.Load()!;
        Assert.AreEqual(mods, saved.ModsRoot);
        Assert.AreEqual(DuplicateHashConcurrency.Four, saved.HashConcurrency);
        if (settingsDirectory != "Sims4ModSieve")
            Assert.AreEqual(savedJson, File.ReadAllText(settingsFile));

        model.DuplicateHashConcurrency = DuplicateHashConcurrency.Eight;
        Assert.AreEqual(mods, model.ModsRoot);
        Assert.AreEqual(mods, temp.Store.Load()!.ModsRoot);
        Assert.AreEqual(DuplicateHashConcurrency.Eight, temp.Store.Load()!.HashConcurrency);
    }

    [TestMethod]
    public async Task MissingAndInvalidInputsKeepStdoutCleanAndProtectExistingFiles()
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        var mods = temp.CreateDirectory("Mods");
        var documents = temp.CreateDirectory("Documents");
        var missing = await RunWithDocuments(settings, documents, "find-mods");
        Assert.AreEqual(1, missing.ExitCode);
        StringAssert.Contains(missing.Error, "未找到");
        var noSource = await RunWithDocuments(settings, documents, "scan-scripts", "--json", "-");
        Assert.AreEqual(2, noSource.ExitCode);
        Assert.AreEqual(string.Empty, noSource.Output);
        StringAssert.Contains(noSource.Error, "config set-mods");

        var damaged = temp.WriteFile(@"Sims4ModSieve\duplicate-settings.json", "{invalid");
        foreach (var args in new[] { new[] { "config", "show" }, new[] { "config", "set-mods", mods },
            new[] { "find-mods" }, new[] { "scan-conflicts", "--json", "-" } })
        {
            var result = await Run(settings, args);
            Assert.AreEqual(4, result.ExitCode);
            Assert.AreEqual(string.Empty, result.Output);
            StringAssert.Contains(result.Error, "设置格式无效");
            Assert.AreEqual("{invalid", File.ReadAllText(damaged));
        }

        var badArchive = temp.WriteFile(@"Mods\broken.ts4script", "not a zip");
        var incomplete = await Run(settings, "scan-scripts", "--source", mods, "--source", Path.Combine(temp.Path, "absent"), "--json", "-");
        Assert.AreEqual(1, incomplete.ExitCode);
        using var document = JsonDocument.Parse(incomplete.Output);
        var root = document.RootElement;
        Assert.AreEqual(1, root.GetProperty("sources").GetArrayLength());
        var issues = root.GetProperty("issues").EnumerateArray().ToArray();
        Assert.IsTrue(issues.Any(issue => Read(issue, "severity") == "incomplete"));
        Assert.IsTrue(issues.Any(issue => Read(issue, "severity") == "abnormal" && Read(issue, "path") == badArchive));
        Assert.AreEqual(2, (await Run(settings, "scan-scripts", "--source", mods, "--json", badArchive)).ExitCode);
        Assert.AreEqual("not a zip", File.ReadAllText(badArchive));
    }

    [TestMethod]
    [DataRow("scan-duplicates")]
    [DataRow("scan-conflicts")]
    [DataRow("scan-scripts")]
    [DataRow("check-health")]
    public async Task UnwritableReportReturnsExecutionFailureWithoutStdout(string command)
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var blocker = temp.WriteFile("blocked", "keep");
        var reportPath = Path.Combine(blocker, "report.json");
        var args = new[] { command, command == "check-health" ? "--mods-root" : "--source", mods, "--json", reportPath };

        var result = await Run(new DuplicateSettingsStore(temp.Path), args);

        Assert.AreEqual(4, result.ExitCode, result.Error);
        Assert.AreEqual(string.Empty, result.Output);
        StringAssert.Contains(result.Error, blocker);
        Assert.IsFalse(File.Exists(reportPath));
        Assert.AreEqual("keep", File.ReadAllText(blocker));
    }

    [TestMethod]
    [DataRow("config", "show")]
    [DataRow("find-mods", null)]
    [DataRow("scan-scripts", null)]
    [DataRow("check-health", null)]
    public async Task UnreadableSettingsReturnExecutionFailureWithoutStdout(string command, string? operand)
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        settings.Save(new(temp.CreateDirectory("Mods"), []));
        var settingsPath = Path.Combine(settings.DataDirectory, "duplicate-settings.json");
        using var locked = File.Open(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await Run(settings, operand is null ? [command] : [command, operand]);

        Assert.AreEqual(4, result.ExitCode, result.Error);
        Assert.AreEqual(string.Empty, result.Output);
        StringAssert.Contains(result.Error, settingsPath);
    }

    [TestMethod]
    public async Task UnreadableScriptStillWritesReportAndReturnsFindings()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var path = Path.Combine(mods, "locked.ts4script");
        WriteScript(path, "x = 1");
        WriteScript(Path.Combine(mods, "readable.ts4script"), "x = 2");
        using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await Run(new DuplicateSettingsStore(temp.Path), "scan-scripts", "--source", mods, "--json", "-");

        Assert.AreEqual(1, result.ExitCode, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        Assert.IsTrue(document.RootElement.GetProperty("issues").EnumerateArray()
            .Any(issue => Read(issue, "path") == path && Read(issue, "severity") == "incomplete"));
    }

    [TestMethod]
    public async Task CommandHelpAndGuideExposeTheReadOnlyWorkflow()
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        foreach (var args in new[] { new[] { "--help" }, new[] { "scan-conflicts", "--help" }, new[] { "check-health", "--help" }, new[] { "config", "set-mods", "--help" } })
        {
            var help = await Run(settings, args);
            Assert.AreEqual(0, help.ExitCode);
            StringAssert.StartsWith(help.Output, "AI 助手请先运行 `guide`");
            StringAssert.Contains(help.Output, "退出码");
            StringAssert.Contains(help.Output, "4 命令未能执行完");
        }
        var duplicateHelp = await Run(settings, "scan-duplicates", "--help");
        Assert.AreEqual(0, duplicateHelp.ExitCode);
        StringAssert.Contains(duplicateHelp.Output, "省略 --json");
        StringAssert.Contains(duplicateHelp.Output, "自动在当前目录生成 HTML");
        foreach (var command in new[] { "scan-duplicates", "scan-conflicts" })
        {
            var help = await Run(settings, command, "--help");
            StringAssert.Contains(help.Output, "--mods-root <目录>");
            StringAssert.Contains(help.Output, "已保存且存在的默认 Mods");
        }

        var guide = await Run(settings, "guide");
        Assert.AreEqual(0, guide.ExitCode);
        StringAssert.Contains(guide.Output, "所有文件操作都通过 Sieve 的命令执行");
        StringAssert.Contains(guide.Output, "check-health --mods-root");
    }

    [TestMethod]
    [DataRow("scan-duplicates", "duplicate", "risk")]
    [DataRow("scan-conflicts", "resource_conflict", "abnormal")]
    [DataRow("scan-scripts", "script_collision", "abnormal")]
    public async Task SeverityAndKindFiltersSelectMatchingDetails(string command, string kind, string severity)
    {
        using var temp = new TempDirectory();
        var source = CreateFilterFixture(temp);
        var settings = new DuplicateSettingsStore(temp.Path);
        var baseline = await Run(settings, command, "--source", source, "--json", "-");
        using var full = JsonDocument.Parse(baseline.Output);
        Assert.IsTrue(full.RootElement.GetProperty("complete").GetBoolean());
        Assert.AreEqual(0, full.RootElement.GetProperty("omittedGroupCount").GetInt32());
        var fullGroups = full.RootElement.GetProperty("groups").EnumerateArray().ToArray();

        var scan = await Run(settings, command, "--source", source, "--json", "-",
            "--severity", severity, "--kind", kind);
        using var filtered = JsonDocument.Parse(scan.Output);
        var root = filtered.RootElement;
        var expected = fullGroups.Where(group => Read(group, "severity") == severity && Read(group, "kind") == kind).ToArray();
        Assert.IsNotEmpty(expected);
        Assert.IsFalse(root.GetProperty("complete").GetBoolean());
        CollectionAssert.AreEqual(expected.Select(GroupKey).ToArray(), root.GetProperty("groups").EnumerateArray().Select(GroupKey).ToArray());
        Assert.AreEqual(fullGroups.Length - expected.Length, root.GetProperty("omittedGroupCount").GetInt32());
        AssertFullSummaryUnchanged(full.RootElement, root);
        Assert.AreEqual(baseline.ExitCode, scan.ExitCode);
        CollectionAssert.AreEqual(new[] { severity }, root.GetProperty("filters").GetProperty("severity").EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { kind }, root.GetProperty("filters").GetProperty("kind").EnumerateArray().Select(item => item.GetString()).ToArray());

        var repeat = await Run(settings, command, "--source", source, "--json", "-",
            "--severity", "abnormal", "--severity", "risk", "--severity", "risk",
            "--kind", kind, "--kind", "read_incomplete", "--limit", "1");
        using var repeated = JsonDocument.Parse(repeat.Output);
        CollectionAssert.AreEqual(new[] { "abnormal", "risk" }, repeated.RootElement.GetProperty("filters").GetProperty("severity")
            .EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEqual(fullGroups.Where(group => Read(group, "kind") == kind && Read(group, "severity") is "abnormal" or "risk")
            .Take(1).Select(GroupKey).ToArray(), repeated.RootElement.GetProperty("groups").EnumerateArray().Select(GroupKey).ToArray());
        Assert.AreEqual(fullGroups.Length - 1, repeated.RootElement.GetProperty("omittedGroupCount").GetInt32());
        Assert.AreEqual(1, repeated.RootElement.GetProperty("filters").GetProperty("limit").GetInt32());
        AssertFullSummaryUnchanged(full.RootElement, repeated.RootElement);
    }

    [TestMethod]
    [DataRow("scan-duplicates", "risk", "-ＣＯＰＹ.package", 2)]
    [DataRow("scan-duplicates", "risk", "", 2)]
    [DataRow("scan-conflicts", "risk", "-ＣＯＰＹ.package", 2)]
    [DataRow("scan-conflicts", "abnormal", "-ＣＯＰＹ.package", 1)]
    [DataRow("scan-conflicts", "abnormal", "Ａ.ts4script", 1)]
    [DataRow("scan-conflicts", "risk", "missing", 0)]
    public async Task PathFilterKeepsWholeGroupsAndComposesWithSeverityAndLimit(
        string command, string severity, string query, int matchCount)
    {
        using var temp = new TempDirectory();
        var source = CreateFilterFixture(temp);
        temp.WriteBytes(@"Mods\broken.ts4script", [1, 2, 3]);
        var settings = new DuplicateSettingsStore(temp.Path);
        var args = new[] { command, "--source", source, "--json", "-", "--severity", severity };
        if (query.Length == 0) args = [.. args, "--extension", ".package"];
        var baseline = await Run(settings, args);
        using var full = JsonDocument.Parse(baseline.Output);
        var root = full.RootElement;
        var normalizedQuery = query switch
        {
            "-ＣＯＰＹ.package" => "-copy.package",
            "Ａ.ts4script" => "a.ts4script",
            _ => query,
        };
        var expected = root.GetProperty("groups").EnumerateArray().Where(group => group.GetProperty("files")
            .EnumerateArray().Any(file => Read(file, "path")!.Contains(normalizedQuery, StringComparison.Ordinal))).ToArray();
        Assert.AreEqual(matchCount, expected.Length);

        foreach (var limit in new[] { 1, 20 })
        {
            var scan = await Run(settings, [.. args, "--path-contains", query,
                "--limit", limit.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            using var document = JsonDocument.Parse(scan.Output);
            var filtered = document.RootElement;
            Assert.AreEqual(baseline.ExitCode, scan.ExitCode);
            AssertFullSummaryUnchanged(root, filtered);
            CollectionAssert.AreEqual(expected.Take(limit).Select(GroupKey).ToArray(),
                filtered.GetProperty("groups").EnumerateArray().Select(GroupKey).ToArray());
            Assert.AreEqual(Math.Min(expected.Length, limit), filtered.GetProperty("visibleGroupCount").GetInt32());
            Assert.AreEqual(root.GetProperty("groupCount").GetInt32() - Math.Min(expected.Length, limit),
                filtered.GetProperty("omittedGroupCount").GetInt32());
            Assert.AreEqual(root.GetProperty("issues").GetRawText(), filtered.GetProperty("issues").GetRawText());
            Assert.AreEqual(query, Read(filtered.GetProperty("filters"), "pathContains"));
            Assert.IsFalse(filtered.GetProperty("complete").GetBoolean());
        }
    }

    [TestMethod]
    public async Task PathKeywordsRankBeforeLimitAndPreserveNonmatchingMembers()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        temp.WriteBytes(@"Mods\a-alpha.package", [1]);
        temp.WriteBytes(@"Mods\a-peer.package", [1]);
        temp.WriteBytes(@"Mods\b-alpha.package", [2, 2]);
        temp.WriteBytes(@"Mods\b-beta.package", [2, 2]);
        temp.WriteBytes(@"Mods\c-alpha-beta.package", [3, 3, 3]);
        temp.WriteBytes(@"Mods\c-peer.package", [3, 3, 3]);
        var scan = await Run(new DuplicateSettingsStore(temp.Path), "scan-duplicates", "--source", source, "--json", "-",
            "--path-contains", "alpha　ＢＥＴＡ", "--severity", "risk", "--limit", "2");
        using var document = JsonDocument.Parse(scan.Output);
        var root = document.RootElement;
        Assert.AreEqual(1, scan.ExitCode);
        Assert.AreEqual(3, root.GetProperty("groupCount").GetInt32());
        Assert.AreEqual(2, root.GetProperty("visibleGroupCount").GetInt32());
        var groups = root.GetProperty("groups").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(new[] { "c-alpha-beta.package", "c-peer.package" }, Names(groups[0]));
        CollectionAssert.AreEquivalent(new[] { "b-alpha.package", "b-beta.package" }, Names(groups[1]));

        static string[] Names(JsonElement group) => group.GetProperty("files").EnumerateArray()
            .Select(file => Path.GetFileName(Read(file, "path"))!).ToArray();
    }

    [TestMethod]
    [DataRow("scan-duplicates")]
    [DataRow("scan-conflicts")]
    [DataRow("scan-scripts")]
    public async Task LimitsAndSummaryOnlyReportOmissionsWithoutChangingFindings(string command)
    {
        using var temp = new TempDirectory();
        var source = CreateFilterFixture(temp);
        var settings = new DuplicateSettingsStore(temp.Path);
        var baseline = await Run(settings, command, "--source", source, "--json", "-");
        using var full = JsonDocument.Parse(baseline.Output);
        var total = full.RootElement.GetProperty("groupCount").GetInt32();
        Assert.IsGreaterThan(1, total);
        foreach (var options in new[] { new[] { "--limit", "1" }, new[] { "--limit", "0" },
            new[] { "--summary-only" }, new[] { "--severity", "no_effect" }, new[] { "--limit", "1000" } })
        {
            var scan = await Run(settings, [command, "--source", source, "--json", "-", .. options]);
            using var filtered = JsonDocument.Parse(scan.Output);
            var root = filtered.RootElement;
            var listed = options is ["--limit", "1"] ? 1 : options is ["--limit", "1000"] ? total : 0;
            Assert.AreEqual(1, scan.ExitCode);
            Assert.IsFalse(root.GetProperty("complete").GetBoolean());
            Assert.AreEqual(listed, root.GetProperty("groups").GetArrayLength());
            Assert.AreEqual(listed, root.GetProperty("visibleGroupCount").GetInt32());
            Assert.AreEqual(total - listed, root.GetProperty("omittedGroupCount").GetInt32());
            StringAssert.Contains(scan.Error, $"还有 {total - listed} 组未列出");
            AssertFullSummaryUnchanged(full.RootElement, root);
            if (options is ["--summary-only"])
            {
                Assert.IsTrue(root.GetProperty("filters").GetProperty("summaryOnly").GetBoolean());
                Assert.AreEqual(0, root.GetProperty("issues").GetArrayLength());
                Assert.AreEqual(root.GetProperty("issueCount").GetInt32(), root.GetProperty("omittedIssueCount").GetInt32());
            }
        }
    }

    [TestMethod]
    [DataRow("scan-duplicates")]
    [DataRow("scan-conflicts")]
    [DataRow("scan-scripts")]
    public async Task FiltersOnEmptyResultsKeepSuccessfulExitCode(string command)
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        var scan = await Run(new DuplicateSettingsStore(temp.Path), command, "--source", source,
            "--json", "-", "--severity", "abnormal", "--limit", "0", "--summary-only");
        using var document = JsonDocument.Parse(scan.Output);
        var root = document.RootElement;
        Assert.AreEqual(0, scan.ExitCode);
        Assert.IsFalse(root.GetProperty("complete").GetBoolean());
        Assert.AreEqual(0, root.GetProperty("groupCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("omittedGroupCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("issueCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("omittedIssueCount").GetInt32());
    }

    [TestMethod]
    [DataRow("scan-duplicates")]
    [DataRow("scan-conflicts")]
    public async Task SummaryOnlyKeepsFullCountsWhenNoPathMatches(string command)
    {
        using var temp = new TempDirectory();
        var source = CreateFilterFixture(temp);
        var settings = new DuplicateSettingsStore(temp.Path);
        var baseline = await Run(settings, command, "--source", source, "--json", "-");
        var scan = await Run(settings, command, "--source", source, "--json", "-",
            "--summary-only", "--path-contains", "no-such-mod-in-fixture");
        Assert.AreEqual(1, baseline.ExitCode);
        Assert.AreEqual(baseline.ExitCode, scan.ExitCode);
        using var full = JsonDocument.Parse(baseline.Output);
        using var summary = JsonDocument.Parse(scan.Output);
        var root = summary.RootElement;
        AssertFullSummaryUnchanged(full.RootElement, root);
        Assert.IsGreaterThan(0, root.GetProperty("groupCount").GetInt32());
        Assert.AreEqual(root.GetProperty("groupCount").GetInt32(), root.GetProperty("omittedGroupCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("groups").GetArrayLength());
    }

    [TestMethod]
    public async Task ScriptSummaryStillReportsWholeFileHashFailures()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        var first = Path.Combine(source, "a.ts4script");
        WriteScript(first, "x = 1");
        WriteScript(Path.Combine(source, "b.ts4script"), "x = 2");
        var report = new CliScanReport("scan-scripts", "argument", null, new HashSet<string> { first },
            new([], [], null, "-", null, true, [], [], null, false, true, true),
            fileHasher: new CountingConflictHasher(first, "hash-failed"));
        await report.RunAsync([new("mods", source)], null, []);
        using var summary = JsonDocument.Parse(report.ToJson());
        var root = summary.RootElement;
        Assert.AreEqual(1, report.ExitCode);
        Assert.AreEqual(1, root.GetProperty("groupCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("ignoredCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("issueCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("omittedIssueCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("incompleteCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("groups").GetArrayLength());
        Assert.AreEqual(0, root.GetProperty("issues").GetArrayLength());
    }

    [TestMethod]
    public async Task ConflictJsonAddsTypeNamesAlongsideOriginalResourceKeys()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        DbpfFixtureBuilder Package(byte value) => new DbpfFixtureBuilder()
            .AddContent([value], type: 0x545AC67A, instanceLo: 1)
            .AddContent([value], type: 0x545AC67A, instanceLo: 2)
            .AddContent([value], type: 0x1CC04273, instanceLo: 3);
        temp.WriteBytes("Mods/a.package", Package(1).Build());
        temp.WriteBytes("Mods/b.package", Package(2).Build());

        var scan = await Run(new DuplicateSettingsStore(temp.Path), "scan-conflicts", "--source", source, "--json", "-");
        Assert.AreEqual(1, scan.ExitCode);
        using var document = JsonDocument.Parse(scan.Output);
        var group = document.RootElement.GetProperty("groups").EnumerateArray().Single();
        var keys = group.GetProperty("resourceKeys").EnumerateArray().Select(key => key.GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "545AC67A:00000000:0000000000000001",
            "545AC67A:00000000:0000000000000002", "1CC04273:00000000:0000000000000003" }, keys);
        Assert.AreEqual(3, group.GetProperty("resourceKeyCount").GetInt32());
        Assert.AreEqual(2, group.GetProperty("files").GetArrayLength());
        Assert.AreEqual(3, group.GetProperty("relations")[0].GetProperty("differentResourceCount").GetInt32());
        var types = group.GetProperty("resourceTypes").EnumerateArray()
            .ToDictionary(type => type.GetProperty("type").GetString()!, type => type.GetProperty("typeName").GetString());
        Assert.AreEqual(2, types.Count);
        Assert.AreEqual("WorldMap（0x1CC04273）", types["0x1CC04273"]);
        Assert.AreEqual("数据表（SimData）", types["0x545AC67A"]);
    }

    [TestMethod]
    public async Task ResourceKeyOmissionKeepsCountsAndOtherGroupDetails()
    {
        using var temp = new TempDirectory();
        var source = CreateFilterFixture(temp);
        var settings = new DuplicateSettingsStore(temp.Path);
        var baseline = await Run(settings, "scan-conflicts", "--source", source, "--json", "-");
        var scan = await Run(settings, "scan-conflicts", "--source", source, "--json", "-", "--omit-resource-keys");
        using var full = JsonDocument.Parse(baseline.Output);
        using var filtered = JsonDocument.Parse(scan.Output);
        var root = filtered.RootElement;
        Assert.AreEqual(baseline.ExitCode, scan.ExitCode);
        AssertFullSummaryUnchanged(full.RootElement, root);
        Assert.IsFalse(root.GetProperty("complete").GetBoolean());
        Assert.IsTrue(root.GetProperty("filters").GetProperty("omitResourceKeys").GetBoolean());
        Assert.AreEqual(0, root.GetProperty("omittedGroupCount").GetInt32());
        StringAssert.Contains(scan.Error, "未展开 resourceKeys");
        var groups = root.GetProperty("groups").EnumerateArray().ToArray();
        Assert.IsTrue(full.RootElement.GetProperty("groups").EnumerateArray().Any(group => group.TryGetProperty("resourceKeys", out _)));
        foreach (var original in full.RootElement.GetProperty("groups").EnumerateArray())
        {
            var actual = groups.Single(group => GroupKey(group) == GroupKey(original));
            Assert.IsFalse(actual.TryGetProperty("resourceKeys", out _));
            foreach (var property in original.EnumerateObject().Where(property => property.Name != "resourceKeys"))
                Assert.AreEqual(property.Value.GetRawText(), actual.GetProperty(property.Name).GetRawText());
            if (original.TryGetProperty("resourceKeys", out var keys))
                Assert.AreEqual(keys.GetArrayLength(), actual.GetProperty("resourceKeyCount").GetInt32());
        }
    }

    [TestMethod]
    public async Task IssueFiltersAndSummaryOnlyPreserveReadProblemTotalsAndExitCode()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        temp.WriteFile(@"Mods\broken.ts4script", "not a zip");
        var absent = Path.Combine(temp.Path, "absent");
        var settings = new DuplicateSettingsStore(temp.Path);
        var baseline = await Run(settings, "scan-scripts", "--source", source, "--source", absent, "--json", "-");
        using var full = JsonDocument.Parse(baseline.Output);
        foreach (var options in new[] { new[] { "--kind", "damaged_file" }, new[] { "--severity", "incomplete" },
            new[] { "--kind", "damaged_file", "--kind", "read_incomplete" }, new[] { "--limit", "0" },
            new[] { "--summary-only" }, new[] { "--severity", "no_effect" } })
        {
            var scan = await Run(settings, ["scan-scripts", "--source", source, "--source", absent, "--json", "-", .. options]);
            using var filtered = JsonDocument.Parse(scan.Output);
            var root = filtered.RootElement;
            var expected = full.RootElement.GetProperty("issues").EnumerateArray().Where(issue => options switch
            {
                ["--kind", var kind] => Read(issue, "kind") == kind,
                ["--severity", var severity] => Read(issue, "severity") == severity,
                ["--summary-only"] => false,
                _ => true,
            }).ToArray();
            Assert.AreEqual(1, scan.ExitCode);
            AssertFullSummaryUnchanged(full.RootElement, root);
            CollectionAssert.AreEqual(expected.Select(issue => issue.GetRawText()).ToArray(),
                root.GetProperty("issues").EnumerateArray().Select(issue => issue.GetRawText()).ToArray());
            Assert.AreEqual(full.RootElement.GetProperty("issueCount").GetInt32() - expected.Length,
                root.GetProperty("omittedIssueCount").GetInt32());
        }
    }

    [TestMethod]
    public async Task HiddenIgnoredGroupsAlsoMarkOutputIncompleteAndKeepFullCounts()
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        var first = temp.WriteFile(@"Mods\first.package", "same");
        var second = temp.WriteFile(@"Mods\second.package", "same");
        var settings = new DuplicateSettingsStore(temp.Path);
        new FileManagementStore(settings.DataDirectory).Update(data => data with
        {
            Ignored = [new(first, 4, DateTime.UtcNow), new(second, 4, DateTime.UtcNow)],
        });
        var scan = await Run(settings, "scan-duplicates", "--source", source, "--json", "-", "--hide-ignored");
        using var document = JsonDocument.Parse(scan.Output);
        var root = document.RootElement;
        Assert.AreEqual(1, scan.ExitCode);
        Assert.IsFalse(root.GetProperty("complete").GetBoolean());
        Assert.IsTrue(root.GetProperty("filters").GetProperty("hideIgnored").GetBoolean());
        Assert.AreEqual(1, root.GetProperty("groupCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("groups").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("omittedGroupCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("severityCounts").GetProperty("risk").GetInt32());
        StringAssert.Contains(scan.Error, "还有 1 组未列出");
    }

    [TestMethod]
    [DataRow("scan-duplicates", "--omit-resource-keys", null)]
    [DataRow("scan-scripts", "--omit-resource-keys", null)]
    [DataRow("scan-scripts", "--path-contains", "MouthScale")]
    [DataRow("scan-duplicates", "--path-contains", null)]
    [DataRow("scan-duplicates", "--kind", "resource_conflict")]
    [DataRow("scan-duplicates", "--kind", "script_collision")]
    [DataRow("scan-duplicates", "--kind", "damaged_file")]
    [DataRow("scan-scripts", "--kind", "duplicate")]
    [DataRow("scan-scripts", "--kind", "bundle_containment")]
    [DataRow("scan-conflicts", "--kind", "unknown")]
    [DataRow("scan-conflicts", "--severity", "unknown")]
    [DataRow("scan-conflicts", "--severity", null)]
    [DataRow("scan-conflicts", "--kind", null)]
    [DataRow("scan-conflicts", "--limit", null)]
    [DataRow("scan-conflicts", "--limit", "-1")]
    [DataRow("scan-conflicts", "--limit", "1.5")]
    [DataRow("scan-conflicts", "--limit", "2147483648")]
    public async Task InvalidOrInapplicableOutputOptionsReturnParameterError(string command, string option, string? value)
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        var settings = new DuplicateSettingsStore(temp.Path);
        var args = new[] { command, "--source", source, "--json", "-", option };
        var scan = await Run(settings, value is null ? args : [.. args, value]);
        Assert.AreEqual(2, scan.ExitCode);
        Assert.AreEqual(string.Empty, scan.Output);
        StringAssert.Contains(scan.Error, option);
        Assert.IsFalse(scan.Error.Contains("正在扫描", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("--severity", "risk")]
    [DataRow("--kind", "duplicate")]
    [DataRow("--limit", "1")]
    [DataRow("--path-contains", "MouthScale")]
    [DataRow("--summary-only", null)]
    public async Task HtmlAndOutputFiltersAreRejectedBeforeWritingReports(string option, string? value)
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        var json = Path.Combine(temp.Path, "report.json");
        var html = Path.Combine(temp.Path, "report.html");
        var args = new[] { "scan-duplicates", "--source", source, "--json", json, "--html", html, option };
        var scan = await Run(new DuplicateSettingsStore(temp.Path), value is null ? args : [.. args, value]);
        Assert.AreEqual(2, scan.ExitCode);
        StringAssert.Contains(scan.Error, "--html 不能");
        Assert.IsFalse(File.Exists(json));
        Assert.IsFalse(File.Exists(html));
    }

    [TestMethod, DoNotParallelize]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    public async Task DuplicateCommandOnlyGeneratesDefaultHtmlWithoutJsonOptionOrOutputFilters(
        bool explicitJson, bool filtered, bool expectHtml)
    {
        using var temp = new TempDirectory();
        var source = temp.CreateDirectory("Mods");
        temp.WriteFile("Mods/a.package", "first");
        temp.WriteFile("Mods/a-copy.package", "first");
        temp.WriteFile("Mods/b.package", "second");
        temp.WriteFile("Mods/b-copy.package", "second");
        var reports = temp.CreateDirectory("Reports");
        var path = Path.Combine(reports, "report.json");
        var args = new List<string> { "scan-duplicates", "--source", source };
        if (explicitJson) args.AddRange(["--json", path]);
        if (filtered) args.AddRange(["--limit", "1"]);

        var originalDirectory = Directory.GetCurrentDirectory();
        (int ExitCode, string Output, string Error) scan;
        try
        {
            Directory.SetCurrentDirectory(reports);
            scan = await Run(new DuplicateSettingsStore(temp.Path), [.. args]);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalDirectory);
        }

        Assert.AreEqual(1, scan.ExitCode);
        var json = Directory.GetFiles(reports, "*.json").Single();
        if (explicitJson)
        {
            Assert.AreEqual(path, json);
            Assert.AreEqual(string.Empty, scan.Output);
        }
        var summary = explicitJson ? scan.Error : scan.Output;
        StringAssert.Contains(summary, $"JSON：{json}");
        Assert.AreEqual(expectHtml, summary.Contains("HTML：", StringComparison.Ordinal));
        Assert.HasCount(expectHtml ? 1 : 0, Directory.GetFiles(reports, "*.html"));
        using var document = JsonDocument.Parse(File.ReadAllText(json));
        Assert.AreEqual(!filtered, document.RootElement.GetProperty("complete").GetBoolean());
        Assert.AreEqual(filtered ? 1 : 2, document.RootElement.GetProperty("groups").GetArrayLength());
    }

    private static string CreateFilterFixture(TempDirectory temp)
    {
        var source = temp.CreateDirectory("Mods");
        var first = new DbpfFixtureBuilder().AddContent([1, 2], instanceLo: 1).AddContent([3], instanceLo: 2).Build();
        var second = new DbpfFixtureBuilder().AddContent([3, 4], instanceLo: 1)
            .AddContent([5, 6], instanceLo: 3).AddContent([7], instanceLo: 4).Build();
        temp.WriteBytes(@"Mods\a.package", first);
        temp.WriteBytes(@"Mods\a-copy.package", first);
        temp.WriteBytes(@"Mods\b.package", second);
        temp.WriteBytes(@"Mods\b-copy.package", second);
        WriteScript(Path.Combine(source, "a.ts4script"), "x = 1");
        WriteScript(Path.Combine(source, "b.ts4script"), "x = 2");
        WriteScript(Path.Combine(source, "c.ts4script"), "x = 0", "other");
        WriteScript(Path.Combine(source, "d.ts4script"), "x = 0", "other");
        return source;
    }

    private static void AssertFullSummaryUnchanged(JsonElement full, JsonElement filtered)
    {
        foreach (var field in new[] { "discoveredFileCount", "hashedFileCount", "ignoredCount", "incompleteCount",
            "abnormalCount", "groupCount", "severityCounts", "issueCount", "duplicateFileCount", "reclaimableBytes" })
            Assert.AreEqual(full.GetProperty(field).GetRawText(), filtered.GetProperty(field).GetRawText(), field);
    }

    private static void WriteScript(string path, string content, string topLevel = "lib")
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry($"{topLevel}/shared.py").Open()))
            writer.Write(content);
        using var other = new StreamWriter(zip.CreateEntry($"{topLevel}/other.py").Open());
        other.Write("x = 0");
    }

    private static string CardKey(ConflictCard card)
    {
        var kind = card.Type switch
        {
            "override" => "resource_conflict",
            "collection" => "bundle_containment",
            "suspected" => "suspected_same_mod",
            "duplicates" => "duplicate",
            "script-duplicate" => "script_duplicate",
            _ => "script_collision",
        };
        var severity = card.Priority switch
        {
            ConflictPairPriority.NeedsReview => "abnormal",
            ConflictPairPriority.CanOrganize => "risk",
            _ => "incomplete",
        };
        var certainty = card.Type == "suspected" || severity == "incomplete" ? "possible" : "confirmed";
        return Key(kind, severity, certainty, card.Files.Select(file => file.Path));
    }

    private static string GroupKey(JsonElement group) => Key(Read(group, "kind")!, Read(group, "severity")!, Read(group, "certainty")!,
        group.GetProperty("files").EnumerateArray().Select(file => Read(file, "path")!));

    private static string Key(string kind, string severity, string certainty, IEnumerable<string> paths) =>
        $"{kind}/{severity}/{certainty}/{string.Join('|', paths.Order(StringComparer.OrdinalIgnoreCase))}";

    private static string? Read(JsonElement element, string key) => element.GetProperty(key).GetString();

    private static Task<(int ExitCode, string Output, string Error)> Run(DuplicateSettingsStore settings, params string[] args) =>
        RunWithDocuments(settings, null, args);

    private static async Task<(int ExitCode, string Output, string Error)> RunWithDocuments(DuplicateSettingsStore settings,
        string? documents, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliCommands.RunAsync(args, settings, output, error, documents);
        return (exit, output.ToString(), error.ToString());
    }
}
