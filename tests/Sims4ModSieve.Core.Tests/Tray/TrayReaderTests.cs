using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Tray;

namespace Sims4ModSieve.Core.Tests.Tray;

[TestClass]
public sealed class TrayReaderTests
{
    [TestMethod]
    public void ExposesOnlyTheFilesGroupedIntoEachTrayEntry()
    {
        using var temp = new TempDirectory();
        var content = temp.WriteBytes("0x0!0x12.householdbinary", Household(Number(10, 42)));
        var metadata = temp.WriteBytes("0x1!0x12.trayitem", Header(0, Number(2, 1)));
        var preview = temp.WriteBytes("0x2!0x12.hhi", [0]);
        var failed = temp.WriteBytes("0x0!0x13.blueprint", [1]);
        temp.WriteBytes("0x0!0x12.txt", [1]);
        temp.WriteBytes("invalid.householdbinary", [1]);

        var entries = TrayReader.Read(temp.Path).ToArray();

        Assert.HasCount(2, entries);
        CollectionAssert.AreEquivalent(new[] { content, metadata, preview }, entries[0].Files.ToArray());
        CollectionAssert.AreEqual(new[] { failed }, entries[1].Files.ToArray());
        Assert.AreEqual(TrayReadStatus.Complete, entries[0].Status);
        Assert.AreEqual(TrayReadStatus.Failed, entries[1].Status);
    }

    [TestMethod]
    public void ReadsHouseholdReferencesAndUsesSpecificMetadataType()
    {
        using var temp = new TempDirectory();
        var title = Field(4, Encoding.UTF8.GetBytes("测试家庭"));
        temp.WriteBytes("0x1!0x12.trayitem", Header(0, [.. Number(2, 1), .. title, .. Field(10, Field(2, []))]));
        temp.WriteBytes("0x2!0x12.hhi", [0]);
        byte[] ids = [.. Field(1, [.. Fixed64(17), .. Fixed64(0)]), 9, .. Fixed64(17), 9, .. Fixed64(18)];
        var outfits = Field(21, Field(1, Field(5, ids)));
        var part = Field(1, [.. Number(1, 23), .. Number(3, 54)]);
        byte[] modifier = [.. Number(1, 31), 21, 0, 0, 128, 63];
        var genetics = Field(28, [.. Field(5, part), .. Field(6, part), .. Field(1, Field(2, modifier))]);
        temp.WriteBytes("0x0!0x12.householdbinary",
            Household([.. outfits, .. genetics, .. Field(18, Field(3, modifier)), .. Number(10, 42),
                .. Number(99, ulong.MaxValue)]));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(0x12UL, entry.Id);
        Assert.AreEqual("测试家庭", entry.Name);
        Assert.AreEqual(TrayEntryType.Household, entry.Type);
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        CollectionAssert.AreEqual(new TrayReference[]
        {
            new(TrayReferenceKind.Clothing, 17, 2, false),
            new(TrayReferenceKind.Clothing, 18, 1, false),
            new(TrayReferenceKind.GeneticPart, 23, 2, false),
            new(TrayReferenceKind.FaceModifier, 31, 2, true),
            new(TrayReferenceKind.SkinTone, 42, 1, false)
        }, entry.References.ToArray());
    }

    [TestMethod]
    [DataRow(0, 0U, TrayReadStatus.Complete)]
    [DataRow(-1, 0U, TrayReadStatus.Failed)]
    [DataRow(0, 1U, TrayReadStatus.Failed)]
    public void ReadsVersionTwoHouseholdsAndRejectsInvalidHeaders(int lengthAdjustment, uint reserved, TrayReadStatus expectedStatus)
    {
        using var temp = new TempDirectory();
        var body = Field(1, Field(6, [.. Number(99, 17), .. Number(10, 42)]));
        byte[] tail = [1, 0, 0, 0, 0];
        var declaredLength = 3 * sizeof(uint) + body.Length + tail.Length + lengthAdjustment;
        temp.WriteBytes("0x0!0x12.householdbinary",
            [.. UInt32(2), .. UInt32((uint)declaredLength), .. UInt32(reserved), .. UInt32((uint)body.Length), .. body, .. tail]);

        var entry = TrayReader.Read(temp.Path).Single();

        Assert.AreEqual(expectedStatus, entry.Status, entry.Reason);
        CollectionAssert.AreEqual(expectedStatus == TrayReadStatus.Complete
            ? new[] { new TrayReference(TrayReferenceKind.SkinTone, 42, 1, false) } : [],
            entry.References.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReadsBuildObjectCountsWithoutTrayitem(bool room)
    {
        using var temp = new TempDirectory();
        const ulong instance = 0xFF95D3B6ABEDEA38;
        byte[] objects = [.. Field(2, Number(15, instance)), .. Field(2, [.. Number(15, 12), .. Number(15, 7)]),
            .. Field(2, Number(15, instance)), .. Field(2, Number(15, 0)), .. Number(7, 100)];
        var directory = Field(1, Number(3, 999));
        byte[] build = room
            ? [.. UInt32(15), .. UInt32((uint)directory.Length), .. directory, .. UInt32(1), .. UInt32(0)]
            : [.. UInt32(0xFEA1BAAD), .. UInt32(2)];
        build = [.. build, .. UInt32((uint)objects.Length), .. objects, 1, 0, 0, 0];
        temp.WriteBytes($"0x0!0x0000000000000012.{(room ? "room" : "blueprint")}", Header(1, SnappyLiteral(build)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual("0x0000000000000012", entry.Name);
        Assert.AreEqual(room ? TrayEntryType.Room : TrayEntryType.Lot, entry.Type);
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        CollectionAssert.AreEqual(new TrayReference[]
        {
            new(TrayReferenceKind.Object, 7, 1, false),
            new(TrayReferenceKind.Object, instance, 2, false)
        }, entry.References.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReadsLotWhenTrayitemIsUnreadable(bool unknownVersion)
    {
        using var temp = new TempDirectory();
        byte[] metadata = unknownVersion ? Header(99, []) : Header(0, [34, 5, 1]);
        temp.WriteBytes("0x1!0x12.trayitem", metadata);
        var objects = Field(2, Number(15, 7));
        byte[] build = [.. UInt32(0xFEA1BAAD), .. UInt32(2), .. UInt32((uint)objects.Length), .. objects];
        temp.WriteBytes("0x0!0x12.blueprint", Header(1, SnappyLiteral(build)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual("0x0000000000000012", entry.Name);
        Assert.AreEqual(TrayEntryType.Lot, entry.Type);
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        Assert.AreEqual("元数据未能读取。", entry.Reason);
        Assert.AreEqual(new TrayReference(TrayReferenceKind.Object, 7, 1, false), entry.References.Single());
    }

    [TestMethod]
    [DataRow(1UL, TrayEntryType.Household)]
    [DataRow(2UL, TrayEntryType.Lot)]
    [DataRow(3UL, TrayEntryType.Room)]
    public void UsesTrayitemTypeNumberWhenNoContentOrSpecificType(ulong typeNumber, TrayEntryType expected)
    {
        using var temp = new TempDirectory();
        temp.WriteBytes("0x1!0x12.trayitem", Header(0, Number(2, typeNumber)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(expected, entry.Type);
        Assert.AreEqual(TrayReadStatus.Unsupported, entry.Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FailsWhenTrayitemTypeContradictsContent(bool specific)
    {
        using var temp = new TempDirectory();
        // 声明为人家，内容却是房子。
        byte[] metadata = specific ? Field(10, Field(2, [])) : Number(2, 1);
        temp.WriteBytes("0x1!0x12.trayitem", Header(0, metadata));
        var objects = Field(2, Number(15, 7));
        byte[] build = [.. UInt32(0xFEA1BAAD), .. UInt32(2), .. UInt32((uint)objects.Length), .. objects];
        temp.WriteBytes("0x0!0x12.blueprint", Header(1, SnappyLiteral(build)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Failed, entry.Status);
        Assert.IsEmpty(entry.References);
    }

    [TestMethod]
    public void TreatsConflictingTrayitemTypesAsUnreadableMetadata()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes("0x1!0x12.trayitem", Header(0, [.. Number(2, 1), .. Field(10, Field(1, []))]));
        temp.WriteBytes("0x0!0x12.householdbinary", Household(Number(10, 42)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        Assert.AreEqual("元数据未能读取。", entry.Reason);
        Assert.AreEqual(42UL, entry.References.Single().Instance);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(5)]
    [DataRow(9)]
    public void AcceptsAnyHouseholdTailLength(int tailLength)
    {
        using var temp = new TempDirectory();
        var body = Field(1, Field(6, Number(10, 42)));
        temp.WriteBytes("0x0!0x12.householdbinary", [.. Header(1, body), .. new byte[tailLength]]);

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        Assert.AreEqual(42UL, entry.References.Single().Instance);
    }

    [TestMethod]
    public void ReportsUnknownRoomObjectSectionAsUnsupported()
    {
        using var temp = new TempDirectory();
        var directory = Field(1, Number(3, 999));
        byte[] build = [.. UInt32(15), .. UInt32((uint)directory.Length), .. directory, .. UInt32(2), .. UInt32(0), .. UInt32(0)];
        temp.WriteBytes("0x0!0x12.room", Header(1, SnappyLiteral(build)));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Unsupported, entry.Status);
    }

    [TestMethod]
    public void IgnoresSizeOfThumbnailsItDoesNotRead()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes("0x0!0x12.householdbinary", Household(Number(10, 42)));
        var path = temp.WriteBytes("0x2!0x12.hhi", []);
        using (var stream = File.OpenWrite(path))
            stream.SetLength(32L * 1024 * 1024 + 1);

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
    }

    [TestMethod]
    public void ReadsSnappyOverlappingCopiesWithAllOffsetWidths()
    {
        using var temp = new TempDirectory();
        // A valid empty object segment followed by 15 zero bytes copied at distance 1.
        byte[] decodedPrefix = [.. UInt32(0xFEA1BAAD), .. UInt32(2), .. UInt32(0)];
        byte[] compressed = [27, 44, .. decodedPrefix, 1, 1, 18, 1, 0, 23, 1, 0, 0, 0];
        temp.WriteBytes("0x0!0x1.blueprint", Header(1, compressed));

        var entry = TrayReader.Read(temp.Path).Single();
        Assert.AreEqual(TrayReadStatus.Complete, entry.Status, entry.Reason);
        Assert.IsEmpty(entry.References);
    }

    [TestMethod]
    [DataRow("truncated")]
    [DataRow("length")]
    [DataRow("oversize")]
    [DataRow("depth")]
    [DataRow("varint")]
    [DataRow("packed")]
    [DataRow("snappy-copy")]
    [DataRow("snappy-length")]
    [DataRow("snappy-budget")]
    public void IsolatesFailedEntries(string damage)
    {
        using var temp = new TempDirectory();
        var house = Household(Number(10, 42));
        switch (damage)
        {
            case "truncated":
                // 截掉 5 字节尾部和 protobuf 的最后 1 字节；尾部本身不校验。
                temp.WriteBytes("0x0!0x1.householdbinary", house[..^6]);
                break;
            case "length":
                house[4] = 255;
                temp.WriteBytes("0x0!0x1.householdbinary", house);
                break;
            case "oversize":
                var path = temp.WriteBytes("0x0!0x1.householdbinary", []);
                using (var stream = File.OpenWrite(path))
                    stream.SetLength(32L * 1024 * 1024 + 1);
                break;
            case "depth":
                byte[] groups = [.. Enumerable.Repeat((byte)11, 17), .. Enumerable.Repeat((byte)12, 17)];
                temp.WriteBytes("0x0!0x1.householdbinary", Household(groups));
                break;
            case "varint":
                temp.WriteBytes("0x0!0x1.householdbinary", Household([80, .. Enumerable.Repeat((byte)255, 10), 1]));
                break;
            case "packed":
                temp.WriteBytes("0x0!0x1.householdbinary", Household(Field(21, Field(1, Field(5, Field(1, [1]))))));
                break;
            case "snappy-copy":
                temp.WriteBytes("0x0!0x1.blueprint", Header(1, [4, 1, 1]));
                break;
            case "snappy-length":
                temp.WriteBytes("0x0!0x1.blueprint", Header(1, [5, 0, 1]));
                break;
            case "snappy-budget":
                temp.WriteBytes("0x0!0x1.blueprint", Header(1, Varint(64 * 1024 * 1024 + 1)));
                break;
        }
        temp.WriteBytes("0x0!0x2.householdbinary", Household(Number(10, 43)));
        temp.WriteBytes("0x0!0x3.rmi", [1]);
        temp.WriteBytes("0x0!0x4.room", Header(2, []));
        temp.WriteBytes("0x0!0xBAD!.room", []);

        var entries = TrayReader.Read(temp.Path).ToArray();
        Assert.HasCount(4, entries);
        Assert.AreEqual(TrayReadStatus.Failed, entries[0].Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(entries[0].Reason));
        Assert.IsEmpty(entries[0].References);
        Assert.AreEqual(TrayReadStatus.Complete, entries[1].Status, entries[1].Reason);
        Assert.AreEqual(43UL, entries[1].References.Single().Instance);
        Assert.AreEqual(TrayReadStatus.Unsupported, entries[2].Status);
        Assert.AreEqual(TrayEntryType.Unknown, entries[2].Type);
        Assert.AreEqual(TrayReadStatus.Unsupported, entries[3].Status);
    }

    private static byte[] Household(byte[] sim) => [.. Header(1, Field(1, Field(6, sim))), 1, 0, 0, 0, 0];
    private static byte[] Header(uint version, byte[] body) => [.. UInt32(version), .. UInt32((uint)body.Length), .. body];
    private static byte[] UInt32(uint value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    private static byte[] Fixed64(ulong value) => [.. UInt32((uint)value), .. UInt32((uint)(value >> 32))];
    private static byte[] Field(int number, byte[] body) => [.. Varint((ulong)(number * 8 + 2)), .. Varint((ulong)body.Length), .. body];
    private static byte[] Number(int number, ulong value) => [.. Varint((ulong)(number * 8)), .. Varint(value)];

    private static byte[] SnappyLiteral(byte[] body) =>
        [.. Varint((ulong)body.Length), .. (body.Length <= 60
            ? new byte[] { (byte)((body.Length - 1) * 4) }
            : new byte[] { 240, (byte)(body.Length - 1) }), .. body];

    private static byte[] Varint(ulong value)
    {
        var data = new List<byte>();
        while (value > 127)
        {
            data.Add((byte)((value & 127) | 128));
            value >>= 7;
        }
        data.Add((byte)value);
        return data.ToArray();
    }
}
