<#
.SYNOPSIS
    Offline checks for scripts\Test-CandidateModel.ps1 and the bench scripts it calls.

.DESCRIPTION
    Nothing is started and no model or live fleet is contacted. The candidate script only runs with -WhatIf or refuses,
    its functions are read from the file and called with synthetic configurations, and the temporary folder this check
    creates is deleted at the end. Exit code 1 on any failure.
#>
$ErrorActionPreference = 'Stop'
$wrapper = Join-Path $PSScriptRoot '..\scripts\Test-CandidateModel.ps1'
$startScript = Join-Path $PSScriptRoot 'Start-BenchBackend.ps1'
$benchScript = Join-Path $PSScriptRoot 'Invoke-Bench.ps1'

function Assert-Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAILED: $Name" }
    Write-Host "PASS: $Name" -ForegroundColor Green
}

function Get-ScriptAst([string]$Path) {
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path, [ref]$null, [ref]$errors)
    if ($errors.Count) { throw "$Path has $($errors.Count) syntax error(s): $($errors[0].Message)" }
    return $ast
}

function Get-ParameterNames($Ast) {
    return @($Ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
}

function Get-Parameter($Ast, [string]$Name) {
    return @($Ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq $Name })[0]
}

# Runs the candidate script in a child PowerShell with the engine that runs this check. Only -WhatIf runs and
# refusals are passed to it, so it never starts a backend.
$engine = (Get-Process -Id $PID).Path
function Invoke-CandidateScript([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $text = & $engine -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $wrapper @Arguments 2>&1 | Out-String
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Text = $text }
    }
    finally { $ErrorActionPreference = $previous }
}

function Get-FreeTestPort {
    foreach ($port in 18810..18899) {
        if (-not (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue)) { return $port }
    }
    throw 'No free port was found between 18810 and 18899 for the dry-run checks.'
}

# Read the candidate script's functions into this scope without running its body.
$wrapperAst = Get-ScriptAst $wrapper
$startAst = Get-ScriptAst $startScript
$benchAst = Get-ScriptAst $benchScript
foreach ($definition in $wrapperAst.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
    Invoke-Expression $definition.Extent.Text
}
. (Join-Path $PSScriptRoot '..\scripts\FleetCommon.ps1')

$configText = @'
{
  "triageModel": "triage-model:1b",
  "mode": "conservative",
  "planModeEnabled": false,
  "nodes": [
    { "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "hub-model:30b", "purpose": "Synthetic hub.", "tier": "heavy", "fallback": true },
    { "name": "worker1", "url": "http://192.0.2.21:11434/v1", "model": "worker-model-a:7b", "purpose": "Synthetic worker.", "tier": "standard" },
    { "name": "worker2", "url": "http://192.0.2.22:11434/v1", "model": "worker-model-b:3b", "purpose": "Synthetic light worker.", "tier": "light" },
    { "name": "eyes", "url": "http://192.0.2.21:11434/v1", "model": "vision-model:7b", "purpose": "Synthetic vision node.", "vision": true },
    { "name": "remote", "url": "http://192.0.2.23:1234/v1", "model": "openai-model:1b", "purpose": "Synthetic OpenAI-style node.", "api": "openai", "tier": "light" }
  ],
  "tools": { "read_file": { "enabled": true } }
}
'@
$noFallbackText = $configText -replace '"fallback": true', '"fallbackOff": true'
$config = ConvertFrom-Json -InputObject $configText
$noFallback = ConvertFrom-Json -InputObject $noFallbackText
$live = @(8000)
$reserved = @(3000, 11434)

$prefix = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) 'candidate-wrapper-check-'))
$scratch = $prefix + [Guid]::NewGuid().ToString('N')
# The candidate script finds a live install through this variable: pointing it at an empty folder keeps the check from
# reading the install record of a real installation.
$previousInstallRoot = $env:AGENT_FLEET_INSTALL_ROOT
$foreignProcess = $null
try {
    New-Item -ItemType Directory -Path $scratch -Force | Out-Null
    $env:AGENT_FLEET_INSTALL_ROOT = Join-Path $scratch 'no-live-install'
    $configPath = Join-Path $scratch 'fleet.config.json'
    $noFallbackPath = Join-Path $scratch 'no-fallback.config.json'
    $utf8 = New-Object Text.UTF8Encoding($false)
    [IO.File]::WriteAllText($configPath, $configText, $utf8)
    [IO.File]::WriteAllText($noFallbackPath, $noFallbackText, $utf8)
    $configHashBefore = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash

    # Script surface: parameters, mandatory inputs and defaults, and the bench parameters the candidate relies on.
    $wrapperParams = Get-ParameterNames $wrapperAst
    $documented = 'Node', 'Model', 'Config', 'Tasks', 'Repeat', 'TimeoutMinutes', 'NoProgressMinutes', 'Port', 'OutDir', 'LiveUrl', 'WorkRoot', 'BinDir', 'AllowHub', 'SingleNode', 'Force', 'WhatIf'
    Assert-Check (@($documented | Where-Object { $wrapperParams -notcontains $_ }).Count -eq 0) 'the candidate script has every documented parameter'
    $mandatory = @($wrapperAst.ParamBlock.Parameters | Where-Object { $_.Attributes.Extent.Text -match 'Mandatory' } | ForEach-Object { $_.Name.VariablePath.UserPath })
    Assert-Check (($mandatory -join ',') -eq 'Node,Model') '-Node and -Model are mandatory'
    Assert-Check ((Get-Parameter $wrapperAst 'Port').DefaultValue.Extent.Text -eq '8010') 'the default -Port is 8010'
    Assert-Check ((Get-Parameter $wrapperAst 'Repeat').DefaultValue.Extent.Text -eq '1') 'the default -Repeat is 1'
    Assert-Check ((Get-Parameter $wrapperAst 'TimeoutMinutes').DefaultValue.Extent.Text -eq '30') 'the default task timeout is 30 minutes'
    Assert-Check ((Get-Parameter $wrapperAst 'NoProgressMinutes').DefaultValue.Extent.Text -eq '15') 'the default no-progress stop is 15 minutes'

    $startParams = Get-ParameterNames $startAst
    Assert-Check ((@('Port', 'Config', 'WorkRoot', 'BinDir', 'NoHubModel', 'HealthTimeoutSeconds', 'Stop') | Where-Object { $startParams -notcontains $_ }).Count -eq 0) `
        'Start-BenchBackend.ps1 keeps the parameters the candidate script passes'
    $startText = Get-Content -LiteralPath $startScript -Raw
    Assert-Check ($startText -match '(?s)if \(\$BinDir\)\s*\{.*?\}\s*else\s*\{\s*Write-Step ''Publishing') 'Start-BenchBackend.ps1 publishes only when no -BinDir is given'
    Assert-Check ((Get-Parameter $startAst 'HealthTimeoutSeconds').DefaultValue.Extent.Text -eq '90') 'Start-BenchBackend.ps1 still waits 90 s by default'
    $benchParams = Get-ParameterNames $benchAst
    Assert-Check ((@('BaseUrl', 'OutDir', 'Repeat', 'Review', 'AutoRetries', 'WorkerOnly', 'Tasks', 'TimeoutMinutes', 'NoProgressMinutes') | Where-Object { $benchParams -notcontains $_ }).Count -eq 0) `
        'Invoke-Bench.ps1 has every parameter the candidate script passes'
    Assert-Check (((Get-Parameter $benchAst 'Review').Attributes.Extent.Text -join ' ') -match "'off'") 'Invoke-Bench.ps1 accepts -Review off'
    Assert-Check (($wrapperAst.Extent.Text -match 'New-CandidateBenchArguments' -and $wrapperAst.Extent.Text -match '& \$benchScript @benchArgs') -and
        (($wrapperAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'New-CandidateBenchArguments' }, $true)).Count -ge 1)) `
        'the candidate run splats the timeout options returned by its bench argument builder'
    $skipSwitchUses = @($startAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandParameterAst] -and $node.ParameterName -eq 'SkipHttpErrorCheck' }, $true))
    Assert-Check ($skipSwitchUses.Count -eq 0) 'Start-BenchBackend.ps1 no longer uses a switch that Windows PowerShell 5.1 lacks'
    $wrapperText = [IO.File]::ReadAllText($wrapper)
    Assert-Check ($wrapperText -match "Review = 'off'" -and $wrapperText -match 'AutoRetries = 0' -and $wrapperText -match 'HealthTimeoutSeconds = 180') `
        'the candidate run uses no second opinion, no automatic retries and a three-minute health wait'

    # Feed the exact candidate argument builder into the benchmark's run record, using a fake configuration response.
    $argumentBuilder = $wrapperAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'New-CandidateBenchArguments' }, $true)
    $runNodes = $benchAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-RunNodes' }, $true)
    $runRecord = $benchAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Write-RunRecord' }, $true)
    Assert-Check ($argumentBuilder -and $runNodes -and $runRecord) 'candidate argument and benchmark record helpers exist'
    Invoke-Expression $argumentBuilder.Extent.Text
    Invoke-Expression $runNodes.Extent.Text
    Invoke-Expression $runRecord.Extent.Text
    $candidateArgs = New-CandidateBenchArguments 'http://192.0.2.10:18010' (Join-Path $scratch 'run-record') 2 23 7 $true @('slugify') $true
    $BaseUrl = $candidateArgs.BaseUrl; $OutDir = $candidateArgs.OutDir; $Repeat = $candidateArgs.Repeat
    $TimeoutMinutes = $candidateArgs.TimeoutMinutes; $NoProgressMinutes = $candidateArgs.NoProgressMinutes
    $WorkerOnly = $candidateArgs.WorkerOnly; $Review = $candidateArgs.Review; $AutoRetries = $candidateArgs.AutoRetries; $Tier = 'as-written'
    $script:wrapperFakeConfig = [pscustomobject]@{ nodes = @([pscustomobject]@{ name = 'worker1'; model = 'candidate-model:2b' }) }
    function Invoke-RestMethod { param([string]$Uri, [int]$TimeoutSec) if ($TimeoutSec -ne 30 -or $Uri -notlike '*/api/fleet-config') { throw "Unexpected request: $Uri" }; $script:wrapperFakeConfig }
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
    Write-RunRecord ([datetime]::SpecifyKind([datetime]'2026-10-14T09:00:00', [DateTimeKind]::Utc)) @('slugify')
    $candidateRun = Get-Content -LiteralPath (Join-Path $OutDir 'run.json') -Raw | ConvertFrom-Json
    Assert-Check ($candidateArgs.TimeoutMinutes -eq 23 -and $candidateArgs.NoProgressMinutes -eq 7) 'candidate timeout values are passed to Invoke-Bench arguments'
    Assert-Check ($candidateRun.options.timeoutMinutes -eq 23 -and $candidateRun.options.noProgressMinutes -eq 7) 'candidate timeout values appear in run.json'

    # Folder names: a model tag or a path must never add folders or characters Windows refuses.
    Assert-Check ((Get-CandidateFolderPart 'model-a:7b') -eq 'model-a-7b') 'folder name: a tag separator becomes a dash'
    Assert-Check ((Get-CandidateFolderPart 'org/name:Q4_K_M') -eq 'org-name-Q4_K_M') 'folder name: slashes and colons are replaced'
    Assert-Check ((Get-CandidateFolderPart '..\..\evil') -eq 'evil') 'folder name: parent-folder steps cannot climb out'
    Assert-Check ((Get-CandidateFolderPart '///') -eq 'model') 'folder name: a name with nothing usable gets a neutral word'
    Assert-Check ((Get-CandidateFolderPart ('x' * 200)).Length -le 60) 'folder name: long names are shortened'
    Assert-Check ((Get-CandidateOutDirName 'worker1' 'model-a:7b' '20261014-120000') -eq 'candidate-worker1-model-a-7b-20261014-120000') `
        'output folder name: node, model and time'

    # The hub: the marked fallback node, else the first heavy text node, else the first text node; vision nodes never.
    Assert-Check (((Get-FleetHubNames $config.nodes) -join ',') -eq 'hub') 'hub: the node marked fallback'
    $heavyLater = ConvertFrom-Json -InputObject '[{"name":"mid","tier":"standard"},{"name":"big","tier":"heavy"}]'
    Assert-Check (((Get-FleetHubNames $heavyLater) -join ',') -eq 'big') 'hub: without a mark, the first heavy text node'
    $noHeavy = ConvertFrom-Json -InputObject '[{"name":"mid","tier":"standard"},{"name":"small","tier":"light"}]'
    Assert-Check (((Get-FleetHubNames $noHeavy) -join ',') -eq 'mid') 'hub: without a mark or a heavy node, the first text node'
    $visionFallback = ConvertFrom-Json -InputObject '[{"name":"eyes","vision":true,"fallback":true},{"name":"mid","tier":"standard"}]'
    Assert-Check (((Get-FleetHubNames $visionFallback) -join ',') -eq 'mid') 'hub: a vision node is never the hub'
    Assert-Check (Test-CandidateIsHub $config.nodes 'hub') 'hub: the hub node is the hub'
    Assert-Check (-not (Test-CandidateIsHub $config.nodes 'worker1')) 'hub: a worker on the network is not the hub'
    $localWorker = ConvertFrom-Json -InputObject '[{"name":"hub","fallback":true,"url":"http://192.0.2.10:11434/v1"},{"name":"local","url":"http://localhost:11435/v1","tier":"light"}]'
    Assert-Check (Test-CandidateIsHub $localWorker 'local') 'hub: a node on this machine is treated as the hub'

    # This computer: the names, addresses and resolver are injected, so no real name is looked up and no real address is used.
    $thisNames = @('checkbox')
    $thisAddresses = @('192.0.2.10')
    $thisResolve = {
        param([string]$Name)
        if ($Name -ieq 'mapped-box.example.test') { return [Net.IPAddress]::Parse('192.0.2.10') }
        if ($Name -ieq 'loop-box.example.test') { return [Net.IPAddress]::Parse('127.0.0.1') }
        if ($Name -ieq 'far-box.example.test') { return [Net.IPAddress]::Parse('192.0.2.99') }
        throw "no such host: $Name"
    }
    $thisMachine = @{ LocalNames = $thisNames; LocalAddresses = $thisAddresses; Resolve = $thisResolve }
    function Test-InjectedHost([string]$HostName) { return (Test-ThisComputer $HostName @thisMachine) }
    Assert-Check (Test-InjectedHost 'localhost') 'this computer: localhost is this computer'
    Assert-Check (Test-InjectedHost '127.0.0.1') 'this computer: an IPv4 loopback address is this computer'
    Assert-Check (Test-InjectedHost '[::1]') 'this computer: an IPv6 loopback address in URL brackets is this computer'
    Assert-Check (Test-InjectedHost '::1') 'this computer: an IPv6 loopback address without brackets is this computer'
    Assert-Check (Test-InjectedHost '192.0.2.10') 'this computer: an address in the injected local list is this computer'
    Assert-Check (Test-InjectedHost 'checkbox') 'this computer: the injected computer name is this computer'
    Assert-Check (Test-InjectedHost 'checkbox.local') 'this computer: the computer name with the .local suffix is this computer'
    Assert-Check (Test-InjectedHost 'CheckBox.LOCAL') 'this computer: the computer name in another letter case is this computer'
    Assert-Check (Test-InjectedHost 'mapped-box.example.test') 'this computer: a name the resolver maps to a local address is this computer'
    Assert-Check (Test-InjectedHost 'loop-box.example.test') 'this computer: a name the resolver maps to a loopback address is this computer'
    Assert-Check (-not (Test-InjectedHost '192.0.2.99')) 'this computer: a different address is not this computer'
    Assert-Check (-not (Test-InjectedHost 'otherbox')) 'this computer: a different name is not this computer'
    Assert-Check (-not (Test-InjectedHost 'otherbox.local')) 'this computer: a different name with the .local suffix is not this computer'
    Assert-Check (-not (Test-InjectedHost 'far-box.example.test')) 'this computer: a name the resolver maps to another address is not this computer'
    $unresolvedThrew = $false
    $unresolved = $true
    try { $unresolved = Test-InjectedHost 'nowhere-box.example.test' } catch { $unresolvedThrew = $true }
    Assert-Check ((-not $unresolvedThrew) -and (-not $unresolved)) 'this computer: a name that cannot be resolved is not this computer and does not throw'
    $ownWorker = ConvertFrom-Json -InputObject '[{"name":"hub","fallback":true,"url":"http://192.0.2.21:11434/v1"},{"name":"lanworker","url":"http://192.0.2.10:11434/v1","tier":"light"}]'
    Assert-Check (Test-CandidateIsHub $ownWorker 'lanworker' $thisMachine) 'hub: a worker at an address of this machine is treated as the hub'

    # The live backends: the default address, and the one the installer recorded when there is one.
    Assert-Check (((Get-LiveBackendUrls $null) -join ' ') -eq 'http://localhost:8000') 'live backend: the default address without an install record'
    $installRoot = Join-Path $scratch 'install'
    New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $installRoot 'fleet-install.json'), '{ "backendUrl": "http://192.0.2.10:8100/" }', $utf8)
    $recorded = Get-LiveBackendUrls $installRoot
    Assert-Check (($recorded -join ' ') -eq 'http://localhost:8000 http://192.0.2.10:8100') 'live backend: the recorded address is checked as well'
    Assert-Check (((Get-LivePorts $recorded) -join ',') -eq '8000,8100') 'live backend: the ports of those addresses are reserved'
    $withLive = Add-LiveUrl $recorded 'http://localhost:8123/'
    Assert-Check (($withLive -join ' ') -eq 'http://localhost:8000 http://192.0.2.10:8100 http://localhost:8123') 'live backend: a named -LiveUrl is added and the default addresses are kept'
    Assert-Check (((Get-LivePorts $withLive) -join ',') -eq '8000,8100,8123') 'live backend: the port of the named -LiveUrl is reserved'
    Assert-Check (((Add-LiveUrl $recorded '') -join ' ') -eq 'http://localhost:8000 http://192.0.2.10:8100') 'live backend: without -LiveUrl the default addresses are used'
    Assert-Check ($null -eq (Add-LiveUrl $recorded 'file:///C:/not-a-backend')) 'live backend: a -LiveUrl that is not an http address is refused'
    Assert-Check ($null -eq (Add-LiveUrl $recorded 'localhost:8123')) 'live backend: a -LiveUrl without a scheme is refused'
    [IO.File]::WriteAllText((Join-Path $installRoot 'fleet-install.json'), '{ not json', $utf8)
    Assert-Check (((Get-LiveBackendUrls $installRoot) -join ' ') -eq 'http://localhost:8000') 'live backend: an unreadable install record is ignored'

    # The live plan check: only a JSON list of plans with statuses can show that the fleet is idle.
    $idle = Get-PlanActivity '[{"status":"done"},{"status":"awaiting-approval"},{"status":"blocked"}]'
    Assert-Check ($idle.Readable -and $idle.Active -eq 0) 'live plans: finished, waiting and blocked plans are not active'
    $busy = Get-PlanActivity '[{"status":"done"},{"status":"running"},{"status":"approved"}]'
    Assert-Check ($busy.Readable -and $busy.Active -eq 2) 'live plans: running and approved plans are active'
    $empty = Get-PlanActivity '[]'
    Assert-Check ($empty.Readable -and $empty.Active -eq 0) 'live plans: an empty list is idle'
    $spacedEmpty = Get-PlanActivity "[ ]`n"
    Assert-Check ($spacedEmpty.Readable -and $spacedEmpty.Active -eq 0) 'live plans: an empty list with spaces is idle'
    $single = Get-PlanActivity '[{"status":"running"}]'
    Assert-Check ($single.Readable -and $single.Active -eq 1) 'live plans: a single running plan is active'
    Assert-Check (-not (Get-PlanActivity '<html><body>Not the fleet</body></html>').Readable) 'live plans: an HTML page is not a plan list'
    Assert-Check (-not (Get-PlanActivity '{"error":"not a list"}').Readable) 'live plans: an object is not a plan list'
    Assert-Check (-not (Get-PlanActivity '[{"name":"no status"}]').Readable) 'live plans: a plan without a status is not readable'
    Assert-Check (-not (Get-PlanActivity '[ not json').Readable) 'live plans: broken JSON is not readable'
    Assert-Check (-not (Get-PlanActivity '').Readable) 'live plans: an empty answer is not readable'

    # Live backends: no answer, an unreadable answer and running or approved plans all block the candidate.
    $closedPort = Get-FreeTestPort
    $unanswered = Get-LiveActivity "http://127.0.0.1:$closedPort"
    Assert-Check (-not $unanswered.Answered -and -not $unanswered.Readable) 'live backend: a port that nothing answers on gives no answer'
    Assert-Check ($null -ne (Get-LiveProblem "http://127.0.0.1:$closedPort" $unanswered)) 'live backend: no answer counts as busy, not idle'
    Assert-Check ($null -ne (Get-LiveProblem 'http://localhost:8000' ([pscustomobject]@{ Answered = $true; Readable = $false; Active = 0; Detail = 'not a list' }))) 'live backend: an answer that is not a plan list counts as busy'
    Assert-Check ($null -ne (Get-LiveProblem 'http://localhost:8000' ([pscustomobject]@{ Answered = $true; Readable = $true; Active = 2; Detail = '' }))) 'live backend: running or approved plans count as busy'
    Assert-Check ($null -eq (Get-LiveProblem 'http://localhost:8000' ([pscustomobject]@{ Answered = $true; Readable = $true; Active = 0; Detail = '' }))) 'live backend: a readable answer with no active plan lets the candidate run'

    # Ports: the node addresses and the recorded web UI address are reserved, not only the defaults.
    $portNodes = ConvertFrom-Json -InputObject '[{"name":"local","url":"http://localhost:11500/v1"},{"name":"far","url":"http://192.0.2.31:11434/v1"}]'
    $reservedWithWeb = Get-CandidateReservedPorts $portNodes 'http://localhost:3033' @(3000, 11434)
    Assert-Check ($reservedWithWeb -contains 11500) 'ports: the port of a node address is reserved while nothing listens on it'
    Assert-Check ($reservedWithWeb -contains 3033 -and $reservedWithWeb -contains 3000 -and $reservedWithWeb -contains 11434) 'ports: the recorded web UI port and the default ports are reserved'
    Assert-Check (-not ((Get-CandidateReservedPorts $portNodes '' @(3000, 11434)) -contains 3033)) 'ports: without a recorded web UI address no other port is reserved'
    $webRoot = Join-Path $scratch 'web-install'
    New-Item -ItemType Directory -Path $webRoot -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $webRoot 'fleet-install.json'), '{ "backendUrl": "http://localhost:8000", "webUrl": "http://localhost:3033" }', $utf8)
    Assert-Check ((Get-RecordedWebUrl $webRoot) -eq 'http://localhost:3033') 'install record: the recorded web UI address is read'
    [IO.File]::WriteAllText((Join-Path $webRoot 'fleet-install.json'), '{ not json', $utf8)
    Assert-Check ((Get-RecordedWebUrl $webRoot) -eq '') 'install record: an unreadable record gives no web UI address'
    Assert-Check ((Get-RecordedWebUrl (Join-Path $scratch 'no-such-install')) -eq '') 'install record: a missing record gives no web UI address'

    # A node that answers on another node's Ollama address is named, because loading the candidate there can unload its model.
    Assert-Check (((Get-SharedOllamaNodes $config.nodes 'worker1') -join ',') -eq 'eyes') 'shared address: the node that answers on the same Ollama address is named'
    Assert-Check (@(Get-SharedOllamaNodes $config.nodes 'worker2').Count -eq 0) 'shared address: a node with its own address shares with nobody'

    # Starting the backend: the DLL path must reach the process as one argument, also in a folder with a space in its path.
    $argcScript = Join-Path $scratch 'argc.ps1'
    [IO.File]::WriteAllText($argcScript, 'Write-Output ("count=" + $args.Count)', $utf8)
    $startProcess = @($startAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Start-Process' }, $true))[0]
    $startElements = @($startProcess.CommandElements)
    $argumentIndex = 0
    for ($i = 0; $i -lt $startElements.Count; $i++) {
        if ($startElements[$i] -is [Management.Automation.Language.CommandParameterAst] -and $startElements[$i].ParameterName -eq 'ArgumentList') { $argumentIndex = $i + 1 }
    }
    Assert-Check ($argumentIndex -gt 0) 'backend start: the backend is started with an argument list'
    $bin = Join-Path (Join-Path $scratch 'with space') 'bin'
    $dllArgument = Invoke-Expression $startElements[$argumentIndex].Extent.Text
    $argcOut = Join-Path $scratch 'argc-out.txt'
    Start-Process -FilePath $engine -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "' + $argcScript + '" ' + $dllArgument) -RedirectStandardOutput $argcOut -Wait -WindowStyle Hidden
    Assert-Check ((Get-Content -LiteralPath $argcOut -Raw).Trim() -eq 'count=1') 'backend start: the DLL path reaches the process as one argument, also when its folder has a space'

    # Stopping the backend: only dotnet running the copy published into the work folder is ever ended.
    foreach ($name in 'Test-IsBenchBackend', 'Assert-BenchPortFree') {
        $definition = $startAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
        Assert-Check ($null -ne $definition) "backend stop: Start-BenchBackend.ps1 defines $name"
        Invoke-Expression $definition.Extent.Text
    }
    $ownDll = Join-Path (Join-Path (Join-Path $scratch 'with space') 'bin') 'AgentFleet.dll'
    $dotnetExe = Join-Path (Join-Path $scratch 'dotnet') 'dotnet.exe'
    Assert-Check (Test-IsBenchBackend $dotnetExe ('"' + $dotnetExe + '" "' + $ownDll + '"') $ownDll) 'backend stop: dotnet running the work folder''s copy is the backend'
    Assert-Check (Test-IsBenchBackend $dotnetExe ('dotnet ' + $ownDll.ToUpperInvariant()) $ownDll) 'backend stop: the path is compared without regard to case or quotes'
    $otherDll = Join-Path (Join-Path (Join-Path $scratch 'with space2') 'bin') 'AgentFleet.dll'
    Assert-Check (-not (Test-IsBenchBackend $dotnetExe ('"' + $dotnetExe + '" "' + $otherDll + '"') $ownDll)) 'backend stop: the backend of another work folder is not this one'
    Assert-Check (-not (Test-IsBenchBackend $engine ('"' + $engine + '" -Command "' + $ownDll + '"') $ownDll)) 'backend stop: a program that is not dotnet is not the backend, whatever its arguments'
    Assert-Check (-not (Test-IsBenchBackend $dotnetExe '' $ownDll)) 'backend stop: a process whose command line cannot be read is not the backend'

    # A real stop: the process id in backend.pid belongs to another program that also listens on the port. It must survive.
    $foreignPort = Get-FreeTestPort
    $benchWork = Join-Path $scratch 'bench-work'
    New-Item -ItemType Directory -Path $benchWork -Force | Out-Null
    $listenCommand = "`$l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $foreignPort); `$l.Start(); Start-Sleep -Seconds 120"
    # Encoded, because Start-Process passes its argument text on without quoting it.
    $encodedListen = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($listenCommand))
    $foreignProcess = Start-Process -FilePath $engine -ArgumentList ('-NoProfile -NonInteractive -EncodedCommand ' + $encodedListen) -PassThru -WindowStyle Hidden
    $listenDeadline = (Get-Date).AddSeconds(20)
    while (-not (Get-NetTCPConnection -LocalPort $foreignPort -State Listen -ErrorAction SilentlyContinue) -and (Get-Date) -lt $listenDeadline) { Start-Sleep -Milliseconds 200 }
    Assert-Check ([bool](Get-NetTCPConnection -LocalPort $foreignPort -State Listen -ErrorAction SilentlyContinue)) 'backend stop: the stand-in program listens on its port'
    [IO.File]::WriteAllText((Join-Path $benchWork 'backend.pid'), "$($foreignProcess.Id)", $utf8)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $stopText = & $engine -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $startScript -Stop -Port $foreignPort -WorkRoot $benchWork 2>&1 | Out-String; $stopCode = $LASTEXITCODE }
    finally { $ErrorActionPreference = $previous }
    Start-Sleep -Milliseconds 500
    Assert-Check ($stopCode -eq 0) 'backend stop: the stop ends cleanly when nothing of its own is running'
    Assert-Check (-not $foreignProcess.HasExited) 'backend stop: a process named in backend.pid that is not the backend keeps running'
    Assert-Check ([bool](Get-NetTCPConnection -LocalPort $foreignPort -State Listen -ErrorAction SilentlyContinue)) 'backend stop: a program on the port that is not the backend keeps listening'
    Assert-Check ($stopText -match 'left running') 'backend stop: the stop says what it left running'
    Assert-Check (-not (Test-Path -LiteralPath (Join-Path $benchWork 'backend.pid'))) 'backend stop: the stale backend.pid is removed'
    $portRefused = $null
    try { Assert-BenchPortFree $foreignPort 1 } catch { $portRefused = $_.Exception.Message }
    Assert-Check ($portRefused -match "listens on port $foreignPort") 'backend start: a port another program holds is refused, not taken over'
    Stop-Process -Id $foreignProcess.Id -Force
    $foreignProcess.WaitForExit(10000) | Out-Null

    # Config files are UTF-8 without a byte-order mark: their characters must survive a read and a write under both engines.
    $purposeText = 'caf' + [char]0x00E9 + ' ' + [char]0x2014 + ' hub'
    $utf8Config = Join-Path $scratch 'utf8-purpose.json'
    [IO.File]::WriteAllText($utf8Config, ('{ "purpose": "' + $purposeText + '" }'), $utf8)
    Assert-Check ((Read-FleetConfig $utf8Config).purpose -ceq $purposeText) 'config read: UTF-8 text without a byte-order mark keeps its characters'
    $utf8Copy = Join-Path $scratch 'utf8-copy.json'
    Write-FleetConfig $utf8Copy (Read-FleetConfig $utf8Config)
    Assert-Check (([IO.File]::ReadAllText($utf8Copy, [Text.Encoding]::UTF8) | ConvertFrom-Json).purpose -ceq $purposeText) 'config copy: the characters survive a write'

    # Results and copied logs: addresses and folder paths of this machine are taken out.
    $leak = Hide-LocalDetail 'No connection (192.0.2.21:11434) at http://192.0.2.22:11434/v1 under Z:\example-profile\AppData and \\share-host\folder'
    Assert-Check ($leak -notmatch '192\.0\.2\.2[12]' -and $leak -notmatch 'example-profile' -and $leak -notmatch 'share-host' -and $leak -notmatch 'http://') 'hidden detail: addresses, web addresses and folder paths are taken out'
    Assert-Check ((Hide-LocalDetail 'Log in Z:\example-temp\candidate-1\work' @('Z:\example-temp\candidate-1')) -eq 'Log in <hidden>\work') 'hidden detail: an extra folder given by the caller is taken out'
    Assert-Check ((Hide-LocalDetail 'Step 3 needs a retry.') -eq 'Step 3 needs a retry.') 'hidden detail: ordinary text is kept as it is'
    $benchText = [IO.File]::ReadAllText($benchScript)
    Assert-Check ($benchText -match [regex]::Escape('FleetCommon.ps1')) 'results file: the bench script loads the shared helpers'
    $addContent = @($benchAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Add-Content' }, $true))
    $unencoded = @($addContent | Where-Object { @($_.CommandElements | Where-Object { $_ -is [Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -eq 'Encoding' }).Count -eq 0 })
    Assert-Check ($addContent.Count -gt 0 -and $unencoded.Count -eq 0) 'results file: every line is written with an explicit encoding, not the system code page'
    $hiddenInBench = @($benchAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Hide-LocalDetail' }, $true))
    Assert-Check ($hiddenInBench.Count -ge 3) 'results file: the blocked reason, the error and the park causes pass through the hiding function'
    $hiddenInCandidate = @($wrapperAst.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Hide-LocalDetail' }, $true))
    Assert-Check ($hiddenInCandidate.Count -ge 1) 'backend logs: the copy in the results folder passes through the hiding function'

    # Refusals: pure checks on synthetic nodes; nothing is contacted.
    function Get-Refusal($Nodes, [string]$NodeName, [int]$Port = 8010, [bool]$InUse = $false, [bool]$AllowHub = $false, [hashtable]$LocalMachine = @{}) {
        return Get-CandidateRefusal -Nodes $Nodes -NodeName $NodeName -Port $Port -LivePorts $live -ReservedPorts $reserved -PortInUse $InUse -AllowHub $AllowHub -LocalMachine $LocalMachine
    }
    Assert-Check ($null -eq (Get-Refusal $config.nodes 'worker1')) 'a text worker on the network is accepted'
    Assert-Check ((Get-Refusal $config.nodes 'nobody') -match "no node named 'nobody'") 'refused: a node that is not in the configuration'
    Assert-Check ((Get-Refusal $config.nodes 'Worker1') -match "no node named 'Worker1'") 'refused: node names must match exactly'
    Assert-Check ((Get-Refusal $config.nodes 'hub') -match "the hub's machine") 'refused: the hub without -AllowHub'
    Assert-Check ($null -eq (Get-Refusal $config.nodes 'hub' -AllowHub $true)) 'accepted: the hub with -AllowHub'
    Assert-Check ((Get-Refusal $config.nodes 'remote') -match 'openai API') 'refused: a node that uses the openai API'
    Assert-Check ((Get-Refusal $config.nodes 'eyes') -match 'vision node') 'refused: a vision node'
    Assert-Check ((Get-Refusal $noFallback.nodes 'worker1') -match 'marks no node as fallback') 'refused: no node marked fallback'
    $twice = ConvertFrom-Json -InputObject '[{"name":"worker1","tier":"standard"},{"name":"worker1","tier":"light"}]'
    Assert-Check ((Get-Refusal $twice 'worker1') -match 'More than one node') 'refused: two nodes with the same name'
    Assert-Check ((Get-Refusal $config.nodes 'worker1' -Port 8000) -match 'live backend') 'refused: the port of a live backend'
    Assert-Check ((Get-Refusal $config.nodes 'worker1' -Port 3000) -match 'web UI or by Ollama') 'refused: the web UI port'
    Assert-Check ((Get-Refusal $config.nodes 'worker1' -Port 11434) -match 'web UI or by Ollama') 'refused: the Ollama port'
    Assert-Check ((Get-Refusal $config.nodes 'worker1' -InUse $true) -match 'already listens') 'refused: a port something already listens on'
    Assert-Check ((Get-Refusal $ownWorker 'lanworker' -LocalMachine $thisMachine) -match "the hub's machine") 'refused: a worker at an address of this machine, without -AllowHub'
    Assert-Check ($null -eq (Get-Refusal $ownWorker 'lanworker' -AllowHub $true -LocalMachine $thisMachine)) 'accepted: a worker at an address of this machine, with -AllowHub'

    # The copy: the named node's model changes and nothing else.
    $candidate = New-CandidateConfig $config 'worker1' 'model-c:1b'
    Assert-Check ((@($candidate.nodes | Where-Object { $_.name -eq 'worker1' })[0].model) -eq 'model-c:1b') 'copy: the named node takes the new model'
    Assert-Check ((@($config.nodes | Where-Object { $_.name -eq 'worker1' })[0].model) -eq 'worker-model-a:7b') 'copy: the original object keeps its model'
    $othersBefore = @($config.nodes | Where-Object { $_.name -ne 'worker1' }) | ConvertTo-Json -Depth 12
    $othersAfter = @($candidate.nodes | Where-Object { $_.name -ne 'worker1' }) | ConvertTo-Json -Depth 12
    Assert-Check ($othersBefore -ceq $othersAfter) 'copy: the other nodes are unchanged'
    Assert-Check (Test-CandidateOnlyChangesModel $config $candidate 'worker1' 'worker-model-a:7b') 'copy: only that node model differs'
    $touchedUrl = New-CandidateConfig $config 'worker1' 'model-c:1b'
    @($touchedUrl.nodes | Where-Object { $_.name -eq 'worker2' })[0].url = 'http://192.0.2.99:11434/v1'
    Assert-Check (-not (Test-CandidateOnlyChangesModel $config $touchedUrl 'worker1' 'worker-model-a:7b')) 'copy: a change to another node is caught'
    $touchedTop = New-CandidateConfig $config 'worker1' 'model-c:1b'
    $touchedTop.triageModel = 'other-triage:1b'
    Assert-Check (-not (Test-CandidateOnlyChangesModel $config $touchedTop 'worker1' 'worker-model-a:7b')) 'copy: a change to a top-level setting is caught'

    # -SingleNode: the one-node copy holds only the target, marked fallback, with the candidate model. Other settings stay.
    $single = New-SingleNodeConfig $config 'worker1' 'model-c:1b'
    Assert-Check (@($single.nodes).Count -eq 1 -and $single.nodes[0].name -eq 'worker1') 'single: only the target node is kept'
    Assert-Check ($single.nodes[0].model -eq 'model-c:1b' -and $single.nodes[0].fallback -eq $true) 'single: the kept node takes the model and the fallback mark'
    Assert-Check (Test-SingleNodeCopy $config $single 'worker1' 'model-c:1b') 'single: the copy differs from the original only by the dropped nodes, the mark and the model'
    Assert-Check (-not (Test-SingleNodeCopy $config $single 'worker1' 'other-model:1b')) 'single: a copy with another model is caught'
    $singleHub = New-SingleNodeConfig $config 'hub' 'model-h:9b'
    Assert-Check ($singleHub.nodes[0].name -eq 'hub' -and $singleHub.nodes[0].fallback -eq $true -and (Test-SingleNodeCopy $config $singleHub 'hub' 'model-h:9b')) 'single: the hub is kept as the only, fallback node'
    $withSpaces = $config | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    foreach ($item in @($withSpaces.nodes | Where-Object { $_.name -ne 'hub' })) {
        $item | Add-Member -NotePropertyName workspace -NotePropertyValue ([pscustomobject]@{ host = "$($item.name).example.test" }) -Force
    }
    $borrowed = New-SingleNodeConfig $withSpaces 'hub' 'model-h:9b'
    Assert-Check (@($borrowed.nodes).Count -eq 2 -and $borrowed.nodes[0].name -eq 'hub' -and [bool]$borrowed.nodes[1].workspace) `
        'single: the hub borrows one other node for its workspace'
    Assert-Check (@($borrowed.nodes | Where-Object { $_.model -cne 'model-h:9b' -or $_.url -cne $borrowed.nodes[0].url }).Count -eq 0) `
        'single: the borrowed node can reach only the candidate model on the target'
    Assert-Check ($borrowed.nodes[1].fallback -eq $false -and (Test-SingleNodeCopy $withSpaces $borrowed 'hub' 'model-h:9b')) 'single: the borrowed node is not the fallback'
    $otherModel = $borrowed | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $otherModel.nodes[1].model = 'other-model:1b'
    Assert-Check (-not (Test-SingleNodeCopy $withSpaces $otherModel 'hub' 'model-h:9b')) 'single: a borrowed node with another model is caught'
    Assert-Check (@((New-SingleNodeConfig $withSpaces 'worker1' 'model-c:1b').nodes).Count -eq 1) 'single: a worker with its own workspace borrows none'
    $singleTop = New-SingleNodeConfig $config 'worker1' 'model-c:1b'
    $singleTop.triageModel = 'other-triage:1b'
    Assert-Check (-not (Test-SingleNodeCopy $config $singleTop 'worker1' 'model-c:1b')) 'single: a change to a top-level setting is caught'
    $singleUrl = New-SingleNodeConfig $config 'worker1' 'model-c:1b'
    $singleUrl.nodes[0].url = 'http://192.0.2.99:11434/v1'
    Assert-Check (-not (Test-SingleNodeCopy $config $singleUrl 'worker1' 'model-c:1b')) 'single: a change to the kept node other than its model is caught'
    $singleTwo = $single | ConvertTo-Json -Depth 12 | ConvertFrom-Json
    $singleTwo.nodes = @($singleTwo.nodes[0], [pscustomobject]@{ name = 'worker2'; url = 'http://192.0.2.22:11434/v1'; model = 'worker-model-b:3b' })
    Assert-Check (-not (Test-SingleNodeCopy $config $singleTwo 'worker1' 'model-c:1b')) 'single: a copy that still holds another node is caught'
    $planConfig = ConvertFrom-Json -InputObject ($configText -replace '"tools"', '"plan": { "testWriterNode": "hub" }, "tools"')
    $planSingle = New-SingleNodeConfig $planConfig 'worker1' 'model-c:1b'
    Assert-Check ($planSingle.plan.testWriterNode -eq 'worker1') 'single: a plan writer that named another node is pointed at the kept node'
    Assert-Check (Test-SingleNodeCopy $planConfig $planSingle 'worker1' 'model-c:1b') 'single: the pointed plan writer is the one accepted difference'
    Assert-Check (-not (Test-SingleNodeCopy $planConfig $single 'worker1' 'model-c:1b')) 'single: a copy that keeps the old plan writer is caught'
    $autoConfig = ConvertFrom-Json -InputObject ($configText -replace '"tools"', '"plan": { "testWriterNode": "auto" }, "tools"')
    Assert-Check ((New-SingleNodeConfig $autoConfig 'worker1' 'model-c:1b').plan.testWriterNode -eq 'auto') 'single: the word auto as plan writer is kept'
    Assert-Check (((Get-SingleNodeWriter 'step' 'worker1') -eq 'step') -and ((Get-SingleNodeWriter 'worker1' 'worker1') -eq 'worker1') -and ((Get-SingleNodeWriter 'hub' 'worker1') -eq 'worker1')) `
        'single: the writer rule keeps auto, step and the kept node, and points any other node at the kept node'
    # The refusals: -SingleNode accepts the hub and a configuration with no fallback mark; a live plan or a busy port still refuses.
    Assert-Check ($null -eq (Get-CandidateRefusal -Nodes $noFallback.nodes -NodeName 'worker1' -Port 8010 -LivePorts $live -ReservedPorts $reserved -PortInUse $false -AllowHub $true -SingleNode $true)) `
        'single: a configuration with no fallback mark is accepted'
    Assert-Check ($null -ne (Get-CandidateRefusal -Nodes $noFallback.nodes -NodeName 'worker1' -Port 8010 -LivePorts $live -ReservedPorts $reserved -PortInUse $false -AllowHub $false -SingleNode $false)) `
        'single: without -SingleNode a configuration with no fallback mark is still refused'
    Assert-Check ($null -ne (Get-CandidateRefusal -Nodes $config.nodes -NodeName 'worker1' -Port 8010 -LivePorts $live -ReservedPorts $reserved -PortInUse $true -AllowHub $true -SingleNode $true)) `
        'single: a port something already listens on is still refused'
    Assert-Check ($null -ne (Get-LiveProblem 'http://localhost:8000' ([pscustomobject]@{ Answered = $true; Readable = $true; Active = 1; Detail = '' }))) `
        'single: a running or approved plan on the live backend still counts as busy'
    Assert-Check ($wrapperText -match '\$workerOnly = -not \$SingleNode' -and $wrapperText -match 'Get-LiveProblem \$url \$activity') `
        'single: the run is never limited to workers, and the live plan check is still made'

    $outDir = Join-Path $scratch 'out-not-created'
    $freePort = Get-FreeTestPort
    $tempBefore = @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Directory -Filter 'agent-fleet-candidate-*' -ErrorAction SilentlyContinue).Count
    $dry = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-WhatIf')
    Assert-Check ($dry.ExitCode -eq 0) 'dry run exits with 0'
    Assert-Check ($dry.Text -match "model 'worker-model-a:7b' -> 'candidate-model:2b'") 'dry run prints the one configuration change'
    Assert-Check ($dry.Text -match 'Dry run complete') 'dry run says it started nothing'
    Assert-Check ($dry.Text -match 'Each task has a 30 min timeout; the no-progress stop is 15 min' -and $dry.Text -match 'TimeoutMinutes 30 and NoProgressMinutes 15') 'the candidate run header prints both default task caps'
    Assert-Check ($dry.Text -match 'same Ollama address as eyes') 'dry run warns that the worker shares its Ollama address with another node'
    Assert-Check ($dry.Text -notmatch '== Starting' -and $dry.Text -notmatch '== Running') 'dry run has no start or run step'
    Assert-Check (-not (Test-Path -LiteralPath $outDir)) 'dry run creates no output folder'
    $tempAfter = @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Directory -Filter 'agent-fleet-candidate-*' -ErrorAction SilentlyContinue).Count
    Assert-Check ($tempAfter -eq $tempBefore) 'dry run creates no temporary copy'
    Assert-Check ((Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash -eq $configHashBefore) 'dry run leaves the configuration byte-identical'

    $dryAlias = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-DryRun')
    Assert-Check ($dryAlias.ExitCode -eq 0) '-DryRun is accepted as -WhatIf'

    $liveDry = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-LiveUrl', 'http://localhost:18999', '-WorkRoot', (Join-Path $scratch 'work-kept'), '-WhatIf')
    Assert-Check ($liveDry.ExitCode -eq 0 -and $liveDry.Text -match 'localhost:18999') '-LiveUrl is checked for plans in the dry run, next to the default addresses'
    Assert-Check (-not (Test-Path -LiteralPath (Join-Path $scratch 'work-kept'))) 'a dry run with -WorkRoot creates no work folder'
    $badLiveDry = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-LiveUrl', 'ftp://192.0.2.5', '-WhatIf')
    Assert-Check ($badLiveDry.ExitCode -eq 2 -and $badLiveDry.Text -match '-LiveUrl is not an http address') 'a -LiveUrl that is not http is refused before anything runs'

    $hubDry = Invoke-CandidateScript @('-Node', 'hub', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-WhatIf', '-AllowHub')
    Assert-Check ($hubDry.ExitCode -eq 0 -and $hubDry.Text -match "is the hub's machine \(-AllowHub\)") 'with -AllowHub the hub is accepted and the run is said to use it'
    Assert-Check ($hubDry.Text -notmatch 'WorkerOnly' -and $hubDry.Text -notmatch 'kept out') 'with -AllowHub the run is not limited to workers'

    # -SingleNode dry runs: the hub and a configuration with no fallback mark are accepted, the run is not limited to workers.
    $singleDry = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-SingleNode', '-WhatIf')
    Assert-Check ($singleDry.ExitCode -eq 0 -and $singleDry.Text -match 'only worker1 stays in the copy' -and $singleDry.Text -match 'Dry run complete') `
        'single dry run: exits 0 and says that only the one node stays in the copy'
    Assert-Check ($singleDry.Text -notmatch 'WorkerOnly' -and $singleDry.Text -notmatch 'kept out' -and $singleDry.Text -notmatch 'NoHubModel') `
        'single dry run: the run is not limited to workers and no hub model is kept out'
    Assert-Check (-not (Test-Path -LiteralPath $outDir)) 'single dry run creates no output folder'
    $singleHubDry = Invoke-CandidateScript @('-Node', 'hub', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', "$freePort", '-SingleNode', '-WhatIf')
    Assert-Check ($singleHubDry.ExitCode -eq 0 -and $singleHubDry.Text -match 'is the hub''s machine \(-SingleNode\)' -and $singleHubDry.Text -notmatch 'Refused') `
        'single dry run: the hub is accepted without -AllowHub and is said to run on -SingleNode'
    Assert-Check ($singleHubDry.Text -notmatch 'WorkerOnly' -and $singleHubDry.Text -notmatch 'kept out') 'single dry run on the hub: no worker-only limit is printed'
    $singleNoFallback = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $noFallbackPath, '-OutDir', $outDir, '-Port', "$freePort", '-SingleNode', '-WhatIf')
    Assert-Check ($singleNoFallback.ExitCode -eq 0 -and $singleNoFallback.Text -notmatch 'marks no node as fallback') `
        'single dry run: a configuration with no fallback mark is accepted'
    $planPath = Join-Path $scratch 'plan-writer.config.json'
    [IO.File]::WriteAllText($planPath, ($configText -replace '"tools"', '"plan": { "testWriterNode": "hub" }, "tools"'), $utf8)
    $singlePlanDry = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $planPath, '-OutDir', $outDir, '-Port', "$freePort", '-SingleNode', '-WhatIf')
    Assert-Check ($singlePlanDry.ExitCode -eq 0 -and $singlePlanDry.Text -match 'plan\.testWriterNode is pointed at worker1') `
        'single dry run: a plan writer that named another node is said to point at the kept node'
    $singleBusy = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $outDir, '-Port', '8000', '-SingleNode', '-WhatIf')
    Assert-Check ($singleBusy.ExitCode -eq 2 -and $singleBusy.Text -match 'port of a live backend') 'single dry run: the live backend port is still refused'
    $singleCopyHash = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash
    Assert-Check ($singleCopyHash -eq $configHashBefore) 'single dry runs leave the configuration byte-identical'

    $cases = @(
        @{ Name = 'an unknown node'; Arguments = @('-Node', 'nobody'); Expect = "There is no node named 'nobody'" },
        @{ Name = 'the hub without -AllowHub'; Arguments = @('-Node', 'hub'); Expect = "the hub's machine" },
        @{ Name = 'an openai node'; Arguments = @('-Node', 'remote'); Expect = 'openai API' },
        @{ Name = 'a vision node'; Arguments = @('-Node', 'eyes'); Expect = 'vision node' },
        @{ Name = 'the live backend port'; Arguments = @('-Node', 'worker1', '-Port', '8000'); Expect = 'port of a live backend' },
        @{ Name = 'the web UI port'; Arguments = @('-Node', 'worker1', '-Port', '3000'); Expect = 'web UI or by Ollama' },
        @{ Name = 'the Ollama port'; Arguments = @('-Node', 'worker1', '-Port', '11434'); Expect = 'web UI or by Ollama' },
        @{ Name = 'a configuration without a fallback mark'; Arguments = @('-Node', 'worker1', '-Config', $noFallbackPath); Expect = 'marks no node as fallback' },
        @{ Name = 'a configuration file that does not exist'; Arguments = @('-Node', 'worker1', '-Config', (Join-Path $scratch 'missing.json')); Expect = 'was not found' }
    )
    foreach ($case in $cases) {
        $caseArgs = @($case.Arguments)
        if ($caseArgs -notcontains '-Config') { $caseArgs += @('-Config', $configPath) }
        if ($caseArgs -notcontains '-Port') { $caseArgs += @('-Port', "$freePort") }
        $caseArgs += @('-Model', 'candidate-model:2b', '-OutDir', $outDir, '-WhatIf')
        $result = Invoke-CandidateScript $caseArgs
        Assert-Check ($result.ExitCode -eq 2 -and $result.Text -match 'Refused:' -and $result.Text -match [regex]::Escape($case.Expect)) "refused with exit 2: $($case.Name)"
    }

    $resultsFolder = Join-Path $scratch 'already-has-results'
    New-Item -ItemType Directory -Path $resultsFolder -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $resultsFolder 'results.jsonl'), '{}' + "`n", $utf8)
    $held = Invoke-CandidateScript @('-Node', 'worker1', '-Model', 'candidate-model:2b', '-Config', $configPath, '-OutDir', $resultsFolder, '-Port', "$freePort", '-WhatIf')
    Assert-Check ($held.ExitCode -eq 2 -and $held.Text -match 'already holds results') 'refused with exit 2: an output folder that already holds results'

    $missingNode = Invoke-CandidateScript @('-Model', 'candidate-model:2b', '-Config', $configPath, '-WhatIf')
    Assert-Check ($missingNode.ExitCode -ne 0) 'without -Node the script does not run'

    $finalHash = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash
    Assert-Check ($finalHash -eq $configHashBefore) 'the configuration is byte-identical after every check'
}
finally {
    # The stand-in listener this check started, when a failed check left it running.
    if ($foreignProcess -and -not $foreignProcess.HasExited) { Stop-Process -Id $foreignProcess.Id -Force -ErrorAction SilentlyContinue; $foreignProcess.WaitForExit(10000) | Out-Null }
    $env:AGENT_FLEET_INSTALL_ROOT = $previousInstallRoot
    if (Test-Path -LiteralPath $scratch) {
        $resolved = (Resolve-Path -LiteralPath $scratch).Path
        if ($resolved -ne $scratch -or -not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Refusing cleanup outside the check folder.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

Write-Host 'PASS: every candidate-wrapper check passed.' -ForegroundColor Green
