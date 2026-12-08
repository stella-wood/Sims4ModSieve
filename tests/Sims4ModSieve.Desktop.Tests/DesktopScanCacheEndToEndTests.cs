using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class DesktopScanCacheEndToEndTests
{
    [TestMethod]
    public Task ConflictScanPersistsCacheReusesResourcesAndReparsesChangedPackage() => WpfTestHost.RunAsync(async () =>
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        var settingsRoot = temp.CreateDirectory("Settings");
        var settings = new DuplicateSettingsStore(settingsRoot);
        settings.Save(new(mods, []));
        var cacheDirectory = temp.CreateDirectory("ScanCache");
        var documents = temp.CreateDirectory("Documents");
        var first = temp.WriteBytes("Mods/a.package", Package(1, "same"u8.ToArray()));
        var changed = temp.WriteBytes("Mods/b.package", File.ReadAllBytes(first));
        var third = temp.WriteBytes("Mods/c.package", Package(2, "first"u8.ToArray()));
        var fourth = temp.WriteBytes("Mods/d.package", Package(2, "other"u8.ToArray()));

        // 每次重建 ViewModel 和扫描服务，命中必须来自已提交的 SQLite 数据。
        async Task<MainWindowViewModel> ScanAsync()
        {
            var model = new MainWindowViewModel(new DuplicateRunService(DuplicateScanner.CreateDefault()),
                new FolderPickerService(), new DuplicateSettingsStore(settingsRoot),
                settingsSupport: new SettingsSupportService(settingsRoot, documents),
                scanCacheDirectory: cacheDirectory);
            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("basic");
            Assert.IsTrue(model.StartConflictScanCommand.CanExecute(null));
            await model.StartConflictScanCommand.ExecuteAsync();
            await model.ConflictRowsRefreshTask;
            Assert.AreEqual("complete", model.ConflictRunState, model.ConflictStatus);
            Assert.IsFalse(model.IsBusy);
            Assert.AreEqual(0, model.ConflictProblems.Count);
            Assert.AreEqual(0, model.ConflictRangeProblems.Count);
            return model;
        }

        var cold = await ScanAsync();
        Assert.AreEqual(2, cold.ConflictResources.Count);
        AssertPair(cold, first, changed, identical: 1, different: 0);
        AssertPair(cold, third, fourth, identical: 0, different: 1);
        var duplicate = cold.ConflictRows.Single(row => row.Kind == ConflictRowKind.Duplicate);
        CollectionAssert.AreEquivalent(new[] { first, changed }, duplicate.SelectionFiles.Select(file => file.Path).ToArray());
        Assert.AreEqual(4L, ResourceReads(cold));

        var database = SqliteSha256Cache.DatabasePath(cacheDirectory);
        Assert.IsTrue(File.Exists(database), "桌面扫描必须创建实际的 SQLite 缓存文件。");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // 缓存表使用产品代码注册的排序规则，测试连接未注册，故只核对表已建好。
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table'";
            Assert.IsGreaterThan(0L, (long)command.ExecuteScalar()!, "SQLite 缓存文件里应已建表。");
        }

        var warm = await ScanAsync();
        CollectionAssert.AreEqual(ResultSnapshot(cold), ResultSnapshot(warm));
        // 读取条目由真实资源读取器计数；完整结果仍在，但零读取说明复用了资源哈希。
        Assert.AreEqual(0L, ResourceReads(warm), warm.LatestScanTiming);

        var originalStamp = new PhysicalFileSystemAccess().GetFileStamp(changed);
        File.WriteAllBytes(changed, Package(1, "diff"u8.ToArray()));
        // 保持大小不变，明确推进修改时间，避免依赖文件系统时钟精度或等待。
        File.SetLastWriteTimeUtc(changed, originalStamp.LastWriteTimeUtc.AddSeconds(2));
        Assert.AreEqual(originalStamp.Length, new FileInfo(changed).Length);

        var updated = await ScanAsync();
        Assert.AreEqual(1L, ResourceReads(updated), updated.LatestScanTiming);
        Assert.AreEqual(2, updated.ConflictResources.Count);
        AssertPair(updated, first, changed, identical: 0, different: 1);
        AssertPair(updated, third, fourth, identical: 0, different: 1);
        Assert.IsFalse(updated.ConflictRows.Any(row => row.Kind == ConflictRowKind.Duplicate));
        Assert.AreEqual(2, updated.ConflictRows.Count(row => row.Depth == 0 && row.Kind == ConflictRowKind.Resource));
        Assert.IsNull(new SqliteSha256Cache(database).GetSha256(changed, originalStamp),
            "提交新文件版本后，旧文件版本的整文件哈希应已失效。");
    });

    private static byte[] Package(uint instance, byte[] content) =>
        new DbpfFixtureBuilder().AddContent(content, instanceLo: instance).Build();

    private static void AssertPair(MainWindowViewModel model, string first, string second, int identical, int different)
    {
        var pair = model.ConflictResources.Single(pair =>
            pair.FirstPath == first && pair.SecondPath == second || pair.FirstPath == second && pair.SecondPath == first);
        Assert.AreEqual(identical, pair.IdenticalResourceCount);
        Assert.AreEqual(different, pair.DifferentResourceCount);
        Assert.AreEqual(0, pair.IncompleteResourceCount);
    }

    private static long ResourceReads(MainWindowViewModel model)
    {
        var stage = model.LatestScanTiming.Split('\n').Single(line =>
            line.StartsWith("资源内容 · 复核索引、读取、解压和哈希：", StringComparison.Ordinal));
        var count = stage.Split('；').Single(field => field.StartsWith("读取条目=", StringComparison.Ordinal));
        return long.Parse(count["读取条目=".Length..], CultureInfo.InvariantCulture);
    }

    private static string[] ResultSnapshot(MainWindowViewModel model) => model.ConflictResources.Select(pair =>
            $"{pair.FirstPath}|{pair.SecondPath}|{pair.IdenticalResourceCount}|{pair.DifferentResourceCount}|{pair.IncompleteResourceCount}")
        .Concat(model.ConflictRows.Where(row => row.Depth == 0).Select(row =>
            $"{row.Kind}|{row.Key}|{row.GroupIndex}|{string.Join('|', row.SelectionFiles.Select(file => file.Path).Order(StringComparer.Ordinal))}"))
        .Order(StringComparer.Ordinal).ToArray();
}
