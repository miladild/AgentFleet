# Scripts

> **At a glance**
> - **What this page is for:** what each script in `scripts/` does, when to run it, and the usual order for setting up a fleet.
> - **Who needs it:** anyone who sets up, updates or checks a fleet.
> - **Time:** reading takes about 10 minutes. Each script takes from seconds to a few minutes.
> - **You need first:** a Windows, Linux or macOS machine, and the repository downloaded. Word meanings are in the [glossary](../docs/glossary.md).
>
> Back to the [docs index](../docs/README.md).

## How the scripts work

Windows scripts are PowerShell. They run in Windows PowerShell 5.1 or PowerShell 7.

Many scripts that change something have a dry-run option. It prints what would happen and changes nothing.

- PowerShell scripts use `-DryRun`.
- Shell scripts use `--dry-run`.

To read the help of a script:

- PowerShell: `Get-Help .\scripts\<name>.ps1 -Full`
- Shell: `<script>.sh --help`

## The usual order

Do these steps in order. A step marked "each extra machine" is repeated per machine.

1. Set up the [hub](../docs/glossary.md#hub).
   - Windows: if runtimes are missing, run `Install-FleetToolchains.ps1` from an elevated PowerShell, then close that window. Then run `Setup-Hub.ps1` from a normal PowerShell. Run all builds from a normal PowerShell.
   - Linux or macOS: run `bash scripts/setup-hub.sh`.
   - Then run `cd agent-fleet; npm run dev`.
   - You should see: the backend on port 8000 and the web UI on port 3000.
2. For each extra machine (a [worker](../docs/glossary.md#worker)):
   1. On the worker, run `Setup-Worker.ps1` (Windows) or `setup-worker.sh` (Linux).
   2. On the hub, run `Add-FleetNode.ps1`.
   3. For a Windows coding worker, pass `-InstallToolchains` to `Setup-Worker.ps1`. It installs the common .NET, Node.js and Python runtimes while elevated.
   4. For a Linux worker, install the runtimes your project needs from the distribution's trusted package sources. The Ollama worker setup script does not change package repositories.
   5. Check the project-pinned versions as the workspace SSH account before an unattended run.
   - You should see: the new machine listed in the web UI under **Config > Machines**.
3. For plan work on a worker, provision a dedicated workspace account. See [How to set up a worker workspace account](#how-to-set-up-a-worker-workspace-account).
4. Run `Test-Fleet.ps1` whenever something looks wrong.
5. When you are happy with the setup, make it start by itself.
   - Windows: from a normal, non-elevated PowerShell run `Install-Autostart.ps1`. After each update run `Deploy-Fleet.ps1`.
   - Linux or macOS: run `bash scripts/install-autostart.sh`. Run it again after each update.
   - The scripts use the configured install root. For another folder, pass `-InstallRoot` once, or set `AGENT_FLEET_INSTALL_ROOT`.
   - The other scripts find the installed copy from the registered service or task.

## Which script do I run?

| Script | Where and who | What it does | When to use it | Example |
|---|---|---|---|---|
| `Install-FleetToolchains.ps1` | Windows hub or coding worker, elevated | Installs fixed, machine-wide .NET 10+, Node.js 20+ and Python 3.13+ packages. It does not run project scripts or builds. `-AuditOnly` checks the machine PATH without admin rights | Only when runtimes are missing | `.\scripts\Install-FleetToolchains.ps1 -AuditOnly` |
| `Setup-Hub.ps1` | the hub, once, as yourself | Checks machine-wide runtimes and Ollama, installs UI packages, builds, creates the config, downloads a model that suits the machine | First setup of a Windows hub | `.\scripts\Setup-Hub.ps1 -DryRun` |
| `setup-hub.sh` | a Linux or macOS hub, as yourself | Checks .NET 10+, Node.js 20+, Python 3.13+ (`python3`) and Ollama. Installs packages, builds, creates local config if missing, optionally downloads a model | First setup of a Linux or macOS hub | `bash scripts/setup-hub.sh --dry-run` |
| `Setup-Worker.ps1` | each Windows worker, elevated | Requires private IPv4 peer addresses (`-AllowFrom`). Installs Ollama, binds it to the network, limits all inbound Ollama rules to those peers. Optionally stops sleep (`-KeepAwake`) | Adding a Windows worker | `.\scripts\Setup-Worker.ps1 -AllowFrom '<hub-private-ip>'` |
| `setup-worker.sh` | each Linux worker, with sudo | Requires one private IPv4 peer and an active, restrictive `ufw` or `firewalld` policy. Checks existing rules, adds peer-scoped access, installs Ollama, optionally turns off Wi-Fi power saving | Adding a Linux worker | `sudo bash scripts/setup-worker.sh --allow-from <hub-private-ip> --dry-run` |
| `Setup-WorkerWorkspace.ps1` | each Windows worker, elevated | Creates a standard SSH account with a public key. Grants it a dedicated `AgentFleet\Workspaces` folder. Refuses broader paths and reparse-point paths. Does not change SSH service or firewall settings | Before running plan steps on a Windows worker | `.\scripts\Setup-WorkerWorkspace.ps1 -PublicKey '<public key>' -DryRun` |
| `setup-worker-workspace.sh` | each Linux worker, with sudo | Creates a standard, non-sudo account. Grants it a workspace folder under that account's home. Canonicalizes the path. Does not change SSH service or firewall settings. `--dry-run` goes in the fourth argument | Before running plan steps on a Linux worker | `sudo bash scripts/setup-worker-workspace.sh agentfleet '<public key>' /home/agentfleet/workspaces` |
| `Add-FleetNode.ps1` | the hub | Checks a worker, downloads the model onto it over the network (`-Pull`), adds it to the fleet | After the worker setup script | `.\scripts\Add-FleetNode.ps1 -Name worker-1 -Address http://192.0.2.20:11434 -Model qwen2.5-coder:7b -Pull` |
| `Set-FleetVision.ps1` | the hub | Shows the mode of a vision machine. With `-Mode` it changes it to off, on demand or always ready, through the running backend | To free graphics memory or keep the vision model loaded | `.\scripts\Set-FleetVision.ps1 -Mode ondemand` |
| `Test-SetFleetVision.ps1` | the hub | Checks the mode, machine choice and saved body of `Set-FleetVision.ps1` without a backend | After you change `Set-FleetVision.ps1` | `.\scripts\Test-SetFleetVision.ps1` |
| `Test-Fleet.ps1` | the hub, any time | The health check: tools, config, every machine, the running backend and UI, the VS Code extension | Whenever something looks wrong | `.\scripts\Test-Fleet.ps1` |
| `Get-FleetModels.ps1` | the hub | Lists every model installed on every machine | To see what each machine holds | `.\scripts\Get-FleetModels.ps1` |
| `Get-FrameworkUpdates.ps1` | the hub, monthly | Read-only. Lists the agent-framework, Microsoft.Extensions.AI, MCP, AG-UI, OllamaSharp and OpenAI packages in the agent project that have newer versions, with release links. `-FromFile` reads saved `dotnet list package --outdated` text | Monthly update check | `.\scripts\Get-FrameworkUpdates.ps1` |
| `Test-FrameworkUpdates.ps1` | any machine, from the repository root | Offline checks of the report parser of `Get-FrameworkUpdates.ps1` against canned text. No network, no fleet. Prints PASS lines and stops at the first failure | After you change `Get-FrameworkUpdates.ps1` | `.\scripts\Test-FrameworkUpdates.ps1` |
| `Test-CandidateModel.ps1` | the hub | Runs the benchmark tasks with a candidate model on one worker, on a throwaway backend that refuses while a live plan runs. Tasks default to a 30-minute timeout and a 15-minute no-progress stop. `-WhatIf` previews it | To compare a model on one worker. See [bench/README.md](../bench/README.md#trying-a-candidate-model) | `.\scripts\Test-CandidateModel.ps1 -Node worker-1 -Model llama3.2:3b -WhatIf` |
| `Install-VSCodeExtension.ps1` | any machine with VS Code | Builds and installs `@fleet` into VS Code and Insiders. `-BackendUrl` sets the backend address | To use the fleet in VS Code. See [the extension page](../vscode-fleet/README.md) | `.\scripts\Install-VSCodeExtension.ps1` |
| `Install-Autostart.ps1` | the hub | Default `Task` mode: run from a normal PowerShell. It builds, publishes and registers limited logon tasks. `Service` mode needs elevation and `-SkipBuild`, so project code is never built elevated. Both modes limit the install folder to the Fleet user, SYSTEM and local Administrators. `-ListenOnLan` and `-WebOnLan` open the ports to your local network. `-Uninstall` removes it | When you want the fleet to start by itself | `.\scripts\Install-Autostart.ps1 -DryRun` |
| `Deploy-Fleet.ps1` | the hub, after changing code | Rebuilds and restarts what `Install-Autostart.ps1` installed | After each update | `.\scripts\Deploy-Fleet.ps1` |
| `Start-Fleet.ps1`, `start-fleet.sh` | in a release download | Starts the downloaded backend and web UI until Ctrl+C. Opens the web UI when it is ready (`-NoBrowser` or `--no-browser` skips that). `Start Agent Fleet.cmd` in a Windows download runs it with a double-click. `Install-Autostart` also runs a download in place | To run a downloaded release | `.\Start-Fleet.ps1 -NoBrowser` |
| `Build-Release.ps1` | any machine with PowerShell 7 | Builds the downloads: the fleet for one platform (`-Runtime`), and the VS Code extension (`-Extension`). The GitHub Release workflow runs it only when someone starts it by hand. Nothing starts it on a push or a tag | When making a release | `pwsh scripts/Build-Release.ps1 -Runtime win-x64 -Extension` |
| `install-autostart.sh` | a Linux or macOS hub, as yourself | Builds, publishes and registers the fleet as user services that start at login (systemd user units, launchd agents). Run again to update. `--uninstall` removes it | Autostart on Linux or macOS | `bash scripts/install-autostart.sh` |
| `FleetCommon.ps1` | not run directly | Helpers the other scripts share | Never directly | - |
| `Install-FleetTray.ps1` | Windows, for an existing install | Adds the tray, Start Menu shortcut and logon task. Supports `-DesktopShortcut`, `-DryRun` and `-Uninstall` | To add the tray to an install made without it | `.\scripts\Install-FleetTray.ps1 -DesktopShortcut` |
| `tray/Fleet-Tray.ps1` | Windows, through the shortcut | The notification-area icon. Launched directly as hidden PowerShell with `-STA` | Never directly | - |
| `tray/FleetTray.Functions.ps1` | not run directly | Shared install discovery and tray decisions, with injectable actions for checks | Never directly | - |
| `tray/New-FleetIcon.ps1` | Windows | Draws the multi-size icon and local PNG previews with the system drawing library | When reproducing the icon | `.\scripts\tray\New-FleetIcon.ps1` |
| `tray/Test-FleetTray.ps1`, `tray/Test-FleetTray.Windows.ps1`, `tray/Test-FleetTray.Package.ps1`, `tray/Test-FleetTray.Docs.ps1` | Windows | Fake logic checks, isolated Windows integration, release file-list checks and documentation checks | After you change the tray | `.\scripts\tray\Test-FleetTray.ps1` |
| `workstation/` | optional | Hardware inventory and Windows tuning helpers for an AI workstation | Not needed to run the fleet | - |

## How to use the Windows tray

The tray adds two items to the notification-area icon: **Open Agent Fleet** and **Close Agent Fleet**.

1. Right-click the tray icon.
2. Choose **Open Agent Fleet**. It shows the web UI and starts a closed fleet.
3. Choose **Close Agent Fleet** to stop. It disables the repeating tasks and stops the fleet.
4. To start it again, use the **Agent Fleet** Start Menu shortcut.

Details:

- `Install-Autostart.ps1` adds the tray unless you pass `-NoTray`.
- `Install-FleetTray.ps1` adds the tray to an existing install.
- Remove the tray with `Install-FleetTray.ps1 -Uninstall`.
- The `fleet-install.json` record lives in the install root.
- Linux and macOS keep their existing startup behavior.

## How to set up a worker workspace account

Plan steps run on a worker inside a dedicated, limited account. Follow these steps for each worker that will run plan steps.

1. On the hub, create a dedicated key with no passphrase. The backend must be able to read it while you are signed in.

   ```powershell
   ssh-keygen -t ed25519 -N "" -f "$env:USERPROFILE\.ssh\agentfleet-worker"
   Get-Content "$env:USERPROFILE\.ssh\agentfleet-worker.pub" -Raw
   ```

2. Copy only the `.pub` contents to the worker. Never copy the private half. Keep it on the hub.
3. On the worker, run the workspace script.
   - Windows, in an elevated PowerShell: `Setup-WorkerWorkspace.ps1 -PublicKey '<public key>'`
   - Linux: `sudo bash scripts/setup-worker-workspace.sh agentfleet '<public key>' /home/agentfleet/workspaces`
4. Read the worker's SSH host fingerprint on the worker itself.
   - Windows: `ssh-keygen -lf C:\ProgramData\ssh\ssh_host_ed25519_key.pub`
   - Linux: `sudo ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`
5. In the web UI, open **Config > Machines**. Enter these values for the worker:
   - the SSH host
   - the limited account
   - the private key path on the hub
   - the SHA256 fingerprint from step 4
   - the platform
   - the absolute workspace root. Linux SFTP roots look like `/home/agentfleet/workspaces`. Windows roots start with a `/` before the drive, for example `/C:/ProgramData/AgentFleet/Workspaces` (the folder `Setup-WorkerWorkspace.ps1` creates by default). SFTP (the file transfer part of SSH) reads paths in this form.

You should see: plan steps for that worker run in the workspace folder, and the worker's account cannot read outside it.

## How to set up a Linux or macOS hub

Before you start, install these from their official download pages:

- the .NET 10 SDK
- Node.js 20 or newer, including npm
- Python 3.13 or newer (`python3`)
- Ollama

Then follow these steps.

1. Open a terminal as your normal user. Do not use `sudo`.
2. From the repository root, run `bash scripts/setup-hub.sh`.
3. To pick a model and skip the model download, run `bash scripts/setup-hub.sh --model qwen2.5-coder:7b --skip-model`.
4. To preview the build and configuration actions only, add `--dry-run`.
5. In a non-interactive session, add `--yes` to approve the model download.

You should see: the web UI dependencies and the backend built, and `.env.local` and `fleet.config.json` created.

What the script does not do:

- It does not add package repositories or install system packages.
- It creates `.env.local` and `fleet.config.json` only when they are absent.
- It offers to pull a model only if Ollama is running.
- It never opens a firewall, changes listening addresses, or overwrites existing settings.

For resource sizing and security details, read [security.md](../docs/security.md).

## Common mistakes

- **PowerShell says "running scripts is disabled".** Run the script as `powershell -ExecutionPolicy Bypass -File .\scripts\<name>.ps1`. Or allow scripts for your user once: `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.
- **A script from a zip download is blocked.** Run `Unblock-File .\scripts\*.ps1`.
- **A shell script fails with odd errors.** `setup-worker.sh`, `setup-hub.sh` and `install-autostart.sh` need LF line endings. Git sets this through `.gitattributes`, so check that you did not copy the files by hand.
- **Running a build from an elevated PowerShell.** Run `Setup-Hub.ps1` and all builds from a normal PowerShell. Only the toolchain and worker setup scripts need elevation.
- **Running `setup-hub.sh` with `sudo`.** Run it as your normal user.
- **Giving `Setup-Worker.ps1` a CIDR network, a host name or `LocalSubnet` for `-AllowFrom`.** These are rejected. Give only the hub's private IPv4 address.
- **Putting the worker's private key on the worker.** Only the public key goes to the worker.

Next: [Adding machines](../docs/adding-machines.md), or [Troubleshooting](../docs/troubleshooting.md) when a check fails.
