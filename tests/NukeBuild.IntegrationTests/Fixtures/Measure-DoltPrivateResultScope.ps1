[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [Parameter(Mandatory)][string]$FixtureRoot,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$RunId,
    [Parameter(Mandatory)][ValidateSet('Ready','Terminal')][string]$Phase
)
<#
.SYNOPSIS
Reads Windows ownership of one disposable F03 fixture's job and listener.
.DESCRIPTION
2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234,
ac-DoltTestInstanceStartupCleansUp. Reads exact, bounded run evidence. Never signals
a process or changes a file, and closes its own job handle before returning.
2026-11-26, ac-StopOwnedDoltTestInstance. Also recognizes the exact disposable
confirmed registered-caller evidence scope for the same complete job observation.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if (-not $IsWindows) { throw 'This inspection requires Windows.' }

$repository=(Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$fixture=(Resolve-Path -LiteralPath $FixtureRoot).ProviderPath
$evidence=Split-Path -LiteralPath $fixture
$results=Join-Path $repository 'TestResults'
$evidenceName=[IO.Path]::GetFileName($evidence)
$fixtureName=[IO.Path]::GetFileName($fixture)
$deleteDenial=$evidenceName -cmatch '^dolt-private-result-denial-[a-f0-9]{32}$' -and $fixtureName -cin @('selected','sibling')
$confirmedCaller=$evidenceName -cmatch '^dolt-confirmed-caller-loss-[a-f0-9]{32}$' -and $fixtureName -cin @('a','b')
if ((Split-Path -LiteralPath $evidence) -ine $results -or (-not $deleteDenial -and -not $confirmedCaller)) {
    throw 'The fixture path is outside the unique F03 test evidence directory.'
}
$fixtureResults=Join-Path $fixture 'TestResults'
$registry=Join-Path $fixtureResults 'dolt-test-instances'
$run=Join-Path $registry $RunId
$runnerHelpers=Join-Path $fixture 'tools/powershell/federation'
foreach($location in @($results,$evidence,$fixture,$fixtureResults,$registry,$run,$runnerHelpers)) {
    if ((Get-Item -LiteralPath $location).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Unexpected linked path in disposable fixture scope: $location"
    }
}
. (Join-Path $runnerHelpers 'DoltTestInstanceProcess.ps1')
Initialize-DoltContainment

# Native layout from JOBOBJECT_BASIC_PROCESS_ID_LIST: two DWORDs followed by ULONG_PTR identifiers.
# This helper only queries the already resolved, run-specific job handle.
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>Reads a complete process list from a test-owned Windows Job Object.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
public static class DoltPrivateResultJobProcessList
{
    private const int BasicProcessIdList = 3;
    private const int MoreData = 234;
    private const int HeaderBytes = sizeof(uint) * 2;
    private const int MaximumCapacity = 4096;

    /// <summary>Returns every process ID from the exact handle, growing the list if Windows reports truncation.</summary>
    public static int[] Read(SafeFileHandle job)
    {
        var capacity = 8;
        for (var attempt = 0; attempt < 5 && capacity <= MaximumCapacity; attempt++)
        {
            var bytes = checked(HeaderBytes + capacity * IntPtr.Size);
            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                Marshal.WriteInt32(buffer, 0, 0);
                Marshal.WriteInt32(buffer, sizeof(uint), 0);
                var complete = QueryInformationJobObject(job, BasicProcessIdList, buffer, bytes, IntPtr.Zero);
                var error = complete ? 0 : Marshal.GetLastWin32Error();
                if (!complete && error != MoreData)
                    throw new Win32Exception(error);

                var assigned = Marshal.ReadInt32(buffer, 0);
                var returned = Marshal.ReadInt32(buffer, sizeof(uint));
                if (assigned < 0 || returned < 0 || returned > capacity || returned > assigned)
                    throw new InvalidOperationException("Windows returned an invalid job process-list header.");
                if (complete && returned == assigned)
                {
                    var ids = new int[returned];
                    for (var index = 0; index < ids.Length; index++)
                        ids[index] = checked((int)Marshal.ReadIntPtr(buffer, HeaderBytes + index * IntPtr.Size).ToInt64());
                    return ids;
                }
                capacity = Math.Max(capacity * 2, assigned);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        throw new InvalidOperationException("The complete Windows job process list exceeded the observation bounds.");
    }

    /// <summary>Queries only the specified job and caller-owned native buffer.</summary>
    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass,
        IntPtr information, int informationLength, IntPtr returnLength);
}
'@

# 2026-11-26, TEST-MCP-234: keep stable birth and owner checks for every member reported by the kernel.
function Get-VerifiedDoltJobMember {
    param([Microsoft.Win32.SafeHandles.SafeFileHandle]$Job,[int]$Identifier,[string]$Owner)

    $process=Get-Process -Id $Identifier -ErrorAction Ignore
    if (-not $process) { return }
    try {
        if ($process.HasExited -or -not [DoltTestNativeContainment]::Contains($Job,$process.SafeHandle)) { return }
        $birth=$process.StartTime.ToUniversalTime().Ticks
        $actualOwner=Get-DoltProcessOwner -Identifier $Identifier
        if ($process.HasExited -or -not $actualOwner) { return }
        if ($actualOwner -cne $Owner) { throw "An exact disposable job member has an unexpected owner: $Identifier" }
        [ordered]@{ Id=$process.Id; Birth=$birth }
    } catch [InvalidOperationException] {
        if (-not $process.HasExited) { throw }
    } finally { $process.Dispose() }
}

$journal=Read-DoltRunState -Path (Join-Path $run 'ownership.json')
$owner=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
if ($journal.runId -cne $RunId -or $journal.root -ine $run -or $journal.owner -cne $owner -or
        $journal.processId -lt 1 -or $journal.port -lt 1024 -or $journal.port -gt 65535) {
    throw 'The exact F03 journal does not belong to this fixture and ordinary user.'
}

$listeners=@(Get-NetTCPConnection -State Listen -ErrorAction Stop |
    Where-Object LocalPort -EQ $journal.port |
    ForEach-Object { [ordered]@{ ProcessId=[int]$_.OwningProcess; Address=$_.LocalAddress } })
$job=[DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $RunId))
try {
    $members=@()
    $kernelJob=$null
    if ($Phase -ceq 'Ready') {
        if ($journal.state -cne 'Ready' -or -not $journal.published -or -not $job -or
                $listeners.Count -ne 1 -or $listeners[0].Address -cne '127.0.0.1' -or
                $listeners[0].ProcessId -ne $journal.processId) {
            throw 'The confirmed fixture has no exact live job and loopback listener.'
        }
        $worker=Read-DoltRunState -Path (Join-Path $run 'worker.json')
        if ($worker.id -eq $journal.processId -or $worker.id -lt 1) {
            throw 'The supervisor and selected server lack separate identities.'
        }
        for ($attempt=0; $attempt -lt 4; $attempt++) {
            $before=@([DoltPrivateResultJobProcessList]::Read($job) | Sort-Object)
            $members=@(foreach ($identifier in $before) {
                if ($identifier -lt 1) { throw 'The exact job returned an invalid process identifier.' }
                Get-VerifiedDoltJobMember -Job $job -Identifier $identifier -Owner $owner
            })
            $active=[int][DoltTestNativeContainment]::ActiveMembers($job)
            $after=@([DoltPrivateResultJobProcessList]::Read($job) | Sort-Object)
            $verified=@($members | ForEach-Object Id | Sort-Object)
            if ($active -eq $before.Count -and $active -eq $after.Count -and $active -eq $verified.Count -and
                    ($before -join ',') -ceq ($after -join ',') -and ($before -join ',') -ceq ($verified -join ',')) {
                $kernelJob=[ordered]@{ ProcessIds=$before; ActiveCount=$active }
                break
            }
        }
        if (-not $kernelJob) {
            throw "The exact job inventory did not stabilize: before [$($before -join ',')], after [$($after -join ',')], verified [$($verified -join ',')], active $active."
        }
        $measuredWorker=@($members | Where-Object Id -EQ $worker.id)
        $measuredDolt=@($members | Where-Object Id -EQ $journal.processId)
        if ($measuredWorker.Count -ne 1 -or $measuredDolt.Count -ne 1 -or
            $measuredWorker[0].Birth -ne $worker.birth -or $measuredDolt[0].Birth -ne $journal.birth) {
            throw 'The exact live job inventory does not contain the recorded worker and server incarnations.'
        }
    } elseif ($journal.state -cnotin @('Failed','Stopped')) {
        throw 'The run has not reached a terminal journal state.'
    }
    [ordered]@{ Members=$members; JobGone=($null -eq $job); Listeners=$listeners; KernelJob=$kernelJob } | ConvertTo-Json -Depth 5 -Compress
} finally {
    if ($job) { $job.Dispose() }
}