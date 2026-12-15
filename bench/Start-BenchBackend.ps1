<#
.SYNOPSIS
    Runs the current source as a second backend, on its own port with its own plans folder, for the benchmark.

.DESCRIPTION
    Publishes agent-fleet\agent to a temporary folder and starts it on -Port (default 8010) with a COPY of the fleet
    configuration (your machines and models) and an empty plans folder, so benchmark plans never mix with yours and the
    running fleet is not touched. The copy has the notice webhook removed. It uses the same machines as the real fleet,
    so they are busy while a benchmark runs.

    Stop it with:  .\bench\Start-BenchBackend.ps1 -Stop

    A stop, and the stop before each start, ends only the backend this work folder started: dotnet running the copy published
    into its bin folder. Any other process is left running, even one whose id is in backend.pid or one that listens on the
    port, and a start refuses a port that such a process still holds.

.PARAMETER Config
    The fleet.config.json to copy. Default: the one Find-FleetConfig finds (the installed copy).

.PARAMETER NoHubModel
    Points the copied configuration's hub node (the one marked fallback, which the configuration must have) at a closed local port,
    so nothing in this backend can load or call the hub's model: a plan that tries to use it fails at once instead of filling the
    hub machine's graphics memory. Use it for runs that must use only the workers; combine it with Invoke-Bench.ps1 -WorkerOnly.

.PARAMETER WorkRoot
    Where the published backend, the copied configuration, the plans and the logs live. With -Stop, the copied configuration in
    this folder is deleted as well, once the backend is stopped.

.PARAMETER BinDir
    A folder that already holds the backend published by an earlier start (AgentFleet.dll). When it is given, the source is not
    published again: the backend starts from this folder, and the stop recognises it there. Without it the source is published
    into the work folder's bin folder, as before. A comparison publishes once and passes the folder to its second side.

.PARAMETER HealthTimeoutSeconds
    How long to wait for /health before giving up. Default 90.

.PARAMETER Setting
    NAME=value settings to start the backend with, for comparing arms. Only FLEET_PLAN_TEST_FIRST (off, on) and
    FLEET_PLAN_FAIL_FIRST (off, warn, enforce) are accepted. The settings are written to backend.settings.json in the
    work folder, which Invoke-Bench.ps1 copies into run.json. Without this parameter the backend starts with none.
#>
[CmdletBinding()]
param(
    [int]$Port = 8010,
    [string]$Config,
    [string]$InstallRoot,
    [string]$WorkRoot = (Join-Path ([IO.Path]::GetTempPath()) 'agent-fleet-bench'),
    [string]$BinDir,
    [ValidateRange(10, 900)][int]$HealthTimeoutSeconds = 90,
    [switch]$NoHubModel,
    [string[]]$Setting,
    [switch]$Stop
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\FleetCommon.ps1"
. "$PSScriptRoot\BenchSettings.ps1"
# A relative folder is made absolute first: the backend is recognised later by the full path it was started with.
$WorkRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkRoot)
$pidFile = Join-Path $WorkRoot 'backend.pid'
# Refused before anything is stopped or published: a bad setting must not touch the backend that is running.
$settings = ConvertTo-BenchSettings $Setting

# The published backend this start runs: the work folder's bin folder, or the one a caller reuses with -BinDir.
$bin = if ($BinDir) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BinDir) } else { Join-Path $WorkRoot 'bin' }
# The program file of that backend. A process is only ever stopped when it is that backend.
$backendDll = [IO.Path]::GetFullPath((Join-Path $bin 'AgentFleet.dll'))

# The executable and the command line of a process, or $null when the process is gone or cannot be read.
function Get-ProcessIdentity([int]$Id) {
    if ($Id -le 0) { return $null }
    try {
        $found = Get-CimInstance Win32_Process -Filter "ProcessId = $Id" -ErrorAction Stop
        if ($found) { return [pscustomobject]@{ Path = $found.ExecutablePath; CommandLine = $found.CommandLine } }
        return $null
    }
    catch [System.Management.Automation.CommandNotFoundException] {
        # No CIM (PowerShell 7 off Windows): the process object carries its command line there.
        $process = Get-Process -Id $Id -ErrorAction SilentlyContinue
        if ($process) { return [pscustomobject]@{ Path = $process.Path; CommandLine = $process.CommandLine } }
        return $null
    }
    catch { return $null }
}

# True only for dotnet running the backend published into this work folder. A process id read from a file can belong to
# another program by now (after a restart the number is reused), and another program can listen on the port: neither is
# stopped. A process whose command line cannot be read is not stopped either.
function Test-IsBenchBackend([string]$ExecutablePath, [string]$CommandLine, [string]$BackendDll) {
    if (-not $ExecutablePath -or -not $CommandLine -or -not $BackendDll) { return $false }
    if ([IO.Path]::GetFileNameWithoutExtension($ExecutablePath) -ine 'dotnet') { return $false }
    # The program file as a whole argument, quoted or not: a folder whose name only starts the same does not match.
    return $CommandLine -match ('(^|[\s"])' + [regex]::Escape($BackendDll) + '($|[\s"])')
}

function Stop-IfBenchBackend([int]$Id, [string]$Found) {
    $identity = Get-ProcessIdentity $Id
    if (-not $identity) { return }
    if (Test-IsBenchBackend $identity.Path $identity.CommandLine $backendDll) {
        Stop-Process -Id $Id -Force -ErrorAction SilentlyContinue
    }
    else { Write-Warn "Process $Id ($Found) is not the benchmark backend of $WorkRoot, so it was left running." }
}

function Stop-BenchBackend {
    if (Test-Path -LiteralPath $pidFile) {
        $id = 0
        if ([int]::TryParse(("$(Get-Content -LiteralPath $pidFile -TotalCount 1)").Trim(), [ref]$id)) { Stop-IfBenchBackend $id 'named in backend.pid' }
        Remove-Item -LiteralPath $pidFile -Force -ErrorAction SilentlyContinue
    }
    foreach ($owner in @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | ForEach-Object { $_.OwningProcess } | Select-Object -Unique)) {
        Stop-IfBenchBackend ([int]$owner) "listening on port $Port"
    }
}

# A start refuses a port that something else still holds: the new backend could not listen on it, and the health check
# would be answered by that other program.
function Assert-BenchPortFree([int]$PortNumber, [int]$WaitSeconds = 5) {
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while (Get-NetTCPConnection -LocalPort $PortNumber -State Listen -ErrorAction SilentlyContinue) {
        if ((Get-Date) -ge $deadline) {
            throw "Something that is not the benchmark backend of this work folder listens on port $PortNumber. Stop it or choose another -Port."
        }
        Start-Sleep -Milliseconds 250
    }
}

if ($Stop) {
    Stop-BenchBackend
    # The file describes a backend that is gone now; a batch must not read its settings afterwards.
    Remove-Item -LiteralPath (Join-Path $WorkRoot 'backend.settings.json') -Force -ErrorAction SilentlyContinue
    # The configuration copy belongs to the backend that is gone now: it holds the fleet's machines, so it is not kept.
    Remove-Item -LiteralPath (Join-Path $WorkRoot 'fleet.config.json') -Force -ErrorAction SilentlyContinue
    Write-Ok "The benchmark backend on port $Port is stopped."
    return
}

New-Item -ItemType Directory -Path $WorkRoot -Force | Out-Null
Stop-BenchBackend
Start-Sleep -Seconds 1
Assert-BenchPortFree $Port
# A file left by an earlier start describes a backend that is gone; it is replaced once this one answers.
Remove-Item -LiteralPath (Join-Path $WorkRoot 'backend.settings.json') -Force -ErrorAction SilentlyContinue

$source = Find-FleetConfig $Config $InstallRoot
if (-not $source) { throw 'No fleet.config.json found. Pass -Config <path>.' }
# (not $config: PowerShell variable names are case-insensitive and that is the typed -Config parameter)
$fleetConfig = Read-FleetConfig $source
if ($fleetConfig.PSObject.Properties.Name -contains 'notifyUrl') { $fleetConfig.PSObject.Properties.Remove('notifyUrl') }
$configCopy = Join-Path $WorkRoot 'fleet.config.json'
if ($NoHubModel) {
    foreach ($node in @($fleetConfig.nodes | Where-Object { $_.fallback -eq $true })) { $node.url = 'http://127.0.0.1:9/v1' }
    Write-Ok 'The hub node of the copy points at a closed port: its model cannot be used by this backend.'
}
Write-FleetConfig $configCopy $fleetConfig
Write-Ok "Configuration copied from $source"

if ($BinDir) {
    if (-not (Test-Path -LiteralPath $backendDll)) { throw "No published backend in $bin. Publish it first, or leave -BinDir out." }
    Write-Ok "Using the backend already published in $bin"
}
else {
    Write-Step 'Publishing the current source'
    dotnet publish (Join-Path $script:RepoRoot 'agent-fleet\agent') -c Release -o $bin -nologo -v q
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
}

$plans = Join-Path $WorkRoot 'plans'
$env:FLEET_CONFIG_PATH = $configCopy
$env:FLEET_PLANS_DIR = $plans
# Its own lab folder too: a value inherited from the launching backend would let this one open that backend's lab files
# and mark its running jobs as interrupted.
$previousLabDir = $env:FLEET_LAB_DIR
$env:FLEET_LAB_DIR = Join-Path $WorkRoot 'lab'
$env:FLEET_FRONTEND_URL = 'http://localhost:3005'
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$previousSettings = $null
try {
    # The settings must be in place when the process starts: the backend reads them once, at startup, from its environment.
    # Names not given are removed here, so a value the launching shell holds is not passed on as if it were a setting.
    $previousSettings = Set-BenchSettingEnvironment $settings
    $startedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    # Start-Process passes the argument text on as it is: the quotes keep a folder with a space in its path in one piece.
    $process = Start-Process dotnet -ArgumentList ('"' + (Join-Path $bin 'AgentFleet.dll') + '"') -WorkingDirectory $bin -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $WorkRoot 'backend.out.log') -RedirectStandardError (Join-Path $WorkRoot 'backend.err.log')
}
finally {
    $env:FLEET_CONFIG_PATH = $null; $env:FLEET_PLANS_DIR = $null; $env:FLEET_LAB_DIR = $previousLabDir; $env:FLEET_FRONTEND_URL = $null; $env:ASPNETCORE_URLS = $null
    # The started process keeps the copy it took; this puts back what the shell had, rather than deleting it.
    if ($null -ne $previousSettings) { Restore-BenchSettingEnvironment $previousSettings }
}
$process.Id | Set-Content -LiteralPath $pidFile

Write-Step "Waiting for http://localhost:$Port/health"
$up = $false
$deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
while (-not $up -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 1
    try { $null = Invoke-WebRequest "http://localhost:$Port/health" -UseBasicParsing -TimeoutSec 3; $up = $true }
    catch {
        # With the hub node closed off on purpose the endpoint says unhealthy (503) while the workers are fine: any answer means it is up.
        # Windows PowerShell 5.1 has no -SkipHttpErrorCheck, so an error status is read from the exception instead.
        if ($NoHubModel -and $_.Exception.Response) { $up = $true }
    }
}
if (-not $up) { throw "The benchmark backend did not answer within $HealthTimeoutSeconds s. See $WorkRoot\backend.err.log" }
# The file says which backend it describes: the port it was started on and when, so a batch can tell it is the right one.
$settingsDocument = [ordered]@{ port = $Port; startedAtUtc = $startedAtUtc; settings = $settings }
[IO.File]::WriteAllText((Join-Path $WorkRoot 'backend.settings.json'), (($settingsDocument | ConvertTo-Json -Depth 3) + [Environment]::NewLine), (New-Object Text.UTF8Encoding($false)))
$settingText = ''
if ($settings.Count) { $settingText = ' with ' + (@($settings.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', ') }
Write-Ok "Benchmark backend up on port $Port (pid $($process.Id))$settingText. Run: .\bench\Invoke-Bench.ps1 -BaseUrl http://localhost:$Port"
