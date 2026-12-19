using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Tests;

namespace Sims4ModSieve.Caching.Tests;

[TestClass]
public sealed class GameInstallationTests
{
    private static string Escape(string path) => path.Replace(@"\", @"\\");

    [TestMethod]
    public void RegistryPrefers64ThenFallsBackTo32()
    {
        using var temp = new TempDirectory();
        var first = Path.Combine(temp.Path, "64");
        Directory.CreateDirectory(Path.Combine(first, "Data"));
        temp.CreateDirectory("Data");
        foreach (var candidate in new[] { first, Path.Combine(temp.Path, "missing") })
        {
            var result = GamePackageInventory.FindDefaultInstallation(
                (steam, view32) => steam ? throw new AssertFailedException() : view32 ? temp.Path : candidate,
                _ => throw new AssertFailedException(), _ => "");
            Assert.AreEqual((candidate == first ? first : temp.Path, "注册表"), result);
        }
    }

    [TestMethod]
    public void MissingRegistryGameUsesSecondEscapedChineseLibrary()
    {
        using var temp = new TempDirectory();
        var library = Path.Combine(temp.Path, "中文库");
        var root = Path.Combine(library, "steamapps", "common", "The Sims 4");
        Directory.CreateDirectory(Path.Combine(root, "Data"));
        var vdf = $$"""
            "libraryfolders" {
                "0" { "path" "{{Escape(temp.Path)}}" "apps" { "123" "42" } }
                "1" { "path" "{{Escape(library)}}" }
            }
            """;
        var result = GamePackageInventory.FindDefaultInstallation((_, _) => temp.Path, path =>
        {
            Assert.AreEqual(Path.Combine(temp.Path, "steamapps", "libraryfolders.vdf"), path);
            return vdf;
        }, _ => "");
        Assert.AreEqual((root, "Steam 库文件夹"), result);
    }

    [TestMethod]
    public void TruncatedVdfFallsBackToEa()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "steamapps", "common", "The Sims 4", "Data"));
        var ea = Path.Combine(temp.Path, @"EA Games\The Sims 4");
        Directory.CreateDirectory(Path.Combine(ea, "Data"));
        var result = GamePackageInventory.FindDefaultInstallation(
            (steam, _) => steam ? temp.Path : throw new UnauthorizedAccessException(),
            _ => "\"libraryfolders\" { \"0\" { \"path\" \"" + Escape(temp.Path) + "\" }",
            folder => folder == Environment.SpecialFolder.ProgramFiles ? temp.Path : "");
        Assert.AreEqual((ea, "EA App 常见安装位置"), result);
    }

    [TestMethod]
    public void InvalidRegistryAndLockedVdfReturnNoLocation()
    {
        using var temp = new TempDirectory();
        var result = GamePackageInventory.FindDefaultInstallation(
            (steam, view32) => steam ? temp.Path : view32 ? "" : temp.Path + "\0",
            _ => throw new IOException(), _ => "");
        Assert.IsNull(result.Root);
        Assert.IsNull(result.Source);
    }
}

