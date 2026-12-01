using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class WindowsRecycleBinIntegrationTests
{
    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task NestedEmptyDirectoryRoundTripsExactRecycleEntryAndRejectsRestoreCollisions()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        var temp = new Sims4ModSieve.Core.Tests.TempDirectory();
        var parent = temp.CreateDirectory("父目录");
        var path = Path.Combine(parent, "中文空文件夹");
        Directory.CreateDirectory(Path.Combine(path, "里面", "仍为空"));
        var identity = PhysicalFileIdentity.ReadDirectory(path);
        Assert.IsNotNull(identity);
        var adapter = new WindowsRecycleBinAdapter();
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, new PhysicalFileMetadataAccess(), store);
        try
        {
            var deleted = await service.DeleteAsync(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(path, identity)], []));
            Assert.AreEqual(0, deleted.Failures.Count, string.Join("\n", deleted.Failures));
            Assert.IsFalse(Directory.Exists(path));
            Assert.IsTrue(Directory.Exists(parent), "不向上清理父目录");
            var restarted = new FileActionService(adapter, new PhysicalFileMetadataAccess(), new FileManagementStore(temp.Path));
            var record = (await restarted.GetRecentlyDeletedAsync()).Files.Single();
            Assert.AreEqual(FileActionTargetKind.EmptyDirectory, record.Item.TargetKind);
            Assert.AreEqual(identity, record.Item.DirectoryIdentity);
            File.WriteAllText(path, "keep this file");
            var blocked = await restarted.RestoreDeletedAsync([record.Id]);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.AreEqual("keep this file", File.ReadAllText(path));
            File.Delete(path);
            Directory.CreateDirectory(path);
            var replacementIdentity = PhysicalFileIdentity.ReadDirectory(path);
            Assert.IsNotNull(replacementIdentity);
            Assert.AreNotEqual(identity, replacementIdentity);
            blocked = await restarted.RestoreDeletedAsync([record.Id]);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.IsFalse(Directory.EnumerateFileSystemEntries(path).Any(), "不合并回收站里的子目录");
            Assert.AreEqual(replacementIdentity, PhysicalFileIdentity.ReadDirectory(path));
            Assert.AreEqual(1, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
            Directory.Delete(path);
            blocked = await adapter.RestoreAsync([record.Item with { DirectoryIdentity = replacementIdentity }]);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.IsFalse(Directory.Exists(path), "记录的目录身份不匹配时，原回收站条目必须保留");
            Assert.AreEqual(1, (await adapter.QueryAsync([record.Item])).PresentItems.Count);
            Directory.Delete(parent);
            blocked = await restarted.RestoreDeletedAsync([record.Id]);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.IsFalse(Directory.Exists(parent), "父目录缺失时不重建");
            Directory.CreateDirectory(parent);
            var restored = await restarted.RestoreDeletedAsync([record.Id]);
            Assert.AreEqual(0, restored.Failures.Count, string.Join("\n", restored.Failures));
            CollectionAssert.AreEqual(new[] { path }, restored.CompletedPaths.ToArray());
            Assert.IsTrue(Directory.Exists(Path.Combine(path, "里面", "仍为空")));
            Assert.AreEqual(identity, PhysicalFileIdentity.ReadDirectory(path), "原回收站条目移回，不重建目录");
            Assert.AreEqual(0, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
            Assert.AreEqual(1, (await adapter.QueryAsync([record.Item])).MissingItems.Count);
        }
        finally
        {
            // Recover only this test's entries; never touch unrelated recycle items.
            if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
            var recovered = true;
            foreach (var record in store.Load().Deleted)
            {
                var presence = await adapter.QueryAsync([record.Item]);
                if (presence.MissingItems.Count > 0) continue;
                if (presence.Failures.Count > 0) { recovered = false; continue; }
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(path)) Directory.Delete(path);
                var restored = await adapter.RestoreAsync([record.Item]);
                recovered &= restored.CompletedPaths.Contains(path, StringComparer.OrdinalIgnoreCase);
            }
            // If this provider cannot restore, retain the test history and parent for manual recovery.
            if (recovered) temp.Dispose();
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task CancelingSecondDirectoryCheckPreservesCompletedRecycleItems()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        var temp = new Sims4ModSieve.Core.Tests.TempDirectory();
        var first = temp.CreateDirectory("first");
        var second = temp.CreateDirectory("second");
        var third = temp.CreateDirectory("third");
        using var cancellation = new CancellationTokenSource();
        var adapter = new WindowsRecycleBinAdapter();
        RecycleBinDeleteResult? result = null;
        try
        {
            var candidates = new[] { first, second, third }.Select(path =>
                FileDeletionCandidate.ForEmptyDirectory(path, PhysicalFileIdentity.ReadDirectory(path))).ToArray();
            result = await adapter.MoveToRecycleBinAsync(candidates, candidate =>
            {
                if (candidate.Path != second) return;
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }, cancellation.Token);
            Assert.AreEqual(first, result.CompletedItems.Single().OriginalPath);
            CollectionAssert.AreEqual(new[] { second, third }, result.Failures.Select(failure => failure.Path).ToArray());
            Assert.IsFalse(Directory.Exists(first));
            Assert.IsTrue(Directory.Exists(second));
            Assert.IsTrue(Directory.Exists(third));
        }
        finally
        {
            if (result is { CompletedItems.Count: > 0 })
            {
                var restored = await adapter.RestoreAsync(result.CompletedItems);
                Assert.AreEqual(0, restored.Failures.Count, string.Join("\n", restored.Failures));
            }
            if (Directory.Exists(first)) temp.Dispose();
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task FinalDirectoryCheckAndPathOnlyAdapterRejectUnsafeDirectoryWithoutRecycling()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        using var temp = new Sims4ModSieve.Core.Tests.TempDirectory();
        var path = temp.CreateDirectory("empty");
        var adapter = new WindowsRecycleBinAdapter();
        var direct = await adapter.MoveToRecycleBinAsync(new[] { path });
        Assert.AreEqual(0, direct.CompletedItems.Count);
        Assert.IsTrue(Directory.Exists(path));
        var callbackRan = false;
        var result = await adapter.MoveToRecycleBinAsync([FileDeletionCandidate.ForEmptyDirectory(path, PhysicalFileIdentity.ReadDirectory(path))],
            _ => { callbackRan = true; throw new IOException("final check rejected"); });
        Assert.IsTrue(callbackRan);
        Assert.AreEqual(0, result.CompletedItems.Count);
        Assert.IsTrue(Directory.Exists(path));
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task DisabledModCanRoundTripThroughWindowsRecycleBin()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        var directory = Path.Combine(Path.GetTempPath(), $"Sims4ModSieve-DisabledRecycle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "已禁用回收站验证.package");
        var disabledPath = path + ".off";
        const string expected = "disabled mod recycle bin round trip";
        var adapter = new WindowsRecycleBinAdapter();
        var store = new FileManagementStore(directory);
        var mods = new ModDisableService(directory);
        var items = new List<RecycleBinItem>();
        try
        {
            await File.WriteAllTextAsync(path, expected);
            var stamp = File.GetLastWriteTimeUtc(path);
            var disabled = mods.Disable([path]);
            Assert.AreEqual(0, disabled.Failures.Count, string.Join("\n", disabled.Failures));
            var record = mods.Load().Records.Single();
            Assert.IsFalse(File.Exists(path));
            await File.WriteAllTextAsync(path, "do-not-overwrite");
            var actions = new FileActionService(adapter, new PhysicalFileMetadataAccess(), store, mods);
            var deleted = await actions.DeleteAsync(actions.Preflight(
                [new(disabledPath, record.Size, record.LastWriteTimeUtc, "", record, record.Identity)], []));
            items.AddRange(store.Load().Deleted.Select(entry => entry.Item));
            Assert.AreEqual(0, deleted.Failures.Count, string.Join("\n", deleted.Failures));
            CollectionAssert.AreEqual(new[] { disabledPath }, deleted.CompletedPaths.ToArray());
            Assert.IsFalse(File.Exists(disabledPath));
            Assert.AreEqual("do-not-overwrite", await File.ReadAllTextAsync(path));
            var restartedMods = new ModDisableService(directory);
            var restarted = new FileActionService(adapter, new PhysicalFileMetadataAccess(), new FileManagementStore(directory), restartedMods);
            Assert.AreEqual(0, restartedMods.Load().Records.Count);
            var history = await restarted.GetRecentlyDeletedAsync();
            Assert.AreEqual(0, history.Failures.Count, string.Join("\n", history.Failures));
            var entry = history.Files.Single();
            Assert.AreEqual(disabledPath, entry.Item.OriginalPath);
            Assert.AreEqual(record.Id, entry.DisabledMod!.Id);
            var restored = await restarted.RestoreDeletedAsync([entry.Id]);
            Assert.AreEqual(0, restored.Failures.Count, string.Join("\n", restored.Failures));
            CollectionAssert.AreEqual(new[] { disabledPath }, restored.CompletedPaths.ToArray());
            Assert.AreEqual(expected, await File.ReadAllTextAsync(disabledPath));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(disabledPath));
            Assert.AreEqual(record.Id, restartedMods.Load().Records.Single().Id);
            Assert.AreEqual("do-not-overwrite", await File.ReadAllTextAsync(path));
            Assert.AreEqual(0, restartedMods.Restore([record.Id]).CompletedPaths.Count);
            Assert.AreEqual("do-not-overwrite", await File.ReadAllTextAsync(path));
            File.Delete(path);
            var enabled = restartedMods.Restore([record.Id]);
            Assert.AreEqual(0, enabled.Failures.Count, string.Join("\n", enabled.Failures));
            CollectionAssert.AreEqual(new[] { path }, enabled.CompletedPaths.ToArray());
            Assert.AreEqual(expected, await File.ReadAllTextAsync(path));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(path));
            Assert.IsFalse(File.Exists(disabledPath));
            Assert.AreEqual(0, restartedMods.Load().Records.Count);
            Assert.AreEqual(0, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
        }
        finally
        {
            var ownItems = items.Concat(store.Load().Deleted.Select(entry => entry.Item))
                .Concat(mods.GetRecycledRecords().Select(entry => entry.Item))
                .Where(item => string.Equals(item.OriginalPath, disabledPath, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(item => Convert.ToHexString(item.AbsolutePidl));
            foreach (var item in ownItems)
            {
                var presence = await adapter.QueryAsync([item]);
                if (presence.Failures.Count > 0) throw new IOException("无法清理测试回收条目：" + string.Join("\n", presence.Failures));
                if (presence.PresentItems.Count == 0) continue;
                if (File.Exists(disabledPath)) File.Delete(disabledPath);
                var cleanup = await adapter.RestoreAsync([item]);
                if (cleanup.Failures.Count > 0) throw new IOException("无法恢复测试回收条目：" + string.Join("\n", cleanup.Failures));
            }
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task PersistentHistoryValidatesExactRecycleItemAndNeverOverwrites()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        var directory = Path.Combine(Path.GetTempPath(), $"Sims4ModSieve-History-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "历史与同名保护.package");
        var adapter = new WindowsRecycleBinAdapter();
        var store = new FileManagementStore(directory);
        var service = new FileActionService(adapter, new PhysicalFileMetadataAccess(), store);
        try
        {
            await File.WriteAllTextAsync(path, "original");
            var info = new FileInfo(path);
            var scannedIdentity = PhysicalFileIdentity.Read(path);
            Assert.IsNotNull(scannedIdentity);
            var deleted = await service.DeleteAsync(service.Preflight(
                [new(path, info.Length, info.LastWriteTimeUtc, "第1组", ExpectedIdentity: scannedIdentity)], []));
            Assert.AreEqual(0, deleted.Failures.Count, string.Join("\n", deleted.Failures));
            var restarted = new FileActionService(adapter, new PhysicalFileMetadataAccess(), new FileManagementStore(directory));
            var history = await restarted.GetRecentlyDeletedAsync();
            Assert.AreEqual(0, history.Failures.Count, string.Join("\n", history.Failures));
            Assert.AreEqual(1, history.Files.Count);
            await File.WriteAllTextAsync(path, "do-not-overwrite");
            var blocked = await restarted.RestoreDeletedAsync([history.Files[0].Id]);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.AreEqual("do-not-overwrite", await File.ReadAllTextAsync(path));
            Assert.AreEqual(1, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
            File.Delete(path);
            var restored = await restarted.RestoreDeletedAsync([history.Files[0].Id]);
            Assert.AreEqual(0, restored.Failures.Count, string.Join("\n", restored.Failures));
            Assert.AreEqual("original", await File.ReadAllTextAsync(path));
            var presence = await adapter.QueryAsync([history.Files[0].Item]);
            Assert.AreEqual(0, presence.Failures.Count, string.Join("\n", presence.Failures));
            Assert.AreEqual(1, presence.MissingItems.Count);
            Assert.AreEqual(0, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
        }
        finally
        {
            foreach (var record in store.Load().Deleted)
                if (!File.Exists(record.Item.OriginalPath)) await adapter.RestoreAsync([record.Item]);
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public async Task UnicodeFileCanRoundTripThroughWindowsRecycleBin()
    {
        if (Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST") != "1")
        {
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST=1 to run the real Recycle Bin test.");
        }

        var directory = Path.Combine(Path.GetTempPath(), $"Sims4ModSieve-Recycle-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "中文回收站验证.package");
        const string expected = "Sims4ModSieve recycle bin round trip";
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, expected);

        try
        {
            var adapter = new WindowsRecycleBinAdapter();
            Assert.IsTrue(adapter.CanRecycle(path));

            var deleted = await adapter.MoveToRecycleBinAsync([path]);
            Assert.AreEqual(0, deleted.Failures.Count, string.Join(Environment.NewLine, deleted.Failures));
            Assert.AreEqual(1, deleted.CompletedItems.Count);
            Assert.IsFalse(File.Exists(path));

            var restored = await adapter.RestoreAsync(deleted.CompletedItems);
            Assert.AreEqual(0, restored.Failures.Count, string.Join(Environment.NewLine, restored.Failures));
            Assert.AreEqual(1, restored.CompletedPaths.Count);
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(expected, await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
