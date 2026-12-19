using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Sims4ModSieve.Caching;

public sealed record GamePackageFile(string Path, string Folder, long Bytes, long LastWriteTicks);

public sealed record GamePackageInventory(IReadOnlyList<GamePackageFile> Packages, IReadOnlyList<string> Issues)
{
    public static bool IsInstallationAvailable(string? root) => root is not null && Directory.Exists(Path.Combine(root, "Data"));

    public static (string? Root, string? Source) FindDefaultInstallation() =>
        FindDefaultInstallation(ReadRegistry, File.ReadAllText, Environment.GetFolderPath);

    private static string? ReadRegistry(bool steam, bool view32)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var hive = RegistryKey.OpenBaseKey(steam ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
            view32 ? RegistryView.Registry32 : RegistryView.Registry64);
        using var key = hive.OpenSubKey(steam ? @"Software\Valve\Steam" : @"SOFTWARE\Maxis\The Sims 4");
        return key?.GetValue(steam ? "SteamPath" : "Install Dir") as string;
    }

    internal static (string? Root, string? Source) FindDefaultInstallation(
        Func<bool, bool, string?> readRegistry, Func<string, string> readFile,
        Func<Environment.SpecialFolder, string> getFolder)
    {
        static bool ReadFailed(Exception ex) => ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or NotSupportedException;

        string? RegistryPath(bool steam, bool view32)
        {
            try
            {
                var path = readRegistry(steam, view32);
                return path != null && Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
            }
            catch (Exception ex) when (ReadFailed(ex)) { return null; }
        }

        foreach (var view32 in new[] { false, true })
        {
            var root = RegistryPath(steam: false, view32);
            if (IsInstallationAvailable(root)) return (root, "注册表");
        }

        if (RegistryPath(steam: true, view32: false) is { } steam)
        {
            try
            {
                var vdf = readFile(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
                foreach (var library in SteamLibraries(vdf))
                {
                    if (!Path.IsPathFullyQualified(library) || library.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                    var root = Path.Combine(library, "steamapps", "common", "The Sims 4");
                    if (IsInstallationAvailable(root)) return (root, "Steam 库文件夹");
                }
            }
            catch (Exception ex) when (ReadFailed(ex) || ex is FormatException) { }
        }


        var candidates = new (Environment.SpecialFolder Folder, string RelativePath, string Source)[]
        {
            (Environment.SpecialFolder.ProgramFilesX86, @"Steam\steamapps\common\The Sims 4", "Steam 常见安装位置"),
            (Environment.SpecialFolder.ProgramFiles, @"EA Games\The Sims 4", "EA App 常见安装位置"),
        };
        foreach (var (folder, path, source) in candidates)
        {
            var programFiles = getFolder(folder);
            if (programFiles.Length == 0) continue;
            var root = Path.Combine(programFiles, path);
            if (IsInstallationAvailable(root)) return (root, source);
        }
        return (null, null);
    }

    // 先校验完整的 KeyValues 结构，避免使用截断文件中残留的路径。
    private static List<string> SteamLibraries(string text)
    {
        var paths = new List<string>();
        var index = 0;
        char Peek()
        {
            while (index < text.Length)
            {
                if (char.IsWhiteSpace(text[index])) { index++; continue; }
                if (!text.AsSpan(index).StartsWith("//")) return text[index];
                while (index < text.Length && text[index] != '\n') index++;
            }
            return '\0';
        }

        string Quoted()
        {
            if (Peek() != '"') throw new FormatException();
            index++;
            var value = new System.Text.StringBuilder();
            while (index < text.Length)
            {
                var c = text[index++];
                if (c == '"') return value.ToString();
                if (c == '\\' && index < text.Length && text[index] is '\\' or '"') c = text[index++];
                value.Append(c);
            }
            throw new FormatException();
        }

        void Block(int depth, bool library)
        {
            if (depth > 16 || Peek() != '{') throw new FormatException();
            index++;
            while (Peek() != '}')
            {
                var key = Quoted();
                var numbered = depth == 0 && uint.TryParse(key, out _);
                if (Peek() == '{') Block(depth + 1, numbered);
                else
                {
                    var value = Quoted();
                    if (numbered || (library && key.Equals("path", StringComparison.OrdinalIgnoreCase)))
                        paths.Add(value);
                }
            }
            index++;
        }

        if (!Quoted().Equals("libraryfolders", StringComparison.OrdinalIgnoreCase)) throw new FormatException();
        Block(0, false);
        Peek();
        if (index != text.Length) throw new FormatException();
        return paths;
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
