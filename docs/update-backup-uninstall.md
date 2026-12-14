# Update, back up and uninstall

> **At a glance**
> - **What this page is for:** it shows how to update Fleet, what to back up and how to restore it, and how to remove Fleet from the hub and from a worker.
> - **Who needs it:** anyone who runs Fleet for more than a day.
> - **Time:** an update takes about 5 minutes. A backup takes about 5 minutes. An uninstall takes about 10 minutes.
> - **You need first:** a working install. Words such as [hub](glossary.md#hub), [worker](glossary.md#worker) and [plan](glossary.md#plan) are in the glossary.

## Before you start

1. Check that no plan is running or approved. A restart stops a running plan.
2. Know where your install is. See [Where the files are](#where-the-files-are).

## Where the files are

Fleet keeps your data in the **backend folder**. An update does not overwrite it.

| How you run Fleet | Backend folder |
|---|---|
| Download | `backend\` inside the folder you unpacked |
| Windows autostart from source | `<install-root>\backend`. The default install root is `C:\ProgramData\AgentFleet`. |
| Linux autostart | `~/.local/share/agent-fleet/backend` |
| macOS autostart | `~/Library/Application Support/AgentFleet/backend` |
| Source checkout, `npm run dev` | Config in `agent-fleet\fleet.config.json`. Data in `agent-fleet\data\`. |

The full list of stores is in [privacy.md](privacy.md#what-fleet-stores-on-the-hub).

## How to update Fleet

### Update from a download

1. Stop Fleet.
   - If you started it with `Start-Fleet` or **Start Agent Fleet.cmd**, use the tray icon **Close Agent Fleet**, or press Ctrl+C in its terminal.
   - If you used `Install-Autostart.ps1` or `install-autostart.sh` from the download folder, run it again with `-Uninstall` (PowerShell) or `--uninstall` (shell) first.
2. Download the new file from the Releases page.
3. Unpack it over the old folder. The download holds no config, no conversations and no plans, so yours are kept.
4. Start Fleet again with `Start-Fleet`, or run `Install-Autostart.ps1` or `install-autostart.sh` again to register it.

You should see: the web UI opens and your chats and machines are still there.

### Update from source

1. Stop any plan that is running.
2. In the repository folder, run `git pull`.
3. Run the step that matches how you run Fleet.
   - Windows autostart: run `.\scripts\Deploy-Fleet.ps1`. It rebuilds the web UI, publishes the backend, restarts both programs and waits for `/health` to answer. A Windows service needs an elevated PowerShell. Scheduled tasks do not.
   - Linux or macOS autostart: run `bash scripts/install-autostart.sh` again.
   - `npm run dev`: stop it, then start it again. Run `npm install` in `agent-fleet` first when the packages changed.

You should see: the web UI loads and **Logs** shows the new start.

If a script reports a problem, run `Test-Fleet.ps1`. See [troubleshooting.md](troubleshooting.md).

## Back up what matters

Back up before an update you are unsure about, and before you delete anything.

| What | Where | Why |
|---|---|---|
| Configuration | `fleet.config.json` in the backend folder | Your machines, models, tools, MCP servers, limits. |
| Config backups | `fleet.config.json.*.bak` | The last ten saved versions. Optional. |
| Conversation record | The `contexts` folder | Chats and what Fleet remembers. |
| Plans | The `plans` folder | Plans, run logs, reports, frozen tests and baselines. |
| Lab data | The `lab` folder | Fit and benchmark numbers, which you can measure again, and the model lab's datasets and records. Back it up if you want to keep the datasets. They can hold chat text. |
| Worker key | The private key file named in each machine's `workspace.keyPath` | Without it the hub cannot log in to the worker. |
| Your projects | Your own folders | Fleet changes files there. Keep them in Git. |

Not worth backing up: `logs`, and `agentfleet-step-temp` in the temp folder.

### How to make a backup

1. Stop the backend. The conversation record is a SQLite database with extra files (`-wal` and `-shm`). A copy made while Fleet runs can be unreadable.
2. Copy `fleet.config.json`, `contexts` and `plans` to a safe place. Copy `lab` if you want it.
3. Start Fleet again.

You should see: the copy holds `contexts\fleet-context.db` and the `plans` files.

The backup holds your chats and may hold file contents and tool results. It is unencrypted. Store it as carefully as the original.

### How to restore a backup

1. Stop the backend.
2. Copy `fleet.config.json`, `contexts` and `plans` into the backend folder of the new or reset install, and `lab` if you backed it up. Replace what is there.
3. Delete `fleet-context.db-wal` and `fleet-context.db-shm` from the `contexts` folder if your copy was made while Fleet ran.
4. Start Fleet.
5. Open **Config > Machines** and check that every machine is green. Addresses in the config must still be valid on the new network.

You should see: your chats in the Sessions list and your plans in the plans panel.

To go back to an earlier config only, copy one `fleet.config.json.<date>-<time>.bak` over `fleet.config.json` while Fleet is stopped. Remove the date and `.bak` from the name.

## How to uninstall Fleet from the hub

Fleet has no uninstaller program. These steps remove what the scripts added. Do them in this order.

1. Stop any plan. Close Fleet.
   - Windows: tray icon, **Close Agent Fleet**.
2. Remove autostart.
   - Windows: in a normal PowerShell, run `.\scripts\Install-Autostart.ps1 -Uninstall`. It removes the tray icon, the Start Menu shortcut, the `fleet-install.json` record, the two scheduled tasks (`AgentFleetBackend`, `AgentFleetFrontend`) or the two Windows services of the same names, and it stops the programs. A service needs an elevated PowerShell.
   - Linux or macOS: run `bash scripts/install-autostart.sh --uninstall`. It removes the systemd user units or the launchd agents.
   - Linux only: if you used `--at-boot`, run `loginctl disable-linger $USER` to stop user services from starting at boot.
   - To remove only the tray, run `.\scripts\Install-FleetTray.ps1 -Uninstall`. Add `-DesktopShortcut` only if you added it.
3. Remove the VS Code extension, if you installed it. In VS Code, uninstall **Agent Fleet** in the Extensions view. Or run `code --uninstall-extension local.agent-fleet-chat`.
4. Delete the files. Uninstall leaves them on purpose. They hold your config, chats and plans. [Back up](#back-up-what-matters) first if you want to keep them.
   - Delete the install root (see [Where the files are](#where-the-files-are)), or the folder you unpacked, or the repository folder.
   - Delete the sandbox key `~/.ssh/agent-fleet_rsa` if you made one.
   - If you used model lab training, run `rm -rf ~/fleet-modellab` in WSL. The setup script also put `uv` in `~/.local/bin` there. Remove it, and the Python and cache it keeps (`uv python dir` and `uv cache dir` show where), if nothing else uses them.
   - Remove the model lab's models: `ollama list` on the hub and on each machine where you made variants, then `ollama rm` each name that starts with `lab-`.
5. Remove the machine-wide settings you set up for Fleet, if you want to.
   - Remove the `AGENT_FLEET_INSTALL_ROOT` environment variable if you set it.
   - Runtimes installed by `Install-FleetToolchains.ps1` (.NET, Node.js, Python) and Ollama stay. Remove them in Windows **Installed apps** if nothing else needs them.

You should see: no `AgentFleetBackend` task or service, no Agent Fleet icon, and nothing listening on ports 8000 and 3000.

## How to remove Fleet from a worker

Do these steps on the worker. Use only the steps for what you set up.

### Ollama access for the hub

- Windows (`Setup-Worker.ps1`), in an elevated PowerShell:
  1. Remove the firewall rule named `Agent Fleet - Ollama from the hub`: `Get-NetFirewallRule -DisplayName 'Agent Fleet - Ollama from the hub' | Remove-NetFirewallRule`.
  2. Remove the machine-wide `OLLAMA_HOST` variable: `[Environment]::SetEnvironmentVariable('OLLAMA_HOST', $null, 'Machine')`.
  3. Restart Ollama.
  - The script also limited the remote address of other inbound Ollama rules to the hub address. Check your Ollama rules in Windows Firewall if you want the old addresses back.
  - If you used `-KeepAwake`, restore the sleep time in the Windows power settings. The script set the plugged-in sleep and hibernate timeouts to never.
- Linux (`setup-worker.sh`), with sudo:
  1. Delete `/etc/systemd/system/ollama.service.d/fleet.conf`, then run `sudo systemctl daemon-reload` and `sudo systemctl restart ollama`.
  2. Remove the firewall rule. For ufw, run `sudo ufw status numbered`, find the rule with the comment `Agent Fleet: Ollama from the hub` and run `sudo ufw delete <number>`. For firewalld, remove the rich rule that names the hub address with `--remove-rich-rule` and run `sudo firewall-cmd --reload`.
  3. If you used `--wifi-powersave-off`, delete `/etc/NetworkManager/conf.d/wifi-powersave-off.conf`.

### Workspace account

If you ran `Setup-WorkerWorkspace.ps1` or `setup-worker-workspace.sh`:

1. Delete the account.
   - Windows, elevated: `Remove-LocalUser -Name agentfleet`. Use the name you chose. Then delete its profile folder under `C:\Users`.
   - Linux: `sudo userdel -r agentfleet`. Use the name you chose.
2. Delete the workspace root folder. On Windows the default is `<install-root>\Workspaces`. On Linux it is the folder you passed, under the account's home.
3. The scripts do not change the SSH server. Stop and disable it if you installed it only for Fleet.

### On the hub

1. Open **Config > Machines**.
2. Remove the machine, or remove its `workspace` entry.
3. Delete the private key file that the entry named, `workspace.keyPath`.

You should see: the machine is gone from the web UI and the hub cannot log in to the worker.

Ollama and its models stay on the worker. Remove a model with `ollama rm <model>`. Variants that the model lab made there start with `lab-`.

## Updating Ollama


The Setup tab of the Config panel has an **Ollama versions** panel. It lists each distinct Ollama address once, even when machines share it. For each address it shows whether it answers and its version (`GET /api/version` on that machine).

What the buttons do:

- **Check for updates** is the only thing that contacts GitHub.
  - It asks `https://api.github.com/repos/ollama/ollama/releases/latest` once.
  - It sends a generic user agent and no credentials.
  - It reads the tag, the publish date and the SHA-256 that GitHub lists for each file.
  - It keeps the answer in memory. Drafts and pre-releases are ignored.
  - Nothing contacts GitHub at start-up, on a timer, or when the page opens.
- **Update** (per machine) and **Update all** are enabled only when all of these are true:
  - The release has been checked.
  - The machine answers.
  - Its version is older than the release. The panel never downgrades and never reinstalls the same version.
  - An update method is set for the machine.
  - No plan is running or approved.
- A confirmation says that Ollama is restarted on the machine and model use is interrupted.
- Machines are updated one at a time, in the background. A second update cannot start while one runs.
- Each start and finish is written to the log with the machine, the old version and the new one.
- A machine with no update method shows the verified download address, its SHA-256 and the silent install command for its platform. You run it by hand.

How the download is protected:

- The backend builds the download address and file name from the checked release. It never takes them from the request.
- The version must be three plain numbers. The file name must be on a fixed list.
- Nothing runs before the file's SHA-256 equals the one in the release.
- A release that lists no digest for the file is refused.

The `ollamaUpdate` block:

```json
"ollamaUpdate": {
  "method": "ssh-linux",
  "host": "192.0.2.21",
  "port": 22,
  "user": "fleet-updater",
  "keyPath": "C:\\Users\\me\\.ssh\\fleet-updater",
  "hostKey": "SHA256:..."
}
```

| `method` | What it does |
|---|---|
| `none` (default) | The panel only shows the version and the manual steps. |
| `local` | Updates the machine the fleet runs on. **Windows only.** See the steps below. |
| `ssh-linux` | Updates a Linux machine with systemd, over SSH. Needs `host`, `user`, `keyPath` and a pinned `hostKey` (`SHA256:...`). A machine with another key is refused. |

What `local` does, in order:

1. Downloads `OllamaSetup.exe` into a new temporary folder.
2. Checks its SHA-256.
3. Stops the `ollama` and `ollama app` processes.
4. Runs the installer silently (`/SILENT /NORESTART`).
5. Waits up to five minutes for the machine to report the new version. If nothing answers, it starts `ollama serve` hidden.
6. Deletes the temporary folder.

`local` is not offered when the fleet runs as a Windows service. The installer would put Ollama in the service account's profile. Run the fleet as a scheduled task, or update by hand.

Windows machines other than the fleet's own, and macOS, are not updated from the panel. They get the manual steps.

**The `ssh-linux` account.**

- It is not the worker workspace account. That account is deliberately unprivileged. It is refused if it has administrator rights.
- Make a separate account for updates. Allow key login only.
- Give it passwordless sudo for exactly these commands and nothing else. Replace `fleet-updater` and the home folder. The file is always `~/.ollama-update/ollama-linux-amd64.tar.zst`.

```
fleet-updater ALL=(root) NOPASSWD: /usr/bin/true, \
  /usr/bin/systemctl stop ollama, /usr/bin/systemctl start ollama, \
  /usr/bin/rm -rf /usr/lib/ollama, \
  /usr/bin/tar -I zstd -xf /home/fleet-updater/.ollama-update/ollama-linux-amd64.tar.zst -C /usr
```

The machine needs `curl` and `zstd`. The fleet does these steps in order:

1. Checks `sudo -n true`, `curl` and `zstd`.
2. Downloads the file with `curl -fsSL` into `~/.ollama-update` (mode 700).
3. Checks it with `sha256sum -c`.
4. Runs `sudo systemctl stop ollama`.
5. Runs `sudo rm -rf /usr/lib/ollama`.
6. Runs `sudo tar -I zstd -xf <file> -C /usr`.
7. Runs `sudo systemctl start ollama`.
8. Waits for the new version, then removes the file.

More about these steps:

- Each sudo command runs as `sudo -n`. A missing sudo rule fails at once instead of waiting for a password.
- Systemd override files are left alone.
- If a step fails after Ollama was stopped, the fleet tries to start it again. The job says exactly what failed.
- To read the host key fingerprint to pin, run `ssh-keyscan` and `ssh-keygen -lf -` against the machine. Do this on a network you trust.

The block is kept when the Config panel saves the machines. A hand edit applies at start-up.

The settings of a machine are in [configuration.md](configuration.md#nodes). The connections Fleet makes are listed in [privacy.md](privacy.md#connections-that-leave-your-network).

Next: [Privacy](privacy.md), or [Troubleshooting](troubleshooting.md) when an update fails.
