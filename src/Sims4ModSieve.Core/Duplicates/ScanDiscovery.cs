using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sims4ModSieve.Core.Duplicates;

/// <summary>只供一次基础排查的顺序扫描阶段共用。文件戳始终由当前阶段重新读取。</summary>
public sealed class ScanDiscovery : IDisposable
{
    private readonly Dictionary<string, Listing> directories = new(StringComparer.Ordinal);
    public int EnumerationCount { get; private set; }

    internal IReadOnlyList<string> Enumerate(IFileSystemAccess fileSystem, string path, Func<string, IReadOnlyList<string>> enumerate)
    {
        var identity = DirectoryIdentity(fileSystem, path);
        if (directories.TryGetValue(path, out var previous))
        {
            if (identity == previous.Identity && previous.Unchanged) return previous.Entries;
            directories.Remove(path);
            previous.Notification.Dispose();
        }

        // 先订阅再枚举，变化信号保持到关闭为止。目录太多时限制同时占用的句柄数。
        var notification = identity is not null && directories.Count < 2048
            ? FindFirstChangeNotificationW(path, false, FileName | DirectoryName | Attributes | Security)
            : null;
        try
        {
            EnumerationCount++;
            var entries = enumerate(path);
            if (notification is { IsInvalid: false } && identity is { } current && current == DirectoryIdentity(fileSystem, path))
            {
                directories.Add(path, new Listing(current, notification, entries));
                notification = null;
            }
            return entries;
        }
        finally { notification?.Dispose(); }
    }

    internal FileAttributes GetAttributes(IFileSystemAccess fileSystem, string directory, string path)
    {
        if (!directories.TryGetValue(directory, out var listing)) return fileSystem.GetAttributes(path);
        if (listing.Files.TryGetValue(path, out var cached) && listing.Unchanged) return cached;
        var attributes = fileSystem.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
            listing.Files[path] = attributes;
        return attributes;
    }

    private static FileIdentity? DirectoryIdentity(IFileSystemAccess fileSystem, string path)
    {
        if (!OperatingSystem.IsWindows() || fileSystem is not PhysicalFileSystemAccess
            || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0])) return null;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") return null;
            return fileSystem.GetDirectoryIdentity(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    public void Dispose()
    {
        foreach (var listing in directories.Values) listing.Notification.Dispose();
        directories.Clear();
    }

    private sealed record Listing(FileIdentity Identity, NotificationHandle Notification, IReadOnlyList<string> Entries)
    {
        public Dictionary<string, FileAttributes> Files { get; } = new(StringComparer.Ordinal);
        public bool Unchanged => WaitForSingleObject(Notification, 0) == WaitTimeout;
    }

    private const uint FileName = 1, DirectoryName = 2, Attributes = 4, Security = 256, WaitTimeout = 258;

    private sealed class NotificationHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindCloseChangeNotification(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern NotificationHandle FindFirstChangeNotificationW(string path, bool subtree, uint filter);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(NotificationHandle handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool FindCloseChangeNotification(IntPtr handle);
}
