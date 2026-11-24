using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

/// <summary>Ordinary-user native controls for negative tests of the owned Windows Dolt fixture.</summary>
/// <remarks>
/// 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
/// The test validates exact job membership, image and incarnation before using these controls.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class DoltTestInstanceWindowsFaultController : IDisposable
{
    private const uint TokenQuery = 0x0008;
    private const uint ThreadSuspendResume = 0x0002;
    private const uint ThreadQueryLimitedInformation = 0x0800;
    private const uint InsufficientBuffer = 122;
    private const uint AddressFamilyInternet = 2;
    private const uint OwnerPidListenerTable = 3;
    private const int Listen = 2;
    private const int Loopback = 0x0100007f;
    private const int TcpRowSize = 24;

    private readonly Dictionary<int, SafeFileHandle> threads = new();

    /// <summary>Reads the real Windows user SID through the already retained process handle.</summary>
    public static string GetOwner(SafeProcessHandle process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User!.Value;
    }

    /// <summary>Reads the Windows IPv4 listener table and verifies one exact loopback PID binding.</summary>
    public static bool OwnsListener(int port, int processId)
    {
        uint size = 0;
        var first = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AddressFamilyInternet, OwnerPidListenerTable, 0);
        if (first != InsufficientBuffer || size < sizeof(int))
            return false;
        var table = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (GetExtendedTcpTable(table, ref size, false, AddressFamilyInternet, OwnerPidListenerTable, 0) != 0)
                return false;
            var count = Marshal.ReadInt32(table);
            if (count < 0 || count > (size - sizeof(int)) / TcpRowSize)
                return false;
            var matches = 0;
            for (var index = 0; index < count; index++)
            {
                var row = IntPtr.Add(table, sizeof(int) + index * TcpRowSize);
                var rawPort = Marshal.ReadInt32(row, 8);
                var localPort = ((rawPort & 0xff) << 8) | ((rawPort >> 8) & 0xff);
                if (Marshal.ReadInt32(row) != Listen || localPort != port)
                    continue;
                if (Marshal.ReadInt32(row, 4) != Loopback || Marshal.ReadInt32(row, 20) != processId)
                    return false;
                matches++;
            }
            return matches == 1;
        }
        finally { Marshal.FreeHGlobal(table); }
    }

    /// <summary>Holds the owned server threads so its kernel listener stays open while SQL cannot answer.</summary>
    public static DoltTestInstanceWindowsFaultController Hold(Process ownedProcess)
    {
        var control = new DoltTestInstanceWindowsFaultController();
        try
        {
            // Each handle names a thread incarnation. Confirm it still belongs to the retained process.
            for (var pass = 0; pass < 4; pass++)
            {
                var before = control.threads.Count;
                ownedProcess.Refresh();
                foreach (ProcessThread thread in ownedProcess.Threads)
                {
                    using (thread)
                    {
                        var id = thread.Id;
                        if (control.threads.ContainsKey(id))
                            continue;
                        var handle = OpenThread(ThreadSuspendResume | ThreadQueryLimitedInformation, false, (uint)id);
                        if (handle.IsInvalid || GetProcessIdOfThread(handle) != ownedProcess.Id ||
                            ownedProcess.HasExited || SuspendThread(handle) == uint.MaxValue)
                        {
                            handle.Dispose();
                            continue;
                        }
                        control.threads.Add(id, handle);
                    }
                }
                if (before == control.threads.Count && control.threads.Count > 0)
                {
                    ownedProcess.Refresh();
                    foreach (ProcessThread thread in ownedProcess.Threads)
                    {
                        using (thread)
                        {
                            if (!control.threads.ContainsKey(thread.Id))
                                throw new InvalidOperationException("A live thread of the owned Dolt fixture could not be held.");
                        }
                    }
                    return control;
                }
            }
            throw new InvalidOperationException("The owned Dolt fixture did not reach a stable thread hold.");
        }
        catch
        {
            control.Dispose();
            throw;
        }
    }

    /// <summary>Releases only threads this controller held, including when a test assertion fails.</summary>
    public void Dispose()
    {
        foreach (var handle in threads.Values)
        {
            _ = ResumeThread(handle);
            handle.Dispose();
        }
        threads.Clear();
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeFileHandle token);

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size, bool order,
        uint addressFamily, uint tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenThread(uint access, bool inheritHandle, uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessIdOfThread(SafeFileHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SuspendThread(SafeFileHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);
}
