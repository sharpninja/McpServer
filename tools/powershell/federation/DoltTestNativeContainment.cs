using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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

    private const uint HandleFlagInherit = 0x00000001;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateNoWindow = 0x08000000;
    private const int ProcThreadAttributeHandleList = 0x00020002;
    private const int ProcThreadAttributeJobList = 0x0002000D;
    private const uint WaitSignaled = 0;
    private const uint WaitTimedOut = 258;

    /// <summary>Holds a direct Windows fixture directory open and returns its stable physical identity.</summary>
    /// <param name="path">The absolute local canonical fixture data directory.</param>
    /// <param name="identity">The volume serial number and directory file index.</param>
    /// <returns>A directory handle that denies deletion while the caller holds it.</returns>
    /// <remarks>2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
    /// B6 reuses the directory identity while holding its handle. Does not open Dolt storage.</remarks>
    public static SafeFileHandle HoldWindowsStoreDirectory(string path, out string identity)
    {
        const uint openDirectoryWithoutFollowingLink = 0x02000000 | 0x00200000;
        const uint directDirectoryAttributes = 0x0010;
        const uint directoryAndReparseAttributes = 0x0010 | 0x0400;

        var expected = Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(path) || expected.Length < 3 || expected[1] != ':' ||
            !expected.Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The Dolt store requires a canonical drive-qualified directory.", nameof(path));

        for (var ancestor = new DirectoryInfo(expected); ancestor is not null; ancestor = ancestor.Parent)
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A reparse point intersects the Dolt store directory.");

        var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>() };
        var handle = CreateFile(expected, 0, 0x00000003, ref security, 3,
            openDirectoryWithoutFollowingLink, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
                throw new Win32Exception();
            var final = new StringBuilder(32768);
            var length = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
            if (length == 0 || length >= final.Capacity ||
                (info.Attributes & directoryAndReparseAttributes) != directDirectoryAttributes ||
                !final.ToString().Equals(@"\\?\" + expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The observed Dolt store directory is linked or resolves elsewhere.");

            identity = FormattableString.Invariant($"{info.VolumeSerial:x8}:{info.IndexHigh:x8}{info.IndexLow:x8}");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StoreFileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Modification;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out StoreFileInformation information);

    [DllImport("kernel32", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    /// <summary>Starts the pinned, fixed loopback SQL probe inside the existing supervisor job.</summary>
    /// <param name="job">The already verified run-owned job held by its supervisor.</param>
    /// <param name="binary">The checksum-verified, absolute Dolt executable path.</param>
    /// <param name="root">The private working directory for this run.</param>
    /// <param name="port">The locally allocated and listener-verified port.</param>
    /// <returns>The exact process handle and two separately redirected output readers.</returns>
    /// <exception cref="Win32Exception">Windows could not start the probe with atomic containment.</exception>
    /// <remarks>
    /// 2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    /// Use Microsoft UpdateProcThreadAttribute JOB_LIST for assignment during process creation
    /// and HANDLE_LIST to permit only the three explicit standard handles. Confirm the returned
    /// process belongs to that job before resuming its initial thread exactly once.
    /// https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute
    /// </remarks>
    public static WindowsReadinessProbe StartWindowsReadinessProbe(SafeFileHandle job, string binary, string root, ushort port)
    {
        if (!Path.IsPathFullyQualified(binary) || binary.Contains('"') || port == 0)
            throw new ArgumentException("Dolt readiness requires an absolute executable path and an allocated port.");

        var inheritable = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = true };
        using var stdin = CreateFile("NUL", 0x80000000, 0x00000003, ref inheritable, 3, 0, IntPtr.Zero);
        if (stdin.IsInvalid)
            throw new Win32Exception();

        StreamReader? stdoutReader = null;
        StreamReader? stderrReader = null;
        SafeProcessHandle? process = null;
        try
        {
            using var stdout = OpenProbePipe(ref inheritable, out stdoutReader);
            using var stderr = OpenProbePipe(ref inheritable, out stderrReader);
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            if (size == IntPtr.Zero)
                throw new Win32Exception();

            var attributes = Marshal.AllocHGlobal(size);
            var values = IntPtr.Zero;
            var initialized = false;
            var heldJob = false;
            try
            {
                initialized = InitializeProcThreadAttributeList(attributes, 2, 0, ref size);
                if (!initialized)
                    throw new Win32Exception();

                values = Marshal.AllocHGlobal(4 * IntPtr.Size);
                Marshal.WriteIntPtr(values, 0, stdin.DangerousGetHandle());
                Marshal.WriteIntPtr(values, IntPtr.Size, stdout.DangerousGetHandle());
                Marshal.WriteIntPtr(values, 2 * IntPtr.Size, stderr.DangerousGetHandle());
                job.DangerousAddRef(ref heldJob);
                var jobValue = IntPtr.Add(values, 3 * IntPtr.Size);
                Marshal.WriteIntPtr(jobValue, job.DangerousGetHandle());
                SetStartupAttribute(attributes, ProcThreadAttributeHandleList, values, 3 * IntPtr.Size);
                SetStartupAttribute(attributes, ProcThreadAttributeJobList, jobValue, IntPtr.Size);

                var startup = new StartupInfoEx
                {
                    Info = new StartupInfo
                    {
                        Size = Marshal.SizeOf<StartupInfoEx>(),
                        Flags = StartfUseStdHandles,
                        StandardInput = stdin.DangerousGetHandle(),
                        StandardOutput = stdout.DangerousGetHandle(),
                        StandardError = stderr.DangerousGetHandle()
                    },
                    AttributeList = attributes
                };
                var command = new StringBuilder(FormattableString.Invariant(
                    $"\"{binary}\" --host 127.0.0.1 --port {port} --no-tls sql -q \"SELECT 1 AS ready\" -r csv"));
                if (!CreateProcess(binary, command, IntPtr.Zero, IntPtr.Zero, true,
                        ExtendedStartupInfoPresent | CreateNoWindow | CreateSuspended, IntPtr.Zero, root, ref startup, out var info))
                    throw new Win32Exception();

                using var thread = new SafeFileHandle(info.Thread, ownsHandle: true);
                process = new SafeProcessHandle(info.Process, ownsHandle: true);
                if (!Contains(job, process))
                    throw new InvalidOperationException("Windows did not confirm the suspended SQL readiness probe in its run job.");
                if (ResumeThread(thread) != 1)
                    throw new InvalidOperationException("Windows did not resume the SQL readiness probe from exactly one suspension.");
                return new WindowsReadinessProbe(process, info.ProcessId, stdoutReader, stderrReader);
            }
            finally
            {
                if (initialized)
                    DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(values);
                Marshal.FreeHGlobal(attributes);
                if (heldJob)
                    job.DangerousRelease();
            }
        }
        catch (Exception launchError)
        {
            try
            {
                if (process is not null && WaitForSingleObject(process, 0) != WaitSignaled)
                {
                    TerminateProcess(process, 1);
                    if (WaitForSingleObject(process, 1000) != WaitSignaled)
                        throw new InvalidOperationException("The exact unpublished SQL probe did not exit after Windows launch failed.", launchError);
                }
            }
            finally
            {
                process?.Dispose();
                stdoutReader?.Dispose();
                stderrReader?.Dispose();
            }
            throw;
        }
    }

    // The writer is returned for inheritance; parent read handles and other handles stay private.
    private static SafeFileHandle OpenProbePipe(ref SecurityAttributes security, out StreamReader reader)
    {
        if (!CreatePipe(out var read, out var write, ref security, 0))
            throw new Win32Exception();
        try
        {
            if (!SetHandleInformation(read, HandleFlagInherit, 0))
                throw new Win32Exception();
            reader = new StreamReader(new FileStream(read, FileAccess.Read), Encoding.UTF8);
            return write;
        }
        catch
        {
            read.Dispose();
            write.Dispose();
            throw;
        }
    }

    private static void SetStartupAttribute(IntPtr list, int attribute, IntPtr value, int bytes)
    {
        if (!UpdateProcThreadAttribute(list, 0, new IntPtr(attribute), value, new IntPtr(bytes), IntPtr.Zero, IntPtr.Zero))
            throw new Win32Exception();
    }

    /// <summary>Owns the exact Windows readiness process handle and the two redirected output streams.</summary>
    public sealed class WindowsReadinessProbe : IDisposable
    {
        private readonly SafeProcessHandle process;

        internal WindowsReadinessProbe(SafeProcessHandle process, uint processId, StreamReader standardOutput, StreamReader standardError)
        {
            this.process = process;
            ProcessId = processId;
            StandardOutput = standardOutput;
            StandardError = standardError;
        }

        /// <summary>The exact process that passed job verification before it executed.</summary>
        public uint ProcessId { get; }

        /// <summary>Reads the probe's standard output.</summary>
        public StreamReader StandardOutput { get; }

        /// <summary>Reads the probe's standard error.</summary>
        public StreamReader StandardError { get; }

        /// <summary>Reads the probe's exit code after its exact process handle signals.</summary>
        public int ExitCode
        {
            get
            {
                if (!GetExitCodeProcess(process, out var code))
                    throw new Win32Exception();
                return unchecked((int)code);
            }
        }

        /// <summary>Waits up to the given milliseconds for the exact process to exit.</summary>
        /// <param name="milliseconds">The finite query budget.</param>
        /// <returns>Whether the exact process exited in time.</returns>
        public bool WaitForExit(uint milliseconds)
        {
            var result = WaitForSingleObject(process, milliseconds);
            if (result != WaitSignaled && result != WaitTimedOut)
                throw new Win32Exception();
            return result == WaitSignaled;
        }

        /// <summary>Closes the parent readers and process handle. The supervisor retains job cleanup authority.</summary>
        public void Dispose()
        {
            StandardOutput.Dispose();
            StandardError.Dispose();
            process.Dispose();
        }
    }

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
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public ushort ShowWindow;
        public ushort ReservedLength;
        public IntPtr ReservedBytes;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo Info;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, ref SecurityAttributes security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle reader, out SafeFileHandle writer,
        ref SecurityAttributes security, uint size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count, uint flags, ref IntPtr size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr attributes, uint flags, IntPtr attribute, IntPtr value,
        IntPtr size, IntPtr previousValue, IntPtr returnedSize);

    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(IntPtr attributes);

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine,
        IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags, IntPtr environment,
        string workingDirectory, ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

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
