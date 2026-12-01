using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Tests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class DirectoryIdentityTests
{
    [TestMethod]
    public void DirectoryHandleKeepsIdentityAfterRenameAndDistinguishesSamePathReplacement()
    {
        using var temp = new TempDirectory();
        var path = temp.CreateDirectory("original");
        var identity = PhysicalFileIdentity.ReadDirectory(path);
        Assert.IsNotNull(identity);
        var moved = Path.Combine(temp.Path, "moved");
        Directory.Move(path, moved);
        Assert.AreEqual(identity, PhysicalFileIdentity.ReadDirectory(moved));
        Directory.CreateDirectory(path);
        Assert.AreNotEqual(identity, PhysicalFileIdentity.ReadDirectory(path));
    }

    [TestMethod]
    public void DirectoryIdentityRejectsAnOrdinaryFile()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteFile("file.txt", "temporary");
        Assert.Throws<IOException>(() => PhysicalFileIdentity.ReadDirectory(path));
    }

    [TestMethod]
    public void DirectoryIdentityRejectsJunctionWithoutFollowingIt()
    {
        using var temp = new TempDirectory();
        var target = temp.CreateDirectory("target");
        var link = Path.Combine(temp.Path, "junction");
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);
        try { Assert.Throws<IOException>(() => PhysicalFileIdentity.ReadDirectory(link)); }
        finally { Directory.Delete(link); }
        Assert.IsTrue(Directory.Exists(target));
    }
}
