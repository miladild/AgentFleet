<#
.SYNOPSIS
    Checks that the benchmark tasks are sound, without involving any model.

.DESCRIPTION
    For every task: task.json has what a plan needs; the hidden tests FAIL on the starting project (otherwise they prove
    nothing) and PASS on the known-correct solution (otherwise the task cannot be won). With -BaseUrl the plan is also
    sent to a backend as a dry run, which says whether the fleet would accept it (no plan is saved). Exit code 1 when
    any task is unsound.
#>
[CmdletBinding()]
param(
    [string[]]$Tasks = @('all'),
    [string]$BaseUrl
)

$ErrorActionPreference = 'Stop'
$tasksRoot = Join-Path $PSScriptRoot 'tasks'
$ids = Get-ChildItem -LiteralPath $tasksRoot -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'task.json') } | ForEach-Object Name
if ($Tasks -notcontains 'all') { $ids = $Tasks }
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('agent-fleet-bench-check-' + [Guid]::NewGuid().ToString('N'))
$bad = 0

function Test-IsTestPath([string]$Path) { return ($Path -match '(^|/)test/' -or $Path -match '\.test\.js$') }

# SHA-256 of a file's content with CRLF read as LF: how a folder was checked out (line-ending conversion) must not decide
# whether two copies are the same.
function Get-ContentDigest([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $stream = New-Object IO.MemoryStream
    for ($index = 0; $index -lt $bytes.Length; $index++) {
        if ($bytes[$index] -eq 13 -and $index + 1 -lt $bytes.Length -and $bytes[$index + 1] -eq 10) { continue }
        $stream.WriteByte($bytes[$index])
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream.ToArray())).Replace('-', '') }
    finally { $sha.Dispose(); $stream.Dispose() }
}

# SHA-256 of every file under a folder, keyed by its path relative to that folder.
function Get-TreeDigest([string]$Root) {
    $map = @{}
    if (-not (Test-Path -LiteralPath $Root)) { return $map }
    $base = (Resolve-Path -LiteralPath $Root).Path
    foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
        $map[$file.FullName.Substring($base.Length).TrimStart('\')] = Get-ContentDigest $file.FullName
    }
    return $map
}

# A test-first task (id ends in -tf) must be its base task with the same project, hidden tests and solution, and with the
# three steps the test-first arm runs: tests, implementation, then the base whole-suite step unchanged.
function Get-TestFirstProblems([string]$Id, $Task, [string]$Dir) {
    $problems = @()
    $baseId = $Id.Substring(0, $Id.Length - 3)
    $baseDir = Join-Path $tasksRoot $baseId
    $base = $null
    try { $base = Get-Content -LiteralPath (Join-Path $baseDir 'task.json') -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
    if (-not $base) { return @("there is no base task '$baseId' to copy") }
    foreach ($folder in 'project', 'hidden', 'solution') {
        $mine = Get-TreeDigest (Join-Path $Dir $folder)
        $theirs = Get-TreeDigest (Join-Path $baseDir $folder)
        $differs = @(@($mine.Keys) + @($theirs.Keys) | Sort-Object -Unique | Where-Object { $mine[$_] -ne $theirs[$_] })
        if ($differs.Count) { $problems += "$folder is not byte-identical to $baseId's: $($differs -join ', ')" }
    }

    $steps = @($Task.steps)
    $baseSteps = @($base.steps)
    if ($steps.Count -ne 3) { return @($problems + "a test-first task has three steps (tests, implementation, whole suite), not $($steps.Count)") }
    $baseTests = @($baseSteps[0].files | Where-Object { Test-IsTestPath $_ })
    $baseSource = @($baseSteps[0].files | Where-Object { -not (Test-IsTestPath $_) })
    $tests = $steps[0]
    $implementation = $steps[1]
    $whole = $steps[2]
    $baseWhole = $baseSteps[-1]

    if ($tests.kind -ne 'tests') { $problems += "step 1 must have kind 'tests'" }
    if ((@($tests.files) -join ',') -ne ($baseTests -join ',')) { $problems += "step 1 must name only the base test file: $($baseTests -join ', ')" }
    if ($tests.verify -ne $baseSteps[0].verify) { $problems += 'step 1 must use the base task''s check command' }
    if ($implementation.PSObject.Properties.Name -contains 'kind') { $problems += 'step 2 must not have a kind' }
    if ((@($implementation.files) -join ',') -ne ($baseSource -join ',')) { $problems += "step 2 must name only the base source file: $($baseSource -join ', ')" }
    if ($implementation.verify -ne $baseSteps[0].verify) { $problems += 'step 2 must use the base task''s check command' }
    if ($whole.PSObject.Properties.Name -contains 'kind') { $problems += 'step 3 must not have a kind' }
    if (@($whole.files).Count) { $problems += 'step 3 must name no files' }
    if ($whole.verify -ne 'npm test') { $problems += "step 3's check must be 'npm test'" }
    if (("$($whole.title)|$($whole.detail)|$($whole.verify)|$($whole.tier)|$($whole.retrySafe)") -ne ("$($baseWhole.title)|$($baseWhole.detail)|$($baseWhole.verify)|$($baseWhole.tier)|$($baseWhole.retrySafe)")) {
        $problems += "step 3 must be the base task's whole-suite step, unchanged"
    }
    return $problems
}

function Invoke-HiddenOn([string]$Project, [string]$HiddenDir) {
    $target = Join-Path $Project '.bench-hidden'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item (Join-Path $HiddenDir '*') $target -Recurse -Force
    $passed = 0; $failed = 0; $ok = $true; $timedOut = $false
    Push-Location $Project
    try {
        foreach ($file in Get-ChildItem $target -Filter '*.test.js') {
            $stdout = [IO.Path]::GetTempFileName()
            $stderr = [IO.Path]::GetTempFileName()
            try {
                $p = Start-Process -FilePath 'node' -ArgumentList @('--test', '--test-reporter=tap', '--test-timeout=60000', ".bench-hidden/$($file.Name)") -WorkingDirectory $Project -RedirectStandardOutput $stdout -RedirectStandardError $stderr -WindowStyle Hidden -PassThru
                $null = $p.Handle
                try { $p.PriorityClass = 'BelowNormal' } catch { }
                if (-not $p.WaitForExit(120000)) {
                    $timedOut = $true
                    $ok = $false
                    & taskkill.exe /F /T /PID $p.Id | Out-Null
                    $p.WaitForExit()
                }
                if ($p.ExitCode -ne 0) { $ok = $false }
                $output = (Get-Content -LiteralPath $stdout -Raw -ErrorAction SilentlyContinue) + (Get-Content -LiteralPath $stderr -Raw -ErrorAction SilentlyContinue)
            }
            finally { Remove-Item -LiteralPath $stdout, $stderr -Force -ErrorAction SilentlyContinue }
            if ($output -match '(?m)^#\s*pass (\d+)') { $passed += [int]$Matches[1] }
            if ($output -match '(?m)^#\s*fail (\d+)') { $failed += [int]$Matches[1] }
        }
    }
    finally { Pop-Location }
    return [pscustomobject]@{ Ok = ($ok -and $passed -gt 0); Passed = $passed; Failed = $failed; TimedOut = $timedOut }
}

try {
    foreach ($id in $ids) {
        $dir = Join-Path $tasksRoot $id
        $problems = @()
        $task = $null
        try { $task = Get-Content -LiteralPath (Join-Path $dir 'task.json') -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $problems += "task.json does not parse: $($_.Exception.Message)" }
        if ($task) {
            if ($task.id -ne $id) { $problems += "task.json id '$($task.id)' is not the folder name" }
            if (-not $task.goal) { $problems += 'no goal' }
            if (-not $task.steps -or @($task.steps).Count -lt 1) { $problems += 'no steps' }
            foreach ($step in @($task.steps)) {
                foreach ($field in 'title', 'detail', 'verify', 'tier') { if (-not $step.$field) { $problems += "a step has no $field" } }
            }
            $last = @($task.steps) | Select-Object -Last 1
            if ($last -and $last.verify -ne 'npm test') { $problems += "the last step's check must be 'npm test', it is '$($last.verify)'" }
            # A step kind switches on a behaviour of the test-first arm, so only the test-first tasks may use one.
            if ($id -like '*-tf') { $problems += @(Get-TestFirstProblems $id $task $dir) }
            elseif (@($task.steps | Where-Object { $_.PSObject.Properties.Name -contains 'kind' }).Count) { $problems += 'only a test-first task (id ends in -tf) may give a step a kind' }
        }
        foreach ($folder in 'project', 'hidden', 'solution') { if (-not (Test-Path (Join-Path $dir $folder))) { $problems += "no $folder folder" } }
        if (-not (Test-Path (Join-Path $dir 'project\package.json'))) { $problems += 'project has no package.json' }
        # The starting project is what the models get. It must not hold a test, and above all not a copy of the hidden ones.
        if (Test-Path (Join-Path $dir 'project')) {
            $leaks = @(Get-ChildItem (Join-Path $dir 'project') -Recurse -Force | Where-Object { $_.Name -like '*hidden*' -or $_.Name -like '*.test.js' -or $_.Name -eq 'node_modules' })
            foreach ($leak in $leaks) { $problems += "project\ contains $($leak.FullName.Substring($dir.Length + 1)): the models would see it" }
        }

        $start = $null; $solved = $null
        if ($problems.Count -eq 0) {
            $a = Join-Path $scratch "$id-start"; New-Item -ItemType Directory -Path $a -Force | Out-Null
            Copy-Item (Join-Path $dir 'project\*') $a -Recurse -Force
            $start = Invoke-HiddenOn $a (Join-Path $dir 'hidden')
            if ($start.Ok) { $problems += 'the hidden tests PASS on the starting project: they prove nothing' }
            $b = Join-Path $scratch "$id-solved"; New-Item -ItemType Directory -Path $b -Force | Out-Null
            Copy-Item (Join-Path $dir 'project\*') $b -Recurse -Force
            Copy-Item (Join-Path $dir 'solution\*') $b -Recurse -Force
            $solved = Invoke-HiddenOn $b (Join-Path $dir 'hidden')
            if (-not $solved.Ok) { $problems += "the hidden tests FAIL on the solution ($($solved.Passed) pass, $($solved.Failed) fail): the task cannot be won" }

            if ($BaseUrl -and $task) {
                $body = @{ title = "check $id"; goal = $task.goal; workingDirectory = $a; steps = $task.steps; dryRun = $true } | ConvertTo-Json -Depth 8
                try {
                    $answer = Invoke-RestMethod -Uri "$BaseUrl/api/plans" -Method Post -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
                    foreach ($p in @($answer.problems)) { if ($p) { $problems += "the fleet would refuse the plan: $p" } }
                }
                catch { $problems += "the fleet refused the plan: $($_.ErrorDetails.Message)" }
            }
        }

        $startText = if ($start) { "start: $($start.Passed) pass / $($start.Failed) fail" } else { 'start: n/a' }
        $solvedText = if ($solved) { "solution: $($solved.Passed) pass / $($solved.Failed) fail" } else { 'solution: n/a' }
        if ($problems.Count -eq 0) { Write-Host ("  [ ok ] {0,-18} {1}; {2}" -f $id, $startText, $solvedText) -ForegroundColor Green }
        else { $bad++; Write-Host ("  [FAIL] {0,-18} {1}; {2}" -f $id, $startText, $solvedText) -ForegroundColor Red; $problems | ForEach-Object { Write-Host "         $_" -ForegroundColor Red } }
    }
}
finally { if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue } }

if ($bad) { Write-Host "`n$bad task(s) unsound." -ForegroundColor Red; exit 1 }
Write-Host "`nAll $(@($ids).Count) task(s) sound." -ForegroundColor Green
