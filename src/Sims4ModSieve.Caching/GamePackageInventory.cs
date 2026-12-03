using System.Diagnostics;
using System.Security.Cryptography;

namespace Sims4ModSieve.Caching;

public sealed record GamePackageFile(string Path, string Folder, long Bytes, long LastWriteTicks);

public sealed record GamePackageInventory(IReadOnlyList<GamePackageFile> Packages, IReadOnlyList<string> Issues)
{
    public static bool IsInstallationAvailable(string? root) => root is not null && Directory.Exists(Path.Combine(root, "Data"));

    public static (string? Root, string? Source) FindDefaultInstallation()
    {
        var candidates = new (Environment.SpecialFolder Folder, string RelativePath, string Source)[]
        {
            (Environment.SpecialFolder.ProgramFilesX86, @"Steam\steamapps\common\The Sims 4", "Steam 常见安装位置"),
            (Environment.SpecialFolder.ProgramFiles, @"EA Games\The Sims 4", "EA App 常见安装位置"),
        };
        foreach (var (folder, path, source) in candidates)
        {
            var programFiles = Environment.GetFolderPath(folder);
            if (programFiles.Length == 0) continue;
            var root = Path.Combine(programFiles, path);
            if (IsInstallationAvailable(root)) return (root, source);
        }
        return (null, null);
    }

    public static GamePackageInventory Read(string root, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsInstallationAvailable(root))
            throw new ArgumentException($"游戏安装目录不存在、不可访问或缺少 Data 文件夹：{root}");

        var packages = new List<GamePackageFile>();
        var issues = new List<string>();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("*", options).Where(folder => IsGameDataFolder(folder.Name)))
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(folder);
            while (pending.TryPop(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (IsLink(directory, issues)) continue;
                    foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
                    {
                        if (entry is DirectoryInfo subdirectory) pending.Push(subdirectory);
                        else if (entry is FileInfo file && file.Extension.Equals(".package", StringComparison.OrdinalIgnoreCase)
                            && !IsLink(file, issues))
                            packages.Add(new(file.FullName, folder.Name, file.Length, file.LastWriteTimeUtc.Ticks));
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    issues.Add($"{directory.FullName} · {exception.Message}");
                }
            }
        }
        issues.Sort(StringComparer.Ordinal);
        return new(packages.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray(), issues);
    }

    public static (string? Version, string? Path) ReadVersion(string root)
    {
        foreach (var executable in new[] { "TS4_x64.exe", "TS4_DX9_x64.exe" })
        {
            var path = Path.Combine(root, "Game", "Bin", executable);
            try
            {
                if (File.Exists(path) && Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var version))
                    return (version.ToString(), path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        return (null, null);
    }

    internal string Fingerprint(string root)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        foreach (var package in Packages)
        {
            writer.Write(Path.GetRelativePath(root, package.Path));
            writer.Write(package.Bytes);
            writer.Write(package.LastWriteTicks);
        }
        buffer.Position = 0;
        return Convert.ToHexString(SHA256.HashData(buffer));
    }

    private static bool IsLink(FileSystemInfo entry, List<string> issues)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        issues.Add($"{entry.FullName} · 未跟随目录联接或文件链接");
        return true;
    }

    private static bool IsGameDataFolder(string name) => name.ToUpperInvariant() switch
    {
        "DATA" or "DELTA" => true,
        ['E' or 'G' or 'S' or 'F', 'P', >= '0' and <= '9', >= '0' and <= '9', .. var digits]
            => digits.All(char.IsAsciiDigit),
        _ => false,
    };
}
