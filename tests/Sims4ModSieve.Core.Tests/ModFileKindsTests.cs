using Sims4ModSieve.Core.Duplicates;

namespace Sims4ModSieve.Core.Tests;

[TestClass]
public sealed class ModFileKindsTests
{
    [TestMethod]
    [DataRow("a.package", true)]
    [DataRow("a.TS4Script", true)]
    [DataRow("a.package.off", false)]
    [DataRow("a.zip", false)]
    [DataRow("package", false)]
    public void RecognizesOnlyFilesTheGameLoads(string path, bool expected) =>
        Assert.AreEqual(expected, ModFileKinds.IsModFile(path));
}
