using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Settings;

namespace Sims4ModSieve.Core.Tests.Settings;

[TestClass]
public sealed class IgnoredFileRecordTests
{
    [TestMethod]
    [DataRow("""{"\ud800Ignored":[]}""")]
    [DataRow("""{"Ignored":[{"Path":"\ud800","Size":1}]}""")]
    public void ReportsBrokenUnicodeEscapesAsInvalidData(string json)
    {
        using var temp = new TempDirectory();
        temp.WriteFile("file-management.json", json);

        Assert.ThrowsExactly<InvalidDataException>(() => IgnoredFileRecord.Read(temp.Path));
    }
}
