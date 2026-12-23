# Installing inference engines

> **At a glance**
> - **What this page is for:** letting the fleet find, install and remove the programs that run models.
> - **You need first:** a working fleet. For another machine, an [SSH workspace](configuration.md#worker-workspace) on it.
> - **Off by default:** the fleet installs nothing until you allow it for a machine in the config file.

The fleet looks for four engines on each computer: Strata, Magnitude, Ollama and Junie Local. It can install and remove the first three. Junie Local is only detected, and only on the fleet's own computer.

## Turn it on for one machine

Add this to the machine's entry in `fleet.config.json`, then restart the backend:

```json
"engineInstall": { "enabled": true }
```

The web UI cannot set this. A save from the web UI keeps it, but drops it when the save changes the machine's host or its workspace, so the permission never moves to a computer you did not give it for.

Entries with the same host are one computer. The one that allows installs, then one with a workspace, gives it its name.

## What can be installed where

| Machine | Strata 0.2.41 | Magnitude 0.3.51 | Ollama 0.40.25 | How |
|---|---|---|---|---|
| The fleet's computer, Windows | yes | yes | yes | PowerShell, as the backend's account |
| The fleet's computer, Linux | yes | yes | yes, needs `zstd` | `/bin/sh`, as the backend's account |
| Another machine, Windows | yes | yes | yes | its SSH workspace account |
| Another machine, Linux | yes | yes | yes, needs `zstd` | its SSH workspace account |
| macOS, ARM, or no workspace | no | no | no | the manual steps |

- Strata needs an NVIDIA card. The CUDA 13 files need driver 580.65 or newer and a card with compute capability 7.5 or higher. The CUDA 12 files need driver 576.02 (Windows) or 575.51 (Linux) and compute capability 6.0. For another card, use the manual steps.
- When the backend runs as a Windows service, it does not install on its own computer: the service account's folders are not yours.
- Every engine comes with manual steps: the same files and hashes, as commands to run yourself.

## Where the files go

| What | Windows | Linux |
|---|---|---|
| Engine folder | `%LOCALAPPDATA%\AgentFleet\engines\<engine>` | `~/.local/share/agent-fleet/engines/<engine>` |
| Start Strata | `strata.cmd` in that folder | `strata` in that folder |
| Start Ollama | `app\ollama.exe` | `app/bin/ollama` |
| Magnitude (its own layout) | `~\.magnitude\cli` and `%LOCALAPPDATA%\Programs\Magnitude CLI` | `~/.magnitude/cli` and `~/.magnitude/bin/magnitude` |

The file `fleet-install.txt` in the engine folder is the record of the install. Its account owns all files. Nothing is added to PATH.

**An install does not start the engine.** Start it yourself, from the same account, then add it under **Machines**. On another machine that is the workspace account, which also runs the commands of approved plan steps, so a plan step could change those files. Install by hand under your own account if you do not want that.

## How an install runs

1. The machine is checked: processor, card, driver, free disk (four times the download), and that the engine is not there yet.
2. The backend downloads the files from the engine's GitHub release. The addresses, sizes and SHA-256 hashes are written in the code. A file that differs is deleted.
3. The files are copied to the machine and their hashes are checked again there.
4. They are unpacked. Strata's engine files go through Strata's own offline command, which also checks the maker's signature.
5. The record is written and the archives are deleted.

A job that fails or is cancelled removes what it copied. If that is not possible, for example because the connection broke, the next install does it. The last step cannot be cancelled.

Automatic updates are off: Strata's start file sets `STRATA_NO_AUTO_UPDATE=1` and `STRATA_UPDATE_CHECK=0`, Magnitude is pinned to its version, and the Ollama archive has no updater. Strata still downloads an engine by itself, signed by its maker, when you first use a model family that needs another one.

## Uninstall

An uninstall removes only what the record names. It is refused when there is no record, while the engine runs, and when it finds models inside the install folders. Models and settings are kept, also in `~/.magnitude` and `~/.ollama`.

## Protections

- **Off by default**, and allowed per machine in the file only.
- **A request names a machine, an engine and an action.** A body with any other field is refused, so no address, version, path or argument can come from outside.
- **Only from this computer, and confirmed.** Confirm, start and cancel are answered only on a loopback connection. A start needs a token that works once, for that action, for two minutes.
- **Never beside other work.** No job starts while a plan runs or waits, or during a model lab job, a fit measurement or an Ollama update. None of those start during an install.
- **No system changes.** No firewall, antivirus, UAC, update, service or logon setting is touched, nothing runs as administrator, and the installer opens no port.
- **Logged.** Every confirmation, refusal, start, stage, cancellation and end is in the backend's log.

**When the web UI is open to your network** (`FLEET_WEB_HOST`), it refuses to confirm, start or stop an install, because its server passes requests on and the backend could not tell another computer's click from yours. Put another proxy in front of the web UI and neither can tell, so do not allow installs on a fleet that is reached that way.

## Not tested on real machines

The automated tests use a fake machine and fake files. They check the order of the steps, the refusals, the hashes and the HTTP answers, not the engines. The scripts were checked for syntax, but these were never run for real: a full download, an unpack, an install or uninstall of any engine on Windows or Linux, and the SSH copy of files this large. Try the first install on a machine you can repair by hand.

The HTTP calls are in [http-api.md](http-api.md#engines).
