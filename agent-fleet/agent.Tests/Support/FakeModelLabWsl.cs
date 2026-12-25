using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>Stands in for WSL: answers the commands and keeps the job files in memory. Nothing runs inside a distro.</summary>
internal sealed class FakeLabWsl : ILabWsl, ILabWslFiles
{
    /// <summary>The home folder the fake distro reports.</summary>
    public const string Home = "/home/tester";

    private readonly object _gate = new();

    /// <summary>The files by Linux path.</summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>The files that are there but cannot be read.</summary>
    public HashSet<string> Unreadable { get; } = new(StringComparer.Ordinal);

    /// <summary>Every command as its argument list, in order.</summary>
    public List<string[]> Commands { get; } = [];

    /// <summary>The Linux folders deleted, in order.</summary>
    public List<string> DeletedDirectories { get; } = [];

    /// <summary>False makes the test -x check fail, as when the environment is not set up.</summary>
    public bool PythonReady { get; set; } = true;

    /// <summary>True makes wsl.exe fail to start, as when WSL is not installed.</summary>
    public bool Missing { get; set; }

    /// <summary>Answers a command before the defaults do, when it returns a result.</summary>
    public Func<IReadOnlyList<string>, LabWslResult?>? Answer { get; set; }

    /// <summary>The free space the fake drives report. The default is ample space on both drives.</summary>
    public LabDiskSpace Disk { get; set; } = new(200L * 1024 * 1024 * 1024, 200L * 1024 * 1024 * 1024);

    /// <inheritdoc />
    public Task<LabDiskSpace> DiskSpaceAsync(string distro, string labFolder, CancellationToken ct) => Task.FromResult(Disk);

    /// <inheritdoc />
    public Task<LabWslResult> RunAsync(string distro, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        lock (_gate)
        {
            Commands.Add([.. arguments]);
        }

        if (Missing)
        {
            throw new Win32Exception("wsl.exe is not installed");
        }

        LabWslResult? custom = Answer?.Invoke(arguments);
        if (custom is not null)
        {
            return Task.FromResult(custom);
        }

        if (arguments[0] == "printenv")
        {
            return Task.FromResult(new LabWslResult(0, Home + "\n"));
        }

        if (arguments[0] == "test")
        {
            bool found = arguments[1] == "-e" ? FileExists(distro, arguments[2]) : PythonReady;
            return Task.FromResult(new LabWslResult(found ? 0 : 1, string.Empty));
        }

        // Nothing is a symbolic link unless a test says so, as in a home folder from before versioned environments.
        if (arguments[0] == "readlink")
        {
            return Task.FromResult(new LabWslResult(1, string.Empty));
        }

        return Task.FromResult(new LabWslResult(0, string.Empty));
    }

    /// <inheritdoc />
    public bool FileExists(string distro, string linuxPath)
    {
        lock (_gate)
        {
            return Files.ContainsKey(linuxPath);
        }
    }

    /// <inheritdoc />
    public string ReadAllText(string distro, string linuxPath)
    {
        lock (_gate)
        {
            if (Unreadable.Contains(linuxPath)) throw new IOException($"{linuxPath} cannot be read.");
            return Files.TryGetValue(linuxPath, out string? text) ? text : throw new FileNotFoundException(linuxPath);
        }
    }

    /// <inheritdoc />
    public void WriteAllText(string distro, string linuxPath, string text)
    {
        lock (_gate)
        {
            Files[linuxPath] = text;
        }
    }

    /// <inheritdoc />
    public void CreateDirectory(string distro, string linuxPath)
    {
        // Folders exist once a file is in them; nothing to record.
    }

    /// <inheritdoc />
    public void DeleteDirectory(string distro, string linuxPath)
    {
        lock (_gate)
        {
            DeletedDirectories.Add(linuxPath);
            foreach (string key in Files.Keys.Where(key => key.StartsWith(linuxPath + "/", StringComparison.Ordinal)).ToList())
            {
                Files.Remove(key);
            }
        }
    }

    /// <summary>Writes a status file as the runner would.</summary>
    public void WriteStatus(string runDir, string stage, string? ggufPath = null, string? error = null, int step = 0, int totalSteps = 0)
    {
        string json = JsonSerializer.Serialize(
            new { stage, step, totalSteps, loss = (double?)null, message = stage, error, ggufPath },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        WriteAllText(string.Empty, runDir + "/status.json", json);
    }

    /// <summary>The job file a runner start info points at.</summary>
    public static string JobFileOf(System.Diagnostics.ProcessStartInfo info) => info.ArgumentList[info.ArgumentList.IndexOf("--job") + 1];

    /// <summary>The run folder of a runner start info: the folder its job file is in.</summary>
    public static string RunDirOf(System.Diagnostics.ProcessStartInfo info)
    {
        string job = JobFileOf(info);
        return job[..job.LastIndexOf('/')];
    }
}

/// <summary>Records what the registrar was asked to register and remove.</summary>
internal sealed class FakeModelLabRegistrar : IModelLabRegistrar
{
    /// <summary>Each registration: the Ollama name, the stock model and the GGUF path.</summary>
    public List<(string Name, string StockModel, string GgufPath)> Registered { get; } = [];

    /// <summary>Why no Ollama can take the models, or null when one can.</summary>
    public string? NoOllama { get; set; }

    /// <inheritdoc />
    public Uri OllamaRoot() => NoOllama is null
        ? new Uri("http://127.0.0.1:11434/")
        : throw new ModelLabException(ModelLabFailure.NotFound, NoOllama);

    /// <summary>The names removed, in order.</summary>
    public List<string> Removed { get; } = [];

    /// <summary>True makes registration fail.</summary>
    public bool Refuse { get; set; }

    /// <summary>True makes a registration wait until it is cancelled, as a slow upload would.</summary>
    public bool Block { get; set; }

    /// <summary>Runs while a registration is in progress, before it answers. A test uses it to ask for a stop at that point.</summary>
    public Func<Task>? WhileRegistering { get; set; }

    /// <inheritdoc />
    public async Task<ModelLabTrainedModel> RegisterAsync(string kind, string name, string ggufPath, string stockModel, CancellationToken ct)
    {
        Registered.Add((name, stockModel, ggufPath));
        if (WhileRegistering is not null)
        {
            await WhileRegistering();
        }

        if (Block)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (Refuse)
        {
            throw new ModelLabException(ModelLabFailure.Upstream, "The model could not be registered in Ollama.");
        }

        return new ModelLabTrainedModel(kind, name, ToolsSupported: true);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string name, CancellationToken ct)
    {
        Removed.Add(name);
        return Task.CompletedTask;
    }
}

/// <summary>A dataset lookup that knows no dataset.</summary>
internal sealed class NoModelLabDatasets : IModelLabDatasets
{
    /// <inheritdoc />
    public string? PathFor(string datasetId) => null;
}
