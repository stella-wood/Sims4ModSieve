using System.Globalization;
using System.Text;

namespace Sims4ModSieve.Core.Tray;

public enum TrayEntryType { Unknown, Household, Lot, Room }
public enum TrayReadStatus { Complete, Unsupported, Failed }
public enum TrayReferenceKind { Clothing, GeneticPart, FaceModifier, SkinTone, Object }

public sealed record TrayReference(TrayReferenceKind Kind, ulong Instance, int Count, bool UnconfirmedField);

public sealed record TrayEntry(ulong Id, string Name, TrayEntryType Type, IReadOnlyList<TrayReference> References,
    TrayReadStatus Status, string? Reason)
{
    public string IdText => $"0x{Id:X16}";
    public IReadOnlyList<string> Files { get; init; } = [];
}

public static class TrayReader
{
    private const int MaxFileBytes = 32 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IEnumerable<TrayEntry> Read(string trayRoot, CancellationToken cancellationToken = default)
    {
        var groups = new SortedDictionary<ulong, List<(string Path, string Extension)>>();
        foreach (var path in Directory.EnumerateFiles(trayRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".trayitem" or ".householdbinary" or ".blueprint" or ".room"
                or ".hhi" or ".sgi" or ".bpi" or ".rmi") || !TryReadId(path, out var id))
                continue;

            if (!groups.TryGetValue(id, out var files))
                groups[id] = files = [];
            files.Add((path, extension));
        }

        foreach (var (id, files) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ReadEntry(id, files) with { Files = files.Select(file => file.Path).ToArray() };
        }
    }

    private static bool TryReadId(string path, out ulong id)
    {
        id = 0;
        var stem = Path.GetFileNameWithoutExtension(path).AsSpan();
        var separator = stem.IndexOf('!');
        return separator is >= 3 and <= 10
            && stem.Length - separator is >= 4 and <= 19
            && stem.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && stem[(separator + 1)..].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(stem[2..separator], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)
            && ulong.TryParse(stem[(separator + 3)..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id);
    }

    private static TrayEntry ReadEntry(ulong id, List<(string Path, string Extension)> files)
    {
        var name = $"0x{id:X16}";
        var payloads = files.Where(file => PayloadType(file.Extension) != TrayEntryType.Unknown).ToArray();
        var type = payloads.Length == 1 ? PayloadType(payloads[0].Extension) : TrayEntryType.Unknown;
        var metadataUnreadable = false;
        TrayEntry result;
        try
        {
            var before = files.Select(file => Stamp(file.Path)).ToArray();
            try
            {
                var metadata = files.Where(file => file.Extension == ".trayitem").ToArray();
                if (metadata.Length > 1 || payloads.Length > 1)
                    throw new InvalidDataException("同一条目有多个元数据文件或多个内容文件。");

                if (metadata.Length == 1)
                {
                    (string? Name, TrayEntryType Type) parsed = default;
                    try
                    {
                        parsed = ReadMetadata(ReadFile(metadata[0].Path));
                    }
                    catch (Exception exception) when (exception is NotSupportedException or InvalidDataException or DecoderFallbackException)
                    {
                        metadataUnreadable = true;
                    }

                    var (title, declaredType) = parsed;
                    if (!string.IsNullOrWhiteSpace(title))
                        name = title;
                    if (type == TrayEntryType.Unknown)
                        type = declaredType;
                    else if (declaredType != TrayEntryType.Unknown && type != declaredType)
                        throw new InvalidDataException("条目类型与内容文件不符。");
                }

                result = payloads.Length == 0
                    ? new TrayEntry(id, name, type, [], TrayReadStatus.Unsupported, "缺少可解析的内容文件。")
                    : new TrayEntry(id, name, type, TrayReferences.Parse(ReadFile(payloads[0].Path), type),
                        TrayReadStatus.Complete, null);
            }
            catch (NotSupportedException exception)
            {
                result = new TrayEntry(id, name, type, [], TrayReadStatus.Unsupported, exception.Message);
            }

            for (var index = 0; index < files.Count; index++)
                if (before[index] != Stamp(files[index].Path))
                    throw new InvalidDataException("条目文件在读取期间发生变化。");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or DecoderFallbackException or System.Security.SecurityException)
        {
            result = new TrayEntry(id, name, type, [], TrayReadStatus.Failed, exception.Message);
        }
        if (metadataUnreadable)
            result = result with { Reason = result.Reason is null ? "元数据未能读取。" : $"{result.Reason} 元数据未能读取。" };
        return result;
    }

    // 只取文件戳；大小上限由真正读取内容的 ReadFile 检查，未读取的缩略图不受限制。
    private static (long Length, DateTime ModifiedUtc) Stamp(string path)
    {
        var file = new FileInfo(path);
        return (file.Length, file.LastWriteTimeUtc);
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        if (length > MaxFileBytes)
            throw new InvalidDataException($"文件大小超出上限（{MaxFileBytes / (1024 * 1024)} MiB）。");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("文件在读取期间增长。");
        return bytes;
    }

    private static TrayEntryType PayloadType(string extension) => extension switch
    {
        ".householdbinary" => TrayEntryType.Household,
        ".blueprint" => TrayEntryType.Lot,
        ".room" => TrayEntryType.Room,
        _ => TrayEntryType.Unknown
    };

    private static (string? Name, TrayEntryType Type) ReadMetadata(ReadOnlySpan<byte> bytes)
    {
        var file = new TrayBinary(bytes);
        if (file.UInt32() != 0)
            throw new NotSupportedException("暂不支持此 .trayitem 版本。");
        var message = new TrayBinary(file.Block(file.UInt32()));
        if (file.HasData)
            throw new InvalidDataException("条目元数据长度与声明不符。");
        string? name = null;
        var type = TrayEntryType.Unknown;
        var specificType = TrayEntryType.Unknown;
        while (message.HasData)
        {
            var field = message.Field();
            switch (field)
            {
                case (2, 0):
                    // 真实样本：家庭 1、地块 2、房间 3（与文件名 ! 前的编号一致）。
                    type = message.Varint() switch
                    {
                        1 => TrayEntryType.Household,
                        2 => TrayEntryType.Lot,
                        3 => TrayEntryType.Room,
                        _ => TrayEntryType.Unknown
                    };
                    break;
                case (4, 2): name = StrictUtf8.GetString(message.Bytes()); break;
                case (10, 2): specificType = Merge(specificType, ReadSpecificType(message.Message())); break;
                default: message.Skip(field); break;
            }
        }
        return (name, Merge(type, specificType));
    }

    private static TrayEntryType Merge(TrayEntryType first, TrayEntryType second)
    {
        if (first != TrayEntryType.Unknown && second != TrayEntryType.Unknown && first != second)
            throw new InvalidDataException("条目元数据包含多个类型。");
        return first != TrayEntryType.Unknown ? first : second;
    }

    private static TrayEntryType ReadSpecificType(TrayBinary message)
    {
        var type = TrayEntryType.Unknown;
        while (message.HasData)
        {
            var field = message.Field();
            var candidate = field switch
            {
                (1, 2) => TrayEntryType.Lot,
                (2, 2) => TrayEntryType.Household,
                (7, 2) => TrayEntryType.Room,
                _ => TrayEntryType.Unknown
            };
            if (candidate != TrayEntryType.Unknown)
            {
                if (type != TrayEntryType.Unknown && type != candidate)
                    throw new InvalidDataException("条目元数据包含多个类型。");
                type = candidate;
            }
            message.Skip(field);
        }
        return type;
    }
}
