# 2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Run the original SQL probe and leave its output open in one test-owned descendant.
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$Specification)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$spec = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Specification)) | ConvertFrom-Json
if (-not $PSCmdlet.ShouldProcess($spec.root, 'exercise the inherited output deadline')) { return }

$probe = [Diagnostics.ProcessStartInfo]::new($spec.binary)
$probe.UseShellExecute = $false
foreach ($argument in $spec.arguments) { $probe.ArgumentList.Add($argument) }
$query = [Diagnostics.Process]::Start($probe)
try {
    if (-not $query.WaitForExit(3000)) {
        $query.Kill()
        throw 'The original SQL query failed to exit before the fixture deadline.'
    }
    if ($query.ExitCode -ne 0) { throw "The original SQL query exited $($query.ExitCode)." }
} finally { $query.Dispose() }

$sleep = (Get-Command sleep -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$holderStart = [Diagnostics.ProcessStartInfo]::new($sleep)
$holderStart.UseShellExecute = $false
$holderStart.ArgumentList.Add('60')
$holder = [Diagnostics.Process]::Start($holderStart)
try {
    $receipt = [ordered]@{
        probePid = $PID
        holderPid = $holder.Id
        probeOutput = [IO.FileInfo]::new("/proc/$PID/fd/1").LinkTarget
    }
    [IO.File]::WriteAllText((Join-Path $spec.root 'native-readiness-holder.json'), ($receipt | ConvertTo-Json))
} catch {
    $holder.Kill()
    throw
} finally { $holder.Dispose() }
exit 0
