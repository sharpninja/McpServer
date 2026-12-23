BeforeAll {
    $lifecyclePath = Join-Path $PSScriptRoot '../../infra/qbrain-container/ContainerLifecycle.ps1'
    if ($env:QBRAIN_CONTAINER_MOCK_SUBJECT -eq '1') {
        . (Join-Path $PSScriptRoot 'ContainerLifecycle.Mock.ps1')
    } else {
        . $lifecyclePath
    }
}

Describe 'TASK-FEDCUT-001 combined runtime contract' {
    BeforeEach {
        $script:doltFixture = [pscustomobject]@{ HasExited = $false; ExitCode = 0; Name = 'dolt' }
        $script:brainFixture = [pscustomobject]@{ HasExited = $false; ExitCode = 0; Name = 'qbrain' }
        $script:cancellation = [Threading.CancellationTokenSource]::new()
        $script:trace = [Collections.Generic.List[string]]::new()
        Mock Invoke-ContainerChildProcess {
            $script:trace.Add("start:$Name")
            if ($Name -eq 'dolt') { return $script:doltFixture }
            return $script:brainFixture
        }
        Mock Test-ContainerDoltSql {
            $script:trace.Add('probe:sql')
            return $true
        }
        Mock Wait-ContainerChildTick { $script:brainFixture.HasExited = $true }
        Mock Close-ContainerChildProcess { $script:trace.Add("stop:$($Child.Name)") }
    }

    AfterEach {
        $script:cancellation.Dispose()
    }

    It 'starts Dolt, verifies SQL, then starts QBrain and fails if it exits unexpectedly' {
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' | Should -Be 1
        $script:trace.ToArray() | Should -Be @('start:dolt','probe:sql','start:qbrain','stop:qbrain','stop:dolt')
        Should -Invoke Invoke-ContainerChildProcess -ParameterFilter {
            $Name -eq 'dolt' -and $Arguments[2] -eq '127.0.0.1' -and $Arguments[-1] -eq '/data/dolt'
        } -Exactly -Times 1
    }

    It 'fails when Dolt exits before readiness without starting QBrain' {
        $script:doltFixture.HasExited = $true
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' | Should -Be 1
        Should -Invoke Invoke-ContainerChildProcess -ParameterFilter { $Name -eq 'qbrain' } -Exactly -Times 0
    }

    It 'fails when SQL never becomes ready and shuts down Dolt' {
        Mock Test-ContainerDoltSql { return $false }
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' -ReadinessTimeout ([timespan]::Zero) | Should -Be 1
        $script:trace.ToArray() | Should -Be @('start:dolt','stop:dolt')
    }

    It 'fails and shuts down QBrain if Dolt dies after both processes start' {
        Mock Wait-ContainerChildTick { $script:doltFixture.HasExited = $true }
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' | Should -Be 1
        $script:trace.ToArray() | Should -Be @('start:dolt','probe:sql','start:qbrain','stop:qbrain','stop:dolt')
    }

    It 'stops QBrain before Dolt and returns success on cancellation' {
        Mock Wait-ContainerChildTick { $script:cancellation.Cancel() }
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' | Should -Be 0
        $script:trace.ToArray() | Should -Be @('start:dolt','probe:sql','start:qbrain','stop:qbrain','stop:dolt')
    }

    It 'stops Dolt when QBrain startup itself fails' {
        Mock Invoke-ContainerChildProcess -ParameterFilter { $Name -eq 'qbrain' } { throw 'fixture launch failure' }
        Invoke-ContainerLifecycle -Cancellation $script:cancellation.Token -DoltDataPath '/data/dolt' | Should -Be 1
        $script:trace.ToArray() | Should -Be @('start:dolt','probe:sql','stop:dolt')
    }
}

Describe 'ac-OmarchySingleContainerReadiness and ac-OmarchyCombinedContainerRetainsData' {
    It 'creates a valid writable configuration for a fresh unseeded container' {
        $configRoot = Join-Path $TestDrive 'fresh'
        $missingSeed = Join-Path $TestDrive 'missing.yaml'
        Initialize-ContainerQBrainConfiguration -ConfigRoot $configRoot -SeedPath $missingSeed
        $target = Join-Path $configRoot 'appsettings.json'
        $initial = Get-Content -LiteralPath $target -Raw | ConvertFrom-Json -AsHashtable
        $initial.Count | Should -Be 0
        @{ Workspaces = @{ fixture = '/workspace/fixture' } } | ConvertTo-Json | Set-Content -LiteralPath $target
        Initialize-ContainerQBrainConfiguration -ConfigRoot $configRoot -SeedPath $missingSeed
        (Get-Content -LiteralPath $target -Raw | ConvertFrom-Json).Workspaces.fixture | Should -Be '/workspace/fixture'
    }

    It 'copies exact seed bytes once and preserves the working projection on replacement' {
        $configRoot = Join-Path $TestDrive 'seeded'
        $seed = Join-Path $TestDrive 'authored.yaml'
        $seedText = @{ Mcp = @{ Database = @{ Provider = 'sqlite' } } } | ConvertTo-Json -Depth 5
        Set-Content -LiteralPath $seed -Value $seedText
        $seedHash = (Get-FileHash -LiteralPath $seed).Hash
        Initialize-ContainerQBrainConfiguration -ConfigRoot $configRoot -SeedPath $seed
        $target = Join-Path $configRoot 'appsettings.yaml'
        (Get-FileHash -LiteralPath $target).Hash | Should -Be $seedHash
        $updated = @{ Workspaces = @{ fixture = '/workspace/fixture' } } | ConvertTo-Json
        Set-Content -LiteralPath $target -Value $updated
        Initialize-ContainerQBrainConfiguration -ConfigRoot $configRoot -SeedPath $seed
        (Get-Content -LiteralPath $target -Raw).Trim() | Should -Be $updated
        (Get-FileHash -LiteralPath $seed).Hash | Should -Be $seedHash
    }
}

Describe 'ac-OmarchySingleContainerReadiness workspace inventory' {
    It 'counts enabled mounted workspaces and excludes disabled workspaces' {
        $bootstrap = @{ apiKey = 'authored-fixture'; workspacePath = $TestDrive }
        $inventory = @{ items = @(
            @{ isEnabled = $true; workspacePath = $TestDrive },
            @{ isEnabled = $true; workspacePath = ''; name = 'global' },
            @{ isEnabled = $false; workspacePath = (Join-Path $TestDrive 'missing-disabled') }
        ) }
        Confirm-ContainerWorkspaceInventory -Bootstrap $bootstrap -Inventory $inventory | Should -Be 1
    }

    It 'refuses missing bootstrap auth, an empty inventory, or a missing enabled workspace directory' {
        $bootstrap = @{ apiKey = 'authored-fixture'; workspacePath = $TestDrive }
        $inventory = @{ items = @(@{ isEnabled = $true; workspacePath = (Join-Path $TestDrive 'missing-enabled') }) }
        { Confirm-ContainerWorkspaceInventory -Bootstrap @{ workspacePath = $TestDrive } -Inventory $inventory } | Should -Throw
        { Confirm-ContainerWorkspaceInventory -Bootstrap $bootstrap -Inventory @{ items = @() } } | Should -Throw
        { Confirm-ContainerWorkspaceInventory -Bootstrap $bootstrap -Inventory $inventory } | Should -Throw
    }
}
