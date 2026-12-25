# Troubleshooting

> **At a glance**
> - **What this page is for:** finding the cause of a problem and the fix, one card per problem.
> - **Who needs it:** anyone whose fleet does not work as expected.
> - **Time:** 2 to 10 minutes per problem.
> - **You need first:** a fleet you have already tried to install or start. See [getting-started.md](getting-started.md).

Every problem here is a card with four lines: **Symptom**, **Cause**, **Fix** and **You should see**. The cards are grouped by when the problem happens: install, start, chat, plan, machines.

## Check these two places first

1. Open the web UI's **Config > Setup** tab. It checks this computer, every machine, the sandbox, the tools and the network. It says what to do about each problem and has a button for fixes it can make itself (downloading a model, starting Ollama).
2. On Windows, from a terminal, run `.\scripts\Test-Fleet.ps1`. It checks the same things and also the VS Code extension. On Linux or macOS there is no shell version of this script, so use the **Config > Setup** tab, which runs the same checks.

The web UI's **Logs** button shows the backend's log live. Terms such as [step](glossary.md#step), [park](glossary.md#park) and [check](glossary.md#check) are in the [glossary](glossary.md).

## Find your symptom

Install and start:

- [The backend is stopped by antivirus or hangs after a build](#antivirus-holds-the-backend)
- [The backend will not start](#the-backend-will-not-start)
- [The old settings are still in use after a restart](#old-settings-after-restarting-the-backend-task)
- [The fleet stopped and did not come back](#the-fleet-stopped-and-did-not-come-back)
- [It works in a terminal but not as a Windows service](#it-works-in-a-terminal-but-not-as-a-service)
- [The page says "This page couldn't load" or has no styling](#the-page-has-no-styling-or-will-not-load)
- [The tray icon is missing](#the-tray-icon-is-missing)
- [Close did not stop everything](#close-did-not-stop-everything)
- [The fleet starts again after Close](#the-fleet-starts-again-after-close)
- [The first start of a download is slow](#the-first-start-of-a-download-is-slow)

Chat:

- ["Refused: the fleet only answers requests addressed to..."](#refused-the-fleet-only-answers-requests-addressed-to)
- [`fetch failed` or a stream error](#fetch-failed-or-a-stream-error)
- [An image gets a note that the vision machine is turned off](#an-image-gets-a-vision-machine-is-turned-off-note)
- [Nothing happens for minutes](#nothing-happens-for-minutes)
- [The hub's large model stays loaded all day](#the-hubs-large-model-stays-loaded-all-day)
- [A file ends with "[the rest was removed ...]"](#a-file-ends-with-the-rest-was-removed)
- [A file called `nul` appears in a Linux worker's project](#a-file-called-nul-appears-on-a-linux-worker)
- [A small model writes nothing for minutes](#a-small-model-writes-nothing-for-minutes)
- [HTTP 500: "The fleet hit an internal error"](#http-500-the-fleet-hit-an-internal-error)
- [The model forgets the task or ignores the tools](#the-model-forgets-the-task-or-ignores-the-tools)
- [The model says it cannot do something a tool can](#the-model-says-it-cannot-do-something-a-tool-can)
- [A tool call failed with a message](#a-tool-call-failed-with-a-message)
- [`run_sandboxed_code` is missing](#run_sandboxed_code-is-missing)
- [An MCP server's tools are missing](#an-mcp-servers-tools-are-missing)
- [`web_search` returns nothing](#web_search-returns-nothing)
- [The code sandbox test fails](#the-code-sandbox-test-fails)
- [`@fleet` does nothing in VS Code](#vs-code-fleet-does-nothing)

Plan:

- [The plan is blocked with a parked step](#the-plan-is-blocked-with-a-parked-step)
- ["Waiting ... before retrying" in the run log](#waiting--before-retrying-in-the-run-log)
- ["The check was changed" in the run log](#the-check-was-changed-in-the-run-log)
- ["The fleet could not change it by itself"](#a-step-stopped-with-the-fleet-could-not-change-it-by-itself)
- [A step is parked with cause `no-change`](#a-step-is-parked-with-cause-no-change)
- [A step is parked with cause `review`](#a-step-is-parked-with-cause-review)
- [A step is parked with cause `test-suspect`](#a-step-is-parked-with-cause-test-suspect)
- [A step is parked with cause `no-model-call`](#a-step-is-parked-with-cause-no-model-call)
- [A round on a slow machine is cut short](#a-round-on-a-slow-machine-is-cut-short)
- ["sshd must already be running"](#the-workspace-script-says-sshd-must-already-be-running)
- ["Worker workspace unavailable ..."](#worker-workspace-unavailable)
- ["Blocked by unattended plan policy"](#blocked-by-unattended-plan-policy)
- ["running scripts is disabled on this system"](#a-check-fails-with-running-scripts-is-disabled-on-this-system)
- ["is not recognized" or "command not found"](#a-step-failed-because-the-machine-lacks-something)
- ["The plan was NOT saved"](#the-plan-was-sent-back-while-planning)
- [A check hangs](#a-check-hangs)
- [A step fails again and again on the same test error](#a-step-fails-again-and-again-on-the-same-test-error)
- [A step finished but a check that passed before now fails](#a-step-finished-but-an-earlier-check-now-fails)
- [Files appeared in the project after a test run](#files-appeared-in-the-project-after-a-test-run)
- [I did not hear about a parked step](#i-did-not-hear-about-a-parked-step)
- [The plan has no diagram](#the-plan-has-no-diagram)
- [Planning is slow](#planning-is-slow)

Machines:

- [A machine is red](#a-machine-is-red)
- [A machine is red at night and green in the morning](#a-machine-is-red-at-night-and-green-in-the-morning)
- [Windows firewall rules from Ollama's installer](#windows-firewall-rules-from-ollamas-installer)

## Install and start

### Antivirus holds the backend

- **Symptom:** the backend starts but does not answer some requests, setup steps stall, or the backend hangs or vanishes right after it is built or published.
- **Cause:** the backend is a program you built yourself. It is unsigned and new to your antivirus. It starts other programs and talks to the network, which security suites watch for. Norton in particular has stopped or held it more than once during development.
- **Fix:** look in your antivirus's history or quarantine and restore the backend. Add an exclusion for the repository folder and for the install folder (`<install-root>`). Do the same for a worker's Ollama folder if a worker behaves oddly.
- **You should see:** the backend answers on <http://localhost:8000/health>.

### The first start of a download is slow

- **Symptom:** after unpacking a release, the web UI takes a minute or more to answer on the first start.
- **Cause:** the release's web UI is about 11,000 small files. The scanner may look at each one before it runs. Later starts take a few seconds.
- **Fix:** wait for the first start to finish. If it stalls, add an exclusion for the folder you unpacked to.
- **You should see:** the web UI answers at <http://localhost:3000>.

### The backend will not start

- **Symptom:** the web UI shows no machines, or the backend exits at once.
- **Cause:** one of these:
  - `fleet.config.json` is invalid. The message names the problem.
  - Port 8000 is in use by something else or an old copy. Check with `Get-NetTCPConnection -LocalPort 8000`.
  - A node URL is not an Ollama address. It must look like `http://host:11434/v1`.
- **Fix:** read the end of the log (`logs\agent-<date>.log` next to the program), or run the backend in a terminal with `npm run dev:agent`. Fix the named cause.
- **You should see:** the backend stays running and the web UI lists your machines.

### Old settings after restarting the backend task

- **Symptom:** after you restart the backend task, the old settings are still in use.
- **Cause:** `Stop-ScheduledTask` stops the task's shell but can leave the previous `AgentFleet.exe` running and listening on the port. The new instance fails and the log shows "address already in use". The old one keeps answering `/health` with `ok`, so the check looks fine.
- **Fix:** stop the task, stop the `AgentFleet.exe` whose path is the install's backend folder, then start the task:

  ```powershell
  Stop-ScheduledTask AgentFleetBackend
  Get-Process AgentFleet | Where-Object Path -eq '<install-root>\backend\AgentFleet.exe' | Stop-Process
  Start-ScheduledTask AgentFleetBackend
  ```

  `scripts\Deploy-Fleet.ps1` already does this.
- **You should see:** the process start time changed and `/health` answers.

### The fleet stopped and did not come back

- **Symptom:** the backend or web UI is not running.
- **Cause:** the two scheduled tasks start at your logon and again every five minutes while they are not running. A backend or web UI that was stopped, crashed or gave up (its port still held, its disk not yet mounted) is started again within five minutes, as long as you are logged in. A task is switched off while `Deploy-Fleet.ps1` replaces it and on again afterwards. After a reboot nothing starts until you log in. See [security.md](security.md) before you change that.
- **Fix:** run `Get-ScheduledTask AgentFleetBackend, AgentFleetFrontend`. The state should be `Running` or `Ready`, not `Disabled`. A running task can show the last result `0x800710E0`. That is the repeat being ignored because the task is already running, not an error. An older install gets the repeat by running `.\scripts\Install-Autostart.ps1 -SkipBuild` again.
- **You should see:** both tasks `Running` or `Ready`.

### It works in a terminal but not as a service

- **Symptom:** the fleet runs fine in a terminal but not as a Windows service.
- **Cause:** the service's account is different from yours. It has a different user profile, different environment variables and a different `PATH`.
- **Fix:** use the scheduled-task install, which runs as you: `.\scripts\Install-Autostart.ps1`.
- **You should see:** the fleet starts at logon and uses your settings.

### The page has no styling or will not load

- **Symptom:** the browser shows Next.js's generic "This page couldn't load" page, or the page has no styling.
- **Cause:** a successful response from `/` only means the server returned HTML. Check whether `/_next/static/...` files return 404 in the browser console. That points to a missing or mixed web build, not a stopped backend. Development and production must use separate output directories: `scripts/serve.mjs dev` and Playwright use `.next-dev`, and production uses `.next`.
- **Fix:** if you run `next dev` directly, set `NEXT_DIST_DIR=.next-dev`. To restore the production UI, run `npm run build` from `agent-fleet`, then restart the web UI process or service. The backend does not need a restart.
- **You should see:** the page loads with its styling.

### The tray icon is missing

- **Symptom:** no Agent Fleet icon near the clock (Windows).
- **Cause:** Windows may hide a new notification-area icon under the up-arrow. When the fleet is closed, a tray launch at logon exits silently.
- **Fix:** drag the icon from the up-arrow onto the bar. To start the fleet again, use the **Agent Fleet** Start Menu shortcut. If the shortcut is missing, run `scripts\Install-FleetTray.ps1` from a lasting scripts folder. `-DryRun` previews what it adds. The tray and shortcut are Windows-only.
- **You should see:** the icon on the bar and the shortcut in the Start Menu.

For contributors: before you run the tray's Windows integration check, add an antivirus exclusion for its fixed fixture folder `C:\fleet-test-tray`. The check prints "Antivirus exclusion needed for this folder before running", refuses to reuse an existing folder and removes its fixture folder when finished. It does not change antivirus settings.

### Close did not stop everything

- **Symptom:** after **Close Agent Fleet**, parts of the fleet still run.
- **Cause:** if the confirmation for a running or approved plan was answered No, nothing was stopped. Close acts on the install recorded in `<install-root>\fleet-install.json`. If you have more than one install, it may have acted on another. It stops that install's backend and production web processes. A separate development session is closed from its own terminal.
- **Fix:** answer Yes at the confirmation, or check the root and the task or service names in `fleet-install.json`. Close a development session from its own terminal.
- **You should see:** the processes of that install stopped.

### The fleet starts again after Close

- **Symptom:** the fleet is running again after you closed it.
- **Cause:** in a scheduled-task install, Close disables both fleet tasks before it stops them. A later install or update can enable those tasks again. The record in `fleet-install.json` may name the wrong tasks.
- **Fix:** check that `fleet-install.json` names the tasks for the install you closed. If it is out of date, rerun `Install-FleetTray.ps1` with the correct `-InstallRoot`, `-BackendName` and `-FrontendName`. The tray's own logon task can stay enabled: it exits silently while both fleet tasks are disabled. In service mode, Close stops the services and their configured boot behavior still applies.
- **You should see:** the fleet stays closed until you open it.

## Chat

### Refused: the fleet only answers requests addressed to...

- **Symptom:** the message "Refused: the fleet only answers requests addressed to...".
- **Cause:** you reached the backend by a host name it does not know.
- **Fix:** use `localhost` or an IP address, or list the name in `FLEET_ALLOWED_HOSTS`.
- **You should see:** the chat answers.

### `fetch failed` or a stream error

- **Symptom:** a chat request ends with `fetch failed` or a stream error.
- **Cause:** the machine that was chosen is unreachable. Requests for a down machine normally go to the fallback node, but a vision request has no fallback, because nothing else can read images.
- **Fix:** check the machine panel on the left. See [A machine is red](#a-machine-is-red).
- **You should see:** the machine green and the request answered.

### An image gets a vision machine is turned off note

- **Symptom:** an image gets a note that the vision machine is turned off.
- **Cause:** its `visionMode` is `off`, so nothing contacts it.
- **Fix:** set `visionMode` to `ondemand` under Machines, or run `Set-FleetVision.ps1`.
- **You should see:** the next image uses the vision machine. The first image after an idle spell takes a few seconds while the model loads.

### Nothing happens for minutes

- **Symptom:** a request runs for minutes with no answer. Planning can also be slow for the same reason, because it runs on your strongest model.
- **Cause:** the model may be spilling out of graphics memory. A model bigger than your card's memory can be ten times slower. A second cause: something other than the fleet loaded the model. On a new Ollama version the default window is the model's maximum, and any program that asks without a size gets it. Every change of size makes Ollama reload the model, which takes 10 to 25 seconds.
- **Fix:** run `ollama ps` on that machine. The `CONTEXT` column is the size the fleet asked for. A `PROCESSOR` split such as `20%/80% CPU/GPU` means the model did not fit. Lower that machine's `contextLength` ([configuration.md](configuration.md#nodes)) or use a smaller model. If `CONTEXT` shows a huge number such as 262144 with only part of the model on the GPU, set `OLLAMA_CONTEXT_LENGTH=32768` in that machine's Ollama environment and restart Ollama. The fleet always asks for a size, and its own health checks ask at the size already loaded.
- **You should see:** `ollama ps` shows the model fully on the GPU at the size the fleet asked for. A machine that times out rests for ten minutes (the Setup tab says so) while the fallback answers.

### The hub's large model stays loaded all day

- **Symptom:** the hub's large model stays loaded all day and slows the computer it runs on.
- **Cause:** a routine health check never loads the hub's own model (the node marked as the fallback). It asks only while the model is loaded anyway, or when a plan asks after an outage. If `ollama ps` still shows the hub model with nobody using it, something else is asking it: another program, or a fleet backend from an older build.
- **Fix:** find and stop the other program or the older backend. Ollama unloads a model after five minutes unused. `OLLAMA_KEEP_ALIVE` changes that.
- **You should see:** `ollama ps` no longer lists the model after the idle time.

### A file ends with the rest was removed

- **Symptom:** a file the model wrote ends with "[the rest was removed to keep this conversation inside the model's window]".
- **Cause:** that text stands in for old tool output the fleet shortened when a conversation outgrew the model's window. A small model can copy it into a file. The fleet refuses a write that contains the text. It does not change the calls the model sees in its own history, because a model copies their shape. It leaves out the oldest calls and their results instead.
- **Fix:** if you still see the text, the conversation is too long for that machine's window. Raise its `contextLength` or use a model with a longer window.
- **You should see:** files without that text.

### A file called nul appears on a Linux worker

- **Symptom:** a file called `nul` (or `con`, `aux`, `prn`, `com1`, `lpt1`) appears in a Linux worker's project.
- **Cause:** the model ran a Windows command such as `> nul` on Linux. A Windows hub cannot hold such a file, so it stays on the worker and is not synced.
- **Fix:** none is needed. It does no harm and goes with the workspace.
- **You should see:** the plan runs on as before.

### A small model writes nothing for minutes

- **Symptom:** a small model writes nothing for minutes, round after round. The plan log shows a round with no edit and the step climbing to the hub.
- **Cause:** a model that thinks before it answers can spend its whole answer (4096 tokens, minutes on a slow machine) on thinking. It ends the turn with no tool call and no text.
- **Fix:** nodes are told not to think by default (`thinking`, [configuration.md](configuration.md#nodes)). If you set a node to `model`, set it back to `off`.
- **You should see:** rounds that contain edits.

### HTTP 500: The fleet hit an internal error

- **Symptom:** a request answers HTTP 500 with "The fleet hit an internal error".
- **Cause:** the backend hit an unexpected error. It answers with `{ "error": "..." }` and no detail on purpose.
- **Fix:** read the backend log. It holds the cause, with the request's method and path.
- **You should see:** the cause named in the log.

### The model forgets the task or ignores the tools

- **Symptom:** the model forgets the task, ignores the tools or answers something else.
- **Cause:** most often the conversation did not fit in what the model may see. The fleet sizes each request for Ollama. A machine set to `"api": "openai"` chooses its own size, which may be small.
- **Fix:** if the log says a request "needs about N tokens but the most it may use is M", give that machine a larger `contextLength` (if its memory allows) or a model with a longer window.
- **You should see:** no "needs about N tokens" line in the log.

### The model says it cannot do something a tool can

- **Symptom:** the model says it cannot do something that a tool can do.
- **Cause:** small models under-claim.
- **Fix:** tell it ("you can run any command with run_command") and ask again, or split the request.
- **You should see:** the model calls the tool.

### A tool call failed with a message

- **Symptom:** a tool call failed and shows a message.
- **Cause:** the message is the real error. Tools return errors to the model, which usually corrects itself.
- **Fix:** read the message and fix what it names.
- **You should see:** the next tool call succeeds.

### run_sandboxed_code is missing

- **Symptom:** the `run_sandboxed_code` tool is not available.
- **Cause:** no Docker was found.
- **Fix:** install Docker Desktop, or set `sandbox` to an SSH host. See [tools-and-mcp.md](tools-and-mcp.md#the-sandbox).
- **You should see:** the tool listed, and **Config > Sandbox**, **Test** passing.

### An MCP server's tools are missing

- **Symptom:** the tools of an MCP server do not appear.
- **Cause:** the server did not start. Common reasons: `npx` is not installed, a `${env:...}` variable is missing, or the URL is wrong.
- **Fix:** the Config panel shows why it did not start, including what the server printed. Fix that cause.
- **You should see:** the server's tools in the list.

### web_search returns nothing

- **Symptom:** `web_search` returns nothing.
- **Cause:** DuckDuckGo rate-limits scripted requests. It answers with a challenge page when it is hit too fast.
- **Fix:** wait a few minutes.
- **You should see:** results again.

### The code sandbox test fails

- **Symptom:** **Config > Sandbox**, **Test** shows a failing step.
- **Cause and fix**, by message:
  - "did not accept the fleet's key": the key is not on that machine yet, or the account name is wrong. Use **Add the key to that machine**, or add the public key by hand.
  - "not allowed to use Docker": on that machine run `sudo usermod -aG docker <account>`, then sign out and back in.
  - "sudo asked for a password": untick **use sudo** and use the docker group instead.
  - "Docker is installed but not running": start Docker Desktop, or run `sudo systemctl start docker` on Linux.
  - "identity ... is not the one the fleet remembered": the machine at that address has a different SSH host key. If you reinstalled it, **Test** and **Save** again. If you did not, find out what is answering at that address before you continue.
  - The first call timed out: the container images were still downloading. Press **Test**, then **Download them now**.
- **Fix:** see the list above.
- **You should see:** every step of **Test** passing.

### VS Code: @fleet does nothing

- **Symptom:** typing `@fleet` shows a list of files instead of a chat participant, or the chat says "Could not reach the fleet backend".
- **Cause:** for the file list, the extension is not loaded in that VS Code build. For "Could not reach", the backend address in VS Code is wrong or the hub does not listen on the network.
- **Fix:** run `code --list-extensions` and `code-insiders --list-extensions` to see which build has the extension. Install with `.\scripts\Install-VSCodeExtension.ps1`, then **fully close and reopen** VS Code. For "Could not reach", set `agentFleet.backendUrl` in VS Code's settings. On the hub it is `http://localhost:8000`. From another machine it is the hub's address, and the hub must listen on the network ([security.md](security.md)).
- **You should see:** `@fleet hello` gets an answer.

## Plan

For how plans run, see [planning.md](planning.md). The diagram [step-repair-flow.html](diagrams/step-repair-flow.html) shows how one step is repaired.

### The plan is blocked with a parked step

- **Symptom:** the plan stopped because nothing more could run. One or more steps are parked.
- **Cause:** the fleet retries a parked step by itself first (see [plan-runs-reference.md](plan-runs-reference.md#automatic-retries)). Once those retries are used, the step is parked and you are notified.
- **Fix:** open the plan (or `@fleet /status` in VS Code). The report says which step is parked and why, which steps waited for it and what to do. Fix the cause, then use **retry step** (a fresh [repair ladder](glossary.md#repair-ladder) with a new budget) or **skip step** (it counts as done without its check). **Approve and resume** retries every parked step.
- **You should see:** the plan runs on. Steps that did not depend on the parked one have already run.

### Waiting ... before retrying in the run log

- **Symptom:** the run log says "Waiting ... before retrying".
- **Cause:** no machine could answer, or a worker could not be reached.
- **Fix:** none is needed. The step waits and asks the machine for a small real answer each time it wakes (and every minute during a long pause, ending the pause as soon as the machine answers). Waiting costs no attempt. It continues until the run deadline, so a night-long outage is survived. Act only if the outage outlasts the deadline.
- **You should see:** the step carries on by itself when the machine answers.

### The check was changed in the run log

- **Symptom:** the run log says "The check was changed" (check healed).
- **Cause:** the step's saved check could not run or never finished. The fleet replaced it with one that still tests the work.
- **Fix:** read the old and the new check under "Checks changed by Fleet" in the report. If you would rather be asked first, approve the plan with **Broken checks: Ask me first**.
- **You should see:** the step continues with the new check.

### A step stopped with the fleet could not change it by itself

- **Symptom:** a step stopped with "the fleet could not change it by itself".
- **Cause:** its check is broken and no replacement passed the rules (it would have passed without the work, or tested less).
- **Fix:** change the step's check to one that finishes and tests the result, or skip the step. Then approve again.
- **You should see:** the step runs with the new check.

### A step is parked with cause no-change

- **Symptom:** a step is parked with cause `no-change`.
- **Cause:** the step names files to change, but nothing was changed and its check passes anyway, so the check cannot show that the work was done. If the step names test files, at least one of them must also have changed.
- **Fix:** the step is retried automatically first, with a fresh repair ladder, unless another pass would only repeat the last one. When it is parked you are notified. Retry the step again to give the model another go, or skip it if the work is already in place. If it happens often, the plan's check is too weak. It should fail until the work is done, for example a test the step adds.
- **You should see:** the step passes with a real change in the files.

### A step is parked with cause review

- **Symptom:** a step is parked with cause `review`.
- **Cause:** the step's check passes, but a model that did not write the code read the changed files against the step's text and found a requirement unmet. Its numbered problems went back to the step's model like a failing check (each one is a "step review" line in the run log). The step climbed the repair ladder and the plan's automatic retries are used up.
- **Fix:** read the problems. If they are right, retry the step. If the reviewer is wrong, skip the step. If the reviewer is more trouble than help, choose **Off** under **Second opinion** when you approve.
- **You should see:** the step done, or skipped.

### A step is parked with cause test-suspect

- **Symptom:** a step is parked with cause `test-suspect`.
- **Cause:** with tests first on, the step's model said a [frozen test](glossary.md#frozen-tests) is wrong, and in the end only frozen tests failed. The fleet never changes a frozen test on one model's word. With the second opinion on, a second model can send it back to its writer once.
- **Fix:** the run log's `test-disputed` line names the test and the model's reason. Read the test against the task. If the test is wrong, correct it yourself and retry the step. If the test is right, retry the step so the model tries again.
- **You should see:** the step passes against a correct test.

### A step is parked with cause no-model-call

- **Symptom:** a step is parked with cause `no-model-call`.
- **Cause:** an attempt ended while its machines were chosen, before any model was called. No round was spent. The step is not retried by itself, because a retry would meet the same reason.
- **Fix:** the run log's line for that attempt gives the reason. Fix the cause, then use **retry step**.
- **You should see:** a model called in the next attempt.

### A round on a slow machine is cut short

- **Symptom:** a round on a slow machine ends before the model finishes.
- **Cause:** one round of model work may take 30 minutes by default.
- **Fix:** give that machine more time on its card in the Config panel's **Machines** tab, or raise the fleet-wide value in the **Run limits** tab (see [configuration.md](configuration.md#limits)).
- **You should see:** the run log's `attempt-started` line shows the new limit.

### The workspace script says sshd must already be running

- **Symptom:** `Setup-WorkerWorkspace.ps1` or `setup-worker-workspace.sh` stops with "OpenSSH Server (sshd) must already be running". Or a plan step cannot connect to a worker.
- **Cause:** the worker has no SSH server running, or port 22 is blocked for the hub. The scripts do not install or start an SSH server and do not change the firewall.
- **Fix:** on the worker, install and start the SSH server, and allow TCP port 22 from the hub only. The steps are in [Install the SSH server on the worker](adding-machines.md#install-the-ssh-server-on-the-worker). Then run the workspace script again.
- **You should see:** `Get-Service sshd` shows `Running` (Windows) or `systemctl is-active ssh` prints `active` (Linux), and the script ends without an error.

### Worker workspace unavailable

- **Symptom:** "Worker workspace unavailable: existing worker file ... differs from the hub checkout".
- **Cause:** the worker's copy of the project holds a change that never reached the hub. The backend stopped in the middle of a step, or someone edited the folder on the worker. The fleet will not overwrite it. A file the fleet itself put there, which nobody touched since, is replaced without asking. That includes the files of a round the fleet undid.
- **Fix:** copy over what you want to keep, or delete that plan's folder under the worker's workspace root. Then use **retry step**.
- **You should see:** the step runs on the worker.

### Blocked by unattended plan policy

- **Symptom:** "Blocked by unattended plan policy".
- **Cause:** a step tried a command that only a person may run: git, a remote service, a delete of folders, a change to a security setting or to the machine's configuration. The command did not run.
- **Fix:** if the project needs it, do it yourself and retry the step.
- **You should see:** the step continues.

### A check fails with running scripts is disabled on this system

- **Symptom:** a check fails on a Windows worker with "running scripts is disabled on this system".
- **Cause:** PowerShell's execution policy blocks a program's script (npm's, for example).
- **Fix:** the fleet runs the same command through `cmd` instead and never changes the policy. You can set the policy yourself for the worker account, for example `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`, if you accept what that allows.
- **You should see:** the check runs.

### A step failed because the machine lacks something

- **Symptom:** a step failed with "is not recognized" or "command not found".
- **Cause:** a missing runtime (`node`, `dotnet`, `python`) is a worker setup problem. A missing project dependency is a project problem.
- **Fix:** for a runtime, the fleet tries another ready worker of the same tier and otherwise parks the step naming the worker. Install the runtime on that worker. A missing project dependency is installed once with the project's own command.
- **You should see:** the step passes on a worker that has the runtime.

### The plan was sent back while planning

- **Symptom:** "The plan was NOT saved, because it would fail when it runs".
- **Cause:** the fleet caught a bad check, or a dependency on an unknown step, on itself or on a later step, before the night. The planning model fixes it and proposes again.
- **Fix:** if it keeps failing, say in your request how the project is tested, for example "tests run with `npm test`".
- **You should see:** a plan that is saved.

### A check hangs

- **Symptom:** a check does not finish.
- **Cause:** it was stopped at its time limit (120 seconds by default). Usually something keeps the process alive: a timer, an open server, a watch mode.
- **Fix:** when a plain node test run is killed, the next repair message names the tests that failed or took five seconds or more and says that the run hung. Later rounds of that step run it with a ten-second limit per test. After two identical timeouts the fleet audits the check and may replace it with one that finishes. Otherwise the step is parked.
- **You should see:** a check that ends within its limit.

### A step fails again and again on the same test error

- **Symptom:** a step fails again and again on the same test error.
- **Cause:** for common causes the repair message carries a short hint in plain words. The hints cover:
  - address not available (a test connecting to `0.0.0.0`);
  - port in use;
  - a request sent before the server listens;
  - a module not found;
  - ES module and CommonJS mixed;
  - a test that never finishes;
  - jest-style tests or `expect` in a project that uses `node:test`.
- **Fix:** read the check's output in the run log. The cause is usually there.
- **You should see:** the check passing once the cause is fixed.

### A step finished but an earlier check now fails

- **Symptom:** a step finished but a check that passed before now fails.
- **Cause:** after a step's own check passes, the fleet also runs the plan's whole-project check. A step that broke something that was green before is sent back, with the broken test or file named.
- **Fix:** none is needed from you. The step is not accepted until it is fixed. A failure that was already there when the step started is not charged to it.
- **You should see:** the step accepted only when the whole-project check passes.

### Files appeared in the project after a test run

- **Symptom:** new files appeared in the project after a test run.
- **Cause:** a step's test run left them behind.
- **Fix:** none is needed. The fleet removes new untracked files that a test run left behind and lists them in the run log. It never removes a tracked file, a file that existed before the run, or a file a step names. If git cannot list the files, it removes nothing and only reports them.
- **You should see:** the removed files listed in the run log.

### I did not hear about a parked step

- **Symptom:** a step was parked and you got no message.
- **Cause:** notices are one line in the run log and one message in VS Code per newly parked step.
- **Fix:** for messages elsewhere, set `notifyUrl` in the fleet configuration (see [configuration.md](configuration.md#notifyurl)).
- **You should see:** a message at your address for each newly parked step.

### The plan has no diagram

- **Symptom:** the plan has no diagram.
- **Cause:** the model's diagram failed validation twice, or the web UI was not reachable from the backend (`FLEET_FRONTEND_URL`). The plan says so.
- **Fix:** set `FLEET_FRONTEND_URL` to an address the backend can reach.
- **You should see:** a diagram on the next plan.

### Planning is slow

- **Symptom:** planning takes long.
- **Cause:** it runs on your strongest model.
- **Fix:** see [Nothing happens for minutes](#nothing-happens-for-minutes).
- **You should see:** faster planning once the model fits in memory.

## Machines

### A machine is red

- **Symptom:** a machine shows a red dot.
- **Cause:** the backend could not reach that machine's Ollama, or could not find its model.
- **What the fleet does on its own:** it keeps checking the machine in the background. A name that leads to several addresses is tried on each one, IPv4 first, and the one that works is used. It never changes anything on the machine.
- **Where it says why:** under the machine on the start page, and as `diagnosis` for that node on `/health`:

  | Cause | What it means | Fix |
  |---|---|---|
  | `name_not_resolved` | The machine's name leads to no address | Check the name, or enter the address |
  | `host_unreachable` | Neither a ping nor a connection is answered | Switch the machine on, wake it, or check its address |
  | `port_blocked` | The machine is on, but the model port is silent | Its firewall most likely allows another address for this computer. Update the rule, and give this computer a fixed address |
  | `port_closed` | Nothing listens on the model port | Start Ollama and set `OLLAMA_HOST=0.0.0.0` there. For Junie Local on this computer, press **Start Junie Local** under the machine (see [Starting Junie Local](configuration.md#starting-junie-local)) |
  | `server_not_answering` | The port is open, but the check fails | The server is busy or stuck. Restart Ollama there |
  | `model_missing` | The model is not installed | Download it (below) |
  | `authentication` | The server asks for credentials | The fleet sends none: point it at a server that needs none |

  `Test-Fleet.ps1` and the `reason` field of `/health` give the plain result of the check:

  | Reason | What it means | Fix |
  |---|---|---|
  | `timeout` | Nothing answered | The machine is off, asleep, on another address, or a firewall drops the hub. See the next two cards. |
  | `model_missing` | Ollama answers but the model is not installed | Press **Download** on the machine's card in **Config > Machines**. Or on that machine run `ollama pull <model>`. |
  | `unreachable` | The connection was refused or the address does not exist. The machine is up but Ollama is not listening on the network, or the address is wrong | Set `OLLAMA_HOST=0.0.0.0` and restart Ollama. `Setup-Worker.ps1` does this. |
  | `http_error` | Something answered, but not like Ollama | Check the port and that the address is Ollama's |

- **Fix:** apply the fix for the reason in the table.
- **You should see:** a green dot.

### A Junie Local or Magnitude machine is turned away because Ollama holds the graphics card

- **Symptom:** a request to a machine that runs on Junie Local, Magnitude or Strata fails with HTTP 409, a plan step waits and asks that machine again (as it does for a machine that is down), the machine's health says `inference_http_409`, or **Start Junie Local** answers "Did not start ... Ollama still holds graphics memory".
- **Cause:** a model in the Ollama on the same computer holds graphics memory and did not leave when the fleet asked it to unload. The engine needs the card to itself, and both on one card can freeze or restart the computer, so the fleet sends nothing to the engine and starts nothing.
- **Fix:** the message names the model. Unload it with `ollama stop` and its name, or stop Ollama, and try again: the next request looks again by itself. If a program keeps loading the model, stop that program or point it at another computer.
- **You should see:** the next request goes through, and the Setup tab shows no warning for the machine. [One engine on the graphics card](configuration.md#one-engine-on-the-graphics-card) says what the fleet checks and when.

### An Ollama machine is turned away because another engine holds the graphics card

- **Symptom:** a request, a fit measurement or a health question to an Ollama machine fails with HTTP 409, and the message says that an engine on the same computer, such as Strata, could not be asked off the graphics card.
- **Cause:** a one-model engine that the fleet uses (Strata, Junie Local or Magnitude) runs on the same computer, or a Magnitude or Junie Local that no machine names runs on the backend's own computer. Before the fleet has that Ollama load a model it asks the engine to unload its own, and the engine did not confirm that it did. The message says why: it is answering a request, it refused the key, or it did not answer. Two models on one card can freeze or restart the computer, so the fleet sends nothing to Ollama.
- **Fix:** for a busy engine, wait: a plan step asks again by itself. For a key that Strata refused, set `FLEET_STRATA_API_KEY` for the backend and restart it. When the engine does not answer, start it again or stop it: an engine that is not running does not stand in the way.
- **You should see:** the next request goes through, and the backend log has a line that begins "Graphics card of this computer for: Ollama. Unloaded: the model of Strata" ("another computer" when it is one). Two machines that take turns on one card load their model again at each turn, so use one engine per computer where you can.

### A machine is turned away because another engine on the same computer holds the graphics card

- **Symptom:** a request to a machine that runs on Junie Local, Magnitude or Strata fails with HTTP 409, its health says `inference_http_409`, or **Start Junie Local** answers "Did not start ...". The message names another engine, such as "Junie Local on the same computer could not be asked off the graphics card", or says that the fleet is waiting for an answer from it.
- **Cause:** two engines are set up on one computer, or one was until you changed the configuration, or a Magnitude or Junie Local that no machine names runs on the backend's own computer (it can start by itself after a restart). Before one loads its model the fleet asks the other to unload, and that one did not confirm that it did. The message says why: it is answering a request, it is loading its model, it refused the key, it did not answer, or it is a Magnitude on another computer, which the fleet cannot stop from here. Two models on one card can freeze or restart the computer, so the fleet sends nothing.
- **Fix:** for a busy engine, wait: a plan step asks again by itself. For a refused key, make the setting the message names and restart the backend. Otherwise stop the engine the message names: one that is not running does not stand in the way. After **Start Junie Local** the card is kept for Junie Local until it answers, also when you close the page. If it did not come up, the card is free again at most three minutes after the message that it did not answer.
- **You should see:** the next request goes through, and the backend log has a line such as "Graphics card of this computer for: Strata. Unloaded: the model of Junie Local". Two engines that take turns load their model again at each turn, so use one engine per computer where you can.

### A machine is turned away because the graphics card has too little free memory

- **Symptom:** a request to a machine on the backend's own computer (Junie Local, Magnitude, Strata or Ollama) fails with HTTP 409, or **Start Junie Local** answers "Did not start ...". The message says "The graphics card has too little free memory for the model of ..." with the figures, or "The free memory of the graphics card could not be read".
- **Cause:** something the fleet cannot ask to stop holds the memory: a game, an image tool, a training program or another model server. Or the machine's `freeGraphicsMemoryMiB` asks for more than the card ever has free. For Ollama, the memory of its own loaded models is not counted, and only a model that is not loaded yet is turned away. When the memory could not be read, `nvidia-smi` failed twice in a row.
- **Fix:** run `nvidia-smi` on that computer: it lists the memory in use and the programs that use the card. Close the one that holds it. If those programs may stay, set `freeGraphicsMemoryMiB` for the machine to what its model needs and restart the backend. If `nvidia-smi` fails too, restart the computer or its graphics driver.
- **You should see:** the next request goes through, and the model is loaded. Within ten seconds of a refusal a request is refused without waiting for memory, so try again after that. [One engine on the graphics card](configuration.md#one-engine-on-the-graphics-card) has the rule.

### A machine is turned away because the model lab uses the graphics card

- **Symptom:** a request to a machine on the hub's computer fails with HTTP 409, and the message begins "The graphics card is in use: a model is being taught on the same computer".
- **Cause:** a model lab training job has the graphics card to itself until it ends. A question to a trained model and the test of a new training engine hold the card in the same way, with their own message.
- **Fix:** wait until the job has ended, or stop it in the **Results** section of the model lab.
- **You should see:** the next request goes through, and the engine loads its model again. [Fine-tuning](model-variants.md#fine-tuning) has the rules.

### A machine is turned away because another copy of the backend uses the graphics card

- **Symptom:** a request to a machine on the hub's computer fails with HTTP 409, and the message says that another copy of the fleet's backend on the same computer is using the graphics card.
- **Cause:** two backend processes run on that computer: a second copy, or an old one that is still shutting down after an update. Only one of them at a time may have an engine load its model. The other copy is loading or using an engine, or runs a model lab job.
- **Fix:** wait: a plan step asks again by itself. If it stays, stop the copy you do not need. Do not delete the lock file: it is free as soon as the process that holds it has ended, also after a crash.
- **You should see:** the next request goes through. If the backend log says instead that the graphics card lock file cannot be used, requests go through but a second copy is not kept away: make the file that the line names readable for the backend's account, or run only one copy.

### A machine is turned away because the graphics card is kept for an engine that was starting

- **Symptom:** a request to a machine on the hub's computer fails with HTTP 409, or the model lab says that it cannot start, and the message begins "The graphics card is kept for Junie Local on port".
- **Cause:** the fleet's backend stopped or was restarted while it was starting Junie Local. The program was left running and may load its model at any moment, and two models on one card can freeze or restart the computer.
- **Fix:** wait: a plan step asks again by itself. The card is free again when Junie Local answers, and after five and a half minutes at most when it does not.
- **You should see:** the next request goes through. If the backend log says that the graphics card could not be reserved on disk, the start went on, but a backend that is restarted during it does not know of it: do not restart the backend until the machines list shows Junie Local as ready.

### A machine is red at night and green in the morning

- **Symptom:** a worker is red at night and green in the morning.
- **Cause:** almost always one of three things:
  1. **The hub's address changed.** Routers hand out addresses that change. If a worker's firewall allows only the hub's old address, the worker silently drops everything from the new one, while other things (SSH, ping) may still work.
  2. **The worker slept.**
  3. **Wi-Fi power saving.** Linux laptops and mini PCs put Wi-Fi to sleep.
- **Fix:**
  1. Give the hub and every worker a fixed address with a DHCP reservation in your router. If the hub must move, rerun the worker setup with its new private IPv4 address, for example `Setup-Worker.ps1 -AllowFrom <hub-private-ip>` on Windows or `sudo ./scripts/setup-worker.sh --allow-from <hub-private-ip>` on Linux. Do not open Ollama to the whole subnet. The backend logs a warning when the address it uses to reach a worker changes.
  2. Turn off sleep with `Setup-Worker.ps1 -KeepAwake` and prefer a wired connection.
  3. Run `setup-worker.sh --wifi-powersave-off`.
- **You should see:** the machine green after the night.

### Windows firewall rules from Ollama's installer

- **Symptom:** a worker's firewall restricts Ollama to the hub's address, but other computers can still reach it.
- **Cause:** Ollama's Windows installer can add an inbound "allow" rule for `ollama.exe` that admits every address. A stricter port rule next to it then does nothing.
- **Fix:** run `Setup-Worker.ps1 -AllowFrom <hub-private-ip>`. It narrows all enabled inbound Ollama rules to the named peer IPs. `-RestrictOllamaRules` is still accepted for compatibility.
- **You should see:** only the hub's address allowed by every inbound Ollama rule.

## Still stuck

Open an issue with the output of `Test-Fleet.ps1` and the last lines of the backend log. Remove anything private first: the log can contain file paths and command text.

Next: [getting-started.md](getting-started.md) to check your setup, or [configuration.md](configuration.md) for every setting.
