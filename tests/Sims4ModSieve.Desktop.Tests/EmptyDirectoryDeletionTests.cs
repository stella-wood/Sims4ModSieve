using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Tests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class EmptyDirectoryDeletionTests
{
    private static readonly FileIdentity Identity = new(1, 2, 3);

    [TestMethod]
    public async Task NestedEmptyTreeRecyclesOnlyOutermostAndRecordsItsIdentity()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "outer");
        var child = Path.Combine(root, "inner");
        var fs = new DirectoryFileSystem(root);
        fs.Entries[root] = [child];
        fs.Entries[child] = [];
        var bin = new DirectoryRecycleBin();
        var store = new FileManagementStore();
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), store, directoryFileSystem: fs);
        var result = await service.DeleteAsync(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity)], []));
        CollectionAssert.AreEqual(new[] { root }, result.CompletedPaths.ToArray());
        CollectionAssert.AreEqual(new[] { root }, bin.Recycled.ToArray());
        Assert.AreEqual(0, result.Failures.Count);
        Assert.IsTrue(fs.IdentityPaths.All(path => path == root), "只核对最外层扫描身份，子目录不要求扫描身份");
        Assert.AreEqual(FileActionTargetKind.EmptyDirectory, store.Load().Deleted.Single().Item.TargetKind);
        Assert.AreEqual(Identity, store.Load().Deleted.Single().Item.DirectoryIdentity);
        Assert.AreEqual(store.Load().Deleted.Single().Id, result.DeletedRecords!.Single().Id);
        var restored = await service.UndoLastDeleteAsync();
        CollectionAssert.AreEqual(new[] { root }, restored.CompletedPaths.ToArray());
        Assert.AreEqual(0, store.Load().Deleted.Count);
    }

    [TestMethod]
    [DataRow("file", "多了文件")]
    [DataRow("hidden", "多了文件")]
    [DataRow("system", "多了文件")]
    [DataRow("directory-link", "链接")]
    [DataRow("file-link", "链接")]
    [DataRow("root-link", "链接")]
    [DataRow("parent-link", "链接")]
    [DataRow("missing", "不存在")]
    [DataRow("not-directory", "多了文件")]
    [DataRow("root-not-directory", "不是文件夹")]
    [DataRow("queued-not-directory", "不是文件夹")]
    [DataRow("denied", "打不开")]
    [DataRow("io", "打不开")]
    [DataRow("metadata", "打不开")]
    [DataRow("identity", "不是扫描时")]
    [DataRow("no-identity", "身份")]
    public async Task AnyUnsafeLayerRejectsWholeTreeWithoutCallingRecycle(string problem, string message)
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "outer");
        var child = Path.Combine(root, "inner");
        var fs = new DirectoryFileSystem(root);
        fs.Entries[root] = [child];
        fs.Entries[child] = [];
        var file = Path.Combine(child, "entry");
        switch (problem)
        {
            case "file": case "hidden": case "system": case "file-link":
                fs.Entries[child] = [file];
                fs.Attributes[file] = problem switch
                { "hidden" => FileAttributes.Hidden, "system" => FileAttributes.System,
                    "file-link" => FileAttributes.ReparsePoint, _ => FileAttributes.Normal };
                break;
            case "directory-link": fs.Attributes[child] = FileAttributes.Directory | FileAttributes.ReparsePoint; break;
            case "root-link": fs.Attributes[root] = FileAttributes.Directory | FileAttributes.ReparsePoint; break;
            case "parent-link": fs.Attributes[temp.Path] = FileAttributes.Directory | FileAttributes.ReparsePoint; break;
            case "missing": fs.Missing = child; break;
            case "not-directory": fs.Attributes[child] = FileAttributes.Normal; break;
            case "root-not-directory": fs.Attributes[root] = FileAttributes.Normal; break;
            case "queued-not-directory":
                fs.AfterGetAttributes = path => { if (path == child) fs.Attributes[child] = FileAttributes.Normal; };
                break;
            case "denied": fs.Denied = child; break;
            case "io": fs.IoFailure = child; break;
            case "metadata": fs.DeniedMetadata = child; break;
            case "identity": fs.Identity = new(1, 20, 3); break;
            case "no-identity": fs.Identity = null; break;
        }
        var bin = new DirectoryRecycleBin();
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), directoryFileSystem: fs);
        var preflight = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity)], []);
        Assert.IsFalse(preflight.CanExecute);
        StringAssert.Contains(preflight.Problems.Single().Message, message);
        var result = await service.DeleteAsync(preflight);
        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(0, bin.Recycled.Count);
        Assert.IsFalse(service.CanUndoLastDelete);
    }

    [TestMethod]
    [DataRow("contents", "多了文件")]
    [DataRow("identity", "不是扫描时")]
    [DataRow("link", "链接")]
    public async Task FinalRecycleCallbackRejectsChangesAndContinuesOtherDirectories(string problem, string message)
    {
        using var temp = new TempDirectory();
        var first = Path.Combine(temp.Path, "first");
        var second = Path.Combine(temp.Path, "second");
        var fs = new DirectoryFileSystem(first);
        fs.Entries[second] = [];
        var bin = new DirectoryRecycleBin { BeforeRecycle = candidate =>
        {
            if (candidate.Path != first) return;
            if (problem == "identity") { fs.Identities[first] = new(1, 20, 3); return; }
            var entry = Path.Combine(first, "arrived-after-preparation");
            fs.Attributes[entry] = problem == "link" ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : FileAttributes.Hidden | FileAttributes.System;
            fs.Entries[first] = [entry];
        } };
        var store = new FileManagementStore();
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), store, directoryFileSystem: fs);
        var preflight = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(first, Identity),
            FileDeletionCandidate.ForEmptyDirectory(second, Identity)], []);
        Assert.IsTrue(preflight.CanExecute);
        var result = await service.DeleteAsync(preflight);
        CollectionAssert.AreEqual(new[] { second }, result.CompletedPaths.ToArray());
        StringAssert.Contains(result.Failures.Single().Message, message);
        Assert.AreEqual(second, store.Load().Deleted.Single().Item.OriginalPath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EmptyChildAdditionOrReplacementDoesNotRequireScannedChildIdentity(bool replace)
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "outer");
        var fs = new DirectoryFileSystem(root);
        var child = Path.Combine(root, "empty-child");
        if (replace) { fs.Entries[root] = [child]; fs.Entries[child] = []; fs.Identities[child] = new(1, 8, 3); }
        var bin = new DirectoryRecycleBin();
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), directoryFileSystem: fs);
        var preflight = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity)], []);
        fs.Identities[child] = new(1, 9, 3);
        fs.Entries[root] = [child];
        fs.Entries[child] = [];
        var result = await service.DeleteAsync(preflight);
        Assert.AreEqual(1, result.CompletedPaths.Count);
        Assert.AreEqual(0, result.Failures.Count);
        Assert.IsFalse(fs.IdentityPaths.Contains(child));
    }

    [TestMethod]
    public async Task ChangedRootAfterConfirmationIsRejectedBeforeAdapter()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "outer");
        var fs = new DirectoryFileSystem(root);
        var bin = new DirectoryRecycleBin();
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), directoryFileSystem: fs);
        var preflight = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity)], []);
        fs.Identity = new(1, 4, 3);
        var result = await service.DeleteAsync(preflight);
        StringAssert.Contains(result.Failures.Single().Message, "不是扫描时");
        Assert.AreEqual(0, bin.Recycled.Count);
    }

    [TestMethod]
    public void DirectoryWithoutScannedIdentityOrWithFileHashCannotEnterFileBranch()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "outer");
        var service = new FileActionService(new DirectoryRecycleBin(), new PhysicalFileMetadataAccess(),
            directoryFileSystem: new DirectoryFileSystem(root));
        Assert.IsFalse(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, null)], []).CanExecute);
        Assert.IsFalse(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity) with { ExpectedSha256 = "hash" }], []).CanExecute);
        var disabled = new DisabledModRecord("disabled", Path.Combine(temp.Path, "mod.package"), 0, default, DateTime.UnixEpoch);
        Assert.IsFalse(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(root, Identity) with { DisabledMod = disabled }], []).CanExecute);
    }

    [TestMethod]
    public void DirectoryRootAndProgramSubtreeAreRejectedBeforeTraversal()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "Sieve");
        var service = new FileActionService(new DirectoryRecycleBin(), new PhysicalFileMetadataAccess(), applicationDirectory: app,
            directoryFileSystem: new DirectoryFileSystem(app));
        foreach (var path in new[] { Path.GetPathRoot(temp.Path)!, temp.Path, app, Path.Combine(app, "empty") })
        {
            var result = service.Preflight([FileDeletionCandidate.ForEmptyDirectory(path, Identity)], []);
            Assert.IsFalse(result.CanExecute);
            StringAssert.Contains(result.Problems.Single().Message, "程序目录");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DirectoryUndoPersistsPartialSuccessAndRetriesOnlyRemainingEntry(bool cancel)
    {
        using var temp = new TempDirectory();
        var first = Path.Combine(temp.Path, "first");
        var second = Path.Combine(temp.Path, "second");
        var fs = new DirectoryFileSystem(first);
        fs.Entries[second] = [];
        var bin = new DirectoryRecycleBin { FailedRestorePath = second, CancelRestore = cancel };
        var store = new FileManagementStore(temp.Path);
        var service = new FileActionService(bin, new PhysicalFileMetadataAccess(), store, directoryFileSystem: fs);
        await service.DeleteAsync(service.Preflight([FileDeletionCandidate.ForEmptyDirectory(first, Identity),
            FileDeletionCandidate.ForEmptyDirectory(second, Identity)], []));
        var restored = await service.UndoLastDeleteAsync();
        CollectionAssert.AreEqual(new[] { first }, restored.CompletedPaths.ToArray());
        Assert.AreEqual(second, new FileManagementStore(temp.Path).Load().Deleted.Single().Item.OriginalPath);
        Assert.IsTrue(service.CanUndoLastDelete);
        bin.FailedRestorePath = null;
        restored = await service.UndoLastDeleteAsync();
        CollectionAssert.AreEqual(new[] { second }, restored.CompletedPaths.ToArray());
        Assert.IsFalse(service.CanUndoLastDelete);
    }

    private sealed class DirectoryFileSystem(string root) : IFileSystemAccess
    {
        public Dictionary<string, IReadOnlyList<string>> Entries { get; } = new(StringComparer.OrdinalIgnoreCase) { [root] = [] };
        public Dictionary<string, FileAttributes> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FileIdentity?> Identities { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> IdentityPaths { get; } = [];
        public FileIdentity? Identity { get; set; } = EmptyDirectoryDeletionTests.Identity;
        public string? Missing { get; set; }
        public string? Denied { get; set; }
        public string? IoFailure { get; set; }
        public string? DeniedMetadata { get; set; }
        public Action<string>? AfterGetAttributes { get; set; }
        public FileAttributes GetAttributes(string path)
        {
            if (path == Missing) throw new DirectoryNotFoundException();
            if (path == DeniedMetadata) throw new UnauthorizedAccessException();
            var attributes = Attributes.GetValueOrDefault(path, FileAttributes.Directory);
            AfterGetAttributes?.Invoke(path);
            return attributes;
        }
        public FileIdentity? GetDirectoryIdentity(string path)
        { IdentityPaths.Add(path); return Identities.TryGetValue(path, out var identity) ? identity : Identity; }
        public IReadOnlyList<string> EnumerateFileSystemEntries(string directory)
        {
            if (directory == Denied) throw new UnauthorizedAccessException();
            if (directory == IoFailure) throw new IOException("test enumeration failure");
            return Entries[directory];
        }
        public bool DirectoryExists(string path) => throw new AssertFailedException("不要用吞掉访问错误的 Exists 判断安全性");
        public FileStamp GetFileStamp(string path) => throw new AssertFailedException("目录不读取文件长度");
        public Stream OpenRead(string path) => throw new AssertFailedException("目录不读取文件内容");
    }

    private sealed class DirectoryRecycleBin : IRecycleBinAdapter
    {
        public List<string> Recycled { get; } = [];
        public Action<FileDeletionCandidate>? BeforeRecycle { get; init; }
        public string? FailedRestorePath { get; set; }
        public bool CancelRestore { get; set; }
        public bool CanRecycle(string path) => true;
        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("目录不能降级到仅接收路径的旧接口");
        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(IReadOnlyList<FileDeletionCandidate> candidates,
            Action<FileDeletionCandidate> verifyBeforeRecycle, CancellationToken cancellationToken = default)
        {
            var completed = new List<RecycleBinItem>();
            var failures = new List<FileActionFailure>();
            foreach (var candidate in candidates)
            {
                BeforeRecycle?.Invoke(candidate);
                try
                {
                    verifyBeforeRecycle(candidate);
                    Recycled.Add(candidate.Path);
                    completed.Add(new(candidate.Path, [4, 0, (byte)Recycled.Count, 0, 0, 0],
                        TargetKind: candidate.TargetKind, DirectoryIdentity: candidate.ExpectedIdentity));
                }
                catch (IOException exception) { failures.Add(new(candidate.Path, exception.Message)); }
            }
            return Task.FromResult(new RecycleBinDeleteResult(completed, failures));
        }
        public Task<RecycleBinPresence> QueryAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecycleBinPresence(items, [], []));
        public Task<FileActionBatchResult> RestoreAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default)
        {
            if (CancelRestore && items.Any(item => item.OriginalPath == FailedRestorePath)) throw new OperationCanceledException();
            return Task.FromResult(new FileActionBatchResult(items.Where(item => item.OriginalPath != FailedRestorePath).Select(item => item.OriginalPath).ToArray(),
                items.Where(item => item.OriginalPath == FailedRestorePath).Select(item => new FileActionFailure(item.OriginalPath, "模拟恢复失败")).ToArray(), false));
        }
    }
}
