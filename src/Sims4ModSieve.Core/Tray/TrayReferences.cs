namespace Sims4ModSieve.Core.Tray;

internal sealed class TrayReferences
{
    private const int MaxDistinctReferences = 250_000;
    private readonly Dictionary<(TrayReferenceKind Kind, ulong Instance), int> counts = [];

    public static IReadOnlyList<TrayReference> Parse(ReadOnlySpan<byte> bytes, TrayEntryType type)
    {
        var file = new TrayBinary(bytes);
        var version = file.UInt32();
        if (version == 2 && type == TrayEntryType.Household)
        {
            if (file.UInt32() != bytes.Length - sizeof(uint))
                throw new InvalidDataException("家庭文件总长度与声明不符。");
            if (file.UInt32() != 0)
                throw new InvalidDataException("家庭文件头的保留字段必须为 0。");
        }
        else if (version != 1)
            throw new NotSupportedException("暂不支持此 Tray 内容文件版本。");
        var body = file.Block(file.UInt32());
        var references = new TrayReferences();
        if (type == TrayEntryType.Household)
        {
            // protobuf 之后的尾部不解析：已知样本都是 5 字节 01 00 00 00 00，含义未确认，长度不作要求。
            references.ReadFields(new TrayBinary(body), Message.Family);
        }
        else
        {
            if (file.HasData)
                throw new InvalidDataException("Snappy 输入长度与声明不符。");
            references.ReadBuild(TraySnappy.Decode(body), type);
        }
        return references.counts.OrderBy(pair => pair.Key.Kind).ThenBy(pair => pair.Key.Instance)
            .Select(pair => new TrayReference(pair.Key.Kind, pair.Key.Instance, pair.Value,
                pair.Key.Kind == TrayReferenceKind.FaceModifier)).ToArray();
    }

    private void ReadBuild(ReadOnlySpan<byte> decoded, TrayEntryType type)
    {
        var build = new TrayBinary(decoded);
        var signature = build.UInt32();
        if (type == TrayEntryType.Lot)
        {
            if (signature != 0xFEA1BAAD)
                throw new InvalidDataException("地块对象段的文件标识无效。");
            if (build.UInt32() != 2)
                throw new NotSupportedException("暂不支持此地块对象段版本。");
        }
        else
        {
            if (signature != 15)
                throw new NotSupportedException("暂不支持此房间内容版本。");
            ReadFields(new TrayBinary(build.Block(build.UInt32())), Message.RoomDirectory);
            // 目录段之后：uint32（已知样本为 1）+ 4 字节（样本为 float 3.0，含义未确认）+ 对象段长度。
            if (build.UInt32() != 1)
                throw new NotSupportedException("暂不支持此房间对象段版本。");
            build.Take(4);
        }
        ReadFields(new TrayBinary(build.Block(build.UInt32())), Message.Objects);
    }

    private enum Message
    {
        Family, AccountFamily, Sim, OutfitList, Outfit, IdList,
        Genetics, PartList, Part, Face, FacePart, RoomDirectory, RoomKey, Objects, Object
    }

    private void ReadFields(TrayBinary reader, Message message)
    {
        var foundFamily = false;
        ulong instance = 0;
        while (reader.HasData)
        {
            var field = reader.Field();
            var child = (message, field.Number, field.Wire) switch
            {
                (Message.Family, 1, 2) => Message.AccountFamily,
                (Message.AccountFamily, 6, 2) => Message.Sim,
                (Message.Sim, 21, 2) => Message.OutfitList,
                (Message.OutfitList, 1, 2) => Message.Outfit,
                (Message.Outfit, 5, 2) => Message.IdList,
                (Message.Sim, 28, 2) => Message.Genetics,
                (Message.Genetics, 5 or 6, 2) => Message.PartList,
                (Message.PartList, 1, 2) => Message.Part,
                (Message.Sim, 18, 2) or (Message.Genetics, 1, 2) => Message.Face,
                (Message.Face, 2 or 3, 2) => Message.FacePart,
                (Message.RoomDirectory, 1, 2) => Message.RoomKey,
                (Message.Objects, 2, 2) => Message.Object,
                _ => (Message?)null
            };
            if (child is { } nested)
            {
                foundFamily |= nested == Message.AccountFamily;
                ReadFields(reader.Message(), nested);
                continue;
            }

            switch (message, field.Number, field.Wire)
            {
                case (Message.IdList, 1, 2):
                    var packed = new TrayBinary(reader.Bytes());
                    while (packed.HasData)
                        Add(TrayReferenceKind.Clothing, packed.UInt64());
                    break;
                case (Message.IdList, 1, 1): Add(TrayReferenceKind.Clothing, reader.UInt64()); break;
                case (Message.Part or Message.FacePart, 1, 0):
                case (Message.Sim, 10, 0):
                case (Message.Object, 15, 0):
                    instance = reader.Varint();
                    break;
                default: reader.Skip(field); break;
            }
        }
        if (message == Message.Family && !foundFamily)
            throw new InvalidDataException("家庭文件缺少家庭数据。");
        switch (message)
        {
            case Message.Part: Add(TrayReferenceKind.GeneticPart, instance); break;
            case Message.FacePart: Add(TrayReferenceKind.FaceModifier, instance); break;
            case Message.Sim: Add(TrayReferenceKind.SkinTone, instance); break;
            case Message.Object: Add(TrayReferenceKind.Object, instance); break;
        }
    }

    private void Add(TrayReferenceKind kind, ulong instance)
    {
        if (instance == 0)
            return;
        var key = (kind, instance);
        if (counts.TryGetValue(key, out var count))
            counts[key] = count + 1;
        else if (counts.Count < MaxDistinctReferences)
            counts.Add(key, 1);
        else
            throw new InvalidDataException("不同资源编号的数量超出上限。");
    }
}
