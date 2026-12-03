using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Core.Tests.Tray;

[TestClass]
public sealed class TrayCcCheckTests
{
    [TestMethod]
    public void CompareMatchesByKindAndInstanceAndKeepsEveryProvidingPackage()
    {
        const ulong sofa = 0xFF95D3B6ABEDEA38;
        var entry = Entry(new(TrayReferenceKind.Clothing, 0x229C, 8, false),
            new(TrayReferenceKind.Object, sofa, 3, false),
            new(TrayReferenceKind.GeneticPart, 12, 1, false),
            new(TrayReferenceKind.SkinTone, 13, 1, false),
            new(TrayReferenceKind.FaceModifier, 14, 1, true));
        var mods = new TrayModIndex(new Dictionary<ulong, IReadOnlyList<TrayModResource>>
        {
            [0x229C] = [new(0x034AEECB, "lashes.package"), new(0x3C1AF1F2, "thumbnail.package")],
            [sofa] = [new(0xC0DB5AE7, "one.package"), new(0x319E4F1D, "one.package"), new(0x319E4F1D, "two.package")],
            [13] = [new(0x034AEECB, "wrong-type.package")],
        }, true);
        var game = new HashSet<ResourceInstanceQuery> { new(0x229C, 0x034AEECB), new(12, 0x034AEECB) };

        var queries = TrayCcCheck.CollectQueries([entry, entry], CancellationToken.None);
        Assert.AreEqual(6, queries.Count);
        Assert.Contains(new ResourceInstanceQuery(14, null), queries);
        var report = TrayCcCheck.Compare("Tray", [entry], mods, game, TrayGameInfo.Available);
        var matched = report.Entries.Single();
        CollectionAssert.AreEqual(new[] { TrayReferenceSupply.Mod, TrayReferenceSupply.Mod, TrayReferenceSupply.Game,
            TrayReferenceSupply.PossiblyMissing, TrayReferenceSupply.Unconfirmed },
            matched.References.Select(reference => reference.Match.Supply).ToArray());
        CollectionAssert.AreEqual(new[] { "lashes.package" }, matched.References[0].Match.ModPackages.ToArray());
        Assert.IsTrue(matched.References[0].Match.OverridesGame);
        CollectionAssert.AreEqual(new[] { "one.package", "two.package" }, matched.References[1].Match.ModPackages.ToArray());
        Assert.IsFalse(matched.References[1].Match.OverridesGame);
        Assert.AreEqual(1, matched.UnconfirmedCount);
        Assert.AreEqual(0, report.UnknownEntryCount);
        Assert.AreEqual(1, report.PossiblyMissingEntryCount);
    }

    [TestMethod]
    [DataRow(TrayGameInfo.Incomplete, true)]
    [DataRow(TrayGameInfo.Unavailable, true)]
    [DataRow(TrayGameInfo.Disabled, true)]
    [DataRow(TrayGameInfo.Available, false)]
    public void CompareLeavesMissesUnknownWhenEitherInventoryCannotProveAbsence(TrayGameInfo gameInfo, bool modsComplete)
    {
        var entry = Entry(new(TrayReferenceKind.Clothing, 1, 1, false),
            new(TrayReferenceKind.FaceModifier, 2, 1, true));
        var gameOnly = Entry(new TrayReference(TrayReferenceKind.Clothing, 3, 1, false));
        var game = gameInfo is TrayGameInfo.Available or TrayGameInfo.Incomplete
            ? new HashSet<ResourceInstanceQuery> { new(3, 0x034AEECB) } : [];
        var report = TrayCcCheck.Compare("Tray", [entry, gameOnly],
            new(new Dictionary<ulong, IReadOnlyList<TrayModResource>>(), modsComplete), game, gameInfo);

        Assert.AreEqual(TrayReferenceSupply.Unknown, report.Entries[0].References[0].Match.Supply);
        Assert.AreEqual(TrayReferenceSupply.Unconfirmed, report.Entries[0].References[1].Match.Supply);
        Assert.AreEqual(game.Count == 0 ? TrayReferenceSupply.Unknown : TrayReferenceSupply.Game,
            report.Entries[1].References[0].Match.Supply);
        Assert.AreEqual(game.Count == 0 ? 2 : 1, report.UnknownEntryCount);
        Assert.AreEqual(0, report.PossiblyMissingEntryCount);
    }

    private static TrayEntry Entry(params TrayReference[] references) =>
        new(1, "条目", TrayEntryType.Household, references, TrayReadStatus.Complete, null);
}
