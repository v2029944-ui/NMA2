using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace NexusMods.Features.Updates;

// Assign before writing the request. Until then, a worker that loses stdin exits on EOF.
[SupportedOSPlatform("windows")]
internal static class ReviewJob
{
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;
    private const uint LimitJobMemory = 0x0200;
    internal const uint MemoryBudget = 1024 * 1024 * 1024;

    internal static SafeFileHandle Attach(Process worker)
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        // Count committed memory across the worker and its descendants. Archive sizes are streamed.
        var limits = new JobLimits { Flags = KillOnJobClose | LimitJobMemory, JobLimit = MemoryBudget };
        if (SetInformationJobObject(job, ExtendedLimitInformation, in limits, Marshal.SizeOf<JobLimits>()) &&
            AssignProcessToJobObject(job, worker.SafeHandle)) return job;

        var error = Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        // JOBOBJECT_BASIC_LIMIT_INFORMATION
        public long PerProcessTime, PerJobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        // IO_COUNTERS and four SIZE_T fields of JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        public ulong Reads, Writes, Other, BytesRead, BytesWritten, OtherBytes;
        public nuint ProcessLimit, JobLimit, PeakProcess, PeakJob;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, in JobLimits limits, int size);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
