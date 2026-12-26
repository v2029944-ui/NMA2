using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexusMods.Games.REEngine;

internal static partial class ReWindowsFile
{
    private const string Kernel = "kernel32.dll";

    // FILE_FLAG_OPEN_REPARSE_POINT applies to the final component. ReLocalHandle pins each
    // parent in turn without FILE_SHARE_DELETE before opening the next component.
    internal static SafeFileHandle Open(string path, bool directory, bool metadataOnly)
    {
        const uint readAttributes = 0x80;
        const uint genericRead = 0x80000000;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        var access = directory || metadataOnly ? readAttributes : genericRead;
        var sharing = directory ? FileShare.ReadWrite : FileShare.Read;
        var file = CreateFileW(path, access, sharing, 0, openExisting, openReparsePoint | backupSemantics, 0);
        if (!file.IsInvalid) return file;
        var error = LastError();
        file.Dispose();
        throw error;
    }

    internal static void RequireLocal(string root)
    {
        if (GetDriveTypeW(root) is not (2 or 3 or 6))
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);
    }

    internal static ReLocalInfo Inspect(SafeFileHandle file, bool directory)
    {
        if (GetFileInformationByHandle(file, out var metadata) == 0) throw LastError();
        const uint forbidden = (uint)(FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline);
        if ((metadata.Attributes & forbidden) != 0 ||
            ((metadata.Attributes & (uint)FileAttributes.Directory) != 0) != directory || !directory && metadata.Links != 1)
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);

        const int fileIdInfo = 18;
        if (GetFileInformationByHandleEx(file, fileIdInfo, out var id, 24) == 0) throw LastError();
        if (id.File == Guid.Empty) throw new ReLocalException(ReEvidenceStatus.Unverified);
        var identity = new RePhysicalObject(FormattableString.Invariant($"win:{id.Volume:X16}"), id.File.ToString("N"));
        var size = ((long)metadata.SizeHigh << 32) | metadata.SizeLow;
        if (size < 0) throw new ReLocalException(ReEvidenceStatus.TooLarge);
        return new ReLocalInfo(identity, size, metadata.Modified, metadata.Created);
    }

    internal static unsafe string Resolve(SafeFileHandle file)
    {
        const uint normalizedDosPath = 0;
        var required = GetFinalPathNameByHandleW(file, null, 0, normalizedDosPath);
        if (required == 0) throw LastError();
        if (required > 32768) throw new ReLocalException(ReEvidenceStatus.UnsafePath);
        var buffer = new char[required];
        fixed (char* pointer = buffer)
        {
            var size = GetFinalPathNameByHandleW(file, pointer, required, normalizedDosPath);
            if (size == 0) throw LastError();
            if (size >= required) throw new ReLocalException(ReEvidenceStatus.Changed);
            var result = new string(buffer, 0, (int)size);
            if (!result.StartsWith(@"\\?\", StringComparison.Ordinal))
                throw new ReLocalException(ReEvidenceStatus.UnsafePath);
            return result[4..];
        }
    }

    private static ReLocalException LastError() =>
        new(Marshal.GetLastPInvokeError() switch
        {
            2 or 3 or 15 => ReEvidenceStatus.Missing,
            5 or 1314 => ReEvidenceStatus.AccessDenied,
            32 or 33 => ReEvidenceStatus.Busy,
            123 or 161 or 206 or 267 or 1920 => ReEvidenceStatus.UnsafePath,
            _ => ReEvidenceStatus.Unreadable,
        });

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct Metadata
    {
        [FieldOffset(0)] internal uint Attributes;
        [FieldOffset(4)] internal long Created;
        [FieldOffset(20)] internal long Modified;
        [FieldOffset(32)] internal uint SizeHigh;
        [FieldOffset(36)] internal uint SizeLow;
        [FieldOffset(40)] internal uint Links;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        internal ulong Volume;
        internal Guid File;
    }

    [LibraryImport(Kernel, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport(Kernel, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetDriveTypeW(string root);

    [LibraryImport(Kernel, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetFileInformationByHandle(SafeFileHandle file, out Metadata info);

    [LibraryImport(Kernel, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileId result, uint size);

    [LibraryImport(Kernel, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle file, char* path, uint length, uint flags);
}
