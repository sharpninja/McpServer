# 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-StopOwnedDoltTestInstance.
# Bind the private B6 reopen to the original canonical directory and cooperative store lease.
# Windows retained-store identity and lease. This never opens the Dolt database.

function Open-DoltStoreDirectory {
    param([System.Collections.IDictionary]$Record,[string]$Registry)

    if (-not $IsWindows -or $Record.storeRunId -cnotmatch '^[0-9a-f]{32}$' -or
            $Record.storeIdentity -cnotmatch '^[0-9a-f]{8}:[0-9a-f]{16}$') {
        throw 'Dolt restart has no verifiable Windows store identity.'
    }

    $canonical = Join-Path (Join-Path $Registry $Record.storeRunId) 'data'
    if ($Record.storeRoot -cne $canonical) { throw 'Dolt restart store is outside its original run.' }
    $identity = ''
    $directory = [DoltTestNativeContainment]::HoldWindowsStoreDirectory($canonical,[ref]$identity)
    if ($identity -cne $Record.storeIdentity) {
        $directory.Dispose()
        throw 'Dolt restart retained-store identity changed.'
    }
    return $directory
}

function Open-DoltStoreLease {
    param([System.Collections.IDictionary]$Record,[string]$Registry)

    $leasePath = Join-Path (Join-Path $Registry $Record.storeRunId) 'store.lease'
    $leaseInfo = Get-Item -LiteralPath $leasePath
    if ($leaseInfo.PSIsContainer -or ($leaseInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Dolt restart store lease is not a direct owned file.'
    }
    try { return [IO.File]::Open($leasePath,'Open','ReadWrite','None') }
    catch [IO.IOException] {
        if (($_.Exception.HResult -band 0xffff) -ne 32) { throw }
        throw [InvalidOperationException]::new('Dolt restart store-in-use: the retained store lease is already held.', $_.Exception)
    }
}

function Add-DoltStoreIdentity {
    param([System.Collections.IDictionary]$Record)

    $root = Join-Path $Record.root 'data'
    $identity = ''
    $directory = [DoltTestNativeContainment]::HoldWindowsStoreDirectory($root,[ref]$identity)
    try {
        $leasePath = Join-Path $Record.root 'store.lease'
        $lease = [IO.File]::Open($leasePath,'CreateNew','ReadWrite','None')
        $lease.Dispose()
        $Record.storeRoot = $root
        $Record.storeRunId = $Record.runId
        $Record.storeIdentity = $identity
        $Record.predecessorRunId = ''
    } finally { $directory.Dispose() }
}
