using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexusMods.Games.REEngine;

internal static partial class ReLinuxFile
{
    private const string LibC = "libc";

    internal static SafeFileHandle Open(SafeFileHandle? parent, string name, bool directory, bool metadataOnly)
    {
        // Linux x64. O_PATH opens a link itself without following it. Inspect rejects such objects.
        const int directoryOnly = 0x10000;
        const int noFollow = 0x20000;
        const int closeOnExec = 0x80000;
        const int pathOnly = 0x200000;
        const int nonBlocking = 0x800;
        const int currentDirectory = -100;
        var flags = noFollow | closeOnExec | (directory || metadataOnly ? pathOnly : nonBlocking);
        var descriptor = OpenAt(parent?.DangerousGetHandle().ToInt32() ?? currentDirectory, name, directory ? flags | directoryOnly : flags);
        GC.KeepAlive(parent);
        if (descriptor < 0) throw LastError();
        var file = new SafeFileHandle(descriptor, ownsHandle: true);
        const int shared = 1;
        const int noWait = 4;
        if (metadataOnly || directory || Lock(file, shared | noWait) == 0) return file;
        var error = LastError();
        file.Dispose();
        throw error;
    }

    internal static ReLocalInfo Inspect(SafeFileHandle file, bool directory)
    {
        const int emptyPath = 0x1000;
        const uint basicStats = 0x7ff;
        const uint requiredStats = 0x3c5; // type, link count, modification/change times, inode and size
        if (Statx(file, string.Empty, emptyPath, basicStats, out var stat) != 0) throw LastError();
        if ((stat.Mask & requiredStats) != requiredStats || stat.Inode == 0)
            throw new ReLocalException(ReEvidenceStatus.Unverified);
        if ((stat.Mode & 0xf000) != (directory ? 0x4000 : 0x8000) || !directory && stat.Links != 1)
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);
        if (stat.Size < 0) throw new ReLocalException(ReEvidenceStatus.TooLarge);
        var volume = FormattableString.Invariant($"linux:{stat.DeviceMajor}:{stat.DeviceMinor}");
        var identity = new RePhysicalObject(volume, stat.Inode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new ReLocalInfo(identity, stat.Size, stat.Modified * 1_000_000_000 + stat.ModifiedNanos,
            stat.Changed * 1_000_000_000 + stat.ChangedNanos);
    }

    private static ReLocalException LastError() =>
        new(Marshal.GetLastPInvokeError() switch
        {
            2 => ReEvidenceStatus.Missing,
            1 or 13 => ReEvidenceStatus.AccessDenied,
            11 or 16 or 26 => ReEvidenceStatus.Busy,
            20 or 36 or 40 => ReEvidenceStatus.UnsafePath,
            _ => ReEvidenceStatus.Unreadable,
        });

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal long Size;
        [FieldOffset(96)] internal long Changed;
        [FieldOffset(104)] internal uint ChangedNanos;
        [FieldOffset(112)] internal long Modified;
        [FieldOffset(120)] internal uint ModifiedNanos;
        [FieldOffset(136)] internal uint DeviceMajor;
        [FieldOffset(140)] internal uint DeviceMinor;
    }

    [LibraryImport(LibC, EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int OpenAt(int directory, string name, int flags);

    [LibraryImport(LibC, EntryPoint = "flock", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Lock(SafeFileHandle file, int operation);

    [LibraryImport(LibC, EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Statx(SafeFileHandle file, string name, int flags, uint mask, out Stat stat);
}
