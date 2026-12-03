using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.FileOperations;

public enum FileActionTargetKind { File, EmptyDirectory }

public sealed record FileDeletionCandidate(
    string Path,
    long ExpectedSize,
    DateTime ExpectedLastWriteTimeUtc,
    string GroupLabel,
    DisabledModRecord? DisabledMod = null,
    FileIdentity? ExpectedIdentity = null,
    string? ExpectedSha256 = null,
    FileActionTargetKind TargetKind = FileActionTargetKind.File)
{
    public static FileDeletionCandidate ForEmptyDirectory(string path, FileIdentity? identity) =>
        new(path, 0, default, "健康检查", ExpectedIdentity: identity, TargetKind: FileActionTargetKind.EmptyDirectory);
}

public sealed record FileActionFailure(string Path, string Message);

public sealed record FileDeletionPreflight(
    IReadOnlyList<FileDeletionCandidate> Candidates,
    IReadOnlyList<FileActionFailure> Problems,
    IReadOnlyList<string> FullySelectedGroups)
{
    public bool CanExecute => Candidates.Count > 0 && Problems.Count == 0;

    public int FileCount => Candidates.Count;

    public long TotalBytes => Candidates.Sum(candidate => candidate.ExpectedSize);
}

public sealed record FileActionBatchResult(
    IReadOnlyList<string> CompletedPaths,
    IReadOnlyList<FileActionFailure> Failures,
    bool CanUndo,
    IReadOnlyList<DeletedFileRecord>? RestoredRecords = null,
    IReadOnlyList<string>? RestoredUndoPaths = null,
    IReadOnlyList<DeletedFileRecord>? DeletedRecords = null);

public sealed record RecycleBinItem(string OriginalPath, byte[] AbsolutePidl, string? RecycledPath = null,
    FileActionTargetKind TargetKind = FileActionTargetKind.File, FileIdentity? DirectoryIdentity = null);

public sealed record RecycleBinPresence(IReadOnlyList<RecycleBinItem> PresentItems,
    IReadOnlyList<RecycleBinItem> MissingItems, IReadOnlyList<FileActionFailure> Failures);
public sealed record DeletedFilesResult(IReadOnlyList<DeletedFileRecord> Files, IReadOnlyList<FileActionFailure> Failures);

public sealed record RecycleBinDeleteResult(
    IReadOnlyList<RecycleBinItem> CompletedItems,
    IReadOnlyList<FileActionFailure> Failures);

public interface IFileMetadataAccess
{
    bool FileExists(string path);

    FileStamp GetFileStamp(string path);

    Stream OpenRead(string path);
}

public sealed class PhysicalFileMetadataAccess : IFileMetadataAccess
{
    public bool FileExists(string path) => File.Exists(path);

    public FileStamp GetFileStamp(string path)
    {
        var info = new FileInfo(path);
        return new FileStamp(info.Length, info.LastWriteTimeUtc, PhysicalFileIdentity.Read(path));
    }

    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
}

public interface IRecycleBinAdapter
{
    bool CanRecycle(string path);

    Task<RecycleBinPresence> QueryAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RecycleBinPresence([], [], [new("", "无法核对回收站状态")]));

    Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default);

    async Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(
        IReadOnlyList<FileDeletionCandidate> candidates, Action<FileDeletionCandidate> verifyBeforeRecycle,
        CancellationToken cancellationToken = default)
    {
        // An older adapter must never silently treat a directory as an ordinary path.
        var files = candidates.Where(candidate => candidate.TargetKind == FileActionTargetKind.File).ToArray();
        var failures = candidates.Where(candidate => candidate.TargetKind != FileActionTargetKind.File)
            .Select(candidate => new FileActionFailure(candidate.Path, "当前回收接口不支持空文件夹，未删除")).ToArray();
        foreach (var file in files) verifyBeforeRecycle(file);
        var result = files.Length == 0 ? new RecycleBinDeleteResult([], [])
            : await MoveToRecycleBinAsync(files.Select(file => file.Path).ToArray(), cancellationToken).ConfigureAwait(false);
        return result with { Failures = result.Failures.Concat(failures).ToArray() };
    }

    Task<FileActionBatchResult> RestoreAsync(
        IReadOnlyList<RecycleBinItem> items,
        CancellationToken cancellationToken = default);
}

public interface IFileActionService
{
    bool CanUndoLastDelete { get; }

    Task<DeletedFilesResult> GetRecentlyDeletedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new DeletedFilesResult([], []));

    Task<FileActionBatchResult> RestoreDeletedAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) =>
        Task.FromResult(new FileActionBatchResult([], [], CanUndoLastDelete));

    void ClearLastDelete();

    FileDeletionPreflight Preflight(
        IReadOnlyList<FileDeletionCandidate> candidates,
        IReadOnlyList<string> fullySelectedGroups);

    Task<FileActionBatchResult> DeleteAsync(
        FileDeletionPreflight preflight,
        CancellationToken cancellationToken = default);

    Task<FileActionBatchResult> UndoLastDeleteAsync(CancellationToken cancellationToken = default);
}

public sealed class FileActionService(
    IRecycleBinAdapter recycleBin,
    IFileMetadataAccess metadata,
    FileManagementStore? historyStore = null,
    ModDisableService? modDisableService = null,
    string? applicationDirectory = null,
    Action<string>? logProtectedPath = null,
    IFileSystemAccess? directoryFileSystem = null) : IFileActionService
{
    private readonly ApplicationDirectoryGuard applicationGuard = new(applicationDirectory,
        logProtectedPath);
    private readonly FileManagementStore historyStore = historyStore ?? new FileManagementStore();
    private readonly StableFileHasher verificationHasher = new(new MetadataFileSystem(metadata));
    private readonly IFileSystemAccess directoryFileSystem = directoryFileSystem ?? new PhysicalFileSystemAccess();

    private sealed class MetadataFileSystem(IFileMetadataAccess metadata) : IFileSystemAccess
    {
        public FileStamp GetFileStamp(string path) => metadata.GetFileStamp(path);
        public Stream OpenRead(string path) => metadata.OpenRead(path);
        public bool DirectoryExists(string path) => throw new NotSupportedException();
        public IReadOnlyList<string> EnumerateFileSystemEntries(string directory) => throw new NotSupportedException();
        public FileAttributes GetAttributes(string path) => throw new NotSupportedException();
    }

    private IReadOnlyList<RecycleBinItem> lastDeletedItems = Array.Empty<RecycleBinItem>();
    private readonly Dictionary<string, DeletedFileRecord> unsavedDeletionRecords = new(StringComparer.Ordinal);
    private (string BatchId, IReadOnlyList<string> Ids, string? PreviousBatchId, IReadOnlyList<string> PreviousIds)? unsavedDeletionBatch;

    public FileActionService()
        : this(new WindowsRecycleBinAdapter(), new PhysicalFileMetadataAccess(),
            new FileManagementStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sims4ModSieve")),
            new ModDisableService())
    {
    }

    public bool CanUndoLastDelete => lastDeletedItems.Count > 0;

    public void ClearLastDelete()
    {
        lastDeletedItems = Array.Empty<RecycleBinItem>();
    }

    public FileDeletionPreflight Preflight(
        IReadOnlyList<FileDeletionCandidate> candidates,
        IReadOnlyList<string> fullySelectedGroups)
    {
        var uniqueCandidates = candidates
            .GroupBy(candidate =>
            {
                var fullPath = Path.GetFullPath(candidate.Path);
                return candidate.TargetKind == FileActionTargetKind.EmptyDirectory
                    ? Path.TrimEndingDirectorySeparator(fullPath) : fullPath;
            }, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First() with { Path = group.Key })
            .ToArray();
        var problems = new List<FileActionFailure>();

        foreach (var candidate in uniqueCandidates)
        {
            if (candidate.TargetKind == FileActionTargetKind.EmptyDirectory)
            {
                try
                {
                    VerifyEmptyDirectory(candidate);
                    if (!recycleBin.CanRecycle(candidate.Path))
                        problems.Add(new(candidate.Path, "该位置不支持可靠的 Windows 回收站操作"));
                }
                catch (Exception exception) when (IsDirectoryException(exception))
                { problems.Add(new(candidate.Path, exception.Message)); }
                continue;
            }
            if (candidate.TargetKind != FileActionTargetKind.File)
            {
                problems.Add(new(candidate.Path, "无法识别删除目标类型，未操作"));
                continue;
            }
            try { applicationGuard.EnsureAllowed(candidate.Path); }
            catch (IOException exception)
            {
                problems.Add(new(candidate.Path, exception.Message));
                continue;
            }
            if (candidate.DisabledMod is { } disabled && (!ModDisableService.IsValidRecord(disabled)
                || !StringComparer.OrdinalIgnoreCase.Equals(disabled.DisabledPath, candidate.Path)
                || disabled.Size != candidate.ExpectedSize || disabled.LastWriteTimeUtc != candidate.ExpectedLastWriteTimeUtc
                || disabled.Identity != candidate.ExpectedIdentity))
            {
                problems.Add(new(candidate.Path, "禁用记录与所选文件不匹配"));
                continue;
            }
            if (!metadata.FileExists(candidate.Path))
            {
                problems.Add(new FileActionFailure(candidate.Path, "文件已不存在，请重新扫描"));
                continue;
            }

            FileStamp currentStamp;
            try
            {
                currentStamp = metadata.GetFileStamp(candidate.Path);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add(new FileActionFailure(candidate.Path, exception.Message));
                continue;
            }

            if (candidate.ExpectedIdentity is null || currentStamp.Identity is null)
            {
                problems.Add(new FileActionFailure(candidate.Path, "缺少可靠文件身份，未操作；请重新扫描或人工核对旧记录"));
                continue;
            }
            if (currentStamp.Length != candidate.ExpectedSize
                || currentStamp.LastWriteTimeUtc != candidate.ExpectedLastWriteTimeUtc
                || currentStamp.Identity != candidate.ExpectedIdentity)
            {
                problems.Add(new FileActionFailure(candidate.Path, "文件在扫描后发生变化，请重新扫描"));
                continue;
            }

            if (!recycleBin.CanRecycle(candidate.Path))
            {
                problems.Add(new FileActionFailure(candidate.Path, "该位置不支持可靠的 Windows 回收站操作"));
            }
        }

        return new FileDeletionPreflight(
            uniqueCandidates,
            problems,
            fullySelectedGroups.Distinct(StringComparer.Ordinal).ToArray());
    }

    public async Task<FileActionBatchResult> DeleteAsync(
        FileDeletionPreflight preflight,
        CancellationToken cancellationToken = default)
    {
        using var operation = (await historyStore.WriteLock.EnterAsync(cancellationToken).ConfigureAwait(false))
            ?.ActivateInCurrentContext();
        var savedHistory = historyStore.Load();
        var history = LoadHistory(savedHistory);
        var ready = new List<FileDeletionCandidate>();
        var preparationFailures = new List<FileActionFailure>();
        await Task.Run(async () =>
        {
            foreach (var candidate in preflight.Candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var refreshed = Preflight([candidate], []);
                if (!refreshed.CanExecute) { preparationFailures.AddRange(refreshed.Problems); continue; }
                try
                {
                    if (candidate.ExpectedSha256 is { } expectedHash)
                    {
                        var actual = await verificationHasher.HashAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
                        if (!StringComparer.OrdinalIgnoreCase.Equals(actual.Sha256, expectedHash))
                        {
                            preparationFailures.Add(new(candidate.Path, "文件内容在扫描后发生变化，请重新扫描"));
                            continue;
                        }
                        if (actual.Stamp != new FileStamp(candidate.ExpectedSize, candidate.ExpectedLastWriteTimeUtc, candidate.ExpectedIdentity))
                        {
                            preparationFailures.Add(new(candidate.Path, "文件在扫描后发生变化，请重新扫描"));
                            continue;
                        }
                        refreshed = Preflight([candidate], []);
                        if (!refreshed.CanExecute) { preparationFailures.AddRange(refreshed.Problems); continue; }
                    }
                    ready.Add(refreshed.Candidates[0]);
                }
                catch (Exception exception) when (IsHistoryException(exception) || exception is InvalidOperationException)
                { preparationFailures.Add(new(candidate.Path, "文件校验或禁用删除记录失败：" + exception.Message)); }
            }
            foreach (var candidate in ready.ToArray())
            {
                var finalCheck = Preflight([candidate], []);
                if (finalCheck.CanExecute) continue;
                ready.Remove(candidate);
                preparationFailures.AddRange(finalCheck.Problems);
            }
            foreach (var candidate in ready.ToArray())
            {
                if (candidate.DisabledMod is not { } disabled) continue;
                try
                {
                    if (modDisableService is null) throw new InvalidOperationException("未连接禁用记录服务");
                    modDisableService.PrepareRecycle([disabled]);
                }
                catch (Exception exception) when (IsHistoryException(exception) || exception is InvalidOperationException)
                {
                    ready.Remove(candidate);
                    preparationFailures.Add(new(candidate.Path, "禁用删除记录未保存：" + exception.Message));
                }
            }
            }, cancellationToken).ConfigureAwait(false);
        if (ready.Count == 0) return new([], preparationFailures, CanUndoLastDelete);
        var readyByPath = new Dictionary<string, FileDeletionCandidate>(ready.Count, StringComparer.OrdinalIgnoreCase);
        var submitted = new List<FileDeletionCandidate>(ready.Count);
        foreach (var candidate in ready)
            if (readyByPath.TryAdd(candidate.Path, candidate)) submitted.Add(candidate);
        var result = submitted.Any(candidate => candidate.TargetKind == FileActionTargetKind.EmptyDirectory)
            ? await recycleBin.MoveToRecycleBinAsync(submitted, candidate =>
                {
                    if (candidate.TargetKind == FileActionTargetKind.EmptyDirectory) VerifyEmptyDirectory(candidate, cancellationToken);
                }, cancellationToken).ConfigureAwait(false)
            : await recycleBin.MoveToRecycleBinAsync(submitted.Select(candidate => candidate.Path).ToArray(), cancellationToken).ConfigureAwait(false);

        var deletedIds = new List<string>();
        var deletedRecords = new List<DeletedFileRecord>();
        var now = DateTime.UtcNow;
        foreach (var item in result.CompletedItems)
        {
            var returnedPath = item.OriginalPath;
            string? originalPath = null;
            // A returned relative path has no reliable base directory.
            try
            {
                if (returnedPath is not null && Path.IsPathFullyQualified(returnedPath))
                    originalPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(returnedPath));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { }
            if (originalPath is null || !readyByPath.Remove(originalPath, out var candidate))
            {
                preparationFailures.Add(new(returnedPath ?? "", "已移入回收站，但未能写入删除记录，请到回收站手动核对"));
                continue;
            }

            var matched = item with { OriginalPath = candidate.Path, TargetKind = candidate.TargetKind,
                DirectoryIdentity = candidate.TargetKind == FileActionTargetKind.EmptyDirectory ? candidate.ExpectedIdentity : null };
            var disabled = candidate.DisabledMod is { DisablePending: true } pending
                ? pending with { DisablePending = false } : candidate.DisabledMod;
            var deleted = new DeletedFileRecord(Guid.NewGuid().ToString("N"), matched, candidate.ExpectedSize, now,
                candidate.ExpectedLastWriteTimeUtc, disabled);
            history.Add(deleted);
            deletedRecords.Add(deleted);
            deletedIds.Add(deleted.Id);
            if (deleted.DisabledMod is not null)
            {
                try { modDisableService!.RememberRecycled(deleted); }
                catch (Exception exception) when (IsHistoryException(exception))
                { preparationFailures.Add(new(candidate.Path, "禁用回收记录未保存：" + exception.Message)); }
            }
        }
        var recycledAny = result.CompletedItems.Count > 0;
        if (recycledAny) lastDeletedItems = deletedRecords.Select(record => record.Item).ToArray();
        return new FileActionBatchResult(
            deletedRecords.Select(record => record.Item.OriginalPath).ToArray(),
            result.Failures.Concat(preparationFailures).Concat(SaveHistory(history, recycledAny
                ? (Guid.NewGuid().ToString("N"), deletedIds, savedHistory.LastDeleteBatchId, savedHistory.GetLastDeleteIds()) : null)).ToArray(),
            CanUndoLastDelete, DeletedRecords: deletedRecords);
    }

    private void VerifyEmptyDirectory(FileDeletionCandidate candidate, CancellationToken cancellationToken = default)
    {
        if (candidate.DisabledMod is not null || candidate.ExpectedSha256 is not null)
            throw new IOException("空文件夹不能使用禁用记录或文件哈希，未删除");
        if (candidate.ExpectedIdentity is null)
            throw new IOException("检查时未取得可靠的文件夹身份，请重新检查");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Path));
        if (Path.GetDirectoryName(root) is null || applicationGuard.IsLocatedWithin(root)
            || root.StartsWith(Path.TrimEndingDirectorySeparator(applicationGuard.DirectoryPath) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException("根目录和程序目录不能作为空文件夹删除");
        try
        {
            for (var parent = Path.GetDirectoryName(root); parent is not null; parent = Path.GetDirectoryName(parent))
                RequireDirectory(parent);
            RequireDirectory(root);
            RequireIdentity();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireDirectory(directory);
                IReadOnlyList<string> entries;
                try { entries = directoryFileSystem.EnumerateFileSystemEntries(directory); }
                catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException)
                { throw new IOException("有一层文件夹打不开，无法完整列出内容，未删除", exception); }
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attributes = directoryFileSystem.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("文件夹里有链接或重解析点，未删除");
                    if ((attributes & FileAttributes.Directory) == 0)
                        throw new IOException("这个文件夹里面多了文件，未删除");
                    pending.Push(entry);
                }
                RequireDirectory(directory);
            }
            RequireDirectory(root);
            RequireIdentity();
            for (var parent = Path.GetDirectoryName(root); parent is not null; parent = Path.GetDirectoryName(parent))
                RequireDirectory(parent);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        { throw new IOException("文件夹或其中一层已经不存在，未删除", exception); }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        { throw new IOException("有一层文件夹打不开，无法确认是否为空，未删除", exception); }

        void RequireDirectory(string path)
        {
            var attributes = directoryFileSystem.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("文件夹或路径中有链接或重解析点，未删除");
            if ((attributes & FileAttributes.Directory) == 0) throw new IOException("这个位置已经不是文件夹，未删除");
        }
        void RequireIdentity()
        {
            var identity = directoryFileSystem.GetDirectoryIdentity(root);
            if (identity is null) throw new IOException("无法核对可靠的文件夹身份，未删除");
            if (identity != candidate.ExpectedIdentity) throw new IOException("这个文件夹已经不是扫描时那个了，未删除");
        }
    }

    private static bool IsDirectoryException(Exception exception) => exception is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or NotSupportedException;

    public async Task<FileActionBatchResult> UndoLastDeleteAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (lastDeletedItems.Count == 0)
            return new FileActionBatchResult([], [], false);

        using var operation = (await historyStore.WriteLock.EnterAsync(cancellationToken).ConfigureAwait(false))
            ?.ActivateInCurrentContext();
        var history = LoadHistory();
        var historyByPidl = new Dictionary<string, DeletedFileRecord>(history.Count, StringComparer.Ordinal);
        foreach (var entry in history)
        {
            cancellationToken.ThrowIfCancellationRequested();
            historyByPidl.TryAdd(PidlKey(entry.Item), entry);
        }
        var restoring = lastDeletedItems;
        var (paths, failures, restoredRecords, _) = await RestoreEntriesAsync(
            restoring,
            (_, item) => historyByPidl.TryGetValue(PidlKey(item), out var record) ? record : null,
            history,
            includeAllCompletedPaths: true,
            cancellationToken).ConfigureAwait(false);
        return new FileActionBatchResult(paths, failures, CanUndoLastDelete, restoredRecords, paths);
    }

    private async Task<(List<string> Paths, List<FileActionFailure> Failures, List<DeletedFileRecord> Records, List<string> UndoPaths)> RestoreEntriesAsync(
        IReadOnlyList<RecycleBinItem> items,
        Func<int, RecycleBinItem, DeletedFileRecord?> resolveRecord,
        List<DeletedFileRecord> history,
        bool includeAllCompletedPaths,
        CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        var failures = new List<FileActionFailure>();
        var restoredRecords = new List<DeletedFileRecord>();
        var restoredUndoPaths = new List<string>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            DeletedFileRecord? record;
            FileActionBatchResult restored;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                record = resolveRecord(index, item);
                restored = await RestoreItemAsync(item, record?.DisabledMod, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (paths.Count > 0)
            {
                failures.AddRange(items.Skip(index).Select(remaining => new FileActionFailure(remaining.OriginalPath, "恢复已取消，文件仍在回收站")));
                break;
            }
            catch (Exception exception) when (IsHistoryException(exception))
            {
                failures.Add(new(item.OriginalPath, exception.Message));
                continue;
            }
            if (includeAllCompletedPaths) paths.AddRange(restored.CompletedPaths);
            failures.AddRange(restored.Failures);
            if (!restored.CompletedPaths.Contains(item.OriginalPath, StringComparer.OrdinalIgnoreCase)) continue;
            if (!includeAllCompletedPaths) paths.Add(item.OriginalPath);
            if (lastDeletedItems.Any(pending => SameItem(pending, item))) restoredUndoPaths.Add(item.OriginalPath);
            if (record is not null) { restoredRecords.Add(record); history.Remove(record); }
            lastDeletedItems = lastDeletedItems.Where(pending => !SameItem(pending, item)).ToArray();
            failures.AddRange(SaveHistory(history));
        }
        return (paths, failures, restoredRecords, restoredUndoPaths);
    }
    private List<DeletedFileRecord> LoadHistory(FileManagementData? savedHistory = null)
    {
        var records = (savedHistory ?? historyStore.Load()).Deleted.ToList();
        foreach (var pending in unsavedDeletionRecords.Values)
            if (!records.Any(record => SameItem(record.Item, pending.Item))) records.Add(pending);
        if (modDisableService is not null)
            foreach (var recovered in modDisableService.GetRecycledRecords())
                if (!records.Any(record => SameItem(record.Item, recovered.Item))) records.Add(recovered);
        return records;
    }

    private IReadOnlyList<FileActionFailure> SaveHistory(List<DeletedFileRecord> history,
        (string BatchId, IReadOnlyList<string> Ids, string? PreviousBatchId, IReadOnlyList<string> PreviousIds)? deletionBatch = null)
    {
        try
        {
            historyStore.Update(data =>
            {
                var lastIds = data.GetLastDeleteIds();
                var lastBatchId = data.LastDeleteBatchId;
                if (deletionBatch is { } current)
                {
                    lastIds = current.Ids;
                    lastBatchId = current.BatchId;
                }
                else if (unsavedDeletionBatch is { } pending && StringComparer.Ordinal.Equals(lastBatchId, pending.PreviousBatchId)
                    && lastIds.SequenceEqual(pending.PreviousIds, StringComparer.Ordinal))
                {
                    lastIds = pending.Ids;
                    lastBatchId = pending.BatchId;
                }
                return data with { Deleted = history.ToArray(), LastDeleteIds = lastIds, LastDeleteBatchId = lastBatchId };
            });
            unsavedDeletionRecords.Clear();
            unsavedDeletionBatch = null;
            return [];
        }
        catch (Exception exception) when (IsHistoryException(exception))
        {
            var newDeleteIds = deletionBatch?.Ids.ToHashSet(StringComparer.Ordinal);
            var pending = history.Where(record => unsavedDeletionRecords.ContainsKey(record.Id)
                || newDeleteIds?.Contains(record.Id) == true).ToArray();
            unsavedDeletionRecords.Clear();
            foreach (var record in pending)
                unsavedDeletionRecords[record.Id] = record;
            if (deletionBatch is { } batch)
                unsavedDeletionBatch = batch;
            return [new("", "删除记录未保存：" + exception.Message)];
        }
    }

    private static bool SameItem(RecycleBinItem first, RecycleBinItem second) =>
        first.AbsolutePidl.AsSpan().SequenceEqual(second.AbsolutePidl);

    private static string PidlKey(RecycleBinItem item) => Convert.ToBase64String(item.AbsolutePidl);

    private static bool IsHistoryException(Exception exception) => exception is IOException or InvalidDataException
        or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException;

    private async Task<FileActionBatchResult> RestoreItemAsync(RecycleBinItem item, DisabledModRecord? disabled,
        CancellationToken cancellationToken)
    {
        var failures = new List<FileActionFailure>();
        if (item.TargetKind == FileActionTargetKind.EmptyDirectory && disabled is not null)
            return new([], [new(item.OriginalPath, "空文件夹不能使用禁用恢复记录")], CanUndoLastDelete);
        try
        {
            if (disabled is not null) applicationGuard.EnsureAllowed(disabled.DisabledPath);
            applicationGuard.EnsureAllowed(item.OriginalPath);
        }
        catch (IOException exception)
        { return new([], [new(item.OriginalPath, exception.Message)], CanUndoLastDelete); }
        if (disabled is not null)
        {
            try
            {
                if (modDisableService is null) throw new InvalidOperationException("未连接禁用记录服务");
                modDisableService.PrepareRecycleRestore(disabled);
            }
            catch (Exception exception) when (IsHistoryException(exception) || exception is InvalidOperationException)
            { return new([], [new(item.OriginalPath, "无法准备禁用恢复记录：" + exception.Message)], CanUndoLastDelete); }
        }
        var result = await recycleBin.RestoreAsync([item], cancellationToken).ConfigureAwait(false);
        if (disabled is not null)
        {
            try
            {
                if (result.CompletedPaths.Contains(item.OriginalPath, StringComparer.OrdinalIgnoreCase))
                    modDisableService!.CompleteRecycleRestore(disabled);
                else modDisableService!.CancelRecycleRestore(disabled.Id);
            }
            catch (Exception exception) when (IsHistoryException(exception))
            { failures.Add(new(item.OriginalPath, "禁用恢复记录未保存：" + exception.Message)); }
        }
        return result with { Failures = result.Failures.Concat(failures).ToArray() };
    }

    public async Task<DeletedFilesResult> GetRecentlyDeletedAsync(CancellationToken cancellationToken = default)
    {
        using var operation = (await historyStore.WriteLock.EnterAsync(cancellationToken).ConfigureAwait(false))
            ?.ActivateInCurrentContext();
        var history = LoadHistory();
        if (history.Count == 0) return new([], []);
        var result = await recycleBin.QueryAsync(history.Select(record => record.Item).ToArray(), cancellationToken).ConfigureAwait(false);
        var failures = result.Failures.ToList();
        if (modDisableService is not null)
        {
            try
            {
                modDisableService.ForgetRecycled(history.Where(record => record.DisabledMod is not null
                    && result.MissingItems.Any(item => SameItem(item, record.Item))).Select(record => record.Id).ToArray());
            }
            catch (Exception exception) when (IsHistoryException(exception))
            { failures.Add(new("", "禁用回收记录未更新：" + exception.Message)); }
        }
        history.RemoveAll(record => result.MissingItems.Any(item => SameItem(item, record.Item)));
        lastDeletedItems = lastDeletedItems.Where(item => !result.MissingItems.Any(missing => SameItem(item, missing))).ToArray();
        return new(history.OrderByDescending(record => record.DeletedAtUtc).ToArray(), failures.Concat(SaveHistory(history)).ToArray());
    }

    public async Task<FileActionBatchResult> RestoreDeletedAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var operation = (await historyStore.WriteLock.EnterAsync(cancellationToken).ConfigureAwait(false))
            ?.ActivateInCurrentContext();
        var history = LoadHistory();
        var selectedIds = ids.ToHashSet(StringComparer.Ordinal);
        var selected = history.Where(record => selectedIds.Contains(record.Id)).ToArray();
        var presence = await recycleBin.QueryAsync(selected.Select(record => record.Item).ToArray(), cancellationToken).ConfigureAwait(false);
        var presentKeys = presence.PresentItems.Select(PidlKey).ToHashSet(StringComparer.Ordinal);
        var present = selected.Where(record => presentKeys.Contains(PidlKey(record.Item))).ToArray();
        var (completed, failures, restoredRecords, restoredUndoPaths) = await RestoreEntriesAsync(
            present.Select(record => record.Item).ToArray(),
            (index, _) => present[index],
            history,
            includeAllCompletedPaths: false,
            cancellationToken).ConfigureAwait(false);
        var missing = presence.MissingItems.Select(item => new FileActionFailure(item.OriginalPath, "找不到回收站中的文件"));
        return new(completed, failures.Concat(presence.Failures).Concat(missing).ToArray(), CanUndoLastDelete, restoredRecords, restoredUndoPaths);
    }

}
