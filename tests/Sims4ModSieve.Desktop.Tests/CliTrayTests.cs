using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class CliTrayTests
{
    [TestMethod]
    public async Task ListsSavedTrayAndContinuesAfterAReadFailure()
    {
        using var temp = new TempDirectory();
        var tray = temp.CreateDirectory("Tray");
        byte[] household = [1, 0, 0, 0, 6, 0, 0, 0, 10, 4, 50, 2, 80, 42, 1, 0, 0, 0, 0];
        var damaged = temp.WriteBytes("Tray/0x1!0x1.blueprint", [1]);
        var valid = temp.WriteBytes("Tray/0x1!0x2.householdbinary", household);
        var settings = new DuplicateSettingsStore(temp.CreateDirectory("settings"));
        settings.Save(new DuplicateSettings(null, [], tray));
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await CliCommands.RunAsync(["tray", "list"], settings, output, error);

        Assert.AreEqual(1, exitCode);
        StringAssert.Contains(output.ToString(), "0x0000000000000001\t0x0000000000000001\t房子\t读取失败");
        StringAssert.Contains(output.ToString(), "0x0000000000000002\t0x0000000000000002\t人家\t已读完");
        StringAssert.Contains(output.ToString(), "肤色\t0x000000000000002A\t1 次");
        Assert.AreEqual("", error.ToString());
        Assert.AreEqual(tray, settings.Load()!.TrayRoot);
        CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(damaged));
        CollectionAssert.AreEqual(household, File.ReadAllBytes(valid));
    }

    [TestMethod]
    public async Task HelpsAndReportsMissingSavedTray()
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(0, await CliCommands.RunAsync(["tray", "list", "--help"], settings, output, error));
        StringAssert.Contains(output.ToString(), "tray list");
        Assert.AreEqual(2, await CliCommands.RunAsync(["tray", "list"], settings, output, error));
        StringAssert.Contains(error.ToString(), "未找到已保存的 Tray 文件夹");
    }

    [TestMethod]
    [TestCategory("RealCorpus")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReportsKnownSofaCountsFromRealTray(bool room)
    {
        var tray = Environment.GetEnvironmentVariable("SIMS4_MOD_SIEVE_REAL_TRAY");
        if (string.IsNullOrWhiteSpace(tray))
            Assert.Inconclusive("Set SIMS4_MOD_SIEVE_REAL_TRAY to the directory containing the two sofa samples.");

        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        settings.Save(new DuplicateSettings(null, [], tray));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await CliCommands.RunAsync(["tray", "list"], settings, output, error);

        Assert.IsTrue(exitCode is 0 or 1, error.ToString());
        var entries = new List<(string Type, Dictionary<ulong, int> Sofas)>();
        foreach (var line in output.ToString().Split(Environment.NewLine))
        {
            var fields = line.Split('\t');
            if (fields is [_, _, "房子" or "房间", "已读完"] && line.StartsWith("0x", StringComparison.Ordinal))
                entries.Add((fields[2], []));
            else if (line.StartsWith("0x", StringComparison.Ordinal))
                entries.Add(("", []));
            else if (fields is ["  物品", var instance, var count] && instance.StartsWith("0xFF95D3B6ABEDEA", StringComparison.Ordinal))
                entries[^1].Sofas.Add(Convert.ToUInt64(instance[2..], 16), int.Parse(count[..^2]));
        }
        if (room)
            Assert.IsTrue(entries.Any(entry => entry.Type == "房间" && HasSofas(entry.Sofas, 5, 0x3B, 0x3C, 0x3E, 0x40, 0x45)),
                "未找到具有 6 种配色、10 个沙发的房间。");
        else
            Assert.IsTrue(entries.Any(entry => entry.Type == "房子" && HasSofas(entry.Sofas, 7, 0x3C, 0x3D, 0x3E, 0x40, 0x41, 0x43)),
                "未找到具有 7 种配色、13 个沙发的房子。");
    }

    private static bool HasSofas(Dictionary<ulong, int> counts, int primaryCount, params ulong[] singleColors) =>
        counts.Count == singleColors.Length + 1
        && counts.GetValueOrDefault(0xFF95D3B6ABEDEA38) == primaryCount
        && singleColors.All(color => counts.GetValueOrDefault(0xFF95D3B6ABEDEA00 | color) == 1);
}
