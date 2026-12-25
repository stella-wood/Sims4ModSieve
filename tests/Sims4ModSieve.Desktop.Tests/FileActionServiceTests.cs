using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.Cryptography;
using System.Text.Json;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class FileActionServiceTests
{
    private static readonly FileIdentity Identity = new(1, 2, 3);

    [TestMethod]
    public void PreflightRejectsFilesChangedAfterScan()
    {
        var metadata = new FakeMetadataAccess();
        metadata.Set(@"D:\Mods\changed.package", new FileStamp(200, DateTime.UnixEpoch.AddMinutes(1), Identity));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);

        var result = service.Preflight([
            new FileDeletionCandidate(@"D:\Mods\changed.package", 100, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity),
        ], []);

        Assert.IsFalse(result.CanExecute);
        Assert.AreEqual(1, result.Problems.Count);
        StringAssert.Contains(result.Problems[0].Message, "发生变化");
    }

    [TestMethod]
    public async Task DeleteAndUndoUseTheSingleRecycleBinAdapter()
    {
        const string path = @"D:\Mods\copy.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new FileStamp(100, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var preflight = service.Preflight([
            new FileDeletionCandidate(path, 100, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity),
        ], []);

        var deletion = await service.DeleteAsync(preflight);

        Assert.AreEqual(1, deletion.CompletedPaths.Count);
        Assert.IsTrue(service.CanUndoLastDelete);
        Assert.AreEqual(1, adapter.DeleteCalls);

        var restore = await service.UndoLastDeleteAsync();

        Assert.AreEqual(1, restore.CompletedPaths.Count);
        Assert.IsFalse(service.CanUndoLastDelete);
        Assert.AreEqual(1, adapter.RestoreCalls);
    }

    [TestMethod]
    public async Task DeleteUsesCanonicalPathForEquivalentRecycleResultAndUndo()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "copy.package");
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter { ResultPath = _ => Path.Combine(temp.Path, ".", "COPY.package") };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, metadata, store);
        var preflight = service.Preflight([new(path, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)], []);

        var result = await service.DeleteAsync(preflight);

        CollectionAssert.AreEqual(new[] { path }, result.CompletedPaths.ToArray());
        Assert.IsEmpty(result.Failures);
        Assert.AreEqual(path, store.Load().Deleted.Single().Item.OriginalPath);
        CollectionAssert.AreEqual(new[] { path }, (await service.UndoLastDeleteAsync()).CompletedPaths.ToArray());
        Assert.IsEmpty(store.Load().Deleted);
    }

    [TestMethod]
    public async Task DeletePersistsMatchedResultsAfterUnmatchedAndInvalidRecyclePaths()
    {
        using var temp = new TempDirectory();
        var paths = new[] { "unmatched.package", "invalid.package", "matched.package" }
            .Select(file => Path.Combine(temp.Path, file)).ToArray();
        var unexpectedPath = Path.Combine(temp.Path, "unexpected.package");
        var invalidPath = paths[1] + '\0';
        var metadata = new FakeMetadataAccess();
        foreach (var path in paths) metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
        var resultPaths = new Dictionary<string, string> { [paths[0]] = unexpectedPath, [paths[1]] = invalidPath };
        var adapter = new FakeRecycleBinAdapter { ResultPath = path => resultPaths.GetValueOrDefault(path, path) };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, metadata, store);
        var preflight = service.Preflight(paths.Select(path =>
            new FileDeletionCandidate(path, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)).ToArray(), []);

        var result = await service.DeleteAsync(preflight);

        CollectionAssert.AreEqual(new[] { paths[2] }, result.CompletedPaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { unexpectedPath, invalidPath }, result.Failures.Select(failure => failure.Path).ToArray());
        foreach (var failure in result.Failures) StringAssert.Contains(failure.Message, "请到回收站手动核对");
        var saved = store.Load();
        Assert.AreEqual(paths[2], saved.Deleted.Single().Item.OriginalPath);
        Assert.AreEqual(result.DeletedRecords!.Single().Id, saved.LastDeleteIds!.Single());
        CollectionAssert.AreEqual(new[] { paths[2] }, (await service.UndoLastDeleteAsync()).CompletedPaths.ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DeleteReplacesPreviousUndoOnlyWhenSomethingWasRecycled(bool recycled)
    {
        using var temp = new TempDirectory();
        var previous = Path.Combine(temp.Path, "previous.package");
        var unmatched = Path.Combine(temp.Path, "unmatched.package");
        var metadata = new FakeMetadataAccess();
        metadata.Set(previous, new(4, DateTime.UnixEpoch, Identity));
        metadata.Set(unmatched, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter
        {
            ResultPath = path => path == unmatched ? "unexpected.package" : path,
            DeleteFailurePath = recycled ? null : unmatched,
        };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, metadata, store);
        await service.DeleteAsync(service.Preflight([new(previous, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)], []));
        var previousId = store.Load().LastDeleteIds!.Single();

        var result = await service.DeleteAsync(service.Preflight([new(unmatched, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)], []));

        Assert.IsEmpty(result.CompletedPaths);
        Assert.AreEqual(!recycled, result.CanUndo);
        Assert.AreEqual(!recycled, service.CanUndoLastDelete);
        var saved = store.Load();
        Assert.AreEqual(previousId, saved.Deleted.Single().Id);

        if (recycled)
        {
            StringAssert.Contains(result.Failures.Single().Message, "请到回收站手动核对");
            Assert.IsEmpty(saved.LastDeleteIds!);
            Assert.IsEmpty((await service.UndoLastDeleteAsync()).CompletedPaths);
            Assert.AreEqual(0, adapter.RestoreCalls);
            CollectionAssert.AreEqual(new[] { previous }, (await service.RestoreDeletedAsync([previousId])).CompletedPaths.ToArray());
        }
        else
        {
            Assert.AreEqual(unmatched, result.Failures.Single().Path);
            Assert.AreEqual(previousId, saved.LastDeleteIds!.Single());
            CollectionAssert.AreEqual(new[] { previous }, (await service.UndoLastDeleteAsync()).CompletedPaths.ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeleteRetriesClearingUnmatchedUndoWithoutReplacingNewerBatch(bool saveNewerBatch)
    {
        using var temp = new TempDirectory();
        var empty = temp.CreateDirectory("empty");
        var previous = Path.Combine(temp.Path, "previous.package");
        var unmatched = Path.Combine(temp.Path, "unmatched.package");
        var newer = Path.Combine(temp.Path, "newer.package");
        var metadata = new FakeMetadataAccess();
        foreach (var path in new[] { previous, unmatched, newer }) metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter { ResultPath = path => path == unmatched ? "unexpected.package" : path };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, metadata, store);
        var first = await DeleteFile(service, previous);
        var previousId = first.DeletedRecords!.Single().Id;
        string directoryId;

        using (File.Open(Path.Combine(temp.Path, "file-management.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var directory = await service.DeleteAsync(service.Preflight(
                [FileDeletionCandidate.ForEmptyDirectory(empty, PhysicalFileIdentity.ReadDirectory(empty))], []));
            directoryId = directory.DeletedRecords!.Single().Id;
            StringAssert.Contains(directory.Failures.Single().Message, "删除记录未保存");

            var result = await DeleteFile(service, unmatched);
            Assert.IsFalse(result.CanUndo);
            Assert.IsTrue(result.Failures.Any(failure => failure.Message.Contains("删除记录未保存", StringComparison.Ordinal)));
        }

        var otherStore = new FileManagementStore(temp.Path);
        var expectedHistoryIds = new List<string> { previousId, directoryId };
        string[] expectedLastDeleteIds = [];
        if (saveNewerBatch)
        {
            var otherService = new FileActionService(adapter, metadata, otherStore);
            var savedNewer = await DeleteFile(otherService, newer);
            var newerId = savedNewer.DeletedRecords!.Single().Id;
            expectedHistoryIds.Add(newerId);
            expectedLastDeleteIds = [newerId];
        }

        await service.GetRecentlyDeletedAsync();

        var saved = otherStore.Load();
        CollectionAssert.AreEquivalent(expectedHistoryIds, saved.Deleted.Select(record => record.Id).ToArray());
        CollectionAssert.AreEqual(expectedLastDeleteIds, saved.LastDeleteIds!.ToArray());
        Assert.IsFalse(service.CanUndoLastDelete);

        static Task<FileActionBatchResult> DeleteFile(FileActionService service, string path) =>
            service.DeleteAsync(service.Preflight([new(path, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)], []));
    }

    [TestMethod]
    public async Task DirectoryHistoryRetryDoesNotReplaceNewerUnmatchedDeletionWithSameUndoIds()
    {
        using var temp = new TempDirectory();
        var empty = temp.CreateDirectory("empty");
        var unmatched = Path.Combine(temp.Path, "unmatched.package");
        var metadata = new FakeMetadataAccess();
        metadata.Set(unmatched, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter { ResultPath = path => path == unmatched ? "unexpected.package" : path };
        var store = new FileManagementStore(temp.Path);
        store.Update(data => data with { LastDeleteIds = [] });
        var service = new FileActionService(adapter, metadata, store);
        FileActionBatchResult directory;
        using (File.Open(Path.Combine(temp.Path, "file-management.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            directory = await service.DeleteAsync(service.Preflight(
                [FileDeletionCandidate.ForEmptyDirectory(empty, PhysicalFileIdentity.ReadDirectory(empty))], []));
        }
        StringAssert.Contains(directory.Failures.Single().Message, "删除记录未保存");
        Assert.IsTrue(directory.CanUndo);

        var otherStore = new FileManagementStore(temp.Path);
        Assert.IsEmpty(otherStore.Load().LastDeleteIds!);
        var otherService = new FileActionService(adapter, metadata, otherStore);
        var deletion = await otherService.DeleteAsync(otherService.Preflight(
            [new(unmatched, 4, DateTime.UnixEpoch, "", ExpectedIdentity: Identity)], []));
        StringAssert.Contains(deletion.Failures.Single().Message, "请到回收站手动核对");
        var newerBatch = otherStore.Load();
        Assert.IsEmpty(newerBatch.LastDeleteIds!);
        Assert.IsNotNull(newerBatch.LastDeleteBatchId);

        await service.GetRecentlyDeletedAsync();

        var saved = otherStore.Load();
        Assert.AreEqual(directory.DeletedRecords!.Single().Id, saved.Deleted.Single().Id);
        Assert.IsEmpty(saved.LastDeleteIds!);
        Assert.AreEqual(newerBatch.LastDeleteBatchId, saved.LastDeleteBatchId);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeleteMatchesEmptyDirectoryWithOrWithoutTrailingSeparator(bool candidateHasSeparator)
    {
        using var temp = new TempDirectory();
        var directory = temp.CreateDirectory("empty");
        var withSeparator = directory + Path.DirectorySeparatorChar;
        var path = candidateHasSeparator ? withSeparator : directory;
        var identity = PhysicalFileIdentity.ReadDirectory(directory);
        Assert.IsNotNull(identity);
        var adapter = new FakeRecycleBinAdapter { ResultPath = _ => candidateHasSeparator ? directory : withSeparator };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(adapter, new FakeMetadataAccess(), store);
        var preflight = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(path, identity)], []);

        var result = await service.DeleteAsync(preflight);

        Assert.IsEmpty(result.Failures);
        CollectionAssert.AreEqual(new[] { directory }, result.CompletedPaths.ToArray());
        var item = store.Load().Deleted.Single().Item;
        Assert.AreEqual(directory, item.OriginalPath);
        Assert.AreEqual(FileActionTargetKind.EmptyDirectory, item.TargetKind);
        Assert.AreEqual(identity, item.DirectoryIdentity);
    }

    [TestMethod]
    public async Task DeleteRechecksStabilityImmediatelyBeforeFileAction()
    {
        const string path = @"D:\Mods\copy.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new FileStamp(100, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var preflight = service.Preflight([
            new FileDeletionCandidate(path, 100, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity),
        ], []);
        metadata.Set(path, new FileStamp(101, DateTime.UnixEpoch, Identity));

        var result = await service.DeleteAsync(preflight);

        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual(0, adapter.DeleteCalls);
    }

    [TestMethod]
    public async Task ClearingLastDeleteRemovesUndoState()
    {
        const string path = @"D:\Mods\copy.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new FileStamp(100, DateTime.UnixEpoch, Identity));
        var service = new FileActionService(new FakeRecycleBinAdapter(), metadata);
        var preflight = service.Preflight([
            new FileDeletionCandidate(path, 100, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity),
        ], []);
        await service.DeleteAsync(preflight);
        Assert.IsTrue(service.CanUndoLastDelete);

        service.ClearLastDelete();

        Assert.IsFalse(service.CanUndoLastDelete);
    }

    [TestMethod]
    public async Task DeleteRejectsSameStampContentChangeAndContinuesOtherFiles()
    {
        const string changed = @"D:\Mods\changed.package";
        const string stable = @"D:\Mods\stable.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(changed, new(4, DateTime.UnixEpoch, Identity), [1, 1, 1, 1]);
        metadata.Set(stable, new(4, DateTime.UnixEpoch, Identity), [2, 2, 2, 2]);
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var preflight = service.Preflight([
            new(changed, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity,
                ExpectedSha256: Convert.ToHexString(SHA256.HashData(new byte[] { 1, 1, 1, 1 }))),
            new(stable, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity,
                ExpectedSha256: Convert.ToHexString(SHA256.HashData(new byte[] { 2, 2, 2, 2 }))),
        ], []);
        metadata.Set(changed, new(4, DateTime.UnixEpoch, Identity), [9, 9, 9, 9]);

        var result = await service.DeleteAsync(preflight);

        CollectionAssert.AreEqual(new[] { stable }, result.CompletedPaths.ToArray());
        Assert.AreEqual(changed, result.Failures.Single().Path);
        Assert.AreEqual(1, adapter.DeleteCalls);
    }

    [TestMethod]
    public async Task DeleteRejectsContentChangeEvenWhenScanCacheHits()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteFile("Mods/copy.package", "AAAA");
        var stampAccess = new PhysicalFileMetadataAccess();
        StableFileHash original;
        using (var cold = CachingStableFileHasher.Open(temp.Path))
        {
            original = await cold.HashAsync(path);
            Assert.IsNotNull(original.Stamp.Identity);
            Assert.IsTrue(cold.Commit());
        }
        File.WriteAllText(path, "BBBB");
        File.SetLastWriteTimeUtc(path, original.Stamp.LastWriteTimeUtc);
        Assert.AreEqual(original.Stamp, stampAccess.GetFileStamp(path));
        using var warm = CachingStableFileHasher.Open(temp.Path);
        Assert.AreEqual(original, await warm.HashAsync(path));
        Assert.AreEqual(1, warm.Hits);

        var bin = new FakeRecycleBinAdapter();
        var actions = new FileActionService(bin, stampAccess, new FileManagementStore(temp.Path));
        var preflight = actions.Preflight([new(path, original.Stamp.Length, original.Stamp.LastWriteTimeUtc, "第 1 组",
            ExpectedIdentity: original.Stamp.Identity, ExpectedSha256: original.Sha256)], []);
        Assert.IsTrue(preflight.CanExecute);
        var result = await actions.DeleteAsync(preflight);
        StringAssert.Contains(result.Failures.Single().Message, "文件内容在扫描后发生变化");
        Assert.AreEqual(0, bin.DeleteCalls);
        Assert.AreEqual("BBBB", File.ReadAllText(path));
    }

    [TestMethod]
    public async Task DeleteRejectsSameStampIdentityReplacement()
    {
        const string path = @"D:\Mods\copy.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var preflight = service.Preflight([new(path, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity)], []);
        metadata.Set(path, new(4, DateTime.UnixEpoch, new FileIdentity(1, 9, 3)));

        var result = await service.DeleteAsync(preflight);

        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual(0, adapter.DeleteCalls);
    }

    [TestMethod]
    public async Task DeleteRejectsUnreadableContentAndKeepsOtherCandidates()
    {
        const string unreadable = @"D:\Mods\unreadable.package";
        const string stable = @"D:\Mods\stable.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(unreadable, new(4, DateTime.UnixEpoch, Identity));
        metadata.Set(stable, new(4, DateTime.UnixEpoch, Identity));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var hash = Convert.ToHexString(SHA256.HashData(new byte[4]));
        var preflight = service.Preflight([
            new(unreadable, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity, ExpectedSha256: hash),
            new(stable, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity, ExpectedSha256: hash),
        ], []);
        metadata.FailRead(unreadable);

        var result = await service.DeleteAsync(preflight);

        CollectionAssert.AreEqual(new[] { stable }, result.CompletedPaths.ToArray());
        Assert.AreEqual(unreadable, result.Failures.Single().Path);
    }

    [TestMethod]
    public void PreflightRejectsUnavailableIdentityWithoutBlockingReadOnlyStamp()
    {
        const string path = @"D:\Mods\copy.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(path, new(4, DateTime.UnixEpoch));
        Assert.IsNull(metadata.GetFileStamp(path).Identity);

        var result = new FileActionService(new FakeRecycleBinAdapter(), metadata)
            .Preflight([new(path, 4, DateTime.UnixEpoch, "第 1 组")], []);

        Assert.IsFalse(result.CanExecute);
        StringAssert.Contains(result.Problems.Single().Message, "文件身份");
    }

    [TestMethod]
    public async Task DeleteRechecksEarlierFileBeforeSubmittingBatch()
    {
        const string first = @"D:\Mods\first.package";
        const string second = @"D:\Mods\second.package";
        var metadata = new FakeMetadataAccess();
        metadata.Set(first, new(4, DateTime.UnixEpoch, Identity));
        metadata.Set(second, new(4, DateTime.UnixEpoch, Identity));
        metadata.AfterRead(second, () => metadata.Set(first, new(4, DateTime.UnixEpoch, new FileIdentity(1, 9, 3))));
        var adapter = new FakeRecycleBinAdapter();
        var service = new FileActionService(adapter, metadata);
        var hash = Convert.ToHexString(SHA256.HashData(new byte[4]));
        var preflight = service.Preflight([
            new(first, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity, ExpectedSha256: hash),
            new(second, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity, ExpectedSha256: hash),
        ], []);

        var result = await service.DeleteAsync(preflight);

        CollectionAssert.AreEqual(new[] { second }, result.CompletedPaths.ToArray());
        Assert.AreEqual(first, result.Failures.Single().Path);
    }

    [TestMethod]
    public void PhysicalPreflightRejectsSameStampReplacement()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "copy.package");
            File.WriteAllText(path, "AAAA");
            var metadata = new PhysicalFileMetadataAccess();
            var scanned = metadata.GetFileStamp(path);
            Assert.IsNotNull(scanned.Identity);
            File.Move(path, Path.Combine(directory, "original.package"));
            File.WriteAllText(path, "BBBB");
            File.SetLastWriteTimeUtc(path, scanned.LastWriteTimeUtc);

            var preflight = new FileActionService(new FakeRecycleBinAdapter(), metadata).Preflight([
                new(path, scanned.Length, scanned.LastWriteTimeUtc, "第 1 组", ExpectedIdentity: scanned.Identity),
            ], []);

            Assert.IsFalse(preflight.CanExecute);
            StringAssert.Contains(preflight.Problems.Single().Message, "发生变化");
            Assert.AreEqual("BBBB", File.ReadAllText(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task UndoPersistsFirstRestoredItemWhenSecondIsCanceled()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-undo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var metadata = new FakeMetadataAccess();
            var paths = new[] { @"D:\Mods\first.package", @"D:\Mods\second.package" };
            foreach (var path in paths) metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
            var adapter = new FakeRecycleBinAdapter { RestoreFailureAt = 2, RestoreException = new OperationCanceledException() };
            var store = new FileManagementStore(directory);
            var service = new FileActionService(adapter, metadata, store);
            await service.DeleteAsync(service.Preflight(paths.Select(path =>
                new FileDeletionCandidate(path, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity)).ToArray(), []));

            var result = await service.UndoLastDeleteAsync();

            CollectionAssert.AreEqual(new[] { paths[0] }, result.CompletedPaths.ToArray());
            Assert.AreEqual(paths[1], result.Failures.Single().Path);
            Assert.IsTrue(result.CanUndo);
            Assert.AreEqual(paths[1], store.Load().Deleted.Single().Item.OriginalPath);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task RestoreDeletedPersistsFirstItemWhenSecondThrowsIo()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            var metadata = new FakeMetadataAccess();
            var paths = new[] { @"D:\Mods\first.package", @"D:\Mods\second.package" };
            foreach (var path in paths) metadata.Set(path, new(4, DateTime.UnixEpoch, Identity));
            var adapter = new FakeRecycleBinAdapter { RestoreFailureAt = 2, RestoreException = new IOException("模拟恢复失败") };
            var store = new FileManagementStore(directory);
            var service = new FileActionService(adapter, metadata, store);
            await service.DeleteAsync(service.Preflight(paths.Select(path =>
                new FileDeletionCandidate(path, 4, DateTime.UnixEpoch, "第 1 组", ExpectedIdentity: Identity)).ToArray(), []));
            var ids = store.Load().Deleted.Select(record => record.Id).ToArray();

            var result = await service.RestoreDeletedAsync(ids);

            CollectionAssert.AreEqual(new[] { paths[0] }, result.CompletedPaths.ToArray());
            Assert.AreEqual(paths[1], result.Failures.Single().Path);
            Assert.AreEqual(paths[1], store.Load().Deleted.Single().Item.OriginalPath);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task DisabledRestoreCanReconcileAfterLedgerWriteFailureAndHistoryRefresh()
    {
        using var temporary = new TempDirectory();
        FileStream? restoredFileLock = null;
        try
        {
            var (actions, record, store) = await RestoreWithLedgerWriteFailure(temporary, () => restoredFileLock?.Dispose());
            // Another process can briefly hold the restored file open while deletion history refreshes.
            restoredFileLock = File.Open(record.DisabledPath, FileMode.Open, FileAccess.Read, FileShare.None);
            await actions.GetRecentlyDeletedAsync();

            var recovered = new ModDisableService(temporary.Path).Load();
            Assert.AreEqual(record.Id, recovered.Records.SingleOrDefault()?.Id, "刷新删除历史后仍应能从禁用账本找回文件记录");
            Assert.IsEmpty(recovered.Failures);
            Assert.IsEmpty(store.Load().Deleted);
        }
        finally { restoredFileLock?.Dispose(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingRestoreRemovedAfterFileDeletedOrMoved(bool move)
    {
        using var temporary = new TempDirectory();
        var (actions, record, store) = await RestoreWithLedgerWriteFailure(temporary);
        var moved = Path.Combine(temporary.CreateDirectory("other"), Path.GetFileName(record.DisabledPath));
        if (move) File.Move(record.DisabledPath, moved);
        else File.Delete(record.DisabledPath);

        Assert.AreEqual(InstallerChecks.DisabledMods, InstallerChecks.CheckUninstall(temporary.Path));
        for (var i = 0; i < 2; i++)
        {
            var result = await actions.GetRecentlyDeletedAsync();
            Assert.IsEmpty(result.Failures);
            Assert.IsEmpty(result.Files);
            Assert.IsEmpty(store.Load().Deleted);
            Assert.IsEmpty(ReadLedger(temporary));
            Assert.AreEqual(0, InstallerChecks.CheckUninstall(temporary.Path));
        }
        if (move) Assert.AreEqual("mod contents", File.ReadAllText(moved));
    }

    [TestMethod]
    public async Task ExistingPendingRestoreIsClearedOnlyOnHistoryRefresh()
    {
        using var temporary = new TempDirectory();
        var path = Path.Combine(temporary.Path, "old.package");
        var record = new DisabledModRecord(Guid.NewGuid().ToString("N"), path, 1, DateTime.UnixEpoch, DateTime.UtcNow,
            Recycled: true, RestorePending: true, RecycleEntry: new("deleted", new(path + ".off", [1, 0]), DateTime.UtcNow));
        temporary.WriteFile("disabled-mods.json", JsonSerializer.Serialize(new[] { record }));
        var mods = new ModDisableService(temporary.Path);
        var adapter = new FakeRecycleBinAdapter { Query = items => new([], items, []) };
        var actions = new FileActionService(adapter, new PhysicalFileMetadataAccess(), new FileManagementStore(temporary.Path), mods);

        Assert.IsEmpty(mods.Load().Records);
        Assert.AreEqual(InstallerChecks.DisabledMods, InstallerChecks.CheckUninstall(temporary.Path));
        Assert.IsEmpty((await actions.GetRecentlyDeletedAsync()).Failures);
        Assert.IsEmpty(ReadLedger(temporary));
        Assert.AreEqual(0, InstallerChecks.CheckUninstall(temporary.Path));
    }

    [TestMethod]
    [DataRow("noParent")]
    [DataRow("replacement")]
    [DataRow("original")]
    [DataRow("queryFailed")]
    [DataRow("empty")]
    [DataRow("present")]
    [DataRow("contradictory")]
    [DataRow("otherMissing")]
    [DataRow("noEntry")]
    [DataRow("changedRecordId")]
    [DataRow("changedEntryId")]
    public async Task PendingRestoreKeptWithoutConfirmedAbsence(string scenario)
    {
        using var temporary = new TempDirectory();
        var parent = Path.Combine(temporary.Path, "Mods");
        if (scenario != "noParent") Directory.CreateDirectory(parent);
        var original = Path.Combine(parent, "a.package");
        var item = new RecycleBinItem(original + ".off", [1, 0]);
        var entry = new DisabledRecycleRecord("deleted", item, DateTime.UtcNow);
        var record = new DisabledModRecord(Guid.NewGuid().ToString("N"), original, 1, DateTime.UnixEpoch, DateTime.UtcNow,
            Recycled: true, RestorePending: true, RecycleEntry: scenario == "noEntry" ? null : entry, Identity: Identity);
        var ledger = temporary.WriteFile("disabled-mods.json", JsonSerializer.Serialize(new[] { record }));
        var store = new FileManagementStore(temporary.Path);
        store.Update(data => data with { Deleted = [new(entry.Id, item, record.Size, entry.DeletedAtUtc,
            record.LastWriteTimeUtc, record with { RecycleEntry = null })] });
        var adapter = new FakeRecycleBinAdapter
        {
            Query = items =>
            {
                if (scenario == "replacement") File.WriteAllText(record.DisabledPath, "other");
                if (scenario == "original") File.WriteAllText(Path.Combine(parent, "A.PACKAGE"), "other");
                if (scenario == "changedRecordId") record = record with { Id = Guid.NewGuid().ToString("N") };
                if (scenario == "changedEntryId") record = record with { RecycleEntry = entry with { Id = "new" } };
                if (scenario is "changedRecordId" or "changedEntryId")
                    File.WriteAllText(ledger, JsonSerializer.Serialize(new[] { record }));
                return scenario switch
                {
                    "queryFailed" => new([], [], [new(item.OriginalPath, "查询失败")]),
                    "empty" => new([], [], []),
                    "present" => new(items, [], []),
                    "contradictory" => new(items, items, []),
                    "otherMissing" => new([], [item with { AbsolutePidl = [2, 0] }], []),
                    _ => new([], items, []),
                };
            },
        };
        var actions = new FileActionService(adapter, new PhysicalFileMetadataAccess(), store, new ModDisableService(temporary.Path));

        var result = await actions.GetRecentlyDeletedAsync();

        Assert.HasCount(scenario == "queryFailed" ? 1 : 0, result.Failures);
        Assert.AreEqual(JsonSerializer.Serialize(new[] { record }), File.ReadAllText(ledger));
        Assert.AreEqual(InstallerChecks.DisabledMods, InstallerChecks.CheckUninstall(temporary.Path));
    }

    [TestMethod]
    public async Task PendingCleanupRetriesAfterSaveFailure()
    {
        using var temporary = new TempDirectory();
        var (actions, record, _) = await RestoreWithLedgerWriteFailure(temporary);
        File.Delete(record.DisabledPath);
        var ledger = Path.Combine(temporary.Path, "disabled-mods.json");
        var before = File.ReadAllText(ledger);
        using (File.Open(ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failed = await actions.GetRecentlyDeletedAsync();
            StringAssert.Contains(failed.Failures.Single().Message, "禁用回收记录未更新");
            Assert.AreEqual(before, File.ReadAllText(ledger));
        }
        Assert.IsEmpty((await actions.GetRecentlyDeletedAsync()).Failures);
        Assert.IsEmpty(ReadLedger(temporary));
    }

    private static DisabledModRecord[] ReadLedger(TempDirectory temporary) =>
        JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(Path.Combine(temporary.Path, "disabled-mods.json")))!;

    private static async Task<(FileActionService Actions, DisabledModRecord Record, FileManagementStore Store)>
        RestoreWithLedgerWriteFailure(TempDirectory temporary, Action? onRefresh = null)
    {
        var path = temporary.WriteFile("restored.package", "mod contents");
        var mods = new ModDisableService(temporary.Path);
        Assert.IsEmpty(mods.Disable([path]).Failures);
        var record = mods.Load().Records.Single();
        var recycledPath = Path.Combine(temporary.Path, "recycled");
        var entry = new DeletedFileRecord(Guid.NewGuid().ToString("N"), new(record.DisabledPath, [0, 0]),
            record.Size, DateTime.UtcNow, record.LastWriteTimeUtc, record);
        mods.PrepareRecycle([record]);
        File.Move(record.DisabledPath, recycledPath);
        mods.RememberRecycled(entry);
        var store = new FileManagementStore(temporary.Path);
        store.Update(data => data with { Deleted = [entry] });

        var ledgerPath = Path.Combine(temporary.Path, "disabled-mods.json");
        FileStream? ledgerLock = null;
        try
        {
            var adapter = new FakeRecycleBinAdapter
            {
                AfterRestore = () =>
                {
                    File.Move(recycledPath, record.DisabledPath);
                    // Allow reads but prevent replacing the ledger during restore.
                    ledgerLock = File.Open(ledgerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                },
                Query = items =>
                {
                    if (File.Exists(recycledPath)) return new(items, [], []);
                    onRefresh?.Invoke();
                    return new([], items, []);
                },
            };
            var actions = new FileActionService(adapter, new PhysicalFileMetadataAccess(), store, mods);

            var restored = await actions.RestoreDeletedAsync([entry.Id]);

            Assert.AreEqual(record.DisabledPath, restored.Failures.Single().Path);
            StringAssert.Contains(restored.Failures.Single().Message, "禁用恢复记录未保存");
            Assert.AreEqual("mod contents", File.ReadAllText(record.DisabledPath));
            Assert.IsTrue(ReadLedger(temporary).Single().RestorePending);
            return (actions, record, store);
        }
        finally { ledgerLock?.Dispose(); }
    }

    private sealed class FakeMetadataAccess : IFileMetadataAccess
    {
        private readonly Dictionary<string, FileStamp> stamps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]> contents = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> unreadable = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Action> afterRead = new(StringComparer.OrdinalIgnoreCase);

        public bool FileExists(string path) => stamps.ContainsKey(path);

        public FileStamp GetFileStamp(string path) => stamps[path];

        public Stream OpenRead(string path)
        {
            if (unreadable.Contains(path)) throw new IOException("读取失败");
            var stream = new MemoryStream(contents.TryGetValue(path, out var content)
                ? content : new byte[stamps[path].Length]);
            if (afterRead.TryGetValue(path, out var callback)) callback();
            return stream;
        }

        public void Set(string path, FileStamp stamp) => stamps[path] = stamp;

        public void Set(string path, FileStamp stamp, byte[] content) { stamps[path] = stamp; contents[path] = content; }

        public void FailRead(string path) => unreadable.Add(path);

        public void AfterRead(string path, Action callback) => afterRead[path] = callback;
    }

    private sealed class FakeRecycleBinAdapter : IRecycleBinAdapter
    {
        private int nextPidl;
        public int DeleteCalls { get; private set; }

        public int RestoreCalls { get; private set; }

        public int RestoreFailureAt { get; init; }

        public Exception? RestoreException { get; init; }

        public Action? AfterRestore { get; init; }

        public Func<IReadOnlyList<RecycleBinItem>, RecycleBinPresence>? Query { get; init; }

        public Func<string, string> ResultPath { get; init; } = path => path;

        public string? DeleteFailurePath { get; init; }

        public bool CanRecycle(string path) => true;

        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(
            IReadOnlyList<string> paths,
            CancellationToken cancellationToken = default)
        {
            DeleteCalls++;
            return Task.FromResult(new RecycleBinDeleteResult(
                paths.Where(path => path != DeleteFailurePath)
                    .Select(path => new RecycleBinItem(ResultPath(path), [1, 2, (byte)++nextPidl, 0])).ToArray(),
                paths.Where(path => path == DeleteFailurePath)
                    .Select(path => new FileActionFailure(path, "未移入回收站")).ToArray()));
        }

        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(
            IReadOnlyList<FileDeletionCandidate> candidates, Action<FileDeletionCandidate> verifyBeforeRecycle,
            CancellationToken cancellationToken = default)
        {
            foreach (var candidate in candidates) verifyBeforeRecycle(candidate);
            return MoveToRecycleBinAsync(candidates.Select(candidate => candidate.Path).ToArray(), cancellationToken);
        }

        public Task<RecycleBinPresence> QueryAsync(IReadOnlyList<RecycleBinItem> items,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Query?.Invoke(items) ?? new RecycleBinPresence(items, [], []));

        public Task<FileActionBatchResult> RestoreAsync(
            IReadOnlyList<RecycleBinItem> items,
            CancellationToken cancellationToken = default)
        {
            RestoreCalls++;
            if (RestoreCalls == RestoreFailureAt) throw RestoreException!;
            AfterRestore?.Invoke();
            return Task.FromResult(new FileActionBatchResult(
                items.Select(item => item.OriginalPath).ToArray(),
                [],
                false));
        }
    }
}
