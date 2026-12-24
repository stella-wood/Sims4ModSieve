using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tray;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Packages.Tests;

[TestClass]
public sealed class GameResourceIndexTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TrayGameMatchesPreserveSnapshotCompletenessAndRejectChangedSnapshots(bool incomplete)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var key = new ResourceKey(0x034AEECB, 0, 17);
        WritePackage(temp, "game/Data/base.package", key);
        if (incomplete) temp.WriteFile("game/Data/broken.package", "broken");
        var index = new GameResourceIndex(data);
        var snapshot = (await index.RefreshAsync(root, new ObservedReader())).Snapshot;
        var queries = new HashSet<ResourceInstanceQuery> { new(17, key.Type), new(18, key.Type) };
        var database = Path.Combine(data, "cache", "game-index.sqlite3");
        var before = File.ReadAllBytes(database);

        var (matches, info) = GameResourceIndex.FindTrayGameMatches(index, queries, true, snapshot);

        Assert.IsTrue(matches.SetEquals([new(17, key.Type)]));
        Assert.AreEqual(incomplete ? TrayGameInfo.Incomplete : TrayGameInfo.Available, info);
        foreach (var selected in new[] { null, snapshot with { PackageFingerprint = "changed" } })
        {
            var unavailable = GameResourceIndex.FindTrayGameMatches(index, queries, true, selected);
            Assert.AreEqual(TrayGameInfo.Unavailable, unavailable.Item2);
            Assert.IsEmpty(unavailable.Item1);
        }
        Assert.AreEqual(TrayGameInfo.Disabled, GameResourceIndex.FindTrayGameMatches(index, queries, false, snapshot).Item2);
        Assert.AreEqual(TrayGameInfo.Unavailable, GameResourceIndex.FindTrayGameMatches(null, queries, true, snapshot).Item2);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(database));
        File.WriteAllText(database, "broken");
        var corrupt = GameResourceIndex.FindTrayGameMatches(index, queries, true, snapshot);
        Assert.AreEqual(TrayGameInfo.Unavailable, corrupt.Item2);
        Assert.IsEmpty(corrupt.Item1);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(3)]
    [DataRow(2)]
    public async Task LegacySnapshotsKeepKnownMatchesButReportIncompleteForAllReads(int? legacyVersion)
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        const ulong instance = 0xFF95D3B6ABEDEA38;
        const uint type = 0xC0DB5AE7;
        var key = new ResourceKey(type, 8, instance);
        WritePackage(temp, "game/Data/base.package", key, new(type, 20, instance));
        var index = new GameResourceIndex(data);
        await index.RefreshAsync(root, new ObservedReader());
        var currentSchema = legacyVersion is null;
        if (legacyVersion is { } version)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(data, "cache", "game-index.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP INDEX resource_keys_instance; PRAGMA user_version = {version};";
            command.ExecuteNonQuery();
        }

        var queries = Enumerable.Range(1, 600).Select(i => new ResourceInstanceQuery((ulong)i, type)).ToHashSet();
        queries.UnionWith([new(instance, type), new(instance, null), new(instance, 0x034AEECB)]);
        var matches = index.FindPresentInstances(queries);

        Assert.IsNotNull(matches);
        Assert.AreEqual(currentSchema, matches.Snapshot.IsComplete);
        Assert.IsTrue(matches.PresentQueries.SetEquals([new(instance, type), new(instance, null)]));
        Assert.AreEqual(currentSchema, index.Inspect(root).Snapshot!.IsComplete);
        var exact = index.FindPresent([key, key with { Group = 3 }]);
        Assert.IsNotNull(exact);
        Assert.AreEqual(currentSchema, exact.Snapshot.IsComplete);
        Assert.IsTrue(exact.PresentKeys.SetEquals([key]));
        if (!currentSchema)
        {
            Assert.IsFalse((await index.RefreshAsync(root, new ObservedReader())).Reused);
            Assert.IsTrue(index.FindPresentInstances(queries)!.Snapshot.IsComplete);
            Assert.IsTrue(index.Inspect(root).Snapshot!.IsComplete);
        }
    }

    [TestMethod]
    public async Task BuildDeduplicatesAndQueriesUnsignedKeysAcrossBatches()
    {
        using var temp = new TempDirectory();
        var shared = new ResourceKey(uint.MaxValue, 0x87654321, 0xFEDCBA9876543210);
        var other = new ResourceKey(7, uint.MaxValue, ulong.MaxValue);
        WritePackage(temp, "Data/base.package", shared, other);
        WritePackage(temp, "Delta/EP01/patch.package", shared);
        var settings = new DuplicateSettingsStore(temp.CreateDirectory("app-data"));
        var index = new GameResourceIndex(settings.DataDirectory);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = new[] { "game-index", "build", "--game-root", temp.Path };

        Assert.IsNull(index.FindPresent([shared]));
        Assert.AreEqual(0, await CliCommands.RunAsync(args, settings, output, error), error.ToString());
        StringAssert.Contains(output.ToString(), "已建立快照");
        StringAssert.Contains(output.ToString(), "去重后的资源键：2 条");
        Assert.IsFalse(File.Exists(SqliteSha256Cache.DatabasePath(settings.DataDirectory)));
        output.GetStringBuilder().Clear();
        Assert.AreEqual(0, await CliCommands.RunAsync(args, settings, output, error), error.ToString());
        StringAssert.Contains(output.ToString(), "已使用现有快照");

        var missing = Enumerable.Range(0, 600).Select(i => new ResourceKey(0x12, 0, (ulong)i));
        var matches = index.FindPresent([shared, .. missing, shared, other]);
        Assert.IsNotNull(matches);
        Assert.IsTrue(matches.Snapshot.IsComplete);
        Assert.IsTrue(matches.PresentKeys.SetEquals([shared, other]));
    }

    [TestMethod]
    public async Task BuildExcludesDeletedMarkersAndRebuildsThePreviousSnapshotFormat()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var deleted = new ResourceKey(1, 0, 1);
        var shared = new ResourceKey(1, 0, 2);
        WritePackage(temp, "game/Data/base.package", shared);
        temp.WriteBytes("game/Delta/patch.package", new DbpfFixtureBuilder()
            .AddContent([], DbpfFixtureBuilder.CompressionDeleted, type: deleted.Type, instanceLo: (uint)deleted.Instance)
            .AddContent([], DbpfFixtureBuilder.CompressionDeleted, type: shared.Type, instanceLo: (uint)shared.Instance)
            .Build());
        var index = new GameResourceIndex(data);
        var reader = new ObservedReader();

        var first = await index.RefreshAsync(root, reader);
        Assert.IsTrue(first.Snapshot.IsComplete);
        Assert.AreEqual(1L, first.ResourceCount);
        Assert.IsTrue(index.FindPresent([deleted, shared])!.PresentKeys.SetEquals([shared]));

        using (var oldFormat = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(data, "cache", "game-index.sqlite3"), Pooling = false,
        }.ToString()))
        {
            oldFormat.Open();
            using var command = oldFormat.CreateCommand();
            command.CommandText = "INSERT INTO resource_keys VALUES (1, 0, 1); PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }
        Assert.IsNull(index.FindPresent([deleted, shared]));
        Assert.IsFalse((await index.RefreshAsync(root, reader)).Reused);
        Assert.AreEqual(4, reader.ReadCount);
        Assert.IsTrue(index.FindPresent([deleted, shared])!.PresentKeys.SetEquals([shared]));
    }

    [TestMethod]
    public async Task FindPresentReturnsNullForAnInvalidSnapshotAndBuildCanReplaceIt()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var key = new ResourceKey(1, 0, 1);
        WritePackage(temp, "game/Data/base.package", key);
        temp.WriteFile("app-data/cache/game-index.sqlite3", "This is not a SQLite database.");
        var index = new GameResourceIndex(data);

        Assert.IsNull(index.FindPresent([key]));
        Assert.IsFalse((await index.RefreshAsync(root, new ObservedReader())).Reused);
        Assert.IsTrue(index.FindPresent([key])!.PresentKeys.SetEquals([key]));
    }

    [TestMethod]
    [DataRow("game_root")]
    [DataRow("package_fingerprint")]
    [DataRow("is_complete")]
    [DataRow("inventory_issues")]
    [DataRow("package_issues")]
    public async Task SnapshotWithMissingRequiredValueIsTreatedAsInvalidAndRebuilt(string column)
    {
        using var temp = new TempDirectory();
        var game = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("data");
        var key = new ResourceKey(1, 0, 1);
        WritePackage(temp, "game/Data/base.package", key);
        // An unreadable package keeps the snapshot incomplete, so the saved issue lists are read as well.
        temp.WriteFile("game/Data/broken.package", "broken");
        var index = new GameResourceIndex(data);
        var reader = LlamaLogicPackageIndexReader.CreateDefault();
        await index.RefreshAsync(game, reader);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(data, "cache", "game-index.sqlite3")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // Damaged pages can return NULL even though the original table forbids it.
            command.CommandText = "CREATE TABLE damaged AS SELECT * FROM snapshot; DROP TABLE snapshot; "
                + $"ALTER TABLE damaged RENAME TO snapshot; UPDATE snapshot SET {column} = NULL;";
            command.ExecuteNonQuery();
        }

        if (column is "game_root" or "package_fingerprint" or "is_complete")
        {
            Assert.IsNull(index.Inspect(game).Snapshot);
            Assert.IsNull(index.FindPresent([key]));
        }
        var rebuilt = await index.RefreshAsync(game, reader);

        Assert.AreEqual(1, rebuilt.ResourceCount);
        Assert.IsNotNull(index.Inspect(game).Snapshot);
        Assert.Contains(key, index.FindPresent([key])!.PresentKeys);
    }

    [TestMethod]
    public async Task RefreshRereadsEveryPackageWhenPathSizeTimestampOrGameVersionChanges()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var first = WritePackage(temp, "game/Data/base.package", new ResourceKey(1, 0, 1));
        var second = WritePackage(temp, "game/EP01/dlc.package", new ResourceKey(2, 0, 2));
        var index = new GameResourceIndex(temp.CreateDirectory("app-data"));
        var reader = new ObservedReader();

        var initial = await index.RefreshAsync(root, reader);
        Assert.AreEqual(2, reader.ReadCount);
        Assert.IsFalse(initial.Reused);
        Assert.IsTrue((await index.RefreshAsync(root, reader)).Reused);
        Assert.AreEqual(2, reader.ReadCount);

        var timestamp = File.GetLastWriteTimeUtc(first).AddMinutes(-5);
        File.SetLastWriteTimeUtc(first, timestamp);
        var touched = await index.RefreshAsync(root, reader);
        Assert.AreNotEqual(initial.Snapshot.PackageFingerprint, touched.Snapshot.PackageFingerprint);
        Assert.AreEqual(4, reader.ReadCount);

        WritePackage(temp, "game/Data/base.package", new ResourceKey(1, 0, 1), new ResourceKey(1, 0, 3));
        File.SetLastWriteTimeUtc(first, timestamp);
        var resized = await index.RefreshAsync(root, reader);
        Assert.AreNotEqual(touched.Snapshot.PackageFingerprint, resized.Snapshot.PackageFingerprint);
        Assert.AreEqual(6, reader.ReadCount);

        File.Move(second, Path.Combine(Path.GetDirectoryName(second)!, "renamed.package"));
        var renamed = await index.RefreshAsync(root, reader);
        Assert.AreNotEqual(resized.Snapshot.PackageFingerprint, renamed.Snapshot.PackageFingerprint);
        Assert.AreEqual(8, reader.ReadCount);

        var exe = Path.Combine(temp.CreateDirectory("game", "Game", "Bin"), "TS4_x64.exe");
        File.Copy(typeof(GameResourceIndexTests).Assembly.Location, exe);
        var versionChanged = await index.RefreshAsync(root, reader);
        Assert.AreEqual(FileVersionInfo.GetVersionInfo(exe).FileVersion, versionChanged.Snapshot.GameVersion);
        Assert.AreEqual(renamed.Snapshot.PackageFingerprint, versionChanged.Snapshot.PackageFingerprint);
        Assert.AreEqual(10, reader.ReadCount);
    }

    [TestMethod]
    public async Task RefreshReusesAnUnchangedBrokenPackageSnapshotAndRebuildsAfterReplacement()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var known = new ResourceKey(1, 0, 1);
        var unconfirmed = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", known);
        var unreadable = temp.WriteFile("game/EP01/broken.package", "invalid");
        var data = temp.CreateDirectory("app-data");
        var index = new GameResourceIndex(data);
        var reader = new ObservedReader();

        var partial = await index.RefreshAsync(root, reader);
        Assert.IsFalse(partial.Snapshot.IsComplete);
        Assert.AreEqual(2, reader.ReadCount);
        StringAssert.Contains(partial.Issues.Single(), unreadable);
        var matches = index.FindPresent([known, unconfirmed]);
        Assert.IsNotNull(matches);
        Assert.IsFalse(matches.Snapshot.IsComplete);
        Assert.IsTrue(matches.PresentKeys.SetEquals([known]));

        var reopened = new GameResourceIndex(data);
        var cached = await reopened.RefreshAsync(root, reader);
        Assert.IsTrue(cached.Reused);
        Assert.AreEqual(partial.Snapshot, cached.Snapshot);
        Assert.AreEqual(partial.ReadAtUtc, cached.ReadAtUtc);
        CollectionAssert.AreEqual(partial.Issues.ToArray(), cached.Issues.ToArray());
        Assert.AreEqual(2, reader.ReadCount);

        WritePackage(temp, "game/EP01/broken.package", unconfirmed);
        var rebuilt = await reopened.RefreshAsync(root, reader);
        Assert.IsFalse(rebuilt.Reused);
        Assert.IsTrue(rebuilt.Snapshot.IsComplete);
        Assert.AreNotEqual(partial.Snapshot.PackageFingerprint, rebuilt.Snapshot.PackageFingerprint);
        Assert.AreEqual(4, reader.ReadCount);
        Assert.IsTrue(reopened.FindPresent([known, unconfirmed])!.PresentKeys.SetEquals([known, unconfirmed]));
    }

    [TestMethod]
    public async Task RefreshRechecksOnlyTheLockedPackageAndRebuildsAfterItsLockIsReleased()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var known = new ResourceKey(1, 0, 1);
        var unavailable = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", known);
        var locked = WritePackage(temp, "game/EP01/locked.package", unavailable);
        var index = new GameResourceIndex(temp.CreateDirectory("app-data"));
        var reader = new ObservedReader();
        GameIndexBuildResult partial;
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            partial = await index.RefreshAsync(root, reader);
            Assert.IsFalse(partial.Snapshot.IsComplete);
            StringAssert.Contains(partial.Issues.Single(), PackageReadIssueCode.AccessFailed);
            Assert.AreEqual(2, reader.ReadCount);

            var cached = await index.RefreshAsync(root, reader);
            Assert.IsTrue(cached.Reused);
            Assert.AreEqual(partial.Snapshot, cached.Snapshot);
            Assert.AreEqual(3, reader.ReadCount);
        }

        var rebuilt = await index.RefreshAsync(root, reader);
        Assert.IsFalse(rebuilt.Reused);
        Assert.IsTrue(rebuilt.Snapshot.IsComplete);
        Assert.AreEqual(partial.Snapshot.PackageFingerprint, rebuilt.Snapshot.PackageFingerprint);
        Assert.IsTrue(index.FindPresent([known, unavailable])!.PresentKeys.SetEquals([known, unavailable]));
    }

    [TestMethod]
    public async Task RefreshRebuildsWhenAnInventoryIssueChangesWithoutChangingPackageFiles()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        WritePackage(temp, "game/Data/base.package", new ResourceKey(1, 0, 1));
        var link = Path.Combine(root, "Data", "linked");
        var target = temp.CreateDirectory("linked-target");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode, await process.StandardError.ReadToEndAsync());
        }
        var index = new GameResourceIndex(temp.CreateDirectory("app-data"));
        var reader = new ObservedReader();

        var partial = await index.RefreshAsync(root, reader);
        Assert.IsFalse(partial.Snapshot.IsComplete);
        StringAssert.Contains(partial.Issues.Single(), link);
        Assert.IsTrue((await index.RefreshAsync(root, reader)).Reused);
        Assert.AreEqual(1, reader.ReadCount);

        Directory.Delete(link);
        var rebuilt = await index.RefreshAsync(root, reader);
        Assert.IsFalse(rebuilt.Reused);
        Assert.IsTrue(rebuilt.Snapshot.IsComplete);
        Assert.AreEqual(partial.Snapshot.PackageFingerprint, rebuilt.Snapshot.PackageFingerprint);
        Assert.AreEqual(2, reader.ReadCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CanceledOrChangedBuildKeepsThePreviousSnapshot(bool cancel)
    {
        using var temp = new TempDirectory();
        using var cancellation = new CancellationTokenSource();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var oldKey = new ResourceKey(1, 0, 1);
        var newKey = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", oldKey);
        var index = new GameResourceIndex(data);
        var first = await index.RefreshAsync(root, new ObservedReader());
        WritePackage(temp, "game/Data/base.package", newKey);
        var modified = WritePackage(temp, "game/GP01/dlc.package", newKey);
        var reader = new ObservedReader(path =>
        {
            if (path == modified)
            {
                if (cancel) cancellation.Cancel();
                else File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(-5));
            }
            return Task.CompletedTask;
        });

        if (cancel)
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => index.RefreshAsync(root, reader, cancellation.Token));
        else
            await Assert.ThrowsExactlyAsync<IOException>(() => index.RefreshAsync(root, reader));

        Directory.Move(root, Path.Combine(temp.Path, "offline"));
        var matches = index.FindPresent([oldKey, newKey]);
        Assert.IsNotNull(matches);
        Assert.AreEqual(first.Snapshot, matches.Snapshot);
        Assert.IsTrue(matches.PresentKeys.SetEquals([oldKey]));
        CollectionAssert.AreEqual(new[] { "game-index.sqlite3" }, Directory.GetFiles(Path.Combine(data, "cache"))
            .Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task ParallelBuildCannotPublishWhileTheFirstBuildIsStagingAndOldSnapshotStaysReadable()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var oldKey = new ResourceKey(1, 0, 1);
        var newKey = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", oldKey);
        var index = new GameResourceIndex(data);
        await index.RefreshAsync(root, new ObservedReader());
        WritePackage(temp, "game/EP01/dlc.package", newKey);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var build = index.RefreshAsync(root, new ObservedReader(_ => { entered.TrySetResult(); return release.Task; }));
        try
        {
            await Task.WhenAny(entered.Task, build);
            if (build.IsCompleted) await build;
            Assert.IsTrue(index.FindPresent([oldKey, newKey])!.PresentKeys.SetEquals([oldKey]));
            await Assert.ThrowsExactlyAsync<IOException>(() => new GameResourceIndex(data).RefreshAsync(root, new ObservedReader()));
        }
        finally
        {
            release.TrySetResult();
            await build;
        }
        Assert.IsTrue(index.FindPresent([oldKey, newKey])!.PresentKeys.SetEquals([oldKey, newKey]));
    }

    [TestMethod]
    public async Task BuildPublishesAfterAShortReadLockWithoutRereadingPackages()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var data = temp.CreateDirectory("app-data");
        var oldKey = new ResourceKey(1, 0, 1);
        var newKey = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", oldKey);
        var index = new GameResourceIndex(data);
        await index.RefreshAsync(root, new ObservedReader());
        WritePackage(temp, "game/EP01/dlc.package", newKey);
        var reader = new ObservedReader();

        Task<GameIndexBuildResult> build;
        using (var oldSnapshot = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(data, "cache", "game-index.sqlite3"), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString()))
        {
            oldSnapshot.Open();
            build = index.RefreshAsync(root, reader);
            var overlap = Task.Delay(TimeSpan.FromMilliseconds(250));
            Assert.AreSame(overlap, await Task.WhenAny(build, overlap), "The old snapshot is still open for reading.");
        }

        Assert.IsFalse((await build).Reused);
        Assert.AreEqual(2, reader.ReadCount);
        Assert.IsTrue(index.FindPresent([oldKey, newKey])!.PresentKeys.SetEquals([oldKey, newKey]));
    }

    [TestMethod]
    public async Task BuildCommandReusesOfflineSnapshotAndHonorsTheSavedSwitch()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "game");
        var key = new ResourceKey(1, 0, 1);
        var store = new DuplicateSettingsStore(temp.CreateDirectory("app-data"));
        store.Save(new(null, []) { GameRoot = root });
        var index = new GameResourceIndex(store.DataDirectory);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(1, await Run());
        StringAssert.Contains(output.ToString(), GameIndexStatus.NoInformation);
        Assert.IsNull(index.Inspect(root).Snapshot);

        WritePackage(temp, "game/Data/base.package", key);
        var exe = Path.Combine(temp.CreateDirectory("game", "Game", "Bin"), "TS4_x64.exe");
        File.Copy(typeof(GameResourceIndexTests).Assembly.Location, exe);
        var version = FileVersionInfo.GetVersionInfo(exe).FileVersion;
        Assert.AreEqual(0, await Run());
        StringAssert.Contains(output.ToString(), "第一次读取游戏本体，以后不用");
        var original = index.Inspect(root);
        Assert.IsNotNull(original.ReadAtUtc);
        Assert.AreEqual(0, await Run());
        StringAssert.Contains(output.ToString(), "已使用现有快照");
        Assert.AreEqual(original.ReadAtUtc, index.Inspect(root).ReadAtUtc);

        File.Move(exe, exe + ".offline");
        Assert.AreEqual(0, await Run());
        StringAssert.Contains(output.ToString(), "已使用现有快照");
        StringAssert.Contains(output.ToString(), $"游戏版本：{version}");
        Assert.AreEqual(original.ReadAtUtc, index.Inspect(root).ReadAtUtc);

        Directory.Move(root, Path.Combine(temp.Path, "offline"));
        Assert.AreEqual(0, await Run());
        StringAssert.Contains(output.ToString(), $"用的是上次读取的游戏本体信息（版本 {version}）");
        Assert.AreEqual(original.ReadAtUtc, index.Inspect(root).ReadAtUtc);
        Assert.IsTrue(index.FindPresent([key])!.PresentKeys.Contains(key));
        Assert.AreEqual(1, await Run("--game-root", Path.Combine(temp.Path, "another-install")));
        StringAssert.Contains(output.ToString(), GameIndexStatus.NoInformation);

        store.Update(settings => settings with { GameRoot = null });
        Assert.AreEqual(0, await Run());
        StringAssert.Contains(output.ToString(), "上次读取的安装位置");
        store.Update(settings => settings with { UseGameBaseInfo = false });
        Assert.AreEqual(1, await Run());
        Assert.AreEqual(GameIndexStatus.NoInformation, output.ToString().Trim());
        Assert.IsTrue(index.FindPresent([key])!.PresentKeys.Contains(key));
        Assert.AreEqual(string.Empty, error.ToString());

        async Task<int> Run(params string[] options)
        {
            output.GetStringBuilder().Clear();
            return await CliCommands.RunAsync(["game-index", "build", .. options], store, output, error);
        }
    }

    [TestMethod]
    public async Task PreparationReturnsOldSnapshotWhenTheInstallationDisappearsDuringRebuild()
    {
        using var temp = new TempDirectory();
        var root = temp.CreateDirectory("game");
        var oldKey = new ResourceKey(1, 0, 1);
        var newKey = new ResourceKey(2, 0, 2);
        WritePackage(temp, "game/Data/base.package", oldKey);
        var index = new GameResourceIndex(temp.CreateDirectory("app-data"));
        var first = await index.RefreshAsync(root, new ObservedReader());
        WritePackage(temp, "game/Data/base.package", newKey);
        var reader = new ObservedReader(_ =>
        {
            Directory.Move(root, Path.Combine(temp.Path, "offline"));
            return Task.CompletedTask;
        });

        var (status, build) = await index.PrepareAsync(index.Inspect(root), reader);

        Assert.IsNull(build);
        Assert.IsFalse(status.IsInstallationAvailable);
        Assert.AreEqual(first.Snapshot, status.Snapshot);
        Assert.AreEqual(first.ReadAtUtc, status.ReadAtUtc);
        Assert.IsTrue(index.FindPresent([oldKey, newKey])!.PresentKeys.SetEquals([oldKey]));
    }

    [TestMethod]
    [TestCategory("RealCorpus")]
    public async Task MeasureRealGameIndexBuild()
    {
        var root = Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_REAL_GAME_ROOT");
        if (string.IsNullOrWhiteSpace(root))
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_REAL_GAME_ROOT to a local game installation to measure its index.");
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliCommands.RunAsync(["game-index", "build", "--game-root", root], settings, output, error);
        Console.WriteLine(output.ToString());
        Assert.AreEqual(0, exit, error + output.ToString());
    }

    private static string WritePackage(TempDirectory temp, string path, params ResourceKey[] keys)
    {
        var builder = new DbpfFixtureBuilder();
        foreach (var key in keys)
            builder.AddResource(type: key.Type, group: key.Group, instanceHi: (uint)(key.Instance >> 32), instanceLo: unchecked((uint)key.Instance));
        return temp.WriteBytes(path, builder.Build());
    }

    private sealed class ObservedReader(Func<string, Task>? afterRead = null) : IPackageIndexReader
    {
        private readonly IPackageIndexReader inner = LlamaLogicPackageIndexReader.CreateDefault();
        internal int ReadCount { get; private set; }

        public async Task<PackageReadResult> ReadIndexAsync(string packagePath, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            var result = await inner.ReadIndexAsync(packagePath, cancellationToken);
            if (afterRead is not null) await afterRead(packagePath);
            return result;
        }
    }
}
