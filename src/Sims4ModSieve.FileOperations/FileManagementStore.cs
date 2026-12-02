using System.IO;
using System.Text.Json;
using Sims4ModSieve.Core.Settings;

namespace Sims4ModSieve.FileOperations;

public sealed record DeletedFileRecord(string Id, RecycleBinItem Item, long Size, DateTime DeletedAtUtc,
    DateTime? LastWriteTimeUtc = null, DisabledModRecord? DisabledMod = null);
public sealed record FileManagementData(IReadOnlyList<IgnoredFileRecord> Ignored,
    IReadOnlyList<DeletedFileRecord> Deleted, IReadOnlyList<string>? LastDeleteIds = null)
{
    public string? LastDeleteBatchId { get; init; }

    internal IReadOnlyList<string> GetLastDeleteIds()
    {
        if (LastDeleteIds is not null) return LastDeleteIds;
        if (Deleted.Count == 0) return [];
        // Older versions used one timestamp for all files in a deletion batch.
        var latest = Deleted.Max(record => record.DeletedAtUtc);
        return Deleted.Where(record => record.DeletedAtUtc == latest).Select(record => record.Id).ToArray();
    }
}

public sealed class FileManagementStore(string? directory = null)
{
    private readonly object gate = new();
    private readonly string? path = directory is null ? null : IgnoredFileRecord.GetStorePath(directory);
    internal FileManagementLock WriteLock { get; } = new(directory);
    private FileManagementData memory = new([], []);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public FileManagementData Load()
    {
        lock (gate)
        {
            if (path is null) return memory;
            string json;
            try
            {
                using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
                json = reader.ReadToEnd();
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return memory; }
            var data = JsonSerializer.Deserialize<FileManagementData>(json, JsonOptions)
                ?? throw new InvalidDataException("删除与忽略配置为空");
            if (data.Deleted is null
                || data.Deleted.Any(item => item is null || item.Item is null || !Path.IsPathFullyQualified(item.Item.OriginalPath)
                    || item.Item.AbsolutePidl is null || item.Item.AbsolutePidl.Length < 2 || item.Size < 0 || string.IsNullOrWhiteSpace(item.Id)
                    || !Enum.IsDefined(item.Item.TargetKind)
                    || item.Item.TargetKind == FileActionTargetKind.EmptyDirectory
                        && (item.DisabledMod is not null || item.Item.DirectoryIdentity is null || item.Size != 0)
                    || item.DisabledMod is { } disabled && (!ModDisableService.IsValidRecord(disabled)
                        || !StringComparer.OrdinalIgnoreCase.Equals(disabled.DisabledPath, item.Item.OriginalPath)
                        || disabled.Size != item.Size || disabled.LastWriteTimeUtc != item.LastWriteTimeUtc)))
                throw new InvalidDataException("删除与忽略配置格式无效");
            return memory = data with { Ignored = IgnoredFileRecord.Validate(data.Ignored) };
        }
    }

    public FileManagementData Update(Func<FileManagementData, FileManagementData> update)
    {
        using var operation = WriteLock.Enter();
        lock (gate)
        {
            var next = update(Load());
            if (path is not null)
            {
                var directory = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(directory);
                var temporary = Path.Combine(directory, Path.GetRandomFileName());
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(next, JsonOptions));
                    File.Move(temporary, path, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return memory = next;
        }
    }
}
