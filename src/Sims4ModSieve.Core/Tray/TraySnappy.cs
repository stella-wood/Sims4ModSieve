namespace Sims4ModSieve.Core.Tray;

internal static class TraySnappy
{
    private const int MaxDecodedBytes = 64 * 1024 * 1024;

    public static byte[] Decode(ReadOnlySpan<byte> compressed)
    {
        var input = new TrayBinary(compressed);
        var size = input.Varint();
        if (size > MaxDecodedBytes)
            throw new InvalidDataException("Snappy 解压大小超出上限。");
        var output = new byte[(int)size];
        var written = 0;
        while (input.HasData)
        {
            var tag = input.Take(1)[0];
            var kind = tag & 3;
            if (kind == 0)
            {
                var lengthCode = tag >> 2;
                uint lengthMinusOne = (uint)lengthCode;
                if (lengthCode >= 60)
                {
                    lengthMinusOne = 0;
                    var extra = input.Take(lengthCode - 59);
                    for (var index = 0; index < extra.Length; index++)
                        lengthMinusOne |= (uint)extra[index] << (8 * index);
                }
                if (lengthMinusOne >= (uint)(output.Length - written))
                    throw new InvalidDataException("Snappy 字面量超出声明的解压长度。");
                var length = (int)lengthMinusOne + 1;
                input.Take(length).CopyTo(output.AsSpan(written));
                written += length;
                continue;
            }

            var count = kind == 1 ? 4 + ((tag >> 2) & 7) : 1 + (tag >> 2);
            var offset = kind switch
            {
                1 => (uint)((tag & 0xe0) << 3 | input.Take(1)[0]),
                2 => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.Take(2)),
                _ => input.UInt32()
            };
            if (offset == 0 || offset > written || count > output.Length - written)
                throw new InvalidDataException("Snappy 复制指令超出解压范围。");
            for (var end = written + count; written < end; written++)
                output[written] = output[written - (int)offset];
        }
        if (written != output.Length)
            throw new InvalidDataException("Snappy 实际解压长度与声明不符。");
        return output;
    }
}
