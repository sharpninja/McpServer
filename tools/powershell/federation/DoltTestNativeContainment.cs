using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>Run-owned OS process containment for the Dolt test fixture.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234; ac-StopOwnedDoltTestInstance and
/// ac-DoltTestInstanceStartupCleansUp. Hold containment before the pinned child can launch.
/// </remarks>
public static class DoltTestNativeContainment
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const uint JobQueryAndTerminate = 0x0004 | 0x0008;
    private const int JobBasicAccountingInformation = 1;
    private const int JobExtendedLimitInformation = 9;
    private const int AlreadyExists = 183;
    private const int FileNotFound = 2;

    /// <summary>Creates one run-named job and enrolls its supervisor before the supervisor starts its child.</summary>
    public static SafeFileHandle EnrollSupervisor(string name)
    {
        var job = CreateJobObject(IntPtr.Zero, name);
        var createError = Marshal.GetLastPInvokeError();
        if (job.IsInvalid || createError == AlreadyExists)
        {
            job.Dispose();
            throw new Win32Exception(createError, "Could not create a distinct Dolt test job.");
        }

        try
        {
            var limits = new ExtendedLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose };
            if (!SetInformationJobObject(job, JobExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimitInformation>()))
                throw new Win32Exception();
            if (!AssignProcessToJobObject(job, GetCurrentProcess()))
                throw new Win32Exception();
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>Opens the run-owned job with query and terminate rights, or returns null after its destruction.</summary>
    public static SafeFileHandle? FindJob(string name)
    {
        var job = OpenJobObject(JobQueryAndTerminate, false, name);
        if (!job.IsInvalid)
            return job;

        var error = Marshal.GetLastPInvokeError();
        job.Dispose();
        if (error == FileNotFound)
            return null;
        throw new Win32Exception(error);
    }

    /// <summary>Checks membership through the currently held native process handle.</summary>
    public static bool Contains(SafeFileHandle job, SafeProcessHandle process)
    {
        if (!IsProcessInJob(process, job, out var result))
            throw new Win32Exception();
        return result;
    }

    /// <summary>Verifies that the exact Dolt child started by this supervisor belongs to its run job.</summary>
    /// <param name="job">The job created and held by the current run supervisor.</param>
    /// <param name="process">The handle returned by launching the pinned Dolt executable.</param>
    /// <exception cref="Win32Exception">Windows could not query or assign job membership.</exception>
    /// <exception cref="InvalidOperationException">Windows did not confirm the child's membership after assignment.</exception>
    /// <remarks>2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-StartIsolatedDoltTestInstance: confirm containment before publishing startup.</remarks>
    public static void EnsureChildMembership(SafeFileHandle job, SafeProcessHandle process)
    {
        if (Contains(job, process))
            return;
        if (!AssignProcessToJobObject(job, process))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not assign the new Dolt fixture to its run job.");
        if (!Contains(job, process))
            throw new InvalidOperationException("Windows did not confirm the new Dolt fixture in its run job.");
    }

    /// <summary>Terminates every member of this specific kernel job.</summary>
    public static void EndJob(SafeFileHandle job)
    {
        if (!TerminateJobObject(job, 1))
            throw new Win32Exception();
    }

    /// <summary>Reads the current active member count from the job held by this handle.</summary>
    public static uint ActiveMembers(SafeFileHandle job)
    {
        if (!QueryInformationJobObject(job, JobBasicAccountingInformation, out var information,
                Marshal.SizeOf<BasicAccountingInformation>(), IntPtr.Zero))
            throw new Win32Exception();
        return information.ActiveProcesses;
    }

    /// <summary>Adopts orphaned descendants of this Linux supervisor, including new child sessions.</summary>
    public static void AdoptLinuxDescendants()
    {
        if (ProcessControl(36, new IntPtr(1), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static extern int ProcessControl(int option, IntPtr argument, IntPtr second, IntPtr third, IntPtr fourth);

    /// <summary>Opens a stable Linux process descriptor.</summary>
    [DllImport("libc", EntryPoint = "pidfd_open", SetLastError = true)]
    public static extern int OpenPid(int pid, uint flags);

    /// <summary>Signals the exact Linux process referenced by this descriptor.</summary>
    [DllImport("libc", EntryPoint = "pidfd_send_signal", SetLastError = true)]
    public static extern int SignalPid(SafeFileHandle process, int signal, IntPtr info, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string name);

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "OpenJobObjectW", SetLastError = true)]
    private static extern SafeFileHandle OpenJobObject(uint access, bool inheritHandle, string name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int category,
        ref ExtendedLimitInformation value, int size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool result);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int category,
        out BasicAccountingInformation value, int size, IntPtr returnedLength);
}
