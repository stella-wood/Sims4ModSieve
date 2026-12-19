using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;

namespace Sims4ModSieve.Packages.Tests;

[TestClass]
public sealed class CliGameIndexProbeTests
{
    [TestMethod]
    public void GameInventoryAcceptsTwoOrMoreAsciiDigitsInPackFolders()
    {
        using var temp = new TempDirectory();
        temp.CreateDirectory("Data");
        foreach (var folder in new[] { "SP01", "SP100", "sp1000", "SP1", "SP10X", "SP10７" })
            temp.WriteBytes($"{folder}/content.package", []);

        var inventory = Sims4ModSieve.Caching.GamePackageInventory.Read(temp.Path);

        CollectionAssert.AreEquivalent(new[] { "SP01", "SP100", "sp1000" },
            inventory.Packages.Select(package => package.Folder).ToArray());
    }

    [TestMethod]
    public async Task GameIndexHelpDistinguishesProbeAndBuildDefaultLocationRules()
    {
        using var temp = new TempDirectory();
        var probe = await Run(temp, "game-index", "probe", "--help");
        var build = await Run(temp, "game-index", "build", "--help");

        Assert.AreEqual(0, probe.Exit, probe.Error);
        StringAssert.Contains(probe.Output, "省略 --game-root 时检查 注册表、Steam 库文件夹、Steam 和 EA App 的常见安装位置。");
        Assert.AreEqual(0, build.Exit, build.Error);
        StringAssert.Contains(build.Output, "先用已保存的安装位置，其次用上次读取的位置，最后查找 注册表、Steam 库文件夹、Steam 和 EA App");
        StringAssert.Contains(build.Output, "所选位置离线时，有该位置的快照即可复用。");
    }

    [TestMethod]
    public async Task ProbeReportsVersionFoldersAndResourceCountsWithoutWritingSettings()
    {
        using var temp = new TempDirectory();
        var basePackage = new DbpfFixtureBuilder().AddResource(type: 0x034AEECB, instanceLo: 1).Build();
        var expansion = new DbpfFixtureBuilder().AddResource(type: 0x034AEECB, instanceLo: 1)
            .AddResource(type: 0xC0DB5AE7, instanceLo: 2).Build();
        var patch = new DbpfFixtureBuilder().AddResource(type: 0x8B18FF6E, instanceLo: 1).Build();
        temp.WriteBytes("Data/Client/base.package", basePackage);
        temp.WriteBytes("EP01/expansion.PACKAGE", expansion);
        temp.WriteBytes("Delta/EP01/subfolder/patch.package", patch);
        temp.WriteFile("Mods/ignored.package", "invalid");
        var exe = Path.Combine(temp.CreateDirectory("Game", "Bin"), "TS4_DX9_x64.exe");
        File.Copy(typeof(CliGameIndexProbeTests).Assembly.Location, exe);
        var version = FileVersionInfo.GetVersionInfo(exe).FileVersion;

        var (exit, output, error) = await Run(temp, "game-index", "probe", "--game-root", temp.Path);

        Assert.AreEqual(0, exit, error);
        StringAssert.Contains(output, $"游戏安装位置：{temp.Path}");
        StringAssert.Contains(output, "位置来源：手动指定（--game-root）");
        StringAssert.Contains(output, $"游戏版本：{version}（{exe} 的文件版本）");
        StringAssert.Contains(output, $"已发现的 package：3 个，{basePackage.Length + expansion.Length + patch.Length} 字节");
        StringAssert.Contains(output, $"  Data · 1 个 · {basePackage.Length} 字节");
        StringAssert.Contains(output, $"  EP01 · 1 个 · {expansion.Length} 字节");
        StringAssert.Contains(output, $"  Delta · 1 个 · {patch.Length} 字节");
        StringAssert.Contains(output, "目录表读完：3/3 个 package");
        StringAssert.Contains(output, "资源总数（按读完的目录表条目计）：4");
        StringAssert.Contains(output, "CASP · 0x034AEECB · 2");
        StringAssert.Contains(output, "OBJD · 0xC0DB5AE7 · 1");
        StringAssert.Contains(output, "COBJ · 0x319E4F1D · 0");
        StringAssert.Contains(output, "SimHotspotControl · 0x8B18FF6E · 1");
        StringAssert.Contains(output, "读取失败的 package：0 个");
        Assert.IsFalse(Directory.Exists(Path.Combine(temp.Path, "settings")));
    }

    [TestMethod]
    public async Task ProbeListsUnreadablePackagesAndKeepsCompleteCountsWithoutAVersion()
    {
        using var temp = new TempDirectory();
        var unreadable = temp.WriteFile("Data/invalid.package", "invalid");
        temp.WriteBytes("SP01/readable.package", new DbpfFixtureBuilder().AddResource(type: 0x319E4F1D).Build());

        var (exit, output, error) = await Run(temp, "game-index", "probe", "--game-root", temp.Path);

        Assert.AreEqual(1, exit, error);
        StringAssert.Contains(output, "游戏版本：找不到");
        StringAssert.Contains(output, "目录表读完：1/2 个 package");
        StringAssert.Contains(output, "COBJ · 0x319E4F1D · 1");
        StringAssert.Contains(output, "读取失败的 package：1 个");
        StringAssert.Contains(output, $"{unreadable} · {PackageReadIssueCode.TooSmallForHeader}");
    }

    [TestMethod]
    public async Task ProbeRejectsAnExplicitDirectoryWithoutGameData()
    {
        using var temp = new TempDirectory();

        var (exit, output, error) = await Run(temp, "game-index", "probe", "--game-root", temp.Path);

        Assert.AreEqual(2, exit);
        Assert.AreEqual(string.Empty, output);
        StringAssert.Contains(error, temp.Path);
        StringAssert.Contains(error, "缺少 Data 文件夹");
    }

    private static async Task<(int Exit, string Output, string Error)> Run(TempDirectory temp, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliCommands.RunAsync(args, new DuplicateSettingsStore(Path.Combine(temp.Path, "settings")), output, error);
        return (exit, output.ToString(), error.ToString());
    }
}
