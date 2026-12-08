using Sims4ModSieve.Core.Settings;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class DuplicateSettingsStoreTests
{
    [TestMethod]
    public void ExplicitDataDirectoryIgnoresUserAndLegacySettingsAndReopensSavedSettings()
    {
        using var files = new Sims4ModSieve.Core.Tests.TempDirectory();
        var userData = files.CreateDirectory("user-data");
        foreach (var name in new[] { "Sims4ModSieve", "Sim4ModSieve", "Sims4ModDoctor" })
            files.WriteFile($"user-data/{name}/duplicate-settings.json", "invalid user settings");
        var data = Path.Combine(files.Path, "portable data");
        var store = new DuplicateSettingsStore(userData, dataDirectory: data);

        Assert.AreEqual(data, store.DataDirectory);
        Assert.IsNull(store.Load());
        var mods = files.CreateDirectory("Mods");
        store.Save(new(mods, []));

        Assert.IsTrue(File.Exists(Path.Combine(data, "duplicate-settings.json")));
        Assert.AreEqual(mods, new DuplicateSettingsStore(userData, dataDirectory: data).Load()!.ModsRoot);
        foreach (var name in new[] { "Sims4ModSieve", "Sim4ModSieve", "Sims4ModDoctor" })
            Assert.AreEqual("invalid user settings", File.ReadAllText(Path.Combine(userData, name, "duplicate-settings.json")));
    }

    [TestMethod]
    public void GameIndexDefaultsOnAndSettingsUpdatesPreserveTheSavedChoice()
    {
        using var files = new SettingsViewModelTests.Scenario();
        var path = Path.Combine(files.Folder("Sims4ModSieve"), "duplicate-settings.json");
        File.WriteAllText(path, "{\"ModsRoot\":null,\"Sources\":[]}");
        var settings = files.Store.Load();
        Assert.IsNotNull(settings);
        Assert.IsTrue(settings.UseGameBaseInfo);
        Assert.IsNull(settings.GameRoot);

        var game = files.Folder("Game");
        files.Store.Update(current => current with { UseGameBaseInfo = false, GameRoot = game });
        files.Store.Update(current => current with { TrayRoot = files.Folder("Tray") });
        var reopened = new DuplicateSettingsStore(files.Root).Load();
        Assert.IsNotNull(reopened);
        Assert.IsFalse(reopened.UseGameBaseInfo);
        Assert.AreEqual(game, reopened.GameRoot);
    }

    [TestMethod]
    public void LegacySettingsWithoutTrayStillLoad()
    {
        using var files = new SettingsViewModelTests.Scenario();
        foreach (var name in new[] { "Sims4ModDoctor", "Sim4ModSieve", "Sims4ModSieve" })
        {
            var path = Path.Combine(files.Root, name, "duplicate-settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = "{\"ModsRoot\":\"" + name + "\",\"Sources\":[]}";
            File.WriteAllText(path, json);
            var loaded = new DuplicateSettingsStore(files.Root).Load()!;
            Assert.AreEqual(name, loaded.ModsRoot);
            Assert.IsNull(loaded.TrayRoot);
            Assert.AreEqual(DuplicateHashConcurrency.Auto, loaded.HashConcurrency);
            Assert.AreEqual(json, File.ReadAllText(path));
        }
    }

    [TestMethod]
    public void RenamePrefersMostRecentLegacyDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"s4ms-settings-{Guid.NewGuid():N}");
        try
        {
            foreach (var name in new[] { "Sim4ModSieve", "Sims4ModDoctor" })
            {
                var path = Path.Combine(directory, name, "duplicate-settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(new DuplicateSettings(name, [])));
            }

            Assert.AreEqual("Sim4ModSieve", new DuplicateSettingsStore(directory).Load()?.ModsRoot);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("Sims4ModDoctor")]
    [DataRow("Sim4ModSieve")]
    public void RenameReadsLegacySettingsAndSavesToNewDirectory(string legacyDirectory)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"s4ms-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var legacyPath = Path.Combine(directory, legacyDirectory, "duplicate-settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
            var legacy = new DuplicateSettings(@"D:\Mods", [new SavedScanSource(@"D:\Downloads", false)]);
            var legacyJson = JsonSerializer.Serialize(legacy);
            File.WriteAllText(legacyPath, legacyJson);

            var store = new DuplicateSettingsStore(directory);
            var loaded = store.Load();
            Assert.IsNotNull(loaded);
            Assert.AreEqual(legacy.ModsRoot, loaded.ModsRoot);
            CollectionAssert.AreEqual(legacy.Sources.ToArray(), loaded.Sources.ToArray());

            var updated = new DuplicateSettings(@"D:\NewMods", [new SavedScanSource(@"D:\NewMods", true)]);
            store.Save(updated);
            Assert.IsTrue(File.Exists(Path.Combine(directory, "Sims4ModSieve", "duplicate-settings.json")));
            Assert.AreEqual(legacyJson, File.ReadAllText(legacyPath));

            loaded = new DuplicateSettingsStore(directory).Load();
            Assert.IsNotNull(loaded);
            Assert.AreEqual(updated.ModsRoot, loaded.ModsRoot);
            CollectionAssert.AreEqual(updated.Sources.ToArray(), loaded.Sources.ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
