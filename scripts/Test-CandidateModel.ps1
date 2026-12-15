<#
.SYNOPSIS
    Tries a candidate model on one worker: runs the benchmark tasks there on a throwaway backend and writes the results.

.DESCRIPTION
    Copies the fleet configuration to a temporary folder with the model of one worker replaced, starts a second backend
    on -Port with that copy (bench\Start-BenchBackend.ps1), runs the benchmark tasks on that worker only (bench\Invoke-Bench.ps1
    with -WorkerOnly, the hub's model kept out, no second opinion and no automatic retries), and writes the results to
    -OutDir. The backend is stopped and the copy deleted at the end, also when the run fails or is interrupted.

    The worker is a machine of the live fleet, so the command refuses while a plan on the live backend is running or
    approved (-Force overrides that). It never writes the live configuration and never uses the live data folder or port.
    The fit measurement on a machine card (Config, Machines) does not choose models: only the task results say whether a
    candidate works.

    Import the results afterwards: results.jsonl from the output folder, in the Models tab or through
    POST /api/lab/results/import.

.PARAMETER Node
    The worker's name as written in the fleet configuration.

.PARAMETER Model
    The Ollama model to try on that worker. It must already be pulled on that machine; this command does not pull it.

.PARAMETER Config
    The fleet.config.json to copy. Default: the one bench\Start-BenchBackend.ps1 finds.

.PARAMETER Tasks
    The benchmark tasks to run. Default: the tasks bench\Invoke-Bench.ps1 runs by default.

.PARAMETER Repeat
    How many times each task runs. Default 1.

.PARAMETER TimeoutMinutes
    Maximum time for each benchmark task. Default 30 minutes.

.PARAMETER NoProgressMinutes
    Stop a task when no round or check finishes for this many minutes. Default 15; 0 disables the no-progress stop.

.PARAMETER Port
    The port of the throwaway backend. Default 8010. It must not be a live backend's port, the web UI's or Ollama's, and
    nothing may already listen on it: the benchmark backend needs the port for itself, and its start refuses a port another
    program holds.

.PARAMETER OutDir
    Where the results go. Default: bench\results\candidate-<node>-<model>-<time>. The folder must not already hold results.

.PARAMETER LiveUrl
    The address of the live backend that calls this script, such as http://localhost:8000. It is checked for plans with the
    default addresses (the installer's record and localhost:8000), and its port is reserved. Only http addresses are accepted.

.PARAMETER WorkRoot
    Where the throwaway backend keeps its published copy, its logs and its configuration copy. Default: a temporary folder that
    is deleted at the end. When it is given, the configuration copies are deleted at the end and the rest stays, so a caller
    can keep the logs with its own results.

.PARAMETER BinDir
    A folder that already holds the backend published by an earlier run (see bench\Start-BenchBackend.ps1 -BinDir). The
    backend starts from it without publishing again, and its stop recognises it there. Without it the backend is published.

.PARAMETER AllowHub
    Allows the candidate on the hub's own machine. The run then uses the hub's model, which loads the hub's graphics
    memory, and the tasks are no longer limited to workers.

.PARAMETER SingleNode
    Runs every benchmark step on the candidate's model alone. The temporary configuration holds that node, marked
    fallback, with the candidate model. A node with no worker workspace of its own (the hub never has one) needs another
    node's workspace for files and checks: one is kept, with its model settings and address replaced by the candidate's,
    so no step can reach another model, the hub's included. The hub's machine
    is allowed (this implies -AllowHub), and the run is never limited to workers, so -WorkerOnly and -NoHubModel are not
    used. A plan writer (plan.testWriterNode) that named another node is pointed at this one. The plan-activity check
    still applies.

.PARAMETER Force
    Runs even while the live backend has a plan running or approved. The candidate then shares that machine with the plan.

.PARAMETER WhatIf
    Prints every step and the configuration change, and starts nothing. Also accepted as -DryRun.

.EXAMPLE
    .\scripts\Test-CandidateModel.ps1 -Node worker1 -Model llama3.2:3b -WhatIf

.EXAMPLE
    .\scripts\Test-CandidateModel.ps1 -Node hub -Model llama3.2:3b -SingleNode -WhatIf
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Node,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Model,
    [string]$Config,
    [string[]]$Tasks,
    [ValidateRange(1, 100)][int]$Repeat = 1,
    [ValidateRange(1, 10000)][int]$TimeoutMinutes = 30,
    [ValidateRange(0, 10000)][int]$NoProgressMinutes = 15,
    [ValidateRange(1, 65535)][int]$Port = 8010,
    [string]$OutDir,
    [string]$LiveUrl,
    [string]$WorkRoot,
    [string]$BinDir,
    [switch]$AllowHub,
    [switch]$SingleNode,
    [switch]$Force,
    [Alias('DryRun')][switch]$WhatIf
)

# Under -File, PowerShell binds a string array from one element per argument only for the first value, so a list passed
# as one comma-separated argument arrives as one text. Split it here so -Tasks a,b and -Tasks a b both give two tasks.
if ($PSBoundParameters.ContainsKey('Tasks')) {
    $Tasks = @($Tasks | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\FleetCommon.ps1"

# The web UI and Ollama answer on these ports on every machine, and the benchmark backend needs its port for itself,
# so a candidate must never be given one of them.
$reservedPorts = @(3000, 11434)
$startScript = Join-Path $script:RepoRoot 'bench\Start-BenchBackend.ps1'
$benchScript = Join-Path $script:RepoRoot 'bench\Invoke-Bench.ps1'

function Stop-Refused([string]$Message) {
    Write-Host "Refused: $Message" -ForegroundColor Red
    exit 2
}

function Test-IsTrue($Value) { return ($Value -eq $true) }

# Keeps letters, digits, dots, underscores and dashes, so a model name such as "name:tag" or "org/name" cannot add a
# folder level or a character that Windows refuses.
function Get-CandidateFolderPart([string]$Text) {
    $part = ($Text -replace '[^A-Za-z0-9._-]+', '-').Trim('-', '.')
    if ($part.Length -gt 60) { $part = $part.Substring(0, 60).TrimEnd('-', '.') }
    if (-not $part) { return 'model' }
    return $part
}

function Get-CandidateOutDirName([string]$NodeName, [string]$ModelName, [string]$Stamp) {
    return 'candidate-{0}-{1}-{2}' -f (Get-CandidateFolderPart $NodeName), (Get-CandidateFolderPart $ModelName), $Stamp
}

# The hub is the node the backend routes its fallback to: the one marked fallback, else the first heavy text node, else
# the first text node. A vision node never is.
function Get-FleetHubNames($Nodes) {
    $text = @($Nodes | Where-Object { -not (Test-IsTrue $_.vision) })
    $marked = @($text | Where-Object { Test-IsTrue $_.fallback })
    if ($marked.Count) { return @($marked | ForEach-Object { $_.name }) }
    $heavy = @($text | Where-Object { "$($_.tier)".Trim() -ieq 'heavy' })
    if ($heavy.Count) { return @($heavy[0].name) }
    if ($text.Count) { return @($text[0].name) }
    return @()
}

# This computer's names: its NetBIOS name and its DNS host name. A name that cannot be read is left out.
function Get-ThisComputerNames {
    $names = @($env:COMPUTERNAME)
    try { $names += [Net.Dns]::GetHostName() } catch { }
    return @($names | Where-Object { $_ })
}

# A loopback address, or one of this computer's own addresses as Get-LocalAddresses lists them.
function Test-OwnAddress([Net.IPAddress]$Address, [string[]]$LocalAddresses) {
    return ([Net.IPAddress]::IsLoopback($Address) -or (@($LocalAddresses) -contains $Address.ToString()))
}

# Is this host (a name or an address, the brackets of an IPv6 address optional) this computer? It is when it is
# localhost, a loopback address, one of this computer's own IPv4 addresses, its name with or without ".local" in any
# letter case, or a name that resolves to one of those. A name that cannot be resolved is not this computer. The names,
# the addresses and the resolver are parameters so the offline checks can pass fixed values; by default they describe
# this machine.
function Test-ThisComputer {
    param(
        [string]$HostName,
        [string[]]$LocalNames = (Get-ThisComputerNames),
        [string[]]$LocalAddresses = (Get-LocalAddresses),
        [scriptblock]$Resolve = { param([string]$Name) [Net.Dns]::GetHostAddresses($Name) }
    )
    $text = "$HostName".Trim().Trim('[', ']')
    if (-not $text) { return $false }
    if ($text -ieq 'localhost') { return $true }
    $address = $null
    if ([Net.IPAddress]::TryParse($text, [ref]$address)) { return (Test-OwnAddress $address $LocalAddresses) }
    $short = $text -ireplace '\.local$', ''
    foreach ($local in @($LocalNames | Where-Object { $_ })) {
        if ($short -ieq ("$local" -ireplace '\.local$', '')) { return $true }
    }
    try { $resolved = @(& $Resolve $text) }
    catch { return $false }
    foreach ($item in $resolved) {
        $resolvedAddress = $null
        if ([Net.IPAddress]::TryParse("$item", [ref]$resolvedAddress) -and (Test-OwnAddress $resolvedAddress $LocalAddresses)) { return $true }
    }
    return $false
}

# The hub node itself (see Get-FleetHubNames), or a node whose URL points at this computer (see Test-ThisComputer):
# localhost, this computer's name or one of its addresses, or a name that resolves to one of those. Its Ollama is the
# hub's own. $LocalMachine carries fixed names, addresses or a resolver for the offline checks; a real run passes none,
# so the machine's own values are used.
function Test-CandidateIsHub($Nodes, [string]$NodeName, [hashtable]$LocalMachine = @{}) {
    $named = @($Nodes | Where-Object { $_.name -ceq $NodeName })
    if ($named.Count -eq 0) { return $false }
    if ((Get-FleetHubNames $Nodes) -contains $NodeName) { return $true }
    $uri = $null
    if (-not [Uri]::TryCreate("$($named[0].url)", [UriKind]::Absolute, [ref]$uri)) { return $false }
    return (Test-ThisComputer $uri.DnsSafeHost @LocalMachine)
}

# The default address of a live backend, plus the address the installer recorded for it when there is one.
function Get-LiveBackendUrls([string]$InstallRoot) {
    $urls = @('http://localhost:8000')
    if ($InstallRoot) {
        $record = Join-Path $InstallRoot 'fleet-install.json'
        if (Test-Path -LiteralPath $record) {
            try { $recorded = "$((Get-Content -LiteralPath $record -Raw | ConvertFrom-Json).backendUrl)" } catch { $recorded = '' }
            if ($recorded) { $urls += $recorded.TrimEnd('/') }
        }
    }
    return @($urls | Select-Object -Unique)
}

# The default live addresses plus the one a caller names (-LiveUrl). Returns $null when the named address is not an http(s) address.
function Add-LiveUrl([string[]]$Urls, [string]$Extra) {
    $list = @($Urls | Where-Object { $_ })
    $text = "$Extra".Trim().TrimEnd('/')
    if (-not $text) { return @($list | Select-Object -Unique) }
    $uri = $null
    if (-not [Uri]::TryCreate($text, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -notin 'http', 'https') { return $null }
    return @(@($list) + $text | Select-Object -Unique)
}

function Get-LivePorts([string[]]$Urls) {
    $ports = @()
    foreach ($url in $Urls) {
        $uri = $null
        if ([Uri]::TryCreate($url, [UriKind]::Absolute, [ref]$uri)) { $ports += $uri.Port }
    }
    return @($ports)
}

function Test-PortListening([int]$Port) {
    return [bool](Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
}

# The reason this candidate must not run, or nothing. The checks come in the order a user can act on them.
function Get-CandidateRefusal {
    param($Nodes, [string]$NodeName, [int]$Port, [int[]]$LivePorts, [int[]]$ReservedPorts, [bool]$PortInUse, [bool]$AllowHub, [bool]$SingleNode = $false, [hashtable]$LocalMachine = @{})
    $named = @($Nodes | Where-Object { $_.name -ceq $NodeName })
    if ($named.Count -eq 0) { return "There is no node named '$NodeName' in the configuration." }
    if ($named.Count -gt 1) { return "More than one node is named '$NodeName' in the configuration." }
    $node = $named[0]
    if (Test-IsTrue $node.vision) { return "'$NodeName' is a vision node. The candidate test needs a text model." }
    if ("$($node.api)".Trim() -ieq 'openai') { return "'$NodeName' uses the openai API. The candidate test covers Ollama machines only." }
    $isHub = Test-CandidateIsHub $Nodes $NodeName $LocalMachine
    if ($isHub -and -not $AllowHub) { return "'$NodeName' is the hub's machine. Pass -AllowHub to try a model there anyway; the hub's graphics memory is then loaded." }
    $markedFallback = @($Nodes | Where-Object { -not (Test-IsTrue $_.vision) -and (Test-IsTrue $_.fallback) })
    # -SingleNode puts the candidate in the copy as the fallback, so the configuration's own mark does not matter.
    if (-not $SingleNode -and -not $markedFallback.Count -and -not ($isHub -and $AllowHub)) {
        return 'The configuration marks no node as fallback, so the hub''s model cannot be kept out of the run. Mark the hub node with "fallback": true.'
    }
    if ($LivePorts -contains $Port) { return "Port $Port is the port of a live backend." }
    if ($ReservedPorts -contains $Port) { return "Port $Port is used by the web UI or by Ollama." }
    if ($PortInUse) { return "Something already listens on port $Port. The benchmark backend needs the port for itself, so choose another -Port." }
    return $null
}

# The copy of the configuration with one node's model replaced; the rest is the same JSON.
function New-CandidateConfig($Config, [string]$NodeName, [string]$Model) {
    $copy = $Config | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    foreach ($node in @($copy.nodes | Where-Object { $_.name -ceq $NodeName })) { $node.model = $Model }
    return $copy
}

# True when the candidate differs from the original in that node's model and nowhere else.
function Test-CandidateOnlyChangesModel($Original, $Candidate, [string]$NodeName, [string]$OldModel) {
    $restored = $Candidate | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    foreach ($node in @($restored.nodes | Where-Object { $_.name -ceq $NodeName })) { $node.model = $OldModel }
    return (($Original | ConvertTo-Json -Depth 12) -ceq ($restored | ConvertTo-Json -Depth 12))
}

# The plan writer a one-node copy keeps: "auto" and "step" stay as they are, a node named as the writer stays as it is, and
# any other node name is pointed at the one node the copy keeps (the backend refuses a writer it does not have).
function Get-SingleNodeWriter($Writer, [string]$NodeName) {
    $text = "$Writer".Trim()
    if (-not $text -or $text -iin 'auto', 'step' -or $text -ceq $NodeName) { return $Writer }
    return $NodeName
}

# The node whose worker workspace a -SingleNode run borrows for files and checks, or nothing when the target has its own
# or none exists. The hub never has a workspace, so without one a step on the hub's machine could not run at all.
function Get-WorkspaceLender($Nodes, [string]$NodeName) {
    $target = @($Nodes | Where-Object { $_.name -ceq $NodeName })[0]
    if ($target.workspace -and $NodeName -ine 'hub') { return $null }
    foreach ($tier in 'standard', 'heavy', 'light') {
        $found = @($Nodes | Where-Object {
                $own = "$($_.tier)".Trim(); if (-not $own) { $own = 'standard' }
                $_.name -cne $NodeName -and $_.name -ine 'hub' -and -not (Test-IsTrue $_.vision) -and $_.workspace -and $own -ieq $tier })
        if ($found.Count) { return $found[0] }
    }
    return $null
}

# The nodes of the -SingleNode copy: the target with the candidate model, marked fallback, and, when it needs one, a second
# entry that carries another node's name, tier and workspace but the target's address and model settings.
function Get-SingleNodeList($Nodes, [string]$NodeName, [string]$Model) {
    $found = @($Nodes | Where-Object { $_.name -ceq $NodeName })
    if ($found.Count -ne 1) { throw "Expected exactly one node named '$NodeName'." }
    $target = $found[0] | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $target.model = $Model
    $target | Add-Member -NotePropertyName fallback -NotePropertyValue $true -Force
    $lender = Get-WorkspaceLender $Nodes $NodeName
    if (-not $lender) { return @($target) }
    $checks = $target | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $checks.name = $lender.name
    $checks | Add-Member -NotePropertyName tier -NotePropertyValue $lender.tier -Force
    $checks | Add-Member -NotePropertyName workspace -NotePropertyValue $lender.workspace -Force
    $checks.fallback = $false
    $checks.PSObject.Properties.Remove('ollamaUpdate')
    return @($target, $checks)
}

# The copy for -SingleNode (see Get-SingleNodeList). The backend needs exactly one fallback node and a plan writer it
# knows, so the copy is made to pass that validation.
function New-SingleNodeConfig($Config, [string]$NodeName, [string]$Model) {
    $copy = $Config | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $copy.nodes = @(Get-SingleNodeList $Config.nodes $NodeName $Model)
    if ($copy.plan -and "$($copy.plan.testWriterNode)".Trim()) {
        $copy.plan.testWriterNode = Get-SingleNodeWriter $copy.plan.testWriterNode $NodeName
    }
    return $copy
}

# The settings other than the named top-level sections, as text in their original order, so two configurations can be compared.
function Get-OtherSettingsText($Value, [string[]]$Skip) {
    return (@($Value.PSObject.Properties | Where-Object { $_.Name -cnotin $Skip } |
        ForEach-Object { "$($_.Name)=" + (ConvertTo-Json -InputObject $_.Value -Depth 12 -Compress) }) -join "`n")
}

# The counterpart of Test-CandidateOnlyChangesModel for -SingleNode: true when the one-node copy differs from the original
# only in the dropped nodes, the target's fallback mark and model, and a plan writer that named another node. Everything
# else (other top-level settings, the target's other fields, the other plan settings) must match the original.
function Test-SingleNodeCopy($Original, $Candidate, [string]$NodeName, [string]$Model) {
    if (@($Original.nodes | Where-Object { $_.name -ceq $NodeName }).Count -ne 1) { return $false }
    $expected = @(Get-SingleNodeList $Original.nodes $NodeName $Model)
    $candidateNodes = @($Candidate.nodes)
    if ($candidateNodes.Count -ne $expected.Count) { return $false }
    for ($i = 0; $i -lt $expected.Count; $i++) {
        if ((ConvertTo-Json -InputObject $candidateNodes[$i] -Depth 12 -Compress) -cne (ConvertTo-Json -InputObject $expected[$i] -Depth 12 -Compress)) { return $false }
    }
    if ((Get-OtherSettingsText $Original @('nodes', 'plan')) -cne (Get-OtherSettingsText $Candidate @('nodes', 'plan'))) { return $false }
    $originalPlan = $Original.plan
    $candidatePlan = $Candidate.plan
    if (-not $originalPlan) { return [bool](-not $candidatePlan) }
    if (-not $candidatePlan) { return $false }
    if ("$($candidatePlan.testWriterNode)" -cne "$(Get-SingleNodeWriter $originalPlan.testWriterNode $NodeName)") { return $false }
    return ((Get-OtherSettingsText $originalPlan @('testWriterNode')) -ceq (Get-OtherSettingsText $candidatePlan @('testWriterNode')))
}

# Counts the plans that are running or approved in the text /api/plans answers with. Anything that is not a JSON list of
# plans cannot show that the fleet is idle, so it is reported as unreadable.
function Get-PlanActivity([string]$Json) {
    $unreadable = [pscustomobject]@{ Readable = $false; Active = 0 }
    $text = "$Json".Trim()
    if (-not $text.StartsWith('[')) { return $unreadable }
    $items = @()
    if ($text -ne '[]') {
        # Windows PowerShell 5.1 emits the whole parsed array as one object, so it is assigned first and then enumerated.
        try { $parsed = ConvertFrom-Json -InputObject $text } catch { return $unreadable }
        $items = @($parsed | Where-Object { $null -ne $_ })
    }
    if (@($items | Where-Object { $_.PSObject.Properties.Name -notcontains 'status' }).Count) { return $unreadable }
    $active = @($items | Where-Object { "$($_.status)" -in 'running', 'approved' })
    return [pscustomobject]@{ Readable = $true; Active = $active.Count }
}

# What the live backend at $Url is doing. Answered is false when nothing answers there at all; an HTTP error answers
# but cannot show that the fleet is idle.
function Get-LiveActivity([string]$Url) {
    try { $response = Invoke-WebRequest -Uri "$Url/api/plans" -UseBasicParsing -TimeoutSec 10 }
    catch {
        return [pscustomobject]@{ Answered = [bool]$_.Exception.Response; Readable = $false; Active = 0; Detail = $_.Exception.Message }
    }
    $activity = Get-PlanActivity "$($response.Content)"
    $detail = if ($activity.Readable) { '' } else { 'the answer is not a list of plans' }
    return [pscustomobject]@{ Answered = $true; Readable = $activity.Readable; Active = $activity.Active; Detail = $detail }
}

# The ports the candidate must never take: the base list (the web UI and Ollama on every machine), the web UI's address as
# the installer recorded it, and the port of every node's address. A node's Ollama can be stopped right now and still be
# this machine's, so the node ports are reserved whether or not something listens on them at the moment.
function Get-CandidateReservedPorts($Nodes, [string]$WebUrl, [int[]]$Base) {
    $nodeUrls = @($Nodes | ForEach-Object { "$($_.url)" })
    return @(@($Base) + @(Get-LivePorts (@($nodeUrls) + @($WebUrl))))
}

# The web UI's address as the installer recorded it, when there is one: its port is reserved as well.
function Get-RecordedWebUrl([string]$InstallRoot) {
    if (-not $InstallRoot) { return '' }
    $record = Join-Path $InstallRoot 'fleet-install.json'
    if (-not (Test-Path -LiteralPath $record)) { return '' }
    try { return "$((Get-Content -LiteralPath $record -Raw | ConvertFrom-Json).webUrl)" } catch { return '' }
}

# The live backend's answer decides whether the candidate may run. Anything but a readable list with no plan running or
# approved counts as busy, including no answer at all: a backend that does not answer may still be running plans.
function Get-LiveProblem([string]$Url, $Activity) {
    if (-not $Activity.Readable) { return "The live backend at $Url did not answer the plan check with a list of plans ($($Activity.Detail)), so it cannot be shown to be idle." }
    if ($Activity.Active -gt 0) { return "The live backend at $Url has $($Activity.Active) plan(s) running or approved, and the candidate would share its machines." }
    return $null
}

# The other nodes that answer on this node's Ollama address. Loading the candidate there can unload their models.
function Get-SharedOllamaNodes($Nodes, [string]$NodeName) {
    $named = @($Nodes | Where-Object { $_.name -ceq $NodeName })
    if ($named.Count -eq 0 -or -not "$($named[0].url)") { return @() }
    $base = Get-OllamaBase "$($named[0].url)"
    return @($Nodes | Where-Object { $_.name -cne $NodeName -and "$($_.url)" -and (Get-OllamaBase "$($_.url)") -ieq $base } | ForEach-Object { $_.name })
}

function New-CandidateBenchArguments([string]$Url, [string]$ResultsDir, [int]$RunRepeat, [int]$RunTimeoutMinutes, [int]$RunNoProgressMinutes, [bool]$WorkerOnly, [string[]]$TaskList, [bool]$IncludeTasks) {
    $arguments = @{ BaseUrl = $Url; OutDir = $ResultsDir; Repeat = $RunRepeat; Review = 'off'; AutoRetries = 0
        TimeoutMinutes = $RunTimeoutMinutes; NoProgressMinutes = $RunNoProgressMinutes }
    if ($WorkerOnly) { $arguments.WorkerOnly = $true }
    if ($IncludeTasks) { $arguments.Tasks = $TaskList }
    return $arguments
}

if ($Config -and -not (Test-Path -LiteralPath $Config)) { Stop-Refused "The configuration file was not found: $Config" }
$source = Find-FleetConfig $Config $null
if (-not $source) { Stop-Refused 'No fleet.config.json found. Pass -Config <path>.' }
try { $original = Read-FleetConfig $source } catch { Stop-Refused "The configuration is not valid JSON: $source" }

if (-not $OutDir) { $OutDir = Join-Path $script:RepoRoot ('bench\results\' + (Get-CandidateOutDirName $Node $Model (Get-Date -Format 'yyyyMMdd-HHmmss'))) }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
if ($WorkRoot) { $WorkRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkRoot) }
if ($BinDir) { $BinDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BinDir) }

$installRoot = Resolve-InstallRoot $null
$liveUrls = Add-LiveUrl (Get-LiveBackendUrls $installRoot) $LiveUrl
if ($null -eq $liveUrls) { Stop-Refused "-LiveUrl is not an http address: $LiveUrl" }
# -SingleNode implies -AllowHub: the only node may be the hub's machine.
$allowHubHere = [bool]($AllowHub -or $SingleNode)
$refusal = Get-CandidateRefusal -Nodes $original.nodes -NodeName $Node -Port $Port -LivePorts (Get-LivePorts $liveUrls) `
    -ReservedPorts (Get-CandidateReservedPorts $original.nodes (Get-RecordedWebUrl $installRoot) $reservedPorts) `
    -PortInUse (Test-PortListening $Port) -AllowHub:$allowHubHere -SingleNode:$SingleNode
if ($refusal) { Stop-Refused $refusal }
if (Test-Path -LiteralPath (Join-Path $OutDir 'results.jsonl')) {
    Stop-Refused "$OutDir already holds results. Choose another -OutDir, so two candidates never share a results file."
}

$namedNode = @($original.nodes | Where-Object { $_.name -ceq $Node })[0]
$oldModel = "$($namedNode.model)"
$isHubRun = Test-CandidateIsHub $original.nodes $Node
# -SingleNode never limits the run to workers: the only node is the one the run uses, so no hub model is kept out.
$workerOnly = -not $SingleNode -and -not ($AllowHub -and $isHubRun)
if ($SingleNode) {
    $candidate = New-SingleNodeConfig $original $Node $Model
    $copyIsOk = Test-SingleNodeCopy $original $candidate $Node $Model
    $copyProblem = 'The one-node copy of the configuration would change more than the dropped nodes, the fallback mark and the model. Nothing was started.'
}
else {
    $candidate = New-CandidateConfig $original $Node $Model
    $copyIsOk = Test-CandidateOnlyChangesModel $original $candidate $Node $oldModel
    $copyProblem = 'The copy of the configuration would change more than the model. Nothing was started.'
}
if (-not $copyIsOk) { Stop-Refused $copyProblem }

$mode = if ($WhatIf) { 'dry run: nothing is started, contacted or written' } else { 'live run' }
Write-Step "Candidate model on $Node ($mode)"
Write-Ok "Configuration read from $source"
if ($SingleNode -and $isHubRun) { Write-Warn "$Node is the hub's machine (-SingleNode): every step runs on this node's model, and the hub's model is not used." }
elseif ($isHubRun) { Write-Warn "$Node is the hub's machine (-AllowHub): the run uses the hub's model and is not limited to workers." }
else { Write-Ok "$Node is a text worker on the Ollama API, not the hub's machine." }
$sharedNodes = @(Get-SharedOllamaNodes $original.nodes $Node)
if ($sharedNodes.Count) { Write-Warn "$Node answers on the same Ollama address as $($sharedNodes -join ', '). Loading the candidate there can unload their model while the run goes on." }
Write-Ok "Port $Port is free and is not a live backend's, the web UI's or Ollama's port."
if ($SingleNode) {
    Write-Info ("Configuration change (-SingleNode): only {0} stays in the copy, marked fallback, model '{1}' -> '{2}'; the other nodes' models are left out." -f $Node, $oldModel, $Model)
    $lender = Get-WorkspaceLender $original.nodes $Node
    if ($lender) { Write-Info "Files and checks run in the workspace of $($lender.name); its entry in the copy uses the candidate model at $Node's address." }
    elseif ($isHubRun) {
        $noWorkspace = 'No node has a worker workspace, so a step would have nowhere to run its checks. Set up a workspace on a worker first.'
        if ($WhatIf) { Write-Warn $noWorkspace } else { Stop-Refused $noWorkspace }
    }
    if ("$($candidate.plan.testWriterNode)" -cne "$($original.plan.testWriterNode)") { Write-Info "plan.testWriterNode is pointed at $Node in the copy, because it named another node." }
}
else { Write-Info ("Configuration change (node and model only): {0}: model '{1}' -> '{2}'" -f $Node, $oldModel, $Model) }
Write-Info "The model must already be pulled on $Node. This command does not pull it."
Write-Info "Results go to $OutDir"
Write-Info ("Each task has a {0} min timeout; the no-progress stop is {1}." -f $TimeoutMinutes, $(if ($NoProgressMinutes -gt 0) { "$NoProgressMinutes min" } else { 'off' }))

$hubNote = if ($SingleNode) { ', with only this node in the configuration' } elseif ($workerOnly) { ', with the hub''s model kept out' } else { '' }
$workerNote = if ($workerOnly) { ', WorkerOnly' } else { '' }
$taskNote = if ($PSBoundParameters.ContainsKey('Tasks')) { "the tasks $($Tasks -join ', ')" } else { 'the default tasks' }
if ($WhatIf) {
    Write-Info "Would ask the live backend at $($liveUrls -join ', ') for its plans, and refuse while any is running or approved."
    Write-Info 'Would copy the configuration to a temporary folder with that one change; the original is not written.'
    Write-Info "Would start the throwaway backend on port $Port with that copy$hubNote."
    if ($BinDir) { Write-Info "Would reuse the backend published in $BinDir instead of publishing it again." }
    Write-Info "Would wait up to 180 s for http://localhost:$Port/health."
    Write-Info "Would run $taskNote against http://localhost:$Port, with Repeat $Repeat, Review off, AutoRetries 0, TimeoutMinutes $TimeoutMinutes and NoProgressMinutes $NoProgressMinutes$workerNote."
    Write-Info 'Would stop the throwaway backend and delete the temporary copy.'
    Write-Ok 'Dry run complete. Nothing was started, contacted or written.'
    exit 0
}

foreach ($url in $liveUrls) {
    $activity = Get-LiveActivity $url
    $problem = Get-LiveProblem $url $activity
    if (-not $problem) { Write-Ok "The live backend at $url has no plan running or approved."; continue }
    $advice = if ($activity.Readable) { 'Wait for them to finish, or pass -Force to run anyway.' } else { 'Pass -Force to run anyway.' }
    if (-not $Force) { Stop-Refused "$problem $advice" }
    Write-Warn "$problem Continuing because of -Force."
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('agent-fleet-candidate-' + [Guid]::NewGuid().ToString('N'))
# With -WorkRoot the caller owns that folder, and the configuration copy goes in it, so a caller can find and delete it after a kill.
if ($WorkRoot) {
    $workRoot = $WorkRoot
    $candidatePath = Join-Path $workRoot 'candidate-fleet.config.json'
}
else {
    $workRoot = Join-Path $tempRoot 'work'
    $candidatePath = Join-Path $tempRoot 'candidate-fleet.config.json'
}
$pidFile = Join-Path $workRoot 'backend.pid'
$hashBefore = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
$exitCode = 0

try {
    New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $workRoot -Force | Out-Null
    Write-FleetConfig $candidatePath $candidate
    Write-Ok 'Candidate configuration written to a temporary folder.'

    $startArgs = @{ Port = $Port; Config = $candidatePath; WorkRoot = $workRoot; HealthTimeoutSeconds = 180 }
    if ($workerOnly) { $startArgs['NoHubModel'] = $true }
    if ($BinDir) { $startArgs['BinDir'] = $BinDir }
    Write-Step "Starting the throwaway backend on port $Port"
    & $startScript @startArgs

    $benchArgs = New-CandidateBenchArguments "http://localhost:$Port" $OutDir $Repeat $TimeoutMinutes $NoProgressMinutes $workerOnly $Tasks $PSBoundParameters.ContainsKey('Tasks')
    Write-Step 'Running the benchmark tasks'
    & $benchScript @benchArgs
}
catch {
    Write-Bad "The run did not finish: $($_.Exception.Message)"
    $exitCode = 1
}
finally {
    $backendPid = 0
    if (Test-Path -LiteralPath $pidFile) {
        $null = [int]::TryParse((Get-Content -LiteralPath $pidFile -TotalCount 1), [ref]$backendPid)
        $stopArgs = @{ Stop = $true; Port = $Port; WorkRoot = $workRoot }
        if ($BinDir) { $stopArgs['BinDir'] = $BinDir }
        try { & $startScript @stopArgs }
        catch {
            Write-Bad "Could not stop the throwaway backend: $($_.Exception.Message). Stop it with bench\Start-BenchBackend.ps1 -Stop -Port $Port."
            $exitCode = 1
        }
        for ($i = 0; $i -lt 30 -and $backendPid -gt 0 -and (Get-Process -Id $backendPid -ErrorAction SilentlyContinue); $i++) {
            Start-Sleep -Milliseconds 500
        }
    }

    $logs = @(Get-ChildItem -LiteralPath $workRoot -Filter 'backend.*.log' -ErrorAction SilentlyContinue)
    if ($exitCode -ne 0 -and $logs.Count) {
        # The logs can name node addresses and this machine's folders. A copy that fails must not stop the cleanup below.
        $logFolder = Join-Path $OutDir 'backend-logs'
        try {
            $secrets = @($tempRoot, $env:USERPROFILE) + @($original.nodes | ForEach-Object { "$($_.url)"; try { ([Uri]"$($_.url)").Host } catch { } })
            New-Item -ItemType Directory -Path $logFolder -Force | Out-Null
            foreach ($log in $logs) {
                [IO.File]::WriteAllText((Join-Path $logFolder $log.Name), (Hide-LocalDetail ([IO.File]::ReadAllText($log.FullName)) $secrets), (New-Object Text.UTF8Encoding($false)))
            }
            Write-Info "The backend's logs were copied to $logFolder, without its addresses or this machine's folder paths."
        }
        catch { Write-Warn "The backend's logs could not be copied: $($_.Exception.Message)" }
    }

    if ((Split-Path -Leaf $tempRoot) -like 'agent-fleet-candidate-*' -and (Test-Path -LiteralPath $tempRoot)) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $tempRoot) { Write-Warn "Could not delete $tempRoot. Delete it by hand: it holds a copy of the configuration." }
    # The configuration copies (the candidate's and the backend's) are deleted even when -WorkRoot keeps the rest of the folder.
    foreach ($copy in @($candidatePath, (Join-Path $workRoot 'fleet.config.json'))) {
        if (Test-Path -LiteralPath $copy) { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
    }

    try { $hashAfter = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash } catch { $hashAfter = '' }
    if ($hashAfter -ne $hashBefore) {
        Write-Bad "The configuration at $source changed or disappeared during the run. This command never writes it: check it before you use the fleet."
        $exitCode = 1
    }
    else { Write-Ok 'The configuration is unchanged.' }
}

if (Test-Path -LiteralPath (Join-Path $OutDir 'results.jsonl')) {
    Write-Info "Results are in $OutDir (results.jsonl; results.json and summary.md once the run has finished)."
    Write-Info 'To import them, import results.jsonl from this folder in the Models tab or through POST /api/lab/results/import.'
}
else { Write-Info "No results were written to $OutDir." }
exit $exitCode
