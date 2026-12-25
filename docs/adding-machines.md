# Adding machines

> **At a glance**
> - **What this page is for:** adding a [worker](glossary.md) machine to the fleet, and checking that it works.
> - **Who needs it:** the person who runs the [hub](glossary.md).
> - **Time:** about 20 minutes, plus the model download.
> - **You need first:** a running hub, a second computer on the same network, and administrator rights on that computer.

A fleet is the hub plus any number of workers. A worker is any computer on your network that runs Ollama. The hub sends it work over your network. Everything here is configuration. No code changes are needed.

## How to add a worker machine: the checklist

Do the steps in order. Each step says what you should see afterwards.

1. **Give the worker a fixed address.** In your router, make a DHCP reservation for the worker and for the hub.
   You should see: the same address for each machine after a restart. Why: the worker's firewall allows only the hub's address. If an address changes, the worker drops the hub without a message.
2. **Find the hub's private address.** In the web UI open **Config**, **Machines**, **Add a machine**, then **How do I get another computer ready?**. The command for each system already has the hub's address filled in.
   You should see: a command for Windows and a command for Linux.
3. **Prepare the worker.** Run the setup script on the worker (see [Prepare a Windows worker](#prepare-a-windows-worker) or [Prepare a Linux worker](#prepare-a-linux-worker)).
   You should see: the script ends without an error, and says that Ollama listens on the network.
4. **Restart Ollama on the worker.** Quit Ollama from the tray icon and start it again, or restart the computer.
   You should see: `ollama list` runs on the worker and lists its models (the list may be empty).
5. **Add the machine on the hub.** Use the web UI ([Add it in the web UI](#add-it-in-the-web-ui)) or the script ([Add it with a script](#add-it-with-a-script)). Choose a name, a model and a tier.
   You should see: a card for the machine under **Config**, **Machines**.
6. **Download the model onto the worker.** In the web UI press **Download onto it**. With the script, add `-Pull`.
   You should see: a progress bar. When it ends, the card's dot turns green.
7. **Check that it works.** Follow [Check that it works](#check-that-it-works).
   You should see: a green dot for the machine and a passing `Test-Fleet.ps1`.
8. **Optional: let plans run on it.** Chat needs only Ollama. Plan steps also need a worker workspace. See [Let plans run on a worker](#let-plans-run-on-a-worker).
   You should see: a workspace entry on the machine's card. This step needs an SSH server on the worker first. See [Install the SSH server on the worker](#install-the-ssh-server-on-the-worker).

### Prepare a Windows worker

On the worker, open PowerShell as administrator (Run as administrator). Use a clone of this repository, or copy the `scripts` folder over. Then run:

```powershell
.\scripts\Setup-Worker.ps1 -AllowFrom <hub-private-ip>
```

Replace `<hub-private-ip>` with the hub's private IPv4 address before you run it (10.x, 172.16 to 172.31.x or 192.168.x). Addresses in the documentation range 192.0.2.x are refused.

The `-AllowFrom` value is required. The script rejects subnet ranges, host names, wildcards and `LocalSubnet`.

The script does these things:

- Installs Ollama if it is missing.
- Makes Ollama listen on the network.
- Adds a firewall rule for that exact peer.
- Narrows Ollama's own inbound rules to the same peer.

It also requires Windows Firewall to be on, with a block-by-default inbound policy. It refuses broader port rules instead of changing unrelated firewall entries.

Options:

- `-KeepAwake`: the machine does not sleep.
- `-DryRun`: shows what the script would do, and changes nothing.
- `-InstallToolchains`: for a coding worker, installs the common .NET, Node.js and Python runtimes for the whole machine. It installs fixed packages only and does not run project code. Check project-pinned versions separately. Extra SDK versions may be needed.

### Prepare a Linux worker

```bash
sudo ./scripts/setup-worker.sh --allow-from <hub-private-ip>
```

Replace `<hub-private-ip>` with the hub's private IPv4 address. The script rejects CIDR networks, host names, wildcards and whole-subnet rules.

The script does these things:

- Installs Ollama with the official installer if it is missing.
- Adds a systemd setting so Ollama listens on the network.
- Opens the port in `ufw` or `firewalld` for that exact address.

For a real run, one of those firewalls must already be active. The script does not install or enable a firewall. It requires UFW's default incoming policy to be deny or reject. It refuses existing broader rules for the Ollama port. For firewalld it checks active zones, services, ports and rules first.

Options:

- `--yes`: approves the Ollama installer when the script has no interactive terminal.
- `--wifi-powersave-off`: turns off Wi-Fi power saving.
- `--dry-run`: shows the planned changes, and does not check or change firewall state.

Install the project runtimes from the distribution's trusted package sources. Verify their pinned versions from the dedicated workspace account before you run plans. This worker setup does not change package repositories.

### Prepare a worker by hand

Use this if you do not want to run scripts. The scripts do only these three things:

1. Install Ollama.
2. Set the environment variable `OLLAMA_HOST` to `0.0.0.0:11434`, then restart Ollama.
3. Allow TCP port 11434 through the machine's firewall from the hub's address only.

### Add it with a script

On the hub:

```powershell
.\scripts\Add-FleetNode.ps1 -Name worker1 -Address 192.0.2.11 -Model qwen2.5-coder:7b -Tier standard -Pull
```

- `-Address` can be the plain address. `:11434` and `/v1` are added for you.
- `-Pull` downloads the model onto the worker over the network. You do not log in there.
- `-Vision` marks it as a vision node. `-VisionMode` sets its mode: `off`, `ondemand` (the default) or `always`.
- `-Fallback` makes it the fallback.
- With two or more text nodes, the script also makes sure the small routing model is installed on the fallback node.

The script checks that the worker answers and has the model before it changes anything. If the backend is running, the script adds the node through the backend, which validates the change. Otherwise it edits `fleet.config.json` directly.

You should see: the new machine is used at once. There is no restart. If the backend was stopped, it reads the machine when it starts.

### Add it in the web UI

1. Open **Config**, then the **Machines** tab, then **Add a machine**.
2. Type the address. An IP address or a name is enough.
3. Press **Connect**. If nothing answers, the panel says what to check.
4. Click one of the models it lists. If the machine has no models, or lacks the one you want, type the model name and press **Download onto it**. A progress bar follows the download. The download carries on if you close the panel.
5. Choose a role.
6. Press **Add and save**.

You should see: a card for the machine with a status dot.

![The Machines tab of Config: one card per machine with its name, role, model, a status dot, and Edit and Remove links](images/machines-panel.png)

*The Machines tab after the machines are added.*

The dot means:

- Green: ready.
- Amber: reachable, but not ready. Most often the model is missing, and the card has a **Download** button for it. Point at the dot to read the reason.
- Red: unreachable.

**Edit** on a card opens its address, its model and a **Check and list models** button. Changing a machine's role, model or address, removing one, or changing the fallback applies when you save. There is no restart.

With two or more machines, the **Routing** tab offers to download the small routing model onto the fallback machine. The **Setup** tab lists anything still missing on any machine.

![The Routing tab of Config: the small routing model that picks a machine, and a button to download it onto the fallback machine](images/routing-tab.png)

*The Routing tab names the small model that picks the machine for each message.*

## Check that it works

1. On the hub, run:

   ```powershell
   .\scripts\Test-Fleet.ps1
   .\scripts\Get-FleetModels.ps1      # every model on every machine
   ```

   You should see: each machine answers, and `Get-FleetModels.ps1` lists the model you added.
2. Open the web UI. Look at the **Nodes** list on the left.
   You should see: a green dot next to the new machine. The hub checks every machine every 10 seconds, so wait up to 10 seconds.

![The chat page, whose Nodes list on the left shows each machine with its model and a status dot](images/chat.png)

*Under **Nodes**, each machine has its model on the right and a dot on the left. Green is ready, amber is reachable but not ready (usually the model is missing), red is unreachable, and grey is turned off (here the vision machine).*

3. Send a short chat message that your tier should handle.
   You should see: an answer, and the machine's name in the chat's activity.

If a dot is not green, go to [Keep it reliable](#keep-it-reliable) and [troubleshooting.md](troubleshooting.md).

## Let plans run on a worker

Chat needs only Ollama on a worker. Plan steps also need a **worker workspace**. This is:

- An SSH login to a dedicated, limited account on the worker.
- A folder on the worker where each step gets its own copy of the project.

The workspace scripts refuse to run until an SSH server is running on the worker. They do not install it, start it or change the firewall. Do the steps below in order.

### Install the SSH server on the worker

Do this on the worker, before anything else in this section.

**Windows worker.** Open PowerShell as administrator.

1. Install OpenSSH Server:

   ```powershell
   Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
   ```

   You should see: `State : Installed` (or `RestartNeeded : False`) in the output.
2. Start it, and start it again at every boot:

   ```powershell
   Set-Service sshd -StartupType Automatic
   Start-Service sshd
   ```

   You should see: `Get-Service sshd` shows `Running`.
3. Allow TCP port 22 from the hub only. The installer may have made a rule that allows every address. Narrow it to the hub, or make one if it is missing:

   ```powershell
   if (Get-NetFirewallRule -Name OpenSSH-Server-In-TCP -ErrorAction SilentlyContinue) {
       Set-NetFirewallRule -Name OpenSSH-Server-In-TCP -RemoteAddress <hub-private-ip>
   } else {
       New-NetFirewallRule -Name OpenSSH-Server-In-TCP -DisplayName 'OpenSSH Server (hub only)' `
           -Direction Inbound -Protocol TCP -LocalPort 22 -Action Allow -RemoteAddress <hub-private-ip>
   }
   ```

   You should see: `(Get-NetFirewallRule -Name OpenSSH-Server-In-TCP | Get-NetFirewallAddressFilter).RemoteAddress` prints the hub's address and nothing else. Check that no other enabled inbound rule opens port 22 to all addresses.

**Linux worker.**

1. Install and start the server. On Debian or Ubuntu:

   ```bash
   sudo apt install openssh-server
   sudo systemctl enable --now ssh
   ```

   You should see: `systemctl is-active ssh` prints `active`. The workspace script checks the service named `ssh`. On a distribution that names it `sshd`, the script stops with a message. Make `ssh` an alias of the real service, or ask for help in an issue.
2. Allow TCP port 22 from the hub only. With `ufw`:

   ```bash
   sudo ufw allow from <hub-private-ip> to any port 22 proto tcp
   ```

   With `firewalld`:

   ```bash
   sudo firewall-cmd --permanent --add-rich-rule='rule family="ipv4" source address="<hub-private-ip>" port port="22" protocol="tcp" accept'
   sudo firewall-cmd --reload
   ```

   You should see: the rule in `sudo ufw status` or `sudo firewall-cmd --list-rich-rules`.

Replace `<hub-private-ip>` with the hub's private address (the same one you gave `Setup-Worker`). **Warning:** if you manage the worker over SSH from another computer, a hub-only rule shuts that computer out. Work at the worker's own keyboard, or also allow your own address.

### Create the workspace account and enter its details

1. On the hub, create a key with no passphrase. The backend must be able to read it while it runs.

   ```powershell
   ssh-keygen -t ed25519 -N "" -f "$env:USERPROFILE\.ssh\agentfleet-worker"
   Get-Content "$env:USERPROFILE\.ssh\agentfleet-worker.pub" -Raw
   ```

   You should see: one line that starts with `ssh-ed25519`. This is the public key.
2. On the worker, run the workspace script with the public key. Never pass the private key.
   - Windows, in an elevated PowerShell: `.\scripts\Setup-WorkerWorkspace.ps1 -PublicKey '<public key>'`
   - Linux: `sudo bash scripts/setup-worker-workspace.sh agentfleet '<public key>' /home/agentfleet/workspaces`

   You should see: the script ends without an error. Add `-DryRun` (Windows) or `--dry-run` as the fourth argument (Linux) first to preview. If it says that sshd must already be running, go back to the SSH server steps.
3. Read the worker's SSH host fingerprint on the worker itself.
   - Windows: `ssh-keygen -lf C:\ProgramData\ssh\ssh_host_ed25519_key.pub`
   - Linux: `sudo ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub`

   You should see: a line with `SHA256:...`.
4. On the hub, open **Config > Machines**, and enter the worker's workspace: the SSH host, the account (`agentfleet`), the private key path on the hub, the fingerprint, the platform and the workspace root (for example `/home/agentfleet/workspaces` on Linux or `/C:/ProgramData/AgentFleet/Workspaces` on Windows: note the `/` before the drive).

   You should see: the workspace entry on the machine's card.

[configuration.md](configuration.md#worker-workspace) lists the fields. [security.md](security.md#worker-plan-workspaces) says what the account can and cannot reach.

### Check what the agent account can run

The account sees less than you do when you log in. Check three things as that account, over SSH, the way the fleet connects.

1. **Its tools are on its PATH.** On Linux run `ssh <account>@<worker> 'command -v node npm git'`.
   You should see: a path for each of the three tools.
   Why this can fail: a command run over SSH does not read login files. A Node.js installed for one user (with a version manager, or unpacked in the home folder) is invisible until its PATH line sits at the very top of `~/.bashrc`, above the line that says "if not running interactively". Without it a step fails with "node: command not found" and the step is parked.
2. **PowerShell may run npm's script (Windows).** Run `Get-ExecutionPolicy -List`.
   You should see: a policy such as `RemoteSigned`.
   Why this can fail: with every scope `Undefined`, Windows uses `Restricted`. A check such as `npm test` then fails with "running scripts is disabled on this system", because npm starts through a script file. A policy of `RemoteSigned` for the account (or for the machine) fixes it. For the account only, run as that account `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`. The fleet never changes this setting itself. It moves a blocked check to `cmd` on its own, but setting it once saves a wasted round.
3. **It can write where plans are staged.** Create and delete a file under the workspace root. Run a small script there.
   You should see: both work.
   Why this can fail: a Linux root on a mount marked `noexec` cannot run scripts. A project script keeps its right to run when it is staged on a Linux worker. That means a file that starts with `#!`, or any file with the execute bit when the hub is Linux or macOS. So `./gradlew` and `scripts/check.sh` work as written. Every other file arrives as a plain file.

Also check the runtimes your projects need in the same session: `node --version`, `dotnet --version`, `python --version`. The fleet parks a step whose check needs a runtime the worker lacks, and says which worker it is.

## Keep it reliable

A machine that is red in the morning is almost always one of these:

1. **Its address changed.** Home routers hand out addresses that can change. If the worker's firewall allows only the hub's address and the hub's address changes, the worker silently drops the hub. Give the hub, and each worker, a fixed address: a DHCP reservation in your router. `Test-Fleet.ps1` prints the address the hub uses to reach the others. The backend log says when it changes.
2. **It went to sleep, or its Wi-Fi did.** Use a wired connection where you can. On Windows use `-KeepAwake`. On Linux use `--wifi-powersave-off`.
3. **Ollama stopped.** Run `ollama list` on that machine.

More in [troubleshooting.md](troubleshooting.md).

## Details

### Which machine gets which job

Each machine ("node") has a **tier** that says what kind of work it should get:

| Tier | Meant for | A typical model |
|---|---|---|
| `heavy` | Hard problems, design, and all planning. Your strongest machine. | `qwen3-coder:30b`, or the biggest that fits |
| `standard` | Ordinary coding: bug fixes, small features, and most plan steps | `qwen2.5-coder:7b` to `14b` |
| `light` | Quick questions and trivial edits | `llama3.2:3b`, `qwen2.5-coder:3b` |

You can leave a tier empty. With only one text node, routing is skipped entirely. With two, requests go to one or the other. You can also have several machines in one tier. The first one that is ready gets the work.

Exactly one node is the **fallback**. It does these things:

- Answers when routing fails.
- Continues a conversation that is in the middle of a tool call, when a `light` machine made the call or the backend was restarted meanwhile. Otherwise the result goes back to the machine that asked for it, which has read the conversation already.
- Stands in when another machine is down.
- Does the routing itself, with a small model.

Make it your most reliable machine.

### Vision machines

A node can be a **vision** node. It reads screenshots and images, for example with `qwen2.5vl:7b`. It is used only when a message contains an image. A vision node has a mode that says when its model is loaded:

- **On demand** (the default): the model loads when an image arrives, and leaves when the machine is idle. The first image waits for the model to load. Nothing holds the model's graphics memory while no images come.
- **Always ready**: the model is kept loaded. Images are answered at once. The model's graphics memory is held the whole time.
- **Off**: nothing contacts the machine. The node stays in the configuration. An image in a chat gets a note that vision is turned off.

On a fresh network, start with on demand. Choose always ready when images are frequent and the first answer must not wait, or when the machine has graphics memory to spare. Choose off when the machine is needed for other work for now. A change of mode applies at once, with no restart.

#### Changing a vision machine's mode

In **Config**, the **Vision machine** choice on a vision node's card sets its mode. From a terminal on the hub:

```powershell
.\scripts\Set-FleetVision.ps1                  # shows the current mode
.\scripts\Set-FleetVision.ps1 -Mode always     # off, ondemand or always
```

Pass `-Node <name>` when the fleet has more than one vision machine. The script saves through the running backend. It refuses the change, and says so, if someone else changed the configuration in the meantime.

### Hub mode

The **Hub mode** switch in the web UI decides how freely the hub's strongest model is used.

- **Conservative** keeps it for complex work and leaves your GPU free for other things.
- **Aggressive** lets it take ordinary requests too. This suits the night, when you are not using the machine.

In a plan the mode decides how much the hub's model helps:

| | Conservative | Aggressive |
|---|---|---|
| Writes a step that the workers could not finish | One last try, after the workers have used up all their tries | From the second rung of the [repair ladder](plan-runs-reference.md#the-repair-ladder) |
| Takes over when a worker's model fails | As the one last try, once the model has been gone for ten minutes ([`modelWaitMinutes`](configuration.md#limits)) | Yes, at once |
| Writes steps of the `heavy` tier | When [`plan.heavyStepsOnHub`](configuration.md#plan) is on (off by default) | Yes |
| Reviews steps, writes tests, repairs broken checks | No | Yes |

The last try is described in [The hub's last try](plan-runs-reference.md#the-hubs-last-try). A plan or step whose recovery is **worker only** never uses the hub, in either mode.

### Choosing models

Start small and go up. A model that fits in graphics memory runs many times faster than one that spills into system RAM.

As a rough guide, a 4-bit quantized model needs about 0.6 GB per billion parameters plus some working space. A 7B model wants about 5 to 6 GB. A 30B model wants about 20 GB. Ollama's default downloads are already 4-bit.

`ollama pull <name>` downloads a model. The [Ollama library](https://ollama.com/library) lists what exists. Models that handle tool calls well matter more for this fleet than raw size, so prefer ones labelled for coding and tools.

Next: [Configuration](configuration.md) for per-machine limits, or [Troubleshooting](troubleshooting.md) if a machine is not green.
