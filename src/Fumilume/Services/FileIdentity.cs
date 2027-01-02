using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fumilume.Services;

internal readonly partial record struct FileIdentity(ulong Volume, UInt128 Id)
{
    private const uint ShareReadWriteDelete = 7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const int FileIdInfoClass = 18;
    private const int FileCaseSensitiveInfoClass = 23;
    private const uint CaseSensitiveFolderFlag = 1;
    private const int MacCaseSensitiveName = 11;
    private const int MacStatBufferLength = 256;
    private const int MacInodeOffset = 8;
    private const int MaximumPathLength = 32768;
    private const int LongPathThreshold = 248;
    private const int MaximumMacPathLength = 1024;

    public static FileIdentity? TryRead(string path)
        => OperatingSystem.IsWindows() ? ReadWindows(path)
            : OperatingSystem.IsMacOS() ? ReadMac(path)
            : null;

    public static bool? IsCaseSensitive(string folder)
    {
        if (OperatingSystem.IsMacOS())
        {
            var answer = PathConf(folder, MacCaseSensitiveName);
            return answer < 0 ? null : answer != 0;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = Open(folder);
        return !handle.IsInvalid
            && GetCaseSensitiveInformation(
                handle, FileCaseSensitiveInfoClass, out var flags, sizeof(uint))
                ? (flags & CaseSensitiveFolderFlag) != 0
                : null;
    }

    public static string FinalDirectoryPath(string path)
        => OperatingSystem.IsWindows() ? FinalWindowsPath(path) : RealPath(path);

    public static bool IsSameItem(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return TryRead(left) is not { } first || TryRead(right) is not { } second || first == second;
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        var identity = TryRead(folder);
        var finalFolder = identity is null ? folder : FinalDirectoryPath(folder);
        for (var current = Path.TrimEndingDirectorySeparator(FinalDirectoryPath(ExistingPart(path)));
             current is not null;
             current = Path.GetDirectoryName(current))
        {
            var found = identity is null ? null : TryRead(current);
            if (found is not null
                    ? found == identity
                    : FileNameRules.ArePathsEqual(current, finalFolder))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<(FileIdentity Parent, string Name)>? EntriesOf(string path, IReadOnlySet<ulong> volumes)
    {
        var existing = ExistingPart(path);
        if (TryRead(existing) is not { } identity)
        {
            return null;
        }

        if (!volumes.Contains(identity.Volume))
        {
            return [];
        }

        var rest = path[existing.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (rest.Contains('~'))
        {
            return null;
        }

        var final = FinalDirectoryPath(existing);
        var entries = new List<(FileIdentity Parent, string Name)>();
        return AddEntries(entries, path, existing.Length)
            && AddEntries(entries, rest.Length == 0 ? final : Path.Combine(final, rest), final.Length)
                ? entries
                : null;
    }

    private static bool AddEntries(List<(FileIdentity Parent, string Name)> entries, string path, int existingLength)
    {
        for (var current = Path.TrimEndingDirectorySeparator(path);
             Path.GetDirectoryName(current) is { Length: > 0 } parent;
             current = parent)
        {
            var opened = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
            if (TryRead(opened) is { } identity)
            {
                entries.Add((identity, Path.GetFileName(current)));
            }
            else if (current.Length <= existingLength)
            {
                return false;
            }
        }

        return true;
    }

    private static string ExistingPart(string path)
    {
        var current = path;
        while (!Path.Exists(current) && Path.GetDirectoryName(current) is { Length: > 0 } parent)
        {
            current = parent;
        }

        return current;
    }

    public static string RealPath(string path)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return ResolveEachLink(path);
        }

        var buffer = new byte[MaximumMacPathLength];
        return RealPathName(path, buffer) == 0
            ? ResolveEachLink(path)
            : Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
    }

    [LibraryImport("libSystem.dylib", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RealPathName(string path, [Out] byte[] resolved);

    private static string FinalWindowsPath(string path)
    {
        using var handle = Open(path);
        if (handle.IsInvalid)
        {
            return path;
        }

        var buffer = new char[MaximumPathLength];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return path;
        }

        var final = new string(buffer, 0, (int)length);
        return final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + final[8..]
            : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..]
            : final;
    }

    private static string ResolveEachLink(string path)
    {
        var resolved = Path.GetPathRoot(path) ?? string.Empty;
        foreach (var name in path[resolved.Length..].Split(
                     Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(resolved, name);
            try
            {
                resolved = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                resolved = next;
            }
        }

        return resolved;
    }

    private static SafeFileHandle Open(string path)
        => CreateFile(WithLongPathPrefix(path), 0, ShareReadWriteDelete, 0, OpenExisting, BackupSemantics, 0);

    private static string WithLongPathPrefix(string path)
    {
        if (path.Length < LongPathThreshold
            || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return path;
        }

        var full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static FileIdentity? ReadWindows(string path)
    {
        using var handle = Open(path);
        if (handle.IsInvalid)
        {
            return null;
        }

        if (GetFileInformationByHandleEx(handle, FileIdInfoClass, out var info, (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            return Usable(info.Volume, new UInt128(info.IdHigh, info.IdLow));
        }

        return GetFileInformationByHandle(handle, out var legacy)
            ? Usable(legacy.Volume, (ulong)legacy.IndexHigh << 32 | legacy.IndexLow)
            : null;
    }

    private static FileIdentity? ReadMac(string path)
    {
        var buffer = new byte[MacStatBufferLength];
        return Stat(path, buffer) == 0
            ? Usable(BitConverter.ToUInt32(buffer, 0), BitConverter.ToUInt64(buffer, MacInodeOffset))
            : null;
    }

    private static FileIdentity? Usable(ulong volume, UInt128 id)
        => id == 0 || id == UInt128.MaxValue ? null : new FileIdentity(volume, id);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong Volume;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint Attributes;
        public uint CreationLow;
        public uint CreationHigh;
        public uint AccessLow;
        public uint AccessHigh;
        public uint WriteLow;
        public uint WriteHigh;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int informationClass, out FileIdInfo information, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCaseSensitiveInformation(
        SafeFileHandle handle, int informationClass, out uint flags, uint size);

    [LibraryImport("libSystem.dylib", EntryPoint = "pathconf", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint PathConf(string path, int name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(
        SafeFileHandle handle, out ByHandleFileInformation information);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);

    [LibraryImport("libSystem.dylib", EntryPoint = "stat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, [Out] byte[] buffer);
}
