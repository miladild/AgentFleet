# Getting started

> **At a glance**
> - **What this page is for:** installing the fleet on one computer, asking a first question and looking at a first plan.
> - **Who needs it:** a first-time user. No earlier knowledge is needed.
> - **Time:** about 30 minutes with a small model on a fast connection. Allow an hour or more for the largest model. The model download takes most of the time.
> - **You need first:** a Windows 10 or 11 computer (Linux and macOS have their own steps), 10 to 30 GB of free disk space (see [What you need](#what-you-need)) and an internet connection.
> - **You get:** one computer running the fleet with one model, a first chat answer and a first plan.

This page takes you in a straight line: install, start, first chat, first plan. Each step says what you should see afterwards.

The computer you set up here becomes the [hub](glossary.md#hub): the machine that runs the fleet's backend and web UI. Extra machines ([workers](glossary.md#worker)) come later. See [adding-machines.md](adding-machines.md).

## What you need

- Windows 10 or 11, or Linux or macOS (see [Linux or macOS](#linux-or-macos)).
- Free disk space: about 10 GB for the tools and a 7B model, about 15 GB with a 14B model, and about 30 GB with the largest model the setup script can choose (`qwen3-coder:30b`, a download of about 19 GB). The model you get depends on your graphics card, see [Step 1](#step-1-install-the-tools-and-set-up-the-hub). The model download is also what makes the install take longer than 30 minutes on a slow connection.
- A graphics card with 8 GB or more of memory is best. Without one, a smaller model still works, but more slowly.
- An internet connection for the first setup (packages and the model). Afterwards the fleet works offline, except for web search.

## Choose how to install

| Way | Choose it when | Go to |
|---|---|---|
| Download | You want to use the fleet and not change it | [Install from a download](#install-from-a-download) |
| Source on Windows | You want to change the code | [Step 1](#step-1-install-the-tools-and-set-up-the-hub) |
| Source on Linux or macOS | You want to change the code | [Linux or macOS](#linux-or-macos) |

## Install from a download

1. Install [Node.js 20 or newer](https://nodejs.org).
2. Install [Ollama](https://ollama.com) if this computer will run a model. You do not need .NET or build tools. If you forget Ollama, the web UI tells you.
3. Download the file from the [Releases page](https://github.com/miladild/AgentFleet/releases): `AgentFleet-<version>-win-x64.zip` or the `linux-x64.tar.gz`.
4. Unpack it to a folder where it can stay.
5. Start it:
   - Windows: double-click **Start Agent Fleet.cmd** in that folder. A tray icon stays running.
   - Linux or macOS: run `bash scripts/start-fleet.sh` and keep that terminal open.

You should see: the web UI opens in your browser at <http://localhost:3000>. On the first visit a **Welcome** box points to [the Setup tab](#the-setup-tab). It suggests a model that suits this computer and downloads it with one button.

Common mistake: unpacking into a temporary folder such as Downloads and deleting it later. Unpack to a folder that stays.

Then continue with [step 3](#step-3-ask-something).

To update, stop the fleet, unpack the new version over the old one and start it again. Your settings and conversations are not in the download, so they are kept.

To start it at every logon from that folder, run `.\scripts\Install-Autostart.ps1` (Linux: `bash scripts/install-autostart.sh`).

## Step 1: install the tools and set up the hub

This step is for the source install on Windows. It uses PowerShell. Open PowerShell in the folder you cloned.

1. Open a second PowerShell with **Run as administrator**.
2. In that window, run:

   ```powershell
   .\scripts\Install-FleetToolchains.ps1
   ```

   This installs only fixed winget packages: .NET SDK 10 or newer, Node.js 20 or newer with npm, and Python 3.13 or newer. It does not run project scripts or builds.
3. Close the administrator window.
4. In your normal PowerShell, run:

   ```powershell
   .\scripts\Setup-Hub.ps1
   ```

   It asks before it installs Ollama or downloads a model.

You should see: `Setup-Hub.ps1` finishes without an error. It has done these things:

1. Checked the .NET, Node/npm and Python runtimes, and Ollama.
2. Installed the web UI's packages and built the backend.
3. Created `agent-fleet\.env.local` and `agent-fleet\fleet.config.json`. This machine is the only node.
4. Downloaded a coding model chosen for this computer:
   - `qwen3-coder:30b` (about 19 GB) for an NVIDIA card with 22 GB of memory or more.
   - `qwen2.5-coder:14b` (about 9 GB) for 11 GB or more.
   - `qwen2.5-coder:7b` (about 5 GB) for 6 GB or more. It is also chosen when the computer has 16 GB of RAM or more.
   - `qwen2.5-coder:3b` (about 2 GB) in every other case.

   Only NVIDIA cards are detected (through `nvidia-smi`). With another card, choose the model yourself with `-Model`. On a Mac the shared memory is used instead.
5. Offered to install the `@fleet` VS Code extension.

Common mistake: running `Setup-Hub.ps1`, a build or an agent command as administrator. Never do that. Only the toolchain installer needs administrator rights.

If a runtime is missing, run the administrator installer again. Then open a fresh normal PowerShell and repeat step 1.4. If the fleet already runs as a service or scheduled task, restart it so it loads the updated machine PATH.

To pick another model, use `-Model`, for example `.\scripts\Setup-Hub.ps1 -Model qwen2.5-coder:14b`. `-AuditOnly` checks that the runtimes are visible machine-wide, without administrator rights.

## Linux or macOS

1. Install these from their official download pages:
   - the .NET 10 SDK
   - Node.js 20 or newer, with npm
   - Python 3.13 or newer, with the `python3` command
   - Ollama
2. From the repository root, run the shared setup script:

   ```sh
   bash scripts/setup-hub.sh
   ```

The script checks those runtimes, installs the web UI packages and builds the backend. It creates local config files only if they are absent. It offers to pull the selected coding model. It does not install system packages or change firewall and listening-address settings.

You should see: the script ends without an error. Then go to [step 2](#step-2-start-the-fleet).

Common mistake: starting the hub with a different user than the one that ran setup. Run both as your normal user.

## Step 2: start the fleet

Run:

```powershell
cd agent-fleet
npm run dev
```

This starts the backend on <http://localhost:8000> and the web UI on <http://localhost:3000>. Keep the terminal open. Open <http://localhost:3000> in a browser.

You should see: a panel on the left that shows your machine with a green dot when it is ready.

Common mistake: closing the terminal. That stops the fleet. To have it start by itself, see [Run it all the time](#run-it-all-the-time).

On Linux or macOS, read [security.md](security.md) before you make the hub reachable from another computer.

### The Setup tab

**Config > Setup** is a checklist of everything the fleet needs. It runs the same checks as `Test-Fleet.ps1`, and each check comes with its fix. Where the fleet can do the fix itself, there is a button.

![The Setup tab: this computer's memory and graphics card, three suggested models with Download and use buttons, and a ready mark for each machine](images/setup-checklist.png)

*The Setup tab shows what is ready and what to fix, so you do not need to read logs first.*

The checklist has five groups:

- **This computer:** its memory, graphics card and free disk space, and three models that suit it. The recommended one is marked. **Download and use** downloads one (with a progress bar) and switches this computer's machine to it. A model that is already downloaded has **Use it**.
- **Machines and models:** whether Ollama runs here. **Start Ollama** appears when it is installed but stopped; it is not needed when this computer's machines run on Junie Local, Magnitude or Strata, which keep the graphics card to themselves (see [One engine on the graphics card](configuration.md#one-engine-on-the-graphics-card)). It also shows whether each machine answers and has its model (**Download** when it does not), and the routing model when you have more than one machine, and warns when an Ollama model sits on the graphics card beside such an engine.
- **Code sandbox:** whether `run_sandboxed_code` can run, and a link to its settings. See [tools-and-mcp.md](tools-and-mcp.md#the-sandbox), which covers using Docker on another machine over SSH.
- **Tools:** programs your tools need that are missing (git, Node.js for `npx` servers, `uv` for `uvx` servers), and MCP servers that did not start.
- **Network and security:** whether other computers can reach the fleet. There is no login, so this matters.

Until the fleet can answer, a box above the chat list says what is missing and opens this tab.

## Step 3: ask something

Use the chat page. Type a message in the box at the bottom right and send it.

![The chat page: the machines with their models and status, recent sessions, the project folder box, and the message box](images/chat.png)

*The chat page with four machines. On the left: the **Project folder** box, recent sessions, and under **Nodes** each machine with its model and a status dot (green is ready, grey is turned off). The message box is at the bottom right.*

Click a machine's model name (or **Compare machines** under the list) to compare the machines. Each one shows its graphics card, VRAM and RAM, whether Ollama answers, and every model installed on it with its size. A bar draws each model against that machine's memory, so you can see at once whether it **fits in VRAM**, is **tight**, **spills into RAM** (slower) or is **too big**. The models the fleet uses are marked, and a configured model that the machine does not have is flagged. Config entries that share one Ollama server, such as a vision entry beside a text one, show as one machine. The hub's hardware is read locally. Another machine's is read over its [worker workspace](configuration.md#worker-workspace) SSH account with a few fixed commands (`nvidia-smi` and a memory query). A machine without a workspace shows its hardware as unknown. **Refresh** reads it all again; otherwise hardware readings are kept for 30 minutes.

Try these three messages in order:

1. `What does the % operator do in Python?` You should see a quick answer, with no tools used.
2. `In C:\path\to\your\project, list the files and tell me what this project does.` You should see that it reads your files.
3. `In C:\path\to\your\project, find where <something> is handled.` You should see that it searches your files.

Replace `C:\path\to\your\project` with the real path. The assistant works on the hub machine's own files.

Common mistake: giving a project name or a relative path. Give the full path to the folder.

To avoid typing the path each time, type the project's folder once under **Project folder** on the main page. You can also tell the assistant "work on C:\path\to\your\project" and it sets the folder. Every message then carries it, so "run the tests" or "where is login handled?" work without a path. The chat also offers suggestions for that project. The browser remembers the folder.

Under each answer are a thumbs up and a thumbs down. They are kept with the machine that answered. **Config > Machines** shows the count on each machine, which helps when you decide which model to keep. When you ask how to set something up, the assistant can open the right settings tab for you.

## Step 4: try plan mode

1. Switch **Plan mode** on (in the web UI, at the message box or in the status line, depending on the layout). You can plan with one machine, but an approved plan only runs once a worker has a workspace (see below).
2. Ask for a change, for example:

   > In C:\path\to\your\project, add input validation to the signup form.

You should see: the assistant explores with read-only tools and proposes a [plan](glossary.md#step) as a card. Nothing runs yet.

![A plan card: the goal, the assumptions and the numbered steps with their checks. This one waits for approval: the Approve and run button is at the bottom](images/plan-new.png)

*A plan card, scrolled to the bottom. A plan that waits for you shows an Approve and run button. Read the steps and checks before you approve.*

3. Read the plan.
4. Press **Approve and run**, or tell the assistant what to change.

Running an approved plan needs at least one worker with a [worker workspace](configuration.md#worker-workspace). The steps run there, never in the hub's own folder. On a single machine you can still plan and read the proposed plan. An approved plan then blocks and says why.

Common mistake: approving a plan on a single machine and expecting it to run. Add a worker first. See [adding-machines.md](adding-machines.md).

### What a worker needs before a plan can run on it

A worker needs an SSH server. The workspace scripts (`Setup-WorkerWorkspace.ps1` and `setup-worker-workspace.sh`) stop with "OpenSSH Server (sshd) must already be running" if it is missing. They do not install it and they do not open the firewall. Do this on the worker first:

1. Install and start the SSH server.
   - Windows, in PowerShell as administrator:

     ```powershell
     Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
     Set-Service sshd -StartupType Automatic
     Start-Service sshd
     ```

   - Linux (Debian or Ubuntu):

     ```bash
     sudo apt install openssh-server
     sudo systemctl enable --now ssh
     ```

   You should see: `Get-Service sshd` shows `Running` (Windows), or `systemctl is-active ssh` prints `active` (Linux).
2. Allow TCP port 22 from the hub only, never from every address. The exact firewall commands are in [Install the SSH server on the worker](adding-machines.md#install-the-ssh-server-on-the-worker).
3. Run the workspace script. [adding-machines.md](adding-machines.md#let-plans-run-on-a-worker) lists every step, including the key.

[planning.md](planning.md) explains what happens after you approve.

## Step 5: check that everything is healthy

Run:

```powershell
.\scripts\Test-Fleet.ps1
```

You should see: a list of what passed and what to fix, with the command for each problem.

On Linux or macOS there is no shell version of this script. Open **Config > Setup** in the web UI instead. It runs the same checks.

## Optional: pin something the fleet must remember

1. Open the web UI's **Context** button while a chat is open.
2. Under "Pin something every agent must respect", type a decision, for example "use CommonJS, not ES modules".
3. Press **Pin**.

From then on every agent that continues that work receives it, on any machine, including the steps of a plan running overnight. [context.md](context.md) explains what is recorded.

## Details

### Use it from VS Code

1. Run:

   ```powershell
   .\scripts\Install-VSCodeExtension.ps1
   ```

2. Fully close and reopen VS Code.
3. Type `@fleet hello` in the chat panel, or choose **Agent Fleet · Fleet Router** from the model picker.

Both call your backend and generate with its configured fleet models. Enabled web tools can still contact their configured external services. More in [vscode-fleet/README.md](../vscode-fleet/README.md).

### Measuring what fits

Once things work, open **Config > Machines** and use **Measure context fit**. It finds the largest context size a machine can use without losing much speed. It measures speed only, not coding skill. [model-lab.md](model-lab.md) explains it.

### Run it all the time

On Windows, run:

```powershell
.\scripts\Install-Autostart.ps1
```

This builds the web UI and publishes the backend to the configured install root. Set `AGENT_FLEET_INSTALL_ROOT` or pass `-InstallRoot C:\fleet-test\install`. It registers two scheduled tasks. They start when you log in, start again every five minutes if they are not running, and run as you. It needs no administrator rights. The web UI starts Next.js directly (`next start` on `127.0.0.1`, or on all interfaces with `-WebOnLan`).

- `.\scripts\Deploy-Fleet.ps1` updates the running copy after you change the code.
- `.\scripts\Install-Autostart.ps1 -Uninstall` removes it.
- To run before anyone logs in, use `-Mode Service` from an elevated PowerShell. Read [security.md](security.md) first: a Windows service runs as a different account by default.

On Linux or macOS, after `setup-hub.sh`, run:

```sh
bash scripts/install-autostart.sh
```

It builds the web UI and publishes the backend to `~/.local/share/agent-fleet` (on macOS `~/Library/Application Support/AgentFleet`). It registers two user services that start when you log in and run as you: systemd user units on Linux, launchd agents on macOS. It uses no sudo and changes no firewall.

- Run it again after you change the code to update the running copy.
- `--uninstall` removes the services and leaves your config and conversations in place.
- On Linux, `--at-boot` also starts them at boot, before you log in.
- `--dry-run` shows the unit files and every command without changing anything.
- Logs are in `journalctl --user -u agent-fleet-backend` (Linux) or next to the install (macOS), and in the backend's `logs` folder.

The Linux path was tested on Ubuntu 24.04 (install, reboot, update, `--at-boot`, uninstall). The macOS path follows the same plan but has not been run on a Mac yet.

### The tray icon and the shortcut

On Windows, installation adds an **Agent Fleet** shortcut under the **Agent Fleet** Start Menu folder and an icon in the notification area near the clock. Windows may hide a new icon under the up-arrow. To keep it visible, drag it onto the bar. To add the tray to an existing install, run `.\scripts\Install-FleetTray.ps1` from a lasting scripts folder.

- **Open Agent Fleet**, or a double-click on the icon, opens the web UI and starts the fleet if it is closed.
- **Close Agent Fleet** stops it and exits the tray. If a plan is running or approved, Close asks first. The default is No.
- With the usual scheduled-task installation, Close also disables repeated and logon starts. The fleet stays closed after a reboot until you use the Start Menu shortcut again.
- In service mode, Open and Close start and stop the services.
- `Install-FleetTray.ps1 -DesktopShortcut` adds a Desktop copy. `-Uninstall` removes the tray and shortcuts while keeping the fleet.
- Linux and macOS keep their existing startup behavior.

### Where things live

| What | Where (development run) | Where (installed, default folder) |
|---|---|---|
| Machines, models, tools, settings | `agent-fleet\fleet.config.json` | `<install-root>\backend\fleet.config.json` |
| Plans | `agent-fleet\data\plans\` | `<install-root>\backend\plans\` |
| Conversations and what the fleet remembers (the durable record) | `agent-fleet\data\contexts\` | `<install-root>\backend\contexts\` |
| Logs | `agent-fleet\agent\bin\...\logs\` | `<install-root>\backend\logs\` |

Installed on Linux, the same folders are under `~/.local/share/agent-fleet/backend/`. On macOS they are under `~/Library/Application Support/AgentFleet/backend/`.

The web UI's **Logs** button shows the backend log. **Config** edits machines, tools, MCP servers and how long chats are kept. The theme switch, three small buttons, sets the page to a light theme, the dark one (the default) or your system's setting. The browser remembers the choice.

The chat page has three layouts. Choose one in **Config > Appearance**, which also holds the theme and the look of the live view. The browser remembers each choice.

- **Workbench** (the default): sessions on the left, the chat in the middle, the fleet on the right.
- **Focus**: one reading column, the fleet in a status line at the bottom, sessions in a drawer. Ctrl+K (Cmd+K on a Mac), or the button at the top right, opens a command menu. Type to find a command: a new chat, a panel, a session, the theme or the layout.
- **Inbox**: starts from what needs you: waiting plans, running work, results, then chats.

### If something does not work

Run `.\scripts\Test-Fleet.ps1` first. Then see [troubleshooting.md](troubleshooting.md). Security suites (Norton, McAfee and similar) may hold or quarantine the freshly built backend. See "Antivirus" in the troubleshooting page.

Next: [adding-machines.md](adding-machines.md) to add a worker, or [planning.md](planning.md) to learn how plans run.
