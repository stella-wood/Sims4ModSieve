using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Desktop.Services;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class DuplicateRunServiceTests
{
    [TestMethod]
    public async Task UsesStableSourceOrderFixedExtensionsAndModsRoot()
    {
        using var temporary = new TempDirectory { StrictCleanup = true };
        var downloads = temporary.CreateDirectory("downloads");
        var mods = temporary.CreateDirectory("Mods");
        var externalCopy = Path.Combine(downloads, "chair-copy.package");
        var modsCopy = Path.Combine(mods, "chair.package");
        File.WriteAllText(externalCopy, "same");
        File.WriteAllText(modsCopy, "same");
        File.WriteAllText(Path.Combine(downloads, "ignored.txt"), "ignored");
        File.WriteAllText(Path.Combine(mods, "ignored-copy.txt"), "ignored");
        var service = new DuplicateRunService(DuplicateScanner.CreateDefault());

        var report = await service.RunAsync(new DuplicateRunInput(
            [
                new DuplicateRunSource(downloads, "下载"),
                new DuplicateRunSource(mods, "Mods"),
            ],
            mods));

        Assert.AreEqual(2, report.DiscoveredFileCount);
        Assert.AreEqual(1, report.Groups.Count);
        Assert.AreEqual(modsCopy, report.Groups[0].SuggestedKeepPath);
        CollectionAssert.AreEqual(new[] { externalCopy }, report.Groups[0].SuggestedDeletePaths.ToArray());
        CollectionAssert.AreEqual(new[] { "目录 1", "目录 2" }, report.Sources.Select(source => source.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "下载", "Mods" }, report.Sources.Select(source => source.Label).ToArray());
    }

    [TestMethod]
    public async Task PassesCancellationToTheScanner()
    {
        using var temporary = new TempDirectory { StrictCleanup = true };
        var source = temporary.CreateDirectory("source");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = new DuplicateRunService(DuplicateScanner.CreateDefault());

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => service.RunAsync(
            new DuplicateRunInput([new DuplicateRunSource(source, "source")]),
            cancellationToken: cancellation.Token));
    }
}
