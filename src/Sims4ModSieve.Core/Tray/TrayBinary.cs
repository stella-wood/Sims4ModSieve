using System.Buffers.Binary;

namespace Sims4ModSieve.Core.Tray;

internal ref struct TrayBinary(ReadOnlySpan<byte> remaining, int depth = 0)
{
    private const int MaxDepth = 16;
    private ReadOnlySpan<byte> remaining = remaining;

    public bool HasData => !remaining.IsEmpty;

    public ReadOnlySpan<byte> Take(int length)
    {
        if ((uint)length > (uint)remaining.Length)
            throw new InvalidDataException("数据长度超出文件范围。");
        var data = remaining[..length];
        remaining = remaining[length..];
        return data;
    }

    public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    public ulong Varint()
    {
        ulong value = 0;
        for (var index = 0; index < 10; index++)
        {
            var next = Take(1)[0];
            if (index == 9 && next > 1)
                break;
            value |= (ulong)(next & 0x7f) << (7 * index);
            if (next < 128)
                return value;
        }
        throw new InvalidDataException("无效的变长整数。");
    }

    public ReadOnlySpan<byte> Block(ulong length)
    {
        if (length > (ulong)remaining.Length)
            throw new InvalidDataException("数据长度超出文件范围。");
        return Take((int)length);
    }

    public ReadOnlySpan<byte> Bytes() => Block(Varint());

    public TrayBinary Message()
    {
        if (depth >= MaxDepth)
            throw new InvalidDataException("protobuf 嵌套过深。");
        return new TrayBinary(Bytes(), depth + 1);
    }

    public (int Number, int Wire) Field()
    {
        var tag = Varint();
        if (tag < 8 || tag > uint.MaxValue)
            throw new InvalidDataException("无效的 protobuf 字段编号。");
        return ((int)(tag >> 3), (int)(tag & 7));
    }

    public void Skip((int Number, int Wire) field, int groupDepth = 0)
    {
        switch (field.Wire)
        {
            case 0: Varint(); break;
            case 1: Take(8); break;
            case 2: Bytes(); break;
            case 3:
                if (depth + groupDepth >= MaxDepth)
                    throw new InvalidDataException("protobuf 嵌套过深。");
                while (HasData)
                {
                    var child = Field();
                    if (child == (field.Number, 4))
                        return;
                    Skip(child, groupDepth + 1);
                }
                throw new InvalidDataException("protobuf 字段组未结束。");
            case 5: Take(4); break;
            default: throw new InvalidDataException("无效的 protobuf 字段类型。");
        }
    }
}
