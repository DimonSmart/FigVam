param(
    [Parameter(Mandatory)]
    [string]$AspireExecutable
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$apphost = Join-Path $root 'src/FigVam.AppHost/FigVam.AppHost.csproj'
$hostDir = Split-Path $apphost
$probe = Join-Path $hostDir 'run'
$report = Join-Path $hostDir 'tunnel-probe-report.json'
$storage = Join-Path ([System.IO.Path]::GetTempPath()) ('figvam-aspire-smoke-' + [guid]::NewGuid())
if ((Test-Path $probe) -or (Test-Path $report)) {
    throw 'Probe path already exists; refusing to overwrite.'
}

function Invoke-Aspire([string[]]$Arguments) {
    & $AspireExecutable @Arguments --apphost $apphost --non-interactive
    if ($LASTEXITCODE -ne 0) { throw "Aspire command failed (exit $LASTEXITCODE): $($Arguments -join ' ')" }
}

function Wait-AppHostShutdown {
    # Detached AppHost and DCP release the launch-profile endpoints asynchronously.
    # Do not let a fresh CLI invocation connect to the previous resource service.
    $ports = @(15212, 19124, 18063, 20051, 5210)
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $listeners = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
            Where-Object { $_.LocalPort -in $ports })
        if ($listeners.Count -eq 0) { return }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "AppHost shutdown left listeners: $($listeners | Select-Object LocalPort, OwningProcess | Out-String)"
}

function Wait-Probe {
    for ($i = 0; $i -lt 60; $i++) {
        if (Test-Path $report) { return Get-Content $report -Raw | ConvertFrom-Json }
        if (Test-Path ($report + '.error')) { throw (Get-Content ($report + '.error') -Raw) }
        Start-Sleep -Seconds 1
    }
    throw 'The tunnel executable did not complete its MCP probe.'
}

function Assert-NotStarted {
    if (Test-Path $report) { throw 'The tunnel started without an explicit Start command.' }
}

$started = $false
try {
    Copy-Item (Join-Path $PSScriptRoot 'tunnel-probe.cjs') $probe
    $env:Storage__Directory = $storage
    $env:McpTunnel__TunnelId = 'tunnel_test'
    $env:McpTunnel__Executable = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
    [Environment]::SetEnvironmentVariable('Parameters__openai-tunnel-api-key', 'figvam-fake-runtime-api-key')

    # The CLI exercises the same resource start/stop commands as Dashboard.
    Invoke-Aspire @('run', '--detach', '--no-build', '--launch-profile', 'http')
    $started = $true
    Invoke-Aspire @('wait', 'server', '--status', 'up', '--timeout', '90')
    Assert-NotStarted
    Invoke-Aspire @('resource', 'mcp-tunnel', 'start')
    $first = Wait-Probe
    Write-Host "Manual start connected to $($first.endpoint)"
    # DCP on Windows can time out while stopping the process tree. Retry the
    # actual stop once if the resource has not reached Down; never accept a
    # running probe or skip the lifecycle checks.
    try {
        Invoke-Aspire @('resource', 'mcp-tunnel', 'stop')
    }
    catch {
        Write-Warning "Initial resource stop failed: $($_.Exception.Message)"
        & $AspireExecutable wait mcp-tunnel --status down --timeout 15 --apphost $apphost --non-interactive
        if ($LASTEXITCODE -ne 0) { Invoke-Aspire @('resource', 'mcp-tunnel', 'stop') }
    }
    Invoke-Aspire @('wait', 'mcp-tunnel', '--status', 'down', '--timeout', '60')
    if (Get-Process -Id $first.pid -ErrorAction SilentlyContinue) {
        throw 'The stopped tunnel probe process is still alive.'
    }
    Invoke-Aspire @('wait', 'server', '--status', 'up', '--timeout', '30')
    Remove-Item $report
    Invoke-Aspire @('resource', 'mcp-tunnel', 'start')
    $second = Wait-Probe
    if ($second.pid -eq $first.pid -or $second.keyFingerprint -ne $first.keyFingerprint) {
        throw 'Restart did not preserve the AppHost transport credential in a new process.'
    }
    Invoke-Aspire @('stop')
    $started = $false
    Wait-AppHostShutdown
    Remove-Item $report

    Invoke-Aspire @('run', '--detach', '--no-build', '--launch-profile', 'http')
    $started = $true
    Invoke-Aspire @('wait', 'server', '--status', 'up', '--timeout', '90')
    Assert-NotStarted
    Invoke-Aspire @('resource', 'mcp-tunnel', 'start')
    $third = Wait-Probe
    if ($third.keyFingerprint -eq $first.keyFingerprint) { throw 'AppHost reused its transport credential.' }
    Write-Host 'AppHost restart rotated transport credentials; discovery and access checks passed.'
}
catch {
    if ($started) {
        Write-Host 'Tunnel resource logs:'
        & $AspireExecutable logs mcp-tunnel --tail 40 --apphost $apphost --non-interactive
        Write-Host 'Server resource logs:'
        & $AspireExecutable logs server --tail 40 --apphost $apphost --non-interactive
        Write-Host 'AppHost and resource service listeners:'
        Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
            Where-Object { $_.LocalPort -in @(15212, 19124, 18063, 20051, 5210) } |
            Format-Table LocalAddress, LocalPort, OwningProcess
    }
    throw
}
finally {
    if ($started) { & $AspireExecutable stop --apphost $apphost --non-interactive }
    Remove-Item $probe, $report, ($report + '.tmp'), ($report + '.error') -Force -ErrorAction SilentlyContinue
    Remove-Item $storage -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:Storage__Directory, Env:McpTunnel__TunnelId, Env:McpTunnel__Executable -ErrorAction SilentlyContinue
    [Environment]::SetEnvironmentVariable('Parameters__openai-tunnel-api-key', $null)
}
