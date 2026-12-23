# TASK-FEDCUT-001, TEST-MCP-234. Converts container signals to orderly shutdown.
param([switch]$HealthCheck)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ContainerLifecycle.ps1')

if ($HealthCheck) {
    if (-not (Test-ContainerDoltSql)) { exit 1 }
    & /usr/bin/curl --fail --silent --max-time 2 http://127.0.0.1:7147/health > $null
    exit $LASTEXITCODE
}

$null = New-Item -ItemType Directory -Force -Path '/data/dolt', '/data/dolt-home'
Initialize-ContainerQBrainConfiguration -ConfigRoot '/data/qbrain-config' -SeedPath '/run/qbrain-config/appsettings.yaml'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>Transfers Linux process signals to a cancellation token without using a PowerShell runspace on a signal thread.</summary>
public sealed class QBrainContainerSignals : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly PosixSignalRegistration terminate;
    private readonly PosixSignalRegistration interrupt;

    public QBrainContainerSignals()
    {
        terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, RequestShutdown);
        interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, RequestShutdown);
    }

    public CancellationToken Token => cancellation.Token;

    private void RequestShutdown(PosixSignalContext context)
    {
        context.Cancel = true;
        cancellation.Cancel();
    }

    public void Dispose()
    {
        interrupt.Dispose();
        terminate.Dispose();
        cancellation.Dispose();
    }
}
'@
$signals = [QBrainContainerSignals]::new()
try {
    $status = Invoke-ContainerLifecycle -Cancellation $signals.Token -DoltDataPath '/data/dolt'
} finally {
    $signals.Dispose()
}
exit $status
