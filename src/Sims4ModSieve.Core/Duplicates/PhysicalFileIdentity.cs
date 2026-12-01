using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sims4ModSieve.Core.Duplicates;

public static class PhysicalFileIdentity
{
    public static FileIdentity? Read(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不支持重解析点文件操作");

        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return ReadIdentity(handle);
    }

    public static FileIdentity? ReadDirectory(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException("无法打开文件夹核对身份", new Win32Exception(Marshal.GetLastWin32Error()));
        if (!GetFileInformationByHandleEx(handle, 9, out FileAttributeTagInfo attributes,
            (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
            throw new IOException("无法核对文件夹属性", new Win32Exception(Marshal.GetLastWin32Error()));
        if ((attributes.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("文件夹是链接或重解析点，未操作");
        if ((attributes.Attributes & FileAttributes.Directory) == 0)
            throw new IOException("这个位置已经不是文件夹，未操作");
        return ReadIdentity(handle);
    }

    private static FileIdentity? ReadIdentity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 18, out FileIdInfo info, (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            var error = Marshal.GetLastWin32Error();
            if (error is 1 or 50 or 87 or 120) return null;
            throw new IOException("无法读取文件身份", new Win32Exception(error));
        }
        return new FileIdentity(info.VolumeSerialNumber, info.FileIdLow, info.FileIdHigh);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public FileAttributes Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint desiredAccess, FileShare shareMode,
        IntPtr securityAttributes, FileMode creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
        out FileAttributeTagInfo fileInformation, uint bufferSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
        out FileIdInfo fileInformation, uint bufferSize);
}
