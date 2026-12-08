using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class WindowsRecycleBinPolicyTests
{
    [TestMethod]
    [DataRow(1, true)]
    [DataRow(null, false)]
    public void MachinePolicyBlocksRecyclingOnlyWhenSet(int? machinePolicy, bool blocked)
    {
        int? ReadPolicy(RegistryHive hive) => hive == RegistryHive.LocalMachine ? machinePolicy : null;

        if (blocked)
        {
            var failure = Assert.ThrowsExactly<IOException>(() => WindowsRecycleBinAdapter.RequireRecyclePolicy(ReadPolicy));
            Assert.AreEqual("该卷的 Windows 回收站已禁用，未改动原文件", failure.Message);
        }
        else
        {
            WindowsRecycleBinAdapter.RequireRecyclePolicy(ReadPolicy);
        }
    }
}
