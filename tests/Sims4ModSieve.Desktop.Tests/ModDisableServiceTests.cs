using Sims4ModSieve.Core.Settings;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class ModDisableServiceTests
{
    [TestMethod]
    public void FolderBatchIncludesNestedModsAndLeavesIndividualRecordUnchanged()
    {
        using var files = new Scenario();
        var old = files.Mod("Mods/old.package", "old");
        files.Service.Disable([old]);
        var individual = files.Service.Load().Records.Single();
        var oldJson = JsonNode.Parse(File.ReadAllText(files.Ledger))![0]!;
        Assert.IsFalse(oldJson.AsObject().ContainsKey("FolderBatch"));
        var package = files.Mod("Mods/a.PACKAGE", "package");
        var script = files.Mod("Mods/one/two/b.ts4script", "script");
        var other = files.Mod("Mods/one/notes.txt", "notes");
        var folder = Path.Combine(files.Root, "Mods");

        var result = files.Service.DisableFolder(Path.Combine(folder, "."));
        Assert.IsEmpty(result.Failures);
        CollectionAssert.AreEquivalent(new[] { package, script }, result.CompletedPaths.ToArray());
        Assert.AreEqual("notes", File.ReadAllText(other));
        Assert.AreEqual("script", File.ReadAllText(script + ".off"));
        Assert.IsTrue(Directory.Exists(folder));
        var restarted = new ModDisableService(files.Data);
        var records = restarted.Load().Records;
        Assert.AreEqual(individual, records.Single(r => r.FolderBatch is null));
        Assert.IsTrue(JsonNode.DeepEquals(oldJson, JsonNode.Parse(File.ReadAllText(files.Ledger))![0]));
        var batch = records.Single(r => r.OriginalPath == package).FolderBatch!;
        Assert.AreEqual(folder, batch.FolderPath);
        Assert.AreEqual(batch, records.Single(r => r.OriginalPath == script).FolderBatch);

        var later = files.Mod("Mods/later.package", "later");
        Assert.IsEmpty(restarted.DisableFolder(folder).Failures);
        Assert.AreNotEqual(batch.Id, restarted.Load().Records.Single(r => r.OriginalPath == later).FolderBatch!.Id);
        var restored = restarted.RestoreFolderBatch(batch.Id);
        Assert.IsEmpty(restored.Failures);
        CollectionAssert.AreEquivalent(new[] { package, script }, restored.CompletedPaths.ToArray());
        Assert.AreEqual("package", File.ReadAllText(package));
        Assert.AreEqual("script", File.ReadAllText(script));
        Assert.AreEqual("old", File.ReadAllText(old + ".off"));
        Assert.AreEqual("later", File.ReadAllText(later + ".off"));
    }

    [TestMethod]
    public void FolderSelectionAndRetryKeepOnlyUnrestoredBatchMembers()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/one.package", "first");
        var second = files.Mod("Mods/two.package", "second");
        var third = files.Mod("Mods/three.ts4script", "third");
        var blocked = files.Mod("Mods/blocked.package", "blocked");
        var collision = files.Mod("Mods/collision.package", "mod");
        files.Mod("Mods/collision.package.off", "unrelated");
        var disabled = files.Service.DisableFolder(Path.Combine(files.Root, "Mods"));
        Assert.AreEqual(collision, disabled.Failures.Single().Path);
        Assert.AreEqual("unrelated", File.ReadAllText(collision + ".off"));
        Assert.AreEqual("mod", File.ReadAllText(collision));
        var records = files.Service.Load().Records;
        Assert.HasCount(4, records);
        var retry = records.Single(r => r.OriginalPath == blocked);
        var batchId = retry.FolderBatch!.Id;
        var ids = records.Where(r => r.OriginalPath == first || r.OriginalPath == second).Select(r => r.Id).ToArray();
        CollectionAssert.AreEquivalent(new[] { first, second }, files.Service.Restore(ids).CompletedPaths.ToArray());

        File.WriteAllText(blocked, "replacement");
        var result = new ModDisableService(files.Data).RestoreFolderBatch(batchId);
        Assert.AreEqual(third, result.CompletedPaths.Single());
        Assert.AreEqual(blocked, result.Failures.Single().Path);
        Assert.AreEqual("replacement", File.ReadAllText(blocked));
        Assert.AreEqual(retry, files.Service.Load().Records.Single());
        File.Move(blocked, blocked + ".backup");
        Assert.AreEqual(blocked, files.Service.RestoreFolderBatch(batchId).CompletedPaths.Single());
        Assert.AreEqual("blocked", File.ReadAllText(blocked));
        Assert.IsEmpty(files.Service.Load().Records);
    }

    [TestMethod]
    public void EmptyMissingAndUnreadableRootsNeverWriteLedger()
    {
        using var files = new Scenario();
        var folder = Path.Combine(files.Root, "Mods");
        Assert.AreEqual(folder, files.Service.DisableFolder(folder).Failures.Single().Path);
        Directory.CreateDirectory(folder);
        var empty = files.Service.DisableFolder(folder);
        Assert.IsEmpty(empty.Failures);
        Assert.IsEmpty(empty.CompletedPaths);
        var path = files.Mod("Mods/a.package", "original");
        var service = new ModDisableService(files.Data) { FolderFileSystem = new FolderAccess { Unreadable = folder } };
        Assert.AreEqual(folder, service.DisableFolder(folder).Failures.Single().Path);
        Assert.IsTrue(File.Exists(path));
        Assert.IsFalse(Directory.Exists(files.Data));
    }

    [TestMethod]
    public void FolderDiscoveryReportsUnreadableChildAndSkipsLinksCloudAndProgramFiles()
    {
        using var files = new Scenario();
        var folder = Path.Combine(files.Root, "Mods");
        var denied = files.Mod("Mods/denied/a.package", "a");
        var link = files.Mod("Mods/link/b.package", "b");
        var cloud = files.Mod("Mods/cloud/c.package", "c");
        var fileLink = files.Mod("Mods/d.package", "d");
        var owned = files.Mod("Mods/Sieve/Assets/e.package", "e");
        var player = files.Mod("Mods/Sieve/player.package", "player");
        var normal = files.Mod("Mods/sub/f.ts4script", "f");
        var access = new FolderAccess
        {
            Unreadable = Path.GetDirectoryName(denied),
            ReparsePoints = [Path.GetDirectoryName(link)!, Path.GetDirectoryName(cloud)!, fileLink]
        };
        var service = new ModDisableService(files.Data, Path.Combine(folder, "Sieve")) { FolderFileSystem = access };
        Assert.AreEqual(Path.GetDirectoryName(link), service.DisableFolder(Path.GetDirectoryName(link)!).Failures.Single().Path);
        var result = service.DisableFolder(folder);
        CollectionAssert.AreEquivalent(new[] { player, normal }, result.CompletedPaths.ToArray());
        CollectionAssert.AreEquivalent(access.ReparsePoints.Append(access.Unreadable).ToArray(), result.Failures.Select(f => f.Path).ToArray());
        foreach (var path in new[] { denied, link, cloud, fileLink, owned }) Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public void FolderDisableRechecksFileIdentityAfterDiscovery()
    {
        using var files = new Scenario();
        var path = files.Mod("Mods/a.package", "old");
        var access = new FolderAccess
        {
            AfterStamp = () =>
            {
                File.Move(path, path + ".backup");
                File.WriteAllText(path, "new");
                File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path + ".backup"));
            }
        };
        var service = new ModDisableService(files.Data) { FolderFileSystem = access };
        var result = service.DisableFolder(Path.Combine(files.Root, "Mods"));
        Assert.AreEqual(path, result.Failures.Single().Path);
        Assert.IsEmpty(result.CompletedPaths);
        Assert.AreEqual("new", File.ReadAllText(path));
        Assert.IsFalse(File.Exists(files.Ledger));
    }

    [TestMethod]
    public void FolderCancellationAfterDiscoveryLeavesFilesAndLedgerAlone()
    {
        using var files = new Scenario();
        using var cancel = new CancellationTokenSource();
        var path = files.Mod("Mods/a.package", "a");
        var service = new ModDisableService(files.Data) { FolderFileSystem = new FolderAccess { AfterStamp = cancel.Cancel } };
        Assert.ThrowsExactly<OperationCanceledException>(() => service.DisableFolder(Path.Combine(files.Root, "Mods"), cancel.Token));
        Assert.IsFalse(File.Exists(files.Ledger));
        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public async Task FolderBatchSurvivesRecycleRestoreAndInterruptedBookkeeping()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/one.package", "one");
        var second = files.Mod("Mods/two.ts4script", "two");
        Assert.IsEmpty(files.Service.DisableFolder(Path.Combine(files.Root, "Mods")).Failures);
        var records = files.Service.Load().Records;
        var batch = records.First().FolderBatch!;
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        var deletion = await actions.DeleteAsync(actions.Preflight(records.Select(Candidate).ToArray(), []));
        Assert.IsEmpty(deletion.Failures);
        Assert.HasCount(2, deletion.CompletedPaths);

        var restarted = new ModDisableService(files.Data);
        var history = files.Actions(bin, restarted);
        var deleted = (await history.GetRecentlyDeletedAsync()).Files;
        Assert.HasCount(2, deleted);
        Assert.IsTrue(deleted.All(r => r.DisabledMod?.FolderBatch == batch));
        var normal = deleted.Single(r => r.DisabledMod!.OriginalPath == first);
        Assert.IsEmpty((await history.RestoreDeletedAsync([normal.Id])).Failures);
        Assert.AreEqual(batch, restarted.Load().Records.Single().FolderBatch);

        // 第二个文件已回来，但在 CompleteRecycleRestore 写回前退出。
        var interrupted = restarted.GetRecycledRecords().Single();
        restarted.PrepareRecycleRestore(interrupted.DisabledMod!);
        Assert.IsEmpty((await bin.RestoreAsync([interrupted.Item])).Failures);
        var recovered = new ModDisableService(files.Data);
        CollectionAssert.AreEquivalent(records.ToArray(), recovered.Load().Records.ToArray());
        CollectionAssert.AreEquivalent(new[] { first, second }, recovered.RestoreFolderBatch(batch.Id).CompletedPaths.ToArray());
    }

    [TestMethod]
    public void FolderBatchReconcilesInterruptedDisableAndRestoreAcrossRestarts()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/one.package", "one");
        var second = files.Mod("Mods/two.ts4script", "two");
        var last = files.Mod("Mods/three.package", "three");
        var batch = new DisabledModFolderBatch(Guid.NewGuid().ToString("N"), Path.Combine(files.Root, "Mods"));
        files.WriteLedger(new[] { first, second, last }.Select(path =>
            files.Record(path) with { FolderBatch = batch, DisablePending = true }).ToArray());
        File.Move(first, first + ".off");
        File.Move(second, second + ".off");
        var disabled = new ModDisableService(files.Data).Load();
        Assert.IsEmpty(disabled.Failures);
        CollectionAssert.AreEquivalent(new[] { first, second }, disabled.Records.Select(r => r.OriginalPath).ToArray());
        Assert.IsTrue(disabled.Records.All(r => r.FolderBatch == batch && !r.DisablePending));
        Assert.IsTrue(File.Exists(last));

        File.Move(first + ".off", first);
        var restarted = new ModDisableService(files.Data);
        Assert.AreEqual(disabled.Records.Single(r => r.OriginalPath == second), restarted.Load().Records.Single());
        Assert.AreEqual(second, restarted.RestoreFolderBatch(batch.Id).CompletedPaths.Single());
        Assert.IsEmpty(restarted.Load().Records);
    }

    [TestMethod]
    public void FolderRestoreReportsOneLedgerWriteFailureAfterAllMoves()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/one.package", "one");
        var second = files.Mod("Mods/two.ts4script", "two");
        files.Service.DisableFolder(Path.Combine(files.Root, "Mods"));
        var batchId = files.Service.Load().Records.First().FolderBatch!.Id;
        using (File.Open(files.Ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = files.Service.RestoreFolderBatch(batchId);
            CollectionAssert.AreEquivalent(new[] { first, second }, result.CompletedPaths.ToArray());
            Assert.HasCount(1, result.Failures);
        }
        Assert.IsEmpty(new ModDisableService(files.Data).Load().Records);
        Assert.AreEqual("one", File.ReadAllText(first));
        Assert.AreEqual("two", File.ReadAllText(second));
    }

    private sealed class FolderAccess : IFileSystemAccess
    {
        private readonly PhysicalFileSystemAccess physical = new();
        public string? Unreadable { get; init; }
        public string[] ReparsePoints { get; init; } = [];
        public Action? AfterStamp { get; init; }
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public IReadOnlyList<string> EnumerateFileSystemEntries(string directory) =>
            directory == Unreadable ? throw new UnauthorizedAccessException() : physical.EnumerateFileSystemEntries(directory);
        public FileAttributes GetAttributes(string path) => File.GetAttributes(path)
            | (ReparsePoints.Contains(path) ? FileAttributes.ReparsePoint : 0);
        public FileStamp GetFileStamp(string path)
        {
            var stamp = physical.GetFileStamp(path);
            AfterStamp?.Invoke();
            return stamp;
        }
        public Stream OpenRead(string path) => throw new NotSupportedException();
    }

    [TestMethod]
    [DataRow(".package.off", ".package")]
    [DataRow(".ts4script.OFF", ".ts4script")]
    [DataRow(".packageOFF", ".package")]
    [DataRow(".ts4scriptOFF", ".ts4script")]
    [DataRow(".package.disabled", ".package")]
    [DataRow(".ts4script.DISABLED", ".ts4script")]
    public void ExternalNamesAreRecordedWithoutChangingFileAndRestoreToOriginalName(string disabledExtension, string originalExtension)
    {
        using var files = new Scenario();
        var disabled = files.Mod("Mods/nested/test" + disabledExtension, "external");
        var original = Path.Combine(Path.GetDirectoryName(disabled)!, "test" + originalExtension);
        var identity = PhysicalFileIdentity.Read(disabled);
        var modified = File.GetLastWriteTimeUtc(disabled);

        var registered = files.Service.RegisterExternal([disabled])!;
        Assert.IsEmpty(registered.Failures);
        var record = new ModDisableService(files.Data).Load().Records.Single();
        Assert.IsTrue(record.IsExternal);
        Assert.AreEqual(disabled, record.DisabledPath);
        Assert.AreEqual(original, record.OriginalPath);
        Assert.AreEqual(identity, record.Identity);
        Assert.AreEqual(modified, record.LastWriteTimeUtc);
        Assert.AreEqual("external", File.ReadAllText(disabled));
        Assert.IsFalse(File.Exists(original));
        Assert.IsNull(files.Service.RegisterExternal([disabled, disabled.ToUpperInvariant()]));
        Assert.AreEqual(record.Id, files.Service.Load().Records.Single().Id);

        CollectionAssert.AreEqual(new[] { original }, files.Service.Restore([record.Id]).CompletedPaths.ToArray());
        Assert.AreEqual("external", File.ReadAllText(original));
        Assert.IsFalse(File.Exists(disabled));
        Assert.IsEmpty(files.Service.Load().Records);
    }

    [TestMethod]
    public void LegacyLedgerDefaultsToSieveAndKeepsItsRecordWhenScannedAgain()
    {
        using var files = new Scenario();
        var original = files.Mod("Mods/legacy.package", "legacy");
        var record = files.Record(original);
        File.Move(original, record.DisabledPath);
        files.WriteLedger(record);
        var oldJson = JsonNode.Parse(File.ReadAllText(files.Ledger))!.AsArray();
        Assert.IsTrue(oldJson[0]!.AsObject().Remove("source"));
        File.WriteAllText(files.Ledger, oldJson.ToJsonString());
        var external = files.Mod("Mods/external.ts4script.off", "external");

        Assert.AreEqual(record, files.Service.Load().Records.Single());
        var registered = files.Service.RegisterExternal([record.DisabledPath, external])!;
        Assert.IsEmpty(registered.Failures);
        Assert.HasCount(2, registered.Records);
        Assert.AreEqual(record, registered.Records.Single(item => item.OriginalPath == original));
        var persisted = JsonNode.Parse(File.ReadAllText(files.Ledger))!.AsArray();
        Assert.AreEqual("sieve", persisted[0]!["source"]!.GetValue<string>());
        Assert.IsNull(persisted[0]!["DisabledSuffix"]);
        Assert.AreEqual("external", persisted[1]!["source"]!.GetValue<string>());
        Assert.HasCount(2, new ModDisableService(files.Data).Load().Records);
    }

    [TestMethod]
    public void ExternalRestoreRejectsOccupiedOriginalAndReplacedDisabledFile()
    {
        using var files = new Scenario();
        var disabled = files.Mod("Mods/blocked.packageOFF", "original");
        var original = files.Mod("Mods/blocked.package", "active");
        var record = files.Service.RegisterExternal([disabled])!.Records.Single();
        Assert.IsEmpty(files.Service.Restore([record.Id]).CompletedPaths);
        Assert.AreEqual("active", File.ReadAllText(original));
        Assert.AreEqual("original", File.ReadAllText(disabled));
        File.Delete(original);
        File.Move(disabled, disabled + ".old");
        File.WriteAllText(disabled, "replaced");
        File.SetLastWriteTimeUtc(disabled, record.LastWriteTimeUtc);
        var result = files.Service.Restore([record.Id]);
        Assert.IsEmpty(result.CompletedPaths);
        Assert.IsNotEmpty(result.Failures);
        Assert.AreEqual(record, files.Service.Load().Records.Single());
        Assert.IsFalse(File.Exists(original));
    }

    [TestMethod]
    public void ExternalReconciliationClearsManualRestoreAndDeletionButKeepsUnavailablePath()
    {
        using var files = new Scenario();
        var renamed = files.Mod("Mods/renamed.package.off", "renamed");
        var deleted = files.Mod("Mods/deleted.ts4scriptOFF", "deleted");
        var unavailable = files.Mod("Mods/Offline/offline.package.disabled", "unavailable");
        var retained = files.Service.RegisterExternal([renamed, deleted, unavailable])!.Records
            .Single(record => record.DisabledPath == unavailable);
        var original = renamed[..^4];
        File.Move(renamed, original);
        File.Delete(deleted);
        var folder = Path.GetDirectoryName(unavailable)!;
        Directory.Move(folder, folder + "-moved");

        var result = new ModDisableService(files.Data).Load();
        Assert.AreEqual(retained, result.Records.Single());
        Assert.HasCount(1, result.Failures);
        Assert.AreEqual(retained, JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Single());
        Assert.AreEqual("renamed", File.ReadAllText(original));
    }

    [TestMethod]
    public void AmbiguousExternalSuffixesAndCancelledRegistrationLeaveFilesAlone()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/ambiguous.package.off", "first");
        var second = files.Mod("Mods/ambiguous.packageOFF", "second");
        var result = files.Service.RegisterExternal([first, second])!;
        Assert.IsEmpty(result.Records);
        Assert.HasCount(1, result.Failures);
        Assert.ThrowsExactly<OperationCanceledException>(() => files.Service.RegisterExternal([first], new CancellationToken(true)));
        Assert.IsFalse(File.Exists(files.Ledger));
        Assert.AreEqual("first", File.ReadAllText(first));
        Assert.AreEqual("second", File.ReadAllText(second));
    }

    [TestMethod]
    public async Task ConcurrentExternalRegistrationsMergeIntoOneLedger()
    {
        using var files = new Scenario();
        var first = files.Mod("Mods/first.package.off", "first");
        var second = files.Mod("Mods/second.packageOFF", "second");
        await Task.WhenAll(
            Task.Run(() => files.Service.RegisterExternal([first])),
            Task.Run(() => new ModDisableService(files.Data).RegisterExternal([first, second])));
        CollectionAssert.AreEquivalent(new[] { first, second },
            files.Service.Load().Records.Select(record => record.DisabledPath).ToArray());
    }

    [TestMethod]
    public void DisableRejectsSameStampPhysicalReplacementFromScan()
    {
        using var files = new Scenario();
        var path = files.Mod("replacement.package", "AAAA");
        var info = new FileInfo(path);
        var expected = new FileStamp(info.Length, info.LastWriteTimeUtc, PhysicalFileIdentity.Read(path));
        Assert.IsNotNull(expected.Identity);
        File.Move(path, path + ".old");
        File.WriteAllText(path, "BBBB");
        File.SetLastWriteTimeUtc(path, expected.LastWriteTimeUtc);

        var result = files.Service.Disable([path], new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase)
            { [path] = expected });

        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(1, result.Failures.Count);
        Assert.IsTrue(File.Exists(path));
        Assert.IsFalse(File.Exists(path + ".off"));
    }

    [TestMethod]
    public void RestoreKeepsLegacyRecordWithoutIdentityForManualReview()
    {
        using var files = new Scenario();
        var path = files.Mod("legacy.package", "AAAA");
        Assert.AreEqual(1, files.Service.Disable([path]).CompletedPaths.Count);
        var record = files.Service.Load().Records.Single();
        var legacy = record with { Identity = null };
        File.WriteAllText(files.Ledger, JsonSerializer.Serialize(new[] { legacy }));

        var result = new ModDisableService(files.Data).Restore([record.Id]);

        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.IsTrue(result.Failures.Any(failure => failure.Message.Contains("人工核对", StringComparison.Ordinal)));
        Assert.IsTrue(File.Exists(path + ".off"));
        Assert.AreEqual(1, new ModDisableService(files.Data).Load().Records.Count);
    }

    [TestMethod]
    public void PackageAndScriptDisableInPlaceAndRestoreAcrossRestart()
    {
        using var files = new Scenario();
        var package = files.Mod("nested/mod.package", "package");
        var script = files.Mod("nested/mod.ts4script", "script");
        var modified = File.GetLastWriteTimeUtc(package);
        var result = files.Service.Disable([package, script, package.ToUpperInvariant()]);
        CollectionAssert.AreEquivalent(new[] { package, script }, result.CompletedPaths.ToArray());
        Assert.AreEqual(0, result.Failures.Count);
        Assert.IsFalse(File.Exists(package));
        Assert.AreEqual("package", File.ReadAllText(package + ".off"));
        Assert.AreEqual("script", File.ReadAllText(script + ".off"));
        Assert.AreEqual(modified, File.GetLastWriteTimeUtc(package + ".off"));
        var restarted = new ModDisableService(files.Data);
        var records = restarted.Load().Records;
        Assert.AreEqual(2, records.Count);
        Assert.AreEqual(records.Single(record => record.OriginalPath == package).Identity,
            PhysicalFileIdentity.Read(package + ".off"));
        var restored = restarted.Restore(records.Select(record => record.Id).ToArray());
        Assert.AreEqual(2, restored.CompletedPaths.Count);
        Assert.AreEqual(0, restored.Failures.Count);
        Assert.AreEqual("package", File.ReadAllText(package));
        Assert.AreEqual("script", File.ReadAllText(script));
        Assert.AreEqual(0, new ModDisableService(files.Data).Load().Records.Count);
    }

    [TestMethod]
    public void DisableCollisionReportsPartialSuccessWithoutOverwriting()
    {
        using var files = new Scenario();
        var blocked = files.Mod("blocked.package", "original");
        var allowed = files.Mod("allowed.ts4script", "script");
        File.WriteAllText(blocked + ".off", "existing");
        var result = files.Service.Disable([blocked, allowed]);
        CollectionAssert.AreEqual(new[] { allowed }, result.CompletedPaths.ToArray());
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual("original", File.ReadAllText(blocked));
        Assert.AreEqual("existing", File.ReadAllText(blocked + ".off"));
        Assert.AreEqual(allowed, files.Service.Load().Records.Single().OriginalPath);
    }

    [TestMethod]
    public void FailedMoveIsRemovedFromPreparedBatchWithoutLosingSuccessfulMove()
    {
        using var files = new Scenario();
        var allowed = files.Mod("allowed.package", "allowed");
        var blocked = files.Mod("blocked.ts4script", "blocked");

        using (File.Open(blocked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = files.Service.Disable([allowed, blocked]);
            CollectionAssert.AreEqual(new[] { allowed }, result.CompletedPaths.ToArray());
            Assert.AreEqual(blocked, result.Failures.Single().Path);
        }

        var saved = JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Single();
        Assert.AreEqual(allowed, saved.OriginalPath);
        Assert.IsFalse(saved.DisablePending);
        Assert.AreEqual("allowed", File.ReadAllText(saved.DisabledPath));
        Assert.AreEqual("blocked", File.ReadAllText(blocked));
        Assert.IsFalse(File.Exists(blocked + ".off"));
    }

    [TestMethod]
    public void RestoreCollisionReportsPartialSuccessAndRetainsBlockedRecord()
    {
        using var files = new Scenario();
        var blocked = files.Mod("blocked.package", "original");
        var allowed = files.Mod("allowed.package", "allowed");
        files.Service.Disable([blocked, allowed]);
        File.WriteAllText(blocked, "replacement");
        var result = files.Service.Restore(files.Service.Load().Records.Select(record => record.Id).ToArray());
        CollectionAssert.AreEqual(new[] { allowed }, result.CompletedPaths.ToArray());
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual("replacement", File.ReadAllText(blocked));
        Assert.AreEqual("original", File.ReadAllText(blocked + ".off"));
        Assert.AreEqual(blocked, new ModDisableService(files.Data).Load().Records.Single().OriginalPath);
    }

    [TestMethod]
    public void UnsupportedMissingAndAlreadyDisabledFilesAreNotRenamed()
    {
        using var files = new Scenario();
        var text = files.Mod("notes.txt", "notes");
        var off = files.Mod("old.package.off", "off");
        var missing = Path.Combine(files.Root, "missing.package");
        var result = files.Service.Disable([text, off, missing]);
        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(3, result.Failures.Count);
        Assert.AreEqual("notes", File.ReadAllText(text));
        Assert.AreEqual("off", File.ReadAllText(off));
        Assert.AreEqual(0, files.Service.Load().Records.Count);
    }

    [TestMethod]
    public void FailedLedgerSaveDoesNotRenameOrLoseExistingRecords()
    {
        using var files = new Scenario();
        var first = files.Mod("first.package", "first");
        var second = files.Mod("second.package", "second");
        var third = files.Mod("third.package", "third");
        files.Service.Disable([first]);
        var before = File.ReadAllText(files.Ledger);
        using (File.Open(files.Ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = files.Service.Disable([second, third]);
            Assert.IsEmpty(result.CompletedPaths);
            CollectionAssert.AreEqual(new[] { second, third }, result.Failures.Select(failure => failure.Path).ToArray());
        }
        Assert.IsTrue(File.Exists(second));
        Assert.IsFalse(File.Exists(second + ".off"));
        Assert.IsTrue(File.Exists(third));
        Assert.IsFalse(File.Exists(third + ".off"));
        Assert.AreEqual(before, File.ReadAllText(files.Ledger));
        Assert.AreEqual(first, files.Service.Load().Records.Single().OriginalPath);
    }

    [TestMethod]
    public void RestoreCompletedBeforeLedgerSaveFailureIsReconciledAfterRestart()
    {
        using var files = new Scenario();
        var original = files.Mod("restore.package", "original");
        files.Service.Disable([original]);
        var record = files.Service.Load().Records.Single();
        using (File.Open(files.Ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = files.Service.Restore([record.Id]);
            CollectionAssert.AreEqual(new[] { original }, result.CompletedPaths.ToArray());
            Assert.AreEqual(1, result.Failures.Count);
        }
        Assert.AreEqual("original", File.ReadAllText(original));
        Assert.AreEqual(0, new ModDisableService(files.Data).Load().Records.Count);
        Assert.AreEqual(0, JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Length);
    }

    [TestMethod]
    public void InterruptedRestoreClearsOnlyMatchingMovesAndKeepsUncertainRecords()
    {
        using var files = new Scenario();
        var moved = files.Mod("moved.package", "moved");
        var untouched = files.Mod("untouched.ts4script", "script");
        var replaced = files.Mod("replaced.package", "before");
        var missing = files.Mod("missing.package", "missing");
        Assert.IsEmpty(files.Service.Disable([moved, untouched, replaced, missing]).Failures);
        var records = files.Service.Load().Records;

        // 模拟启用到一半退出，重启前另一个文件被同大小、同时间的新文件替换。
        File.Move(moved + ".off", moved);
        File.Move(replaced + ".off", replaced + ".backup");
        File.WriteAllText(replaced, "after!");
        File.SetLastWriteTimeUtc(replaced, File.GetLastWriteTimeUtc(replaced + ".backup"));
        File.Move(missing + ".off", missing + ".backup");

        var state = new ModDisableService(files.Data).Load();
        CollectionAssert.AreEquivalent(new[] { replaced, missing }, state.Failures.Select(f => f.Path).ToArray());
        var expected = records.Where(r => r.OriginalPath != moved).ToArray();
        CollectionAssert.AreEqual(expected, state.Records.ToArray());
        CollectionAssert.AreEqual(expected, JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!);
        Assert.AreEqual("after!", File.ReadAllText(replaced));
        Assert.AreEqual("script", File.ReadAllText(untouched + ".off"));
    }

    [TestMethod]
    public void InterruptedDisableBeforeRenameClearsOnlyMatchingPendingRecord()
    {
        using var files = new Scenario();
        var original = files.Mod("pending.package", "original");
        files.WriteLedger(files.Record(original));
        var result = new ModDisableService(files.Data).Load();
        Assert.AreEqual(0, result.Records.Count);
        Assert.AreEqual(0, result.Failures.Count);
        Assert.AreEqual("original", File.ReadAllText(original));
        Assert.AreEqual(0, JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Length);
    }

    [TestMethod]
    public void InterruptedDisableAfterRenameRetainsRecoverableRecord()
    {
        using var files = new Scenario();
        var original = files.Mod("pending.ts4script", "original");
        var record = files.Record(original);
        files.WriteLedger(record);
        File.Move(original, record.DisabledPath);
        var service = new ModDisableService(files.Data);
        Assert.AreEqual(record, service.Load().Records.Single());
        Assert.AreEqual(1, service.Restore([record.Id]).CompletedPaths.Count);
        Assert.AreEqual("original", File.ReadAllText(original));
    }

    [TestMethod]
    public void InterruptedDisableBatchRecoversMovedFilesAndClearsUnstartedRecords()
    {
        using var files = new Scenario();
        var moved = files.Record(files.Mod("moved.package", "moved")) with { DisablePending = true };
        var unstarted = files.Record(files.Mod("unstarted.ts4script", "unstarted")) with { DisablePending = true };
        var occupied = files.Record(files.Mod("occupied.package", "original")) with { DisablePending = true };
        files.WriteLedger(moved, unstarted, occupied);
        File.Move(moved.OriginalPath, moved.DisabledPath);
        File.WriteAllText(occupied.DisabledPath, "unrelated");
        // Model a restart after the first rename, before any further moves or the final save.
        var restarted = new ModDisableService(files.Data);
        var state = restarted.Load();

        Assert.AreEqual(moved with { DisablePending = false }, state.Records.Single());
        Assert.IsEmpty(state.Failures);
        Assert.AreEqual(state.Records.Single(), JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Single());
        Assert.AreEqual("unstarted", File.ReadAllText(unstarted.OriginalPath));
        Assert.IsFalse(File.Exists(unstarted.DisabledPath));
        Assert.AreEqual("original", File.ReadAllText(occupied.OriginalPath));
        Assert.AreEqual("unrelated", File.ReadAllText(occupied.DisabledPath));
        CollectionAssert.AreEqual(new[] { moved.OriginalPath }, restarted.Restore([moved.Id]).CompletedPaths.ToArray());
        Assert.AreEqual("moved", File.ReadAllText(moved.OriginalPath));
    }

    [TestMethod]
    public void InterruptedDisableRecoversMatchingOffFileWhenDirectoryOccupiesOriginalPath()
    {
        using var files = new Scenario();
        var record = files.Record(files.Mod("pending.package", "original")) with { DisablePending = true };
        files.WriteLedger(record);
        File.Move(record.OriginalPath, record.DisabledPath);
        Directory.CreateDirectory(record.OriginalPath);

        var restarted = new ModDisableService(files.Data);
        var state = restarted.Load();
        var recovered = record with { DisablePending = false };
        Assert.AreEqual(recovered, state.Records.Single());
        Assert.IsEmpty(state.Failures);
        Assert.AreEqual(recovered, JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Single());

        var blocked = restarted.Restore([record.Id]);
        Assert.IsEmpty(blocked.CompletedPaths);
        Assert.AreEqual(record.OriginalPath, blocked.Failures.Single().Path);
        Assert.IsTrue(Directory.Exists(record.OriginalPath));
        Assert.AreEqual("original", File.ReadAllText(record.DisabledPath));

        Directory.Delete(record.OriginalPath);
        CollectionAssert.AreEqual(new[] { record.OriginalPath }, restarted.Restore([record.Id]).CompletedPaths.ToArray());
        Assert.AreEqual("original", File.ReadAllText(record.OriginalPath));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InterruptedDisableKeepsUncertainRecordWithoutAdoptingUnrelatedOffFile(bool originalPathIsDirectory)
    {
        using var files = new Scenario();
        var record = files.Record(files.Mod("pending.package", "AAAA")) with { DisablePending = true };
        files.WriteLedger(record);
        File.Move(record.OriginalPath, record.OriginalPath + ".backup");
        if (originalPathIsDirectory) Directory.CreateDirectory(record.OriginalPath);
        File.WriteAllText(record.DisabledPath, "BBBB");
        File.SetLastWriteTimeUtc(record.DisabledPath, record.LastWriteTimeUtc);

        var restarted = new ModDisableService(files.Data);
        var state = restarted.Load();
        Assert.AreEqual(record, state.Records.Single());
        Assert.AreEqual(record.OriginalPath, state.Failures.Single().Path);
        Assert.IsEmpty(restarted.Restore([record.Id]).CompletedPaths);
        Assert.AreEqual("BBBB", File.ReadAllText(record.DisabledPath));
        Assert.IsFalse(File.Exists(record.OriginalPath));
        Assert.AreEqual(originalPathIsDirectory, Directory.Exists(record.OriginalPath));
    }

    [TestMethod]
    public void MissingAndChangedFilesRetainRecordsAndCannotBeRestored()
    {
        using var files = new Scenario();
        var missing = files.Mod("missing.package", "original");
        var changed = files.Mod("changed.package", "original");
        var pending = files.Mod("pending.package", "original");
        files.Service.Disable([missing, changed]);
        var records = files.Service.Load().Records.ToList();
        records.Add(files.Record(pending));
        files.WriteLedger(records.ToArray());
        File.Delete(missing + ".off");
        File.WriteAllText(changed + ".off", "changed content");
        File.WriteAllText(pending, "replacement pending");
        var state = new ModDisableService(files.Data).Load();
        Assert.AreEqual(3, state.Records.Count);
        Assert.AreEqual(3, state.Failures.Count);
        var result = files.Service.Restore(state.Records.Select(record => record.Id).ToArray());
        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual("changed content", File.ReadAllText(changed + ".off"));
        Assert.AreEqual("replacement pending", File.ReadAllText(pending));
        Assert.AreEqual(3, files.Service.Load().Records.Count);
    }

    [TestMethod]
    public void UnrecordedOffFilesAreNeverAdoptedOrRestoredByPath()
    {
        using var files = new Scenario();
        var off = files.Mod("manual.package.off", "manual");
        Assert.AreEqual(0, files.Service.Load().Records.Count);
        var result = files.Service.Restore([off]);
        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.AreEqual(1, result.Failures.Count);
        Assert.AreEqual("manual", File.ReadAllText(off));
    }

    [TestMethod]
    public void DirectoryTargetsAreNeverOverwrittenOrMoved()
    {
        using var files = new Scenario();
        var original = files.Mod("directory.package", "original");
        Directory.CreateDirectory(original + ".off");
        Assert.AreEqual(0, files.Service.Disable([original]).CompletedPaths.Count);
        Assert.AreEqual("original", File.ReadAllText(original));
        Directory.Delete(original + ".off");
        files.Service.Disable([original]);
        Directory.CreateDirectory(original);
        var result = files.Service.Restore([files.Service.Load().Records.Single().Id]);
        Assert.AreEqual(0, result.CompletedPaths.Count);
        Assert.IsTrue(Directory.Exists(original));
        Assert.AreEqual("original", File.ReadAllText(original + ".off"));
    }

    [TestMethod]
    public void MalformedLedgerCannotRenameFilesOrBeOverwritten()
    {
        using var files = new Scenario();
        var original = files.Mod("safe.package", "safe");
        var valid = files.Record(original);
        foreach (var bad in new[]
        {
            "{}", "null", "[null]",
            JsonSerializer.Serialize(new[] { valid with { OriginalPath = "relative.package" } }),
            JsonSerializer.Serialize(new[] { valid with { OriginalPath = Path.Combine(files.Root, "notes.txt") } }),
            JsonSerializer.Serialize(new[] { valid with { OriginalPath = Path.Combine(files.Root, "folder", "..", "safe.package") } }),
            JsonSerializer.Serialize(new[] { valid with { Size = -1 } }),
            JsonSerializer.Serialize(new[] { valid, valid }),
        })
        {
            Directory.CreateDirectory(files.Data);
            File.WriteAllText(files.Ledger, bad);
            if (bad == "{}")
            {
                Assert.ThrowsExactly<JsonException>(() => files.Service.Load());
                Assert.ThrowsExactly<JsonException>(() => files.Service.Disable([original]));
                Assert.ThrowsExactly<JsonException>(() => files.Service.Restore([valid.Id]));
            }
            else
            {
                Assert.ThrowsExactly<InvalidDataException>(() => files.Service.Load());
                Assert.ThrowsExactly<InvalidDataException>(() => files.Service.Disable([original]));
                Assert.ThrowsExactly<InvalidDataException>(() => files.Service.Restore([valid.Id]));
            }
            Assert.AreEqual("safe", File.ReadAllText(original));
            Assert.IsFalse(File.Exists(original + ".off"));
            Assert.AreEqual(bad, File.ReadAllText(files.Ledger));
        }
    }

    [TestMethod]
    public void SerializedDisabledPathCannotRedirectRestore()
    {
        using var files = new Scenario();
        var original = files.Mod("mod.package", "mod");
        var unrelated = files.Mod("unrelated.package.off", "unrelated");
        var record = files.Record(original);
        files.WriteLedger(record);
        File.Move(original, record.DisabledPath);
        var json = JsonSerializer.Serialize(new[] { new { record.Id, record.OriginalPath, record.Size,
            record.LastWriteTimeUtc, record.DisabledAtUtc, record.Identity, DisabledPath = unrelated } });
        File.WriteAllText(files.Ledger, json);
        var result = files.Service.Restore([record.Id]);
        Assert.AreEqual(1, result.CompletedPaths.Count);
        Assert.AreEqual("mod", File.ReadAllText(original));
        Assert.AreEqual("unrelated", File.ReadAllText(unrelated));
    }

    [TestMethod]
    public void LegacyManagementDataKeepsIgnoreAndDeletedRecordsWithoutQuarantine()
    {
        using var files = new Scenario();
        var original = files.Mod("old.package", "old");
        var ignored = new IgnoredFileRecord(original, 3, DateTime.UtcNow);
        var deleted = new DeletedFileRecord("deleted", new(original, [0, 0]), 3, DateTime.UtcNow);
        Directory.CreateDirectory(files.Data);
        var path = Path.Combine(files.Data, "file-management.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { Ignored = new[] { ignored }, Deleted = new[] { deleted },
            QuarantineRoot = Path.Combine(files.Root, "Quarantine") }));
        var store = new FileManagementStore(files.Data);
        var state = store.Load();
        Assert.AreEqual(ignored, state.Ignored.Single());
        Assert.AreEqual(deleted.Id, state.Deleted.Single().Id);
        CollectionAssert.AreEqual(deleted.Item.AbsolutePidl, state.Deleted.Single().Item.AbsolutePidl);
        store.Update(data => data);
        Assert.IsFalse(File.ReadAllText(path).Contains("QuarantineRoot", StringComparison.Ordinal));
        Assert.AreEqual(1, new FileManagementStore(files.Data).Load().Deleted.Count);
    }

    [TestMethod]
    public async Task DeletedDisabledFilesRestoreAsOffAcrossRestartWithoutTouchingOriginal()
    {
        using var files = new Scenario();
        var package = files.Mod("mod.package", "package");
        var script = files.Mod("mod.ts4script", "script");
        files.Service.Disable([package, script]);
        var disabled = files.Service.Load().Records.ToArray();
        File.WriteAllText(package, "replacement");
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        var result = await actions.DeleteAsync(actions.Preflight(disabled.Select(Candidate).ToArray(), []));
        CollectionAssert.AreEquivalent(disabled.Select(record => record.DisabledPath).ToArray(), result.CompletedPaths.ToArray());
        Assert.AreEqual(0, result.Failures.Count);
        Assert.AreEqual(0, files.Service.Load().Records.Count);
        Assert.AreEqual(0, files.Service.Load().Failures.Count);
        Assert.AreEqual("replacement", File.ReadAllText(package));
        var restartedMods = new ModDisableService(files.Data);
        var restarted = files.Actions(bin, restartedMods);
        var recent = await restarted.GetRecentlyDeletedAsync();
        Assert.AreEqual(2, recent.Files.Count);
        Assert.IsTrue(recent.Files.All(record => record.DisabledMod is not null && record.Item.OriginalPath.EndsWith(".off", StringComparison.Ordinal)));
        var restored = await restarted.RestoreDeletedAsync(recent.Files.Select(record => record.Id).ToArray());
        Assert.AreEqual(2, restored.CompletedPaths.Count);
        Assert.AreEqual(0, restored.Failures.Count);
        CollectionAssert.AreEquivalent(disabled.Select(record => record.Id).ToArray(), restartedMods.Load().Records.Select(record => record.Id).ToArray());
        Assert.AreEqual("package", File.ReadAllText(package + ".off"));
        Assert.AreEqual("script", File.ReadAllText(script + ".off"));
        Assert.AreEqual("replacement", File.ReadAllText(package));
        Assert.IsFalse(File.Exists(script));
        Assert.AreEqual(0, (await restarted.GetRecentlyDeletedAsync()).Files.Count);
        Assert.AreEqual(0, restartedMods.GetRecycledRecords().Count);
        var enable = restartedMods.Restore(disabled.Select(record => record.Id).ToArray());
        CollectionAssert.AreEqual(new[] { script }, enable.CompletedPaths.ToArray());
        Assert.AreEqual("replacement", File.ReadAllText(package));
        Assert.AreEqual("script", File.ReadAllText(script));
    }

    [TestMethod]
    public async Task UndoDisabledDeletionKeepsOffSuffixAndRestoreFailureKeepsHiddenRecord()
    {
        using var files = new Scenario();
        var original = files.Mod("undo.package", "disabled");
        files.Service.Disable([original]);
        var record = files.Service.Load().Records.Single();
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        await actions.DeleteAsync(actions.Preflight([Candidate(record)], []));
        bin.FailRestore = true;
        var failed = await actions.UndoLastDeleteAsync();
        Assert.AreEqual(0, failed.CompletedPaths.Count);
        Assert.AreEqual(1, failed.Failures.Count);
        Assert.IsTrue(actions.CanUndoLastDelete);
        Assert.AreEqual(0, new ModDisableService(files.Data).Load().Records.Count);
        Assert.IsFalse(File.Exists(record.DisabledPath));
        Assert.AreEqual(1, (await actions.GetRecentlyDeletedAsync()).Files.Count);
        bin.FailRestore = false;
        var restored = await actions.UndoLastDeleteAsync();
        CollectionAssert.AreEqual(new[] { record.DisabledPath }, restored.CompletedPaths.ToArray());
        Assert.AreEqual(0, restored.Failures.Count);
        Assert.IsFalse(actions.CanUndoLastDelete);
        Assert.IsFalse(File.Exists(original));
        Assert.AreEqual("disabled", File.ReadAllText(record.DisabledPath));
        Assert.AreEqual(record.Id, new ModDisableService(files.Data).Load().Records.Single().Id);
        Assert.AreEqual(0, (await actions.GetRecentlyDeletedAsync()).Files.Count);
    }

    [TestMethod]
    public async Task DisabledDeleteRechecksChangesAndRequiresSavedIntentBeforeRecycling()
    {
        using var files = new Scenario();
        var original = files.Mod("protected.package", "disabled");
        files.Service.Disable([original]);
        var record = files.Service.Load().Records.Single();
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        var preflight = actions.Preflight([Candidate(record)], []);
        Assert.IsTrue(preflight.CanExecute);
        Assert.AreEqual(record.Id, files.Service.Load().Records.Single().Id, "仅预检或取消确认不会移除记录");
        Assert.AreEqual(0, bin.DeleteCalls);
        File.AppendAllText(record.DisabledPath, "changed");
        var changed = await actions.DeleteAsync(preflight);
        Assert.AreEqual(0, changed.CompletedPaths.Count);
        Assert.AreEqual(0, bin.DeleteCalls);
        Assert.AreEqual(record.Id, files.Service.Load().Records.Single().Id);
        File.WriteAllText(record.DisabledPath, "disabled");
        File.SetLastWriteTimeUtc(record.DisabledPath, record.LastWriteTimeUtc);
        var before = File.ReadAllText(files.Ledger);
        using (File.Open(files.Ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var blocked = await actions.DeleteAsync(preflight);
            Assert.AreEqual(0, blocked.CompletedPaths.Count);
            Assert.AreEqual(1, blocked.Failures.Count);
            Assert.AreEqual(0, bin.DeleteCalls);
        }
        Assert.AreEqual(before, File.ReadAllText(files.Ledger));
        Assert.AreEqual("disabled", File.ReadAllText(record.DisabledPath));
        Assert.AreEqual(record.Id, files.Service.Load().Records.Single().Id);
    }

    [TestMethod]
    public async Task DisabledDeletionPartialFailureLeavesOnlyFailedFileActive()
    {
        using var files = new Scenario();
        var first = files.Mod("first.package", "first");
        var second = files.Mod("second.ts4script", "second");
        files.Service.Disable([first, second]);
        var records = files.Service.Load().Records.ToArray();
        var bin = new TemporaryRecycleBin(files.Root) { FailDeletePath = first + ".off" };
        var actions = files.Actions(bin);
        var deleted = await actions.DeleteAsync(actions.Preflight(records.Select(Candidate).ToArray(), []));
        CollectionAssert.AreEqual(new[] { second + ".off" }, deleted.CompletedPaths.ToArray());
        Assert.AreEqual(1, deleted.Failures.Count);
        Assert.AreEqual(first, files.Service.Load().Records.Single().OriginalPath);
        Assert.AreEqual(0, files.Service.Load().Failures.Count);
        Assert.AreEqual(second + ".off", (await actions.GetRecentlyDeletedAsync()).Files.Single().Item.OriginalPath);
        Assert.AreEqual("first", File.ReadAllText(first + ".off"));
    }

    [TestMethod]
    public async Task FailedDeletionHistorySaveRecoversExactDisabledEntryFromMirrorAfterRestart()
    {
        using var files = new Scenario();
        var original = files.Mod("mirror.package", "disabled");
        files.Service.Disable([original]);
        var record = files.Service.Load().Records.Single();
        var history = new FileManagementStore(files.Data);
        history.Update(data => data);
        var historyPath = Path.Combine(files.Data, "file-management.json");
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        using (File.Open(historyPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var deleted = await actions.DeleteAsync(actions.Preflight([Candidate(record)], []));
            Assert.AreEqual(1, deleted.CompletedPaths.Count);
            Assert.AreEqual(1, deleted.Failures.Count);
        }
        Assert.AreEqual(0, new FileManagementStore(files.Data).Load().Deleted.Count);
        var restartedMods = new ModDisableService(files.Data);
        var mirrored = restartedMods.GetRecycledRecords().Single();
        Assert.AreEqual(0, restartedMods.Load().Records.Count);
        var restartedActions = files.Actions(bin, restartedMods);
        var recovered = (await restartedActions.GetRecentlyDeletedAsync()).Files.Single();
        Assert.AreEqual(mirrored.Id, recovered.Id);
        CollectionAssert.AreEqual(mirrored.Item.AbsolutePidl, recovered.Item.AbsolutePidl);
        Assert.AreEqual(record.Id, recovered.DisabledMod!.Id);
        Assert.AreEqual(1, (await restartedActions.RestoreDeletedAsync([recovered.Id])).CompletedPaths.Count);
        Assert.AreEqual("disabled", File.ReadAllText(record.DisabledPath));
        Assert.AreEqual(record.Id, restartedMods.Load().Records.Single().Id);
    }

    [TestMethod]
    public async Task OldRecycledDisabledVersionCannotOverwriteNewOffAndClearedBinLeavesNoGhost()
    {
        using var files = new Scenario();
        var original = files.Mod("version.package", "old version");
        files.Service.Disable([original]);
        var old = files.Service.Load().Records.Single();
        var bin = new TemporaryRecycleBin(files.Root);
        var actions = files.Actions(bin);
        await actions.DeleteAsync(actions.Preflight([Candidate(old)], []));
        var deleted = (await actions.GetRecentlyDeletedAsync()).Files.Single();
        File.WriteAllText(original, "new version contents");
        Assert.AreEqual(1, files.Service.Disable([original]).CompletedPaths.Count);
        var current = files.Service.Load().Records.Single();
        Assert.AreNotEqual(old.Id, current.Id);
        var collision = await actions.RestoreDeletedAsync([deleted.Id]);
        Assert.AreEqual(0, collision.CompletedPaths.Count);
        Assert.AreEqual(1, collision.Failures.Count);
        Assert.AreEqual("new version contents", File.ReadAllText(current.DisabledPath));
        Assert.AreEqual(current.Id, files.Service.Load().Records.Single().Id);
        Assert.AreEqual(1, (await actions.GetRecentlyDeletedAsync()).Files.Count);
        bin.Empty();
        Assert.AreEqual(0, (await actions.GetRecentlyDeletedAsync()).Files.Count);
        Assert.AreEqual(0, files.Service.GetRecycledRecords().Count);
        var restartedMods = new ModDisableService(files.Data);
        Assert.AreEqual(current.Id, restartedMods.Load().Records.Single().Id);
        Assert.AreEqual(0, restartedMods.Load().Failures.Count);
        Assert.AreEqual(0, (await files.Actions(bin, restartedMods).GetRecentlyDeletedAsync()).Files.Count);
    }

    [TestMethod]
    public async Task InterruptedRecycleAndRestoreReconcileOnlyRecordedTransition()
    {
        using var files = new Scenario();
        var original = files.Mod("interrupted.package", "disabled");
        var second = files.Mod("interrupted.ts4script", "script");
        files.Service.Disable([original, second]);
        var record = files.Service.Load().Records.Single(item => item.OriginalPath == original);
        var other = files.Service.Load().Records.Single(item => item.OriginalPath == second);
        files.Service.PrepareRecycle([record]);
        Assert.AreEqual(record.Id, new ModDisableService(files.Data).Load().Records.Single(item => item.OriginalPath == original).Id,
            "回收前中断时实际.off仍在，应继续显示");
        files.Service.PrepareRecycle([record]);
        files.Service.PrepareRecycle([other]);
        var prepared = JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!;
        Assert.AreEqual(2, prepared.Count(item => item.RecyclePending), "准备后续候选不能清掉本批已有回收意图");
        var bin = new TemporaryRecycleBin(files.Root);
        var recycled = (await bin.MoveToRecycleBinAsync([record.DisabledPath, other.DisabledPath])).CompletedItems
            .Single(item => item.OriginalPath == record.DisabledPath);
        var restarted = new ModDisableService(files.Data);
        Assert.AreEqual(0, restarted.Load().Records.Count);
        Assert.AreEqual(0, restarted.Load().Failures.Count);
        var persisted = JsonSerializer.Deserialize<DisabledModRecord[]>(File.ReadAllText(files.Ledger))!.Single(item => item.Id == record.Id);
        Assert.AreEqual(record.Id, persisted.Id, "Shell返回前中断也必须保留原名恢复信息");
        restarted.PrepareRecycleRestore(record);
        Assert.AreEqual(0, new ModDisableService(files.Data).Load().Records.Count,
            "只有恢复意图而.off尚未回来时不能发布已禁用项");
        await bin.RestoreAsync([recycled]);
        var afterRestore = new ModDisableService(files.Data).Load();
        Assert.AreEqual(record.Id, afterRestore.Records.Single().Id);
        Assert.AreEqual(0, afterRestore.Failures.Count);
        Assert.IsFalse(File.Exists(original));
        Assert.AreEqual("disabled", File.ReadAllText(record.DisabledPath));
    }

    private static FileDeletionCandidate Candidate(DisabledModRecord record) =>
        new(record.DisabledPath, record.Size, record.LastWriteTimeUtc, "", record, record.Identity);

    private sealed class TemporaryRecycleBin(string root) : IRecycleBinAdapter
    {
        private readonly string directory = Path.Combine(root, "Recycle");
        private int sequence;
        public int DeleteCalls { get; private set; }
        public bool FailRestore { get; set; }
        public string? FailDeletePath { get; set; }
        public bool CanRecycle(string path) => true;

        public Task<RecycleBinDeleteResult> MoveToRecycleBinAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
        {
            DeleteCalls++;
            Directory.CreateDirectory(directory);
            var completed = new List<RecycleBinItem>();
            var failures = new List<FileActionFailure>();
            foreach (var path in paths)
            {
                if (path == FailDeletePath) { failures.Add(new(path, "模拟回收失败")); continue; }
                var target = Path.Combine(directory, (++sequence).ToString());
                File.Move(path, target);
                completed.Add(new(path, [4, 0, (byte)sequence, 0, 0, 0], target));
            }
            return Task.FromResult(new RecycleBinDeleteResult(completed, failures));
        }

        public Task<RecycleBinPresence> QueryAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecycleBinPresence(items.Where(item => File.Exists(item.RecycledPath)).ToArray(),
                items.Where(item => !File.Exists(item.RecycledPath)).ToArray(), []));

        public Task<FileActionBatchResult> RestoreAsync(IReadOnlyList<RecycleBinItem> items, CancellationToken cancellationToken = default)
        {
            var completed = new List<string>();
            var failures = new List<FileActionFailure>();
            foreach (var item in items)
            {
                if (FailRestore || File.Exists(item.OriginalPath)) { failures.Add(new(item.OriginalPath, "模拟恢复失败或目标已存在")); continue; }
                File.Move(item.RecycledPath!, item.OriginalPath);
                completed.Add(item.OriginalPath);
            }
            return Task.FromResult(new FileActionBatchResult(completed, failures, false));
        }

        public void Empty()
        {
            foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
        }
    }

    private sealed class Scenario : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-disable-" + Guid.NewGuid().ToString("N"));
        public string Data => Path.Combine(Root, "data");
        public string Ledger => Path.Combine(Data, "disabled-mods.json");
        public ModDisableService Service { get; }

        public Scenario()
        {
            Directory.CreateDirectory(Root);
            Service = new(Data);
        }

        public string Mod(string relative, string content)
        {
            var path = Path.GetFullPath(Path.Combine(Root, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public DisabledModRecord Record(string path) => new(Guid.NewGuid().ToString("N"), path,
            new FileInfo(path).Length, File.GetLastWriteTimeUtc(path), DateTime.UtcNow,
            Identity: PhysicalFileIdentity.Read(path));

        public void WriteLedger(params DisabledModRecord[] records)
        {
            Directory.CreateDirectory(Data);
            File.WriteAllText(Ledger, JsonSerializer.Serialize(records));
        }

        public FileActionService Actions(IRecycleBinAdapter bin, ModDisableService? mods = null) =>
            new(bin, new PhysicalFileMetadataAccess(), new FileManagementStore(Data), mods ?? Service);

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
