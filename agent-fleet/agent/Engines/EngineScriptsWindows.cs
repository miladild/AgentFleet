namespace AgentFleet;

/// <summary>The Windows scripts, for the PowerShell 5.1 that every Windows has. Engines go under the account's local app data.</summary>
internal sealed class EngineScriptsWindows : EngineScripts
{
    /// <inheritdoc/>
    protected override string EnginesFolder => "AppData/Local/AgentFleet/engines";

    // Runs the body so that any failure prints one line and ends with exit code 1. $me is the account's folder.
    private static string Wrap(string body) => $$"""
        $ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $me=$env:USERPROFILE
        try {
        {{body}}
        } catch { [Console]::Out.WriteLine($_.Exception.Message); exit 1 }
        exit 0
        """.ReplaceLineEndings("\n");

    private string InEngine(string engine, string body) => Wrap($$"""
        $base="$me\{{EnginesFolder.Replace('/', '\\')}}\{{engine}}"; $mark="$base\{{MarkerFile}}"
        $state=''; if (Test-Path -LiteralPath $mark) { $state=[IO.File]::ReadAllText($mark).Trim() }
        if ((Test-Path -LiteralPath $base) -and ((Get-Item -LiteralPath $base -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "The folder $base is a link, so it is left alone." }
        {{body}}
        """);

    /// <inheritdoc/>
    public override string Facts() => Wrap($$"""
        "arch=$env:PROCESSOR_ARCHITECTURE"
        try { 'free=' + (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($me))).AvailableFreeSpace } catch {}
        try { Add-Type -AssemblyName Microsoft.VisualBasic; 'ram=' + (New-Object Microsoft.VisualBasic.Devices.ComputerInfo).TotalPhysicalMemory } catch {}
        try { & nvidia-smi '--query-gpu=name,memory.total,driver_version,compute_cap' '--format=csv,noheader,nounits' | ForEach-Object { "gpu=$_" } } catch {}
        function Find($id, $file, $command) {
          if (Test-Path -LiteralPath $file) { return $file }
          $c=Get-Command $command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
          if ($c) { return $c.Path }
        }
        $f=Find 'ollama' "$me\AppData\Local\Programs\Ollama\ollama.exe" 'ollama.exe'
        if ($f) { 'found.ollama=' + (Get-Item -LiteralPath $f).VersionInfo.ProductVersion }
        $c="$me\.magnitude\cli\current"
        if (Test-Path -LiteralPath $c) { 'found.magnitude=' + [IO.File]::ReadAllText($c).Trim() } elseif (Find 'magnitude' "$me\AppData\Local\Programs\Magnitude CLI\magnitude.exe" 'magnitude.exe') { 'found.magnitude=' }
        $c="$me\AppData\Local\Strata\terminal\current\VERSION"
        if (Test-Path -LiteralPath $c) { 'found.strata=' + [IO.File]::ReadAllText($c).Trim() } elseif (Find 'strata' "$me\AppData\Local\Strata\terminal\current\bin\strata.cmd" 'strata.cmd') { 'found.strata=' }
        foreach ($e in 'strata','magnitude','ollama') {
          $m="$me\{{EnginesFolder.Replace('/', '\\')}}\$e\{{MarkerFile}}"
          if (Test-Path -LiteralPath $m) { "fleet.$e=" + [IO.File]::ReadAllText($m).Trim() }
        }
        """);

    /// <inheritdoc/>
    public override string Prepare(string engine) => InEngine(engine, $$"""
        if (Test-Path -LiteralPath $base) {
          if ($state -ne '{{InstallingMarker}}') { throw "The folder $base already exists and no unfinished install left it. Look at it and remove it by hand." }
          [IO.Directory]::Delete($base, $true)
        }
        {{(engine == NodeApi.Magnitude ? MagnitudePaths + "\nif ((Test-Path -LiteralPath $cli) -or (Test-Path -LiteralPath $cmd)) { throw 'Magnitude is already in its own folders.' }" : string.Empty)}}
        [void][IO.Directory]::CreateDirectory("$base\download")
        [IO.File]::WriteAllText($mark, '{{InstallingMarker}}')
        """);

    /// <inheritdoc/>
    public override IReadOnlyList<EngineStep> Install(EnginePackage package)
    {
        string engine = package.Engine;
        string target = TargetFolder(engine);
        List<EngineStep> steps =
        [
            new("Verifying the files on the machine", InEngine(engine, string.Join('\n', package.Files.Select(file =>
                $"if ((Get-FileHash -Algorithm SHA256 -LiteralPath \"$base\\download\\{file.Name}\").Hash -ne '{file.Sha256}') {{ throw 'The SHA-256 of {file.Name} is wrong on the machine, so nothing was installed.' }}"))), Long),
            // Windows' own tar reads both zip and tar.gz.
            new("Unpacking", InEngine(engine, $$"""
                [void][IO.Directory]::CreateDirectory("$base\{{target}}")
                & "$env:SystemRoot\System32\tar.exe" -xf "$base\download\{{package.Files[0].Name}}" -C "$base\{{target}}"
                if ($LASTEXITCODE -ne 0) { throw 'The archive could not be unpacked.' }
                if (-not (Test-Path -LiteralPath "$base\{{target}}\{{ProgramFile(engine)}}")) { throw 'The archive does not hold the expected program.' }
                """), Long)
        ];

        if (engine == NodeApi.Strata)
        {
            steps.AddRange(package.Files.Skip(1).Select(file => new EngineStep("Adding the engine for the graphics card", InEngine(engine, AddStrataEngine(file)), Long)));
        }

        steps.Add(new EngineStep("Finishing", InEngine(engine, $$"""
            {{FinishScript(package)}}
            [IO.Directory]::Delete("$base\download", $true)
            [IO.File]::WriteAllText($mark, '{{InstalledMarker}}{{package.Version}}')
            """), Short));
        return steps;
    }

    /// <inheritdoc/>
    public override string ClearUnfinished(string engine) => InEngine(engine, $$"""
        if ($state -eq '{{InstallingMarker}}') { [IO.Directory]::Delete($base, $true) }
        """);

    /// <inheritdoc/>
    public override string Uninstall(string engine) => InEngine(engine, $$"""
        if ($state -notmatch '^{{InstalledMarker}}(\d+\.\d+\.\d+)$') { throw 'The fleet has no record of installing this engine here, so nothing was removed.' }
        $version=$Matches[1]
        {{OwnPaths(engine)}}
        foreach ($p in (Get-Process).Path) {
          if ($p -and (($files -contains $p) -or ($folders | ? { $p.StartsWith("$_\", 'OrdinalIgnoreCase') }))) { throw 'The engine is running. Stop it, then uninstall it.' }
        }
        $folders=@($folders | ? { Test-Path -LiteralPath $_ })
        foreach ($f in $folders) {
          if (('models','packs','mtp' | ? { Test-Path -LiteralPath "$f\$_" }) -or (Get-ChildItem -LiteralPath $f -Recurse -File -Force | ? { '.gguf','.safetensors','.pack','.strata' -contains $_.Extension -and $_.FullName -notlike '*\{{ShippedModelFolder}}\*' } | select -First 1)) { throw "There are model files in $f. Move them to another folder first: an uninstall never removes models." }
        }
        foreach ($f in $folders) { [IO.Directory]::Delete($f, $true) }
        foreach ($f in $files) { if (Test-Path -LiteralPath $f) { [IO.File]::Delete($f) } }
        [IO.File]::Delete($mark)
        foreach ($f in $parents) { if ((Test-Path -LiteralPath $f) -and -not (Get-ChildItem -LiteralPath $f -Force)) { [IO.Directory]::Delete($f) } }
        """);

    // What an install of this engine made: its folders, its single files, and the folders to remove once they are empty.
    private static string OwnPaths(string engine) => engine switch
    {
        NodeApi.Strata => """$folders="$base\terminal","$base\components"; $files=@("$base\strata.cmd"); $parents=@($base)""",
        NodeApi.Magnitude => MagnitudePaths + "\n" + """$folders=@("$cli\$version"); $files="$cli\current","$cmd\magnitude.exe"; $parents=$cli,$cmd,$base""",
        _ => """$folders=@("$base\app"); $files=@(); $parents=@($base)"""
    };

    private const string MagnitudePaths = "$cli=\"$me\\.magnitude\\cli\"; $cmd=\"$me\\AppData\\Local\\Programs\\Magnitude CLI\"";

    private static string TargetFolder(string engine) => engine == NodeApi.Strata ? "terminal" : "app";

    private static string ProgramFile(string engine) => engine switch
    {
        NodeApi.Strata => @"bin\strata.cmd",
        NodeApi.Magnitude => "magnitude-launcher.exe",
        _ => "ollama.exe"
    };

    // Strata's own command for a file that is already here: it uses no network, and checks the maker's signature and the card.
    // The empty install folder keeps it from finding a model to try the engine with, which would open a port for a moment.
    private static string AddStrataEngine(EngineFile file) => $$"""
        $env:STRATA_NO_AUTO_UPDATE='1'; $env:STRATA_UPDATE_CHECK='0'; $env:STRATA_NO_ACQUIRE='1'; $env:STRATA_INSTALL_DIR="$base\download\none"
        [void][IO.Directory]::CreateDirectory("$base\download\none")
        $ErrorActionPreference='Continue'
        $out=& "$base\terminal\bin\strata.cmd" components install-file "$base\download\{{file.Name}}" --components-dir "$base\components" --output json 2>$null
        $code=$LASTEXITCODE; $ErrorActionPreference='Stop'
        if ($code -ne 0) {
          $why="exit code $code"; try { $why=($out | Select-Object -Last 1 | ConvertFrom-Json).error.message } catch {}
          throw "Strata did not accept {{file.Name}}: $why"
        }
        """;

    private static string FinishScript(EnginePackage package) => package.Engine switch
    {
        NodeApi.Strata => """
            [IO.File]::WriteAllLines("$base\strata.cmd", [string[]]('@echo off','set "STRATA_NO_AUTO_UPDATE=1"','set "STRATA_UPDATE_CHECK=0"','set "STRATA_COMPONENTS_DIR=%~dp0components"','call "%~dp0terminal\bin\strata.cmd" %*','exit /b %errorlevel%'))
            """,
        // Magnitude's launcher only runs a version from Magnitude's own folder. The pin stops its server from updating itself.
        NodeApi.Magnitude => $$"""
            {{MagnitudePaths}}
            if ((Test-Path -LiteralPath $cli) -or (Test-Path -LiteralPath $cmd)) { throw 'Magnitude is already in its own folders.' }
            try {
              [void][IO.Directory]::CreateDirectory($cli); [void][IO.Directory]::CreateDirectory($cmd)
              [IO.Directory]::Move("$base\app", "$cli\{{package.Version}}")
              [IO.File]::WriteAllText("$cli\current", "{{package.Version}}`n")
              [IO.File]::Copy("$cli\{{package.Version}}\magnitude-launcher.exe", "$cmd\magnitude.exe")
              $ErrorActionPreference='Continue'
              & "$cli\{{package.Version}}\magnitude.exe" _set-update-pin {{package.Version}} 2>$null | Out-Null
              $code=$LASTEXITCODE; $ErrorActionPreference='Stop'
              if ($code -ne 0) { throw 'Magnitude did not accept the version pin that keeps it from updating itself.' }
            } catch {
              foreach ($f in $cli,$cmd) { if (Test-Path -LiteralPath $f) { [IO.Directory]::Delete($f, $true) } }
              throw
            }
            """,
        _ => string.Empty
    };
}
