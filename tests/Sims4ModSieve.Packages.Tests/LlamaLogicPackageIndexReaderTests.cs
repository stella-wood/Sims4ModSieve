using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;

namespace Sims4ModSieve.Packages.Tests;

[TestClass]
public sealed class LlamaLogicPackageIndexReaderTests
{
    [TestMethod]
    public async Task ValidEmptyPackagePreservesZeroResourceInventory()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("empty.package", new DbpfFixtureBuilder().Build());
        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);
        Assert.IsTrue(result.IsSuccess, result.Issue?.Message);
        Assert.AreEqual(0, result.Summary!.ResourceCount);
    }

    private static LlamaLogicPackageIndexReader CreateReader(IFileSystemAccess fileSystem) =>
        new(new PackagePrechecker(fileSystem), fileSystem);

    [TestMethod]
    public async Task ToolingClassificationKeepsCompleteIndexAndDoesNotClassifyNameMapOrUnknownTypes()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("metadata.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x7FB6AD8A).AddResource(type: 0x6BF15BBE)
            .AddResource(type: 0x01357924).AddResource(type: 0x0166038C)
            .AddResource(type: 0xF00DBA5E).Build());
        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsNotNull(result.Summary);
        Assert.AreEqual(5, result.Summary.ResourceCount);
        Assert.IsTrue(new[] { 0x7FB6AD8Au, 0x6BF15BBEu, 0x01357924u }.All(result.Summary.ToolingMetadataTypes.Contains));
        Assert.IsFalse(result.Summary.ToolingMetadataTypes.Contains(0x0166038C));
        Assert.IsFalse(result.Summary.ToolingMetadataTypes.Contains(0xF00DBA5E));
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, result.Summary.Resources.Select(entry => entry.Ordinal).ToArray());
    }

    [TestMethod]
    public void TuningTypesCoverSpecificTuningButNotSimDataOrUnknown()
    {
        Assert.IsTrue(LlamaLogicPackageIndexReader.IsTuningType(0x03B33DDF));
        Assert.IsTrue(LlamaLogicPackageIndexReader.IsTuningType(0x6017E896));
        Assert.IsTrue(LlamaLogicPackageIndexReader.IsTuningType(0xE882D22F));
        Assert.IsTrue(LlamaLogicPackageIndexReader.IsTuningType(0x7DF2169C));
        Assert.IsFalse(LlamaLogicPackageIndexReader.IsTuningType(0x545AC67A));
        Assert.IsFalse(LlamaLogicPackageIndexReader.IsTuningType(0xF00DBA5E));
    }

    [TestMethod]
    [DataRow(0x8B18FF6Eu, "捏人滑杆热点（SimHotspotControl）")]
    [DataRow(0x2BC04EDFu, "贴图（LRLEImage）")]
    [DataRow(0x545AC67Au, "数据表（SimData）")]
    [DataRow(0x3C1AF1F2u, "缩略图（CASPartThumbnail）")]
    [DataRow(0x6017E896u, "调参 XML（BuffTuning）")]
    [DataRow(0xE882D22Fu, "调参 XML（InteractionTuning）")]
    [DataRow(0x62E94D38u, "合并调参（CombinedTuning）")]
    [DataRow(0x0166038Cu, "NameMap（0x0166038C）")]
    [DataRow(0xF00DBA5Eu, "0xF00DBA5E")]
    public void ResourceTypeDisplayNameUsesTranslationAndLibraryFallback(uint type, string expected) =>
        Assert.AreEqual(expected, LlamaLogicPackageIndexReader.GetResourceTypeDisplayName(type));

    [TestMethod]
    [DataRow(0x545AC67Au, "数据表", "(SimData) 0x545AC67A")]
    [DataRow(0x0166038Cu, "NameMap", "(NameMap) 0x0166038C")]
    [DataRow(0xF00DBA5Eu, "0xF00DBA5E", null)]
    public void ResourceTypeLabelUsesBestNameAndShowsNumberInTooltip(uint type, string label, string? tooltip) =>
        Assert.AreEqual((label, tooltip), LlamaLogicPackageIndexReader.GetResourceTypeLabel(type));

    [TestMethod]
    public async Task ReportsEveryResourceKeyInIndexOrder()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("角色.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x034AEECB, group: 0x0000000A, instanceLo: 0xAAAA0001)
            .AddResource(type: 0x034AEECB, group: 0x0000000A, instanceLo: 0xAAAA0002)
            .AddResource(type: 0x00B2D882, group: 0x00000000, instanceLo: 0xBBBB0001)
            .Build());

        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsTrue(result.IsSuccess, $"{result.Issue?.Code} {result.Issue?.Detail}");
        Assert.IsNotNull(result.Summary);
        Assert.AreEqual(3, result.Summary.ResourceCount);
        CollectionAssert.AreEqual(
            new[] { 0, 1, 2 },
            result.Summary.Resources.Select(entry => entry.Ordinal).ToArray());
        CollectionAssert.AreEqual(
            new[] { 0x034AEECBu, 0x034AEECBu, 0x00B2D882u },
            result.Summary.Resources.Select(entry => entry.Key.Type).ToArray());
    }

    [TestMethod]
    public async Task KeepsTheRawCompressionValueEvenWhenItCannotBeClassified()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("资源.package", new DbpfFixtureBuilder()
            .AddResource()
            .Build());

        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsNotNull(result.Summary);
        var entry = result.Summary.Resources.Single();
        Assert.IsFalse(string.IsNullOrWhiteSpace(entry.CompressionRaw));
    }

    // 需求：OperationCanceledException 必须原样传播，不得被转成失败结果。
    [TestMethod]
    public async Task PropagatesCancellationInsteadOfReturningAFailure()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("取消.package", new DbpfFixtureBuilder().AddResources(4).Build());
        using var source = new CancellationTokenSource();
        var reader = CreateReader(
            new CancelOnOpenFileSystem(new PhysicalFileSystemAccess(), source));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => reader.ReadIndexAsync(path, source.Token));
    }

    [TestMethod]
    public async Task PropagatesCancellationRequestedBeforeTheCallStarts()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("先取消.package", new DbpfFixtureBuilder().AddResource().Build());
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path, source.Token));
    }

    // 需求：读取前后文件发生变化时不得返回完整成功。
    [TestMethod]
    public async Task RefusesToReportSuccessWhenTheFileChangesWhileItIsBeingRead()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("变动.package", new DbpfFixtureBuilder().AddResources(3).Build());

        // 第一次取戳发生在预检，第二次发生在读取之后；只让第二次漂移。
        var reader = CreateReader(new StampDriftFileSystem(new PhysicalFileSystemAccess(), 2));
        var result = await reader.ReadIndexAsync(path);

        Assert.IsFalse(result.IsSuccess);
        Assert.IsNotNull(result.Issue);
        Assert.AreEqual(PackageReadIssueCode.ChangedDuringRead, result.Issue.Code);
        Assert.AreEqual(PackageReadStage.Stability, result.Issue.Stage);
        Assert.IsNull(result.Summary);
    }

    // 需求：单个损坏文件不能导致批量分析整体失败。
    [TestMethod]
    public async Task LetsOneBrokenFileFailWithoutAffectingTheRestOfTheBatch()
    {
        using var temp = new TempDirectory();
        var good = new DbpfFixtureBuilder().AddResources(2).Build();
        var paths = new[]
        {
            temp.WriteBytes("一号.package", good),
            temp.WriteBytes("二号.package", DbpfFixtureBuilder.Truncate(good, good.Length - 12)),
            temp.WriteBytes("三号.package", new DbpfFixtureBuilder().WithMagic("ZIP\0").AddResource().Build()),
            temp.WriteBytes("四号.package", good),
        };

        var reader = LlamaLogicPackageIndexReader.CreateDefault();
        var results = new List<PackageReadResult>();
        foreach (var path in paths)
        {
            results.Add(await reader.ReadIndexAsync(path));
        }

        Assert.IsTrue(results[0].IsSuccess);
        Assert.IsFalse(results[1].IsSuccess);
        Assert.IsFalse(results[2].IsSuccess);
        Assert.IsTrue(results[3].IsSuccess, "一个坏文件不应影响它后面的文件。");
        Assert.AreEqual(PackageReadIssueCode.MagicMismatch, results[2].Issue?.Code);
    }

    // 第三方库用有序 HashSet 与以 ResourceKey 为键的字典存索引，重复 TGI 会被折叠。
    // 一个专门用来找重复资源的工具，绝不能在地基上把重复吃掉还报成功。
    [TestMethod]
    public async Task RefusesAPackageWhoseDuplicateKeysWouldBeSilentlyCollapsed()
    {
        using var temp = new TempDirectory();
        var path = temp.WriteBytes("重复键.package", new DbpfFixtureBuilder()
            .AddResource(type: 0x0904DF10, group: 0x0000000A, instanceLo: 0xAAAA0001)
            .AddResource(type: 0x0904DF10, group: 0x0000000A, instanceLo: 0xAAAA0001)
            .AddResource(type: 0x545AC67A, group: 0x0000000A, instanceLo: 0xBBBB0001)
            .Build());

        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsFalse(result.IsSuccess, "重复的资源键被静默折叠了。");
        Assert.AreEqual(PackageReadIssueCode.DuplicateResourceKeys, result.Issue?.Code);
        Assert.IsNull(result.Summary);
    }

    [TestMethod]
    public async Task ReturnsAStructuredFailureForAnEmptyPath()
    {
        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync("   ");

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(PackageReadIssueCode.PathInvalid, result.Issue?.Code);
    }

    [TestMethod]
    public async Task ReturnsAStructuredFailureForAMissingFile()
    {
        using var temp = new TempDirectory();

        var result = await LlamaLogicPackageIndexReader.CreateDefault()
            .ReadIndexAsync(Path.Combine(temp.Path, "没有这个文件.package"));

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(PackageReadIssueCode.NotFound, result.Issue?.Code);
    }

    [TestMethod]
    public async Task ReadsThroughLongUnicodePaths()
    {
        using var temp = new TempDirectory();
        var parts = Enumerable.Range(0, 10)
            .Select(index => $"很长的目录_{index:D2}_abcdefghijkl")
            .ToArray();
        var directory = temp.CreateDirectory(parts);
        var relative = Path.Combine(
            Path.GetRelativePath(temp.Path, directory),
            "模拟人生角色.package");
        var path = temp.WriteBytes(relative, new DbpfFixtureBuilder().AddResources(2).Build());
        Assert.IsGreaterThan(260, directory.Length);

        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsTrue(result.IsSuccess, $"{result.Issue?.Code} {result.Issue?.Detail}");
        Assert.AreEqual(2, result.Summary?.ResourceCount);
    }

    [TestMethod]
    public async Task StopsBeforeTheLibrarySeesAnAbsurdResourceCount()
    {
        using var temp = new TempDirectory();
        var package = new DbpfFixtureBuilder().AddResource().Build();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            package.AsSpan(0x24),
            uint.MaxValue);
        var path = temp.WriteBytes("恶意数量.package", package);

        var result = await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(path);

        Assert.IsFalse(result.IsSuccess);
        Assert.AreEqual(PackageReadIssueCode.ResourceCountExceedsLimit, result.Issue?.Code);
        Assert.AreEqual(PackageReadStage.Precheck, result.Issue?.Stage);
    }
}
