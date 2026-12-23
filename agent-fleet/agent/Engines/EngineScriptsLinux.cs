namespace AgentFleet;

/// <summary>The Linux scripts, for /bin/sh. Engines go under the account's own data folder, so nothing needs sudo.</summary>
internal sealed class EngineScriptsLinux : EngineScripts
{
    /// <inheritdoc/>
    protected override string EnginesFolder => ".local/share/agent-fleet/engines";

    // Errors go to the normal output, so the last line of a failed script is its reason.
    private static string Wrap(string body) => $$"""
        set -eu; exec 2>&1; fail() { echo "$1"; exit 1; }
        {{body}}
        """.ReplaceLineEndings("\n");

    private string InEngine(string engine, string body) => Wrap($$"""
        base="$HOME/{{EnginesFolder}}/{{engine}}"; mark="$base/{{MarkerFile}}"
        state=''; [ ! -f "$mark" ] || state=$(cat "$mark")
        [ ! -L "$base" ] || fail "The folder $base is a link, so it is left alone."
        {{body}}
        """);

    /// <inheritdoc/>
    public override string Facts() => Wrap($$"""
        echo "arch=$(uname -m)"
        free=$(df -Pk "$HOME" | awk 'NR==2 {print $4}') && echo "free=$((free * 1024))" || true
        ram=$(awk '/^MemTotal:/ {print $2}' /proc/meminfo) && echo "ram=$((ram * 1024))" || true
        if command -v nvidia-smi >/dev/null; then
          cards=$(nvidia-smi --query-gpu=name,memory.total,driver_version,compute_cap --format=csv,noheader,nounits) && echo "$cards" | sed 's/^/gpu=/' || true
        fi
        if command -v zstd >/dev/null; then echo zstd=yes; fi
        if command -v ollama >/dev/null || [ -x /usr/local/bin/ollama ] || [ -x /usr/bin/ollama ]; then echo found.ollama=; fi
        if [ -L "$HOME/.magnitude/cli/current" ]; then echo "found.magnitude=$(basename "$(readlink "$HOME/.magnitude/cli/current")")"
        elif command -v magnitude >/dev/null || [ -e "$HOME/.magnitude/bin/magnitude" ]; then echo found.magnitude=; fi
        strata="$HOME/.local/share/strata/terminal/current/VERSION"
        if [ -f "$strata" ]; then echo "found.strata=$(cat "$strata")"
        elif command -v strata >/dev/null || [ -e "$HOME/.local/bin/strata" ]; then echo found.strata=; fi
        for e in strata magnitude ollama; do
          m="$HOME/{{EnginesFolder}}/$e/{{MarkerFile}}"
          if [ -f "$m" ]; then echo "fleet.$e=$(cat "$m")"; fi
        done
        """);

    /// <inheritdoc/>
    public override string Prepare(string engine) => InEngine(engine, $$"""
        if [ -e "$base" ]; then
          [ "$state" = '{{InstallingMarker}}' ] || fail "The folder $base already exists and no unfinished install left it. Look at it and remove it by hand."
          rm -rf "$base"
        fi
        {{(engine == NodeApi.Magnitude ? MagnitudeFree : string.Empty)}}
        mkdir -p "$base/download"
        printf '%s' '{{InstallingMarker}}' > "$mark"
        """);

    /// <inheritdoc/>
    public override IReadOnlyList<EngineStep> Install(EnginePackage package)
    {
        string engine = package.Engine;
        string target = TargetFolder(engine);
        string unpack = package.Files[0].Name.EndsWith(".zst", StringComparison.Ordinal) ? "tar -I zstd -xf" : "tar -xzf";
        List<EngineStep> steps =
        [
            new("Verifying the files on the machine", InEngine(engine, string.Join('\n', package.Files.Select(file =>
                $"echo '{file.Sha256}  '\"$base/download/{file.Name}\" | sha256sum -c - >/dev/null || fail 'The SHA-256 of {file.Name} is wrong on the machine, so nothing was installed.'"))), Long),
            new("Unpacking", InEngine(engine, $$"""
                mkdir "$base/{{target}}"
                {{unpack}} "$base/download/{{package.Files[0].Name}}" -C "$base/{{target}}" --no-same-owner
                [ -f "$base/{{target}}/{{ProgramFile(engine)}}" ] || fail 'The archive does not hold the expected program.'
                """), Long)
        ];

        if (engine == NodeApi.Strata)
        {
            steps.AddRange(package.Files.Skip(1).Select(file => new EngineStep("Adding the engine for the graphics card", InEngine(engine, AddStrataEngine(file)), Long)));
        }

        steps.Add(new EngineStep("Finishing", InEngine(engine, $$"""
            {{FinishScript(package)}}
            rm -rf "$base/download"
            printf '%s' '{{InstalledMarker}}{{package.Version}}' > "$mark"
            """), Short));
        return steps;
    }

    /// <inheritdoc/>
    public override string ClearUnfinished(string engine) => InEngine(engine, $$"""
        if [ "$state" = '{{InstallingMarker}}' ]; then rm -rf "$base"; fi
        """);

    /// <inheritdoc/>
    public override string Uninstall(string engine) => InEngine(engine, $$"""
        version=$(printf '%s\n' "$state" | sed -n 's/^{{InstalledMarker}}\([0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*\)$/\1/p')
        [ -n "$version" ] || fail 'The fleet has no record of installing this engine here, so nothing was removed.'
        {{OwnFolders(engine)}}
        for p in /proc/[0-9]*/exe; do
          t=$(readlink "$p" 2>/dev/null) || continue
          for f in "$@"; do case "$t" in "$f"/*) fail 'The engine is running. Stop it, then uninstall it.' ;; esac; done
        done
        for f in "$@"; do
          [ -d "$f" ] || continue
          for m in models Models packs mtp; do [ ! -e "$f/$m" ] || fail "There are models in $f/$m. Move them to another folder first: an uninstall never removes models."; done
          models=$(find "$f" -type f \( -name '*.gguf' -o -name '*.safetensors' -o -name '*.pack' -o -name '*.strata' \) -not -path '*/{{ShippedModelFolder}}/*' | head -n 1)
          [ -z "$models" ] || fail "There are model files in $f. Move them to another folder first: an uninstall never removes models."
        done
        for f in "$@"; do rm -rf "$f"; done
        {{RemoveOwnFiles(engine)}}
        rm -f "$mark"
        rmdir "$base" 2>/dev/null || true
        """);

    private const string MagnitudeFree = """
        if [ -e "$HOME/.magnitude/cli" ] || [ -e "$HOME/.magnitude/bin/magnitude" ] || [ -L "$HOME/.magnitude/bin/magnitude" ]; then fail 'Magnitude is already in its own folders.'; fi
        """;

    private static string TargetFolder(string engine) => engine == NodeApi.Strata ? "terminal" : "app";

    private static string ProgramFile(string engine) => engine switch
    {
        NodeApi.Strata => "bin/strata",
        NodeApi.Magnitude => "magnitude",
        _ => "bin/ollama"
    };

    // The folders an install made, as the script's arguments ("$@").
    private static string OwnFolders(string engine) => engine switch
    {
        NodeApi.Strata => "set -- \"$base/terminal\" \"$base/components\"",
        NodeApi.Magnitude => "set -- \"$HOME/.magnitude/cli/$version\"",
        _ => "set -- \"$base/app\""
    };

    private static string RemoveOwnFiles(string engine) => engine switch
    {
        NodeApi.Strata => "rm -f \"$base/strata\"",
        NodeApi.Magnitude => """
            for l in "$HOME/.magnitude/cli/current" "$HOME/.magnitude/bin/magnitude"; do if [ -L "$l" ]; then rm -f "$l"; fi; done
            rmdir "$HOME/.magnitude/cli" "$HOME/.magnitude/bin" 2>/dev/null || true
            """,
        _ => string.Empty
    };

    // Strata's own command for a file that is already here: it uses no network, and checks the maker's signature and the card.
    // The empty install folder keeps it from finding a model to try the engine with, which would open a port for a moment.
    private static string AddStrataEngine(EngineFile file) => $$"""
        export STRATA_NO_AUTO_UPDATE=1 STRATA_UPDATE_CHECK=0 STRATA_NO_ACQUIRE=1 STRATA_INSTALL_DIR="$base/download/none"
        mkdir -p "$base/download/none"
        sh "$base/terminal/bin/strata" components install-file "$base/download/{{file.Name}}" --components-dir "$base/components"
        """;

    private static string FinishScript(EnginePackage package) => package.Engine switch
    {
        NodeApi.Strata => """
            cat > "$base/strata" <<'END'
            #!/bin/sh
            here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
            export STRATA_NO_AUTO_UPDATE=1 STRATA_UPDATE_CHECK=0 STRATA_COMPONENTS_DIR="$here/components"
            exec sh "$here/terminal/bin/strata" "$@"
            END
            chmod 755 "$base/strata"
            """,
        // The pin stops Magnitude's server from updating itself.
        NodeApi.Magnitude => $$"""
            {{MagnitudeFree}}
            mkdir -p "$HOME/.magnitude/cli" "$HOME/.magnitude/bin"
            mv "$base/app" "$HOME/.magnitude/cli/{{package.Version}}"
            ln -s '{{package.Version}}' "$HOME/.magnitude/cli/current"
            ln -s ../cli/current/magnitude "$HOME/.magnitude/bin/magnitude"
            if ! "$HOME/.magnitude/bin/magnitude" _set-update-pin {{package.Version}} >/dev/null; then
              rm -rf "$HOME/.magnitude/cli" "$HOME/.magnitude/bin/magnitude"
              fail 'Magnitude did not accept the version pin that keeps it from updating itself.'
            fi
            """,
        _ => string.Empty
    };
}
