using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Sims4ModSieve.Core.Packages;

namespace Sims4ModSieve.Caching;

public sealed record GameIndexSnapshot(string GameRoot, string? GameVersion, string PackageFingerprint, bool IsComplete);

public sealed record GameIndexBuildResult(GameIndexSnapshot Snapshot, long ResourceCount, long DatabaseBytes,
    DateTime ReadAtUtc, TimeSpan Elapsed, bool Reused, IReadOnlyList<string> Issues);

public sealed record GameIndexMatches(GameIndexSnapshot Snapshot, IReadOnlySet<ResourceKey> PresentKeys);

public sealed record GameIndexStatus(string? GameRoot, string? LocationSource, bool IsInstallationAvailable,
    GameIndexSnapshot? Snapshot, DateTime? ReadAtUtc)
{
    public const string NoInformation = "没有游戏本体信息，这项暂时没法判断";
    public string? OfflineNotice => !IsInstallationAvailable && Snapshot is { } snapshot
        ? $"用的是上次读取的游戏本体信息（版本 {snapshot.GameVersion ?? "未知"}）" : null;
}

public sealed class GameResourceIndex(string dataDirectory)
{
    private const int SchemaVersion = 2;
    private const int QueryBatchSize = 256;
    private readonly string databasePath = Path.GetFullPath(Path.Combine(dataDirectory, "cache", "game-index.sqlite3"));

    public GameIndexStatus Inspect(string? preferredRoot = null, string? locationSource = null)
    {
        var (saved, readAtUtc) = ReadSavedSnapshot();
        var (root, source) = preferredRoot is not null
            ? (Path.TrimEndingDirectorySeparator(Path.GetFullPath(preferredRoot)), locationSource)
            : saved is not null ? (saved.GameRoot, "上次读取的安装位置") : GamePackageInventory.FindDefaultInstallation();
        var matchingSnapshot = saved is not null && StringComparer.OrdinalIgnoreCase.Equals(root, saved.GameRoot);
        return new(root, source, GamePackageInventory.IsInstallationAvailable(root), matchingSnapshot ? saved : null,
            matchingSnapshot ? readAtUtc : null);
    }

    public async Task<(GameIndexStatus Status, GameIndexBuildResult? Build)> PrepareAsync(GameIndexStatus status,
        IPackageIndexReader reader, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!status.IsInstallationAvailable || status.GameRoot is not { } root) return (status, null);
        try
        {
            var result = await RefreshAsync(root, reader, cancellationToken).ConfigureAwait(false);
            return (status with { Snapshot = result.Snapshot, ReadAtUtc = result.ReadAtUtc }, result);
        }
        catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException)
            && !GamePackageInventory.IsInstallationAvailable(root))
        {
            return (status with { IsInstallationAvailable = false }, null);
        }
    }

    public async Task<GameIndexBuildResult> RefreshAsync(string gameRoot, IPackageIndexReader reader,
        CancellationToken cancellationToken = default)
    {
        var elapsed = Stopwatch.StartNew();
        cancellationToken.ThrowIfCancellationRequested();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        using var buildLock = OpenBuildLock();
        var inventory = GamePackageInventory.Read(root, cancellationToken);
        if (inventory.Packages.Count == 0)
            throw new ArgumentException($"没有可读取的游戏 package，请核对游戏安装目录：{root}");
        var version = GamePackageInventory.ReadVersion(root).Version;
        var fingerprint = inventory.Fingerprint(root);
        var snapshot = new GameIndexSnapshot(root, version, fingerprint, inventory.Issues.Count == 0);

        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.IsComplete && TryReuse(snapshot, elapsed) is { } cached)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return cached;
        }

        var stagingPath = databasePath + ".building";
        DeleteStagingFiles(stagingPath);
        try
        {
            var issues = inventory.Issues.ToList();
            long resourceCount;
            using (var connection = Open(stagingPath, SqliteOpenMode.ReadWriteCreate))
            {
                snapshot = await PopulateAsync(connection, snapshot, inventory, reader, issues, cancellationToken).ConfigureAwait(false);
                using var command = connection.CreateCommand();
                // Compact the private database before measuring or publishing it.
                command.CommandText = "VACUUM;";
                command.ExecuteNonQuery();
                resourceCount = CountResources(connection);
            }

            var newDatabase = new FileInfo(stagingPath);
            var databaseBytes = newDatabase.Length;
            var readAtUtc = newDatabase.LastWriteTimeUtc;
            Stopwatch? publishRetry = null;
            while (true)
            {
                var current = GamePackageInventory.Read(root, cancellationToken);
                if (GamePackageInventory.ReadVersion(root).Version != version || current.Fingerprint(root) != fingerprint
                    || !current.Issues.SequenceEqual(inventory.Issues, StringComparer.Ordinal))
                    throw new IOException("建库期间游戏版本或 package 清单发生变化，请重试。");

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Move(stagingPath, databasePath, overwrite: true);
                    break;
                }
                catch (Exception exception) when (CanRetryPublish(exception)
                    && (publishRetry is null || publishRetry.Elapsed < TimeSpan.FromSeconds(2)))
                {
                    // Windows keeps the destination in use while a reader holds its SQLite connection.
                    publishRetry ??= Stopwatch.StartNew();
                    await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                }
            }
            return new(snapshot, resourceCount, databaseBytes, readAtUtc, elapsed.Elapsed, false, issues);
        }
        finally
        {
            try { DeleteStagingFiles(stagingPath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>没有可用快照时返回 null。只有完整快照才允许将未命中的键判为不存在。</summary>
    public GameIndexMatches? FindPresent(IEnumerable<ResourceKey> keys, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(databasePath)) return null;
        try
        {
            using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
            return ReadSnapshot(connection) is { } snapshot
                ? new(snapshot, FindMatchingKeys(connection, keys, cancellationToken)) : null;
        }
        catch (SqliteException exception) when (IsInvalidSnapshot(exception))
        {
            return null;
        }
    }

    private static HashSet<ResourceKey> FindMatchingKeys(SqliteConnection connection, IEnumerable<ResourceKey> keys,
        CancellationToken cancellationToken)
    {
        var present = new HashSet<ResourceKey>();
        foreach (var batch in keys.Chunk(QueryBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var command = connection.CreateCommand();
            var rows = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                var key = batch[i];
                rows[i] = $"($t{i}, $g{i}, $i{i})";
                command.Parameters.AddWithValue($"$t{i}", unchecked((int)key.Type));
                command.Parameters.AddWithValue($"$g{i}", unchecked((int)key.Group));
                command.Parameters.AddWithValue($"$i{i}", unchecked((long)key.Instance));
            }
            command.CommandText = "WITH requested(type, group_id, instance) AS (VALUES " + string.Join(",", rows) + ") " + """
                SELECT type, group_id, instance FROM requested AS key
                WHERE EXISTS (SELECT 1 FROM resource_keys AS game
                    WHERE game.type = key.type AND game.group_id = key.group_id AND game.instance = key.instance);
                """;
            using var matches = command.ExecuteReader();
            while (matches.Read())
                present.Add(new(unchecked((uint)matches.GetInt32(0)), unchecked((uint)matches.GetInt32(1)),
                    unchecked((ulong)matches.GetInt64(2))));
        }
        return present;
    }

    private GameIndexBuildResult? TryReuse(GameIndexSnapshot expected, Stopwatch elapsed)
    {
        if (!File.Exists(databasePath)) return null;
        try
        {
            using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
            if (ReadSnapshot(connection) is not { IsComplete: true } snapshot
                || !StringComparer.OrdinalIgnoreCase.Equals(expected.GameRoot, snapshot.GameRoot)
                || expected.GameVersion is { } version && version != snapshot.GameVersion
                || expected.PackageFingerprint != snapshot.PackageFingerprint)
                return null;
            var file = new FileInfo(databasePath);
            return new(snapshot, CountResources(connection), file.Length, file.LastWriteTimeUtc, elapsed.Elapsed, true, []);
        }
        catch (SqliteException exception) when (IsInvalidSnapshot(exception))
        {
            return null;
        }
    }

    private (GameIndexSnapshot? Snapshot, DateTime? ReadAtUtc) ReadSavedSnapshot()
    {
        if (!File.Exists(databasePath)) return (null, null);
        try
        {
            using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
            return ReadSnapshot(connection) is { } snapshot ? (snapshot, File.GetLastWriteTimeUtc(databasePath)) : (null, null);
        }
        catch (SqliteException exception) when (IsInvalidSnapshot(exception))
        {
            return (null, null);
        }
    }

    private static bool IsInvalidSnapshot(SqliteException exception) => exception.SqliteErrorCode is 1 or 11 or 26;

    private static async Task<GameIndexSnapshot> PopulateAsync(SqliteConnection connection, GameIndexSnapshot snapshot,
        GamePackageInventory inventory, IPackageIndexReader reader, List<string> issues, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA user_version = {SchemaVersion};" + """
            CREATE TABLE resource_keys (
                type INTEGER NOT NULL, group_id INTEGER NOT NULL, instance INTEGER NOT NULL,
                PRIMARY KEY (type, group_id, instance)
            ) WITHOUT ROWID, STRICT;
            CREATE TABLE snapshot (
                id INTEGER PRIMARY KEY CHECK (id = 1), game_root TEXT NOT NULL, game_version TEXT,
                package_fingerprint TEXT NOT NULL, is_complete INTEGER NOT NULL CHECK (is_complete IN (0, 1))
            ) STRICT;
            """;
        command.ExecuteNonQuery();

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO resource_keys VALUES ($type, $group, $instance) ON CONFLICT DO NOTHING;";
        var type = insert.Parameters.Add("$type", SqliteType.Integer);
        var group = insert.Parameters.Add("$group", SqliteType.Integer);
        var instance = insert.Parameters.Add("$instance", SqliteType.Integer);
        insert.Prepare();
        foreach (var package in inventory.Packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await reader.ReadIndexAsync(package.Path, cancellationToken).ConfigureAwait(false);
            if (result.Issue is { } issue)
            {
                issues.Add($"{issue.Path} · {issue.Code} · {issue.Message}");
                continue;
            }
            foreach (var entry in result.Summary!.Resources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Compression == PackageCompression.Deleted) continue;
                // Signed SQLite integers preserve every bit and use fewer bytes for small values.
                type.Value = unchecked((int)entry.Key.Type);
                group.Value = unchecked((int)entry.Key.Group);
                instance.Value = unchecked((long)entry.Key.Instance);
                insert.ExecuteNonQuery();
            }
        }

        snapshot = snapshot with { IsComplete = issues.Count == 0 };
        command.CommandText = "INSERT INTO snapshot VALUES (1, $root, $version, $fingerprint, $complete);";
        command.Parameters.AddWithValue("$root", snapshot.GameRoot);
        command.Parameters.AddWithValue("$version", (object?)snapshot.GameVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("$fingerprint", snapshot.PackageFingerprint);
        command.Parameters.AddWithValue("$complete", snapshot.IsComplete);
        command.ExecuteNonQuery();
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return snapshot;
    }

    private static GameIndexSnapshot? ReadSnapshot(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        if (!Equals(command.ExecuteScalar(), (long)SchemaVersion)) return null;
        command.CommandText = "SELECT game_root, game_version, package_fingerprint, is_complete FROM snapshot WHERE id = 1;";
        using var row = command.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1), row.GetString(2), row.GetBoolean(3)) : null;
    }

    private static long CountResources(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM resource_keys;";
        return (long)command.ExecuteScalar()!;
    }

    private FileStream OpenBuildLock()
    {
        try
        {
            return new FileStream(databasePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (IOException exception) when (IsSharingViolation(exception))
        {
            throw new IOException("另一个 Sieve 正在建立游戏本体索引，请稍后重试。", exception);
        }
    }

    private static bool IsSharingViolation(IOException exception) => (exception.HResult & 0xffff) is 32 or 33;

    private bool CanRetryPublish(Exception exception) => exception is IOException io && IsSharingViolation(io)
        // Windows MoveFileEx can report access denied when an open destination disallows deletion.
        || OperatingSystem.IsWindows() && exception is UnauthorizedAccessException { HResult: unchecked((int)0x80070005) }
            && File.Exists(databasePath);

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false,
        }.ToString());
        try { connection.Open(); }
        catch { connection.Dispose(); throw; }
        return connection;
    }

    private static void DeleteStagingFiles(string path)
    {
        File.Delete(path);
        File.Delete(path + "-journal");
    }
}
