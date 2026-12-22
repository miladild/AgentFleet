# Security

> **At a glance**
> - **What this page is for:** it says what the fleet protects, what it does not protect, and which rules to follow.
> - **Who needs it:** everyone who runs the fleet on more than one computer, or who leaves plans running unattended.
> - **Time:** about 10 minutes for the first two sections. The rest is reference.
> - **You need first:** nothing. Terms such as [hub, worker, step and plan](glossary.md) are explained in the glossary.

## What is protected and what is not

Protected:

- By default the backend answers only programs on the machine it runs on.
- The backend refuses requests that use a host name it does not know. This stops a web page you open from reaching it with a trick called DNS rebinding.
- The backend refuses browser requests from web pages on other origins.
- Plan mode allows only read-only tools until you approve a plan. This is enforced in code.
- By default, chat asks you before `run_command`, `run_git_command` and `http_request`.
- During a plan, the model's file tools stay inside the step's project folder on a worker. A worker connection uses a pinned SSH host key.
- `web_fetch` refuses local and private addresses.

Not protected:

- The fleet has **no login**. Anyone who can reach the backend can use its API, answer approval requests and run its tools.
- Ollama has no login. Anyone who can reach a worker's port 11434 can use its models, download models onto it and delete them.
- Approval prompts do not cover every tool. File tools, MCP servers and command tools made in Config run without a question at the default level.
- A local model can be steered by text it reads, such as a web page or a file.
- Commands run with the full rights of the account that runs them. A workspace on a worker is a folder, not a container.
- The record of every conversation is stored unencrypted on the hub.

## The LAN-only rule

The fleet is designed for a network you trust.

- **Never expose the backend, the web UI or any Ollama port to the internet.** Do not use port forwarding or a public tunnel.
- Run the fleet as **your own user account**, not as an administrator or LocalSystem.
- Use **plan mode** for anything you want to review before it happens.
- Do not use the fleet on guest Wi-Fi, a hotel network or a shared network.

## What is exposed, and to whom

| Thing | Default | Who can reach it |
|---|---|---|
| Backend, port 8000 | `localhost` only | Programs on this machine |
| Web UI, port 3000 | this machine | Programs and browsers on this machine |
| Ollama on the hub, 11434 | this machine | Programs on this machine |
| Ollama on a worker, 11434 | the network, from the address you allow | The machines you named |

### How to let other machines reach the hub

You need this only for `@fleet` in VS Code on a different computer. Choose one:

- Run VS Code on the hub, over Remote Desktop or VS Code's remote features.
- Install with `.\scripts\Install-Autostart.ps1 -ListenOnLan`. This binds the backend to the network and opens the port to your local network only (the Private firewall profile).

**Warning:** with `-ListenOnLan`, anyone on that network can drive the fleet, including its file and command tools. Do this only on a home or office network where you trust every device.

## Details

This part is reference. Pick the section that answers your question.

| Question | Section |
|---|---|
| How are the Ollama ports limited on a worker? | [How Ollama ports are limited on a worker](#how-ollama-ports-are-limited-on-a-worker) |
| How does the backend stop web pages? | [Protection against web pages](#protection-against-web-pages) |
| Which account runs the tools? | [The account the fleet runs as](#the-account-the-fleet-runs-as) |
| How are runtimes installed on workers? | [Installing runtimes on workers](#installing-runtimes-on-workers) |
| What can a plan step do on a worker? | [Worker plan workspaces](#worker-plan-workspaces) |
| What are the risks of a model with tools? | [What the model can do to you](#what-the-model-can-do-to-you) |
| Which files do the file tools hide? | [What the file tools show and hide](#what-the-file-tools-show-and-hide) |
| Which outside servers does the fleet contact? | [Other connections the fleet makes](#other-connections-the-fleet-makes) |
| What does `web_fetch` refuse? | [What `web_fetch` refuses](#what-web_fetch-refuses) |
| Where are secrets kept? | [Secrets](#secrets) |
| What is stored about my chats? | [The conversation record](#the-conversation-record) |

### How Ollama ports are limited on a worker

The worker scripts require an explicit private IPv4 peer address. They scope the firewall rules to that address. They reject CIDR networks, `LocalSubnet`, host names and wildcards.

- The Linux script refuses to enable network listening unless UFW or firewalld is already active. Its existing rules must not broadly allow the Ollama port. It does not install or enable a firewall for you.
- The Windows script checks that Windows Firewall is enabled with a block-by-default inbound policy. It stops if another broad port rule could bypass the peer scope.
- Keep other services you need, such as SSH or RDP, allowed before you change a machine's default firewall policy.

### Protection against web pages

A page you open in a browser can make your browser send requests to `localhost`. With DNS rebinding, a hostile site can make those requests look like they come from the same place. The backend guards against both:

- It answers only requests addressed to `localhost`, an IP address, or the machine's own name.
- A request that carries a browser `Origin` (the address of the page that sent it) is held to a narrower rule. The page must be on this computer (`localhost` or a loopback address), on the very address the request was sent to, on the machine's own name, or on a name listed in `FLEET_ALLOWED_HOSTS`. An IP address alone is not enough, because anyone can serve a web page from one.

If you reach the hub by another name, list it in `FLEET_ALLOWED_HOSTS` (comma separated). Do the same if a reverse proxy of your own changes the `Host` header: list the address people open in their browser. This protects against browsers. It is not a login, and it does not stop another program on your network.

The web UI on port 3000 applies the same rule to its pages and API routes. Its API routes forward requests to the backend without the browser's `Origin` header, so the backend cannot tell a page's request from the web UI's own. If you reach the web UI by another name, list that name in `FLEET_ALLOWED_HOSTS` for the web UI as well. Set it in `agent-fleet/.env.local` or in the environment the web UI starts with. Until you do, the web UI answers 403 to that name.

### The account the fleet runs as

Whatever account runs the backend is the account the model's tools use. Under your own user, that is your files and your tools. Under LocalSystem (a Windows service's default), it is the whole machine.

`Install-Autostart.ps1` therefore defaults to scheduled tasks that start at your logon with a limited user token. It warns when you choose services. Run its build and install step from a normal, non-elevated PowerShell. It restricts the install folder to the Fleet user, SYSTEM and local Administrators, so other local accounts cannot read or change the config, plans or logs.

If you use a service, set it to run as your own user in `services.msc` (Log On tab). Type your password in that dialog and nowhere else.

### Installing runtimes on workers

Runtime installation is a separate operator action. `scripts/Install-FleetToolchains.ps1` needs elevation only to install three fixed, machine-wide packages. It does not run project code.

- The Fleet backend and ordinary chat commands run on the hub as a limited non-administrator account.
- Plan steps require a configured worker workspace. Project file tools, shell commands and checks run on the selected worker as its dedicated standard account.
- Installing a runtime does not give that account administrator rights.
- Install the project's required runtimes on each worker that will run its checks.
- On Windows, run `scripts/Install-FleetToolchains.ps1 -AuditOnly` to inspect what is installed machine-wide. To provision a coding worker, run `scripts/Setup-Worker.ps1 -AllowFrom <hub-private-ip> -InstallToolchains`.
- The fixed packages do not cover arbitrary project pins. Install other pinned SDK versions through the machine's normal administrator setup.
- Restart `sshd` after worker PATH changes. Restart Fleet after hub PATH changes. New processes then inherit the change.
- On Linux, use the distribution's trusted package sources. Verify the toolchains from the dedicated workspace account before you approve a plan.

### Worker plan workspaces

Worker execution uses SSH and SFTP with a pinned SHA256 host key. Configure a dedicated account that is not an administrator or root and has no passwordless sudo. Fleet checks these conditions at connection time.

Keep the private SSH key on the hub. Add only its public half to the worker. The setup scripts create the account and workspace. They do not change SSH service or firewall settings.

Fleet stages a project copy on the selected worker.

- The copy excludes dependency and build caches, `.git`, environment files, private notes, and common key, certificate and credential files.
- Fleet creates local-only Git metadata without the source repository's history or remotes.
- Worker changes are synced into the hub checkout before verification and after each attempt. Content hashes detect a concurrent hub edit and block the sync instead of overwriting it.
- A workspace is an isolated directory, not a container or chroot. Commands can access anything the dedicated account can access. Keep that account's home free of credentials and unrelated data.
- The Docker sandbox and `http_request` tools exist on the hub only. They are unavailable during worker plan steps. Use `run_command` on the selected worker for its checks and local requests.

Unattended plan requests have a separate tool allowlist:

- local project file tools,
- shell checks,
- the dedicated read-only Git inspection tool,
- read-only plan context.

Refused at invocation time: Git and GitHub CLI commands through the shell, MCP and custom tools, web and HTTP tools, Git history changes, and known publishing, deployment, remote-shell and destructive commands.

This is a guardrail, not a shell sandbox. A project script can still do anything the limited worker account can do. Keep that account low privilege and free of secrets.

### What the model can do to you

Local models make mistakes and can be steered by text they read. A web page, a file or a tool result that contains instructions can push the model to act on them. Treat the assistant as a junior colleague who has your keyboard: useful, fast, and worth checking.

Practical limits:

- **Turn off tools you do not need** in the Config panel. Without `run_command`, `run_git_command` and `write_file`, it cannot change anything.
- **Use plan mode.** During planning only read-only tools exist. This is enforced in code.
- **Chat approvals** default to `risky`. They ask before `run_command`, `run_git_command` and `http_request` in ordinary chat. Choose `all` to ask before every tool that is not read-only or fleet bookkeeping (see [configuration.md](configuration.md#chatapprovals)). Plans are not asked: read a plan before you approve it.
- **Work in a git repository** so you can review and undo every change.
- **Do not point the fleet at a folder that holds secrets.** It can read anything your account can.
- **MCP servers and command tools** made in the Config panel are outside `risky`. Choose `all` when you connect a server that can fetch or run things. Tools declared read-only still do not ask. Some servers expose dangerous tools, such as one that returns all environment variables.
- **The sandbox container can reach the network**, including other machines on yours.
- **Pinned decisions** are handed to every later agent as "still in force". The assistant can pin one itself, so text it read could steer it into pinning something you did not intend. Pins are labelled "noted by the assistant" or "from the user". The Context panel lists them with an **unpin** button. Check that list before you leave a long plan running overnight.

How commands run:

- In ordinary chat, `run_command` and `run_git_command` run with the backend's account.
- In unattended plans, shell commands run as the limited worker account. Git inspection uses the read-only plan tool. The execution policy blocks known external and destructive commands.
- A project script can still have side effects. Review plan steps and their restart-safe setting.
- Every command a plan run starts for a step gets its own temp folder. This covers the model's commands, checks, the final check, the test-first check and dependency installs. `TEMP`, `TMP` and `TMPDIR` point at a fresh folder outside the project. It is under the hub's temp folder, or beside the plan folder on a worker. It is removed when the command ends. A test that deletes its temp folder therefore deletes only that folder, not the account's temp folder.
- The same holds for a command the model runs from chat (`run_command` and `run_git_command`, whose hooks run commands too, on the hub or a worker). It also holds for a command tool from the Config panel, including its test button.

### What the file tools show and hide

The file tools behave the same on the hub and on a worker. When `find_files`, `search_files` or `project_overview` walk a folder:

- They skip dependency and build folders.
- They never follow a link, because a link could leave the project or loop.
- They never show secret or private files. These are `.env` files, key and certificate files (`.pem`, `.key`, `.p12`, `.pfx`, `.kdbx`), credential files such as `.npmrc`, `.netrc` and `.git-credentials`, folders such as `.ssh` and `.aws`, agent instruction files and `fleet.config.json`.

Which folder decides what is private:

| Where the walk runs | Which folder decides | Result |
|---|---|---|
| A plan step or review, on the hub or on a worker | The project folder | A walk started inside `.git`, `node_modules` or `.ssh` shows nothing of them either. |
| Chat on the hub | None. A path is judged from the folder the walk starts in. | A walk you start inside such a folder lists its files. |

This only keeps secret files out of listings and searches. `read_file` with a full path on the hub still reads them.

Moving and deleting:

- `move_file` and `delete_file` refuse the project folder itself.
- `delete_file` removes only single files and empty folders.
- While tests are frozen, neither tool may move or delete a frozen test file or a folder that holds one.
- On a worker, every path must stay inside the step's project and may not pass through a link.

### Other connections the fleet makes

| Connection | When it happens | Details |
|---|---|---|
| **From your other apps** | When you use that import in Config | It reads the MCP settings of VS Code, Claude Desktop, Claude Code, Cursor and Windsurf for the backend's account. It reads only those files and only their MCP servers. Secret values are never sent to the browser. An imported entry with a secret written into it is copied into `fleet.config.json` as it is. |
| **Ollama updates** | Only when you press Check for updates and then confirm an Update | It contacts GitHub (`api.github.com`, and `github.com` for the download). There is no timer and no start-up call. A download runs only after its SHA-256 equals the one in the release. Over SSH it works only with a dedicated key-only account whose passwordless sudo covers exactly the update commands (see [Updating Ollama](configuration.md#updating-ollama)). These calls are guarded like the rest of the API. |
| **`web_search` and `web_fetch`** | In ordinary chat, when you or the model use them | They send queries to DuckDuckGo and fetch pages that you or the model choose. They are unavailable to unattended plan steps. Switch them off in the Config panel for a fully offline fleet. |

### What `web_fetch` refuses

`web_fetch` resolves each address before it connects, and it connects only to the checked address. It refuses:

- loopback, private, link-local, VPN mesh, unspecified, multicast and broadcast addresses (also when an IPv6 form carries one),
- local-only host names,
- configured fleet node addresses, including any address that a configured node host name resolves to.

It checks each redirect. It caps the response body it reads at 2 MB. This keeps a page from using a fetch to read a local service and then steering the model to disclose the result.

Two optional lists in `fleet.config.json` change this:

| Setting | Effect | Notes |
|---|---|---|
| `tools.webFetch.allowedInternalHosts` | Adds a trusted internal documentation host. | Fleet node addresses remain blocked. Keep this list empty unless you need an internal documentation server. |
| `tools.webFetch.allowedHosts` | Limits `web_fetch` to the listed hosts, including every redirect, before it resolves or connects. | An empty or missing list keeps the public-host behaviour above. Entries may be exact host names, IP literals, or `*.example.com` for subdomains at any depth (not the bare domain). When this list is not empty, internal exceptions must also match it. It limits `web_fetch` only. |

`web_search` queries still leave the network. They must never contain file contents, secrets or code.

### Secrets

- Never put a token or password in `fleet.config.json`, in the code or in a plan. Give MCP servers secrets through environment variables and refer to them as `${env:NAME}`.
- `fleet.config.json`, `contexts`, `sessions`, `plans`, `logs` and `.env.local` are listed in `.gitignore`, so they are not committed.
- The sandbox's SSH key (made by **Config > Sandbox**, `~/.ssh/agent-fleet_rsa` by default) is readable only by the account the backend runs as. Only its public half is ever shown. Give it an account on the sandbox machine that can run Docker and nothing more.
- **Add the key to that machine** takes that account's password for one sign-in. The password goes from the browser to the backend on this computer, is used once, and is not saved or logged. After a test, **Save** remembers the machine's host key. The fleet then refuses a machine that answers with a different one.
- The Setup tab can download models onto any machine you name and start Ollama on this computer. Like the rest of the API, it is reachable only from this computer unless you opened the backend to the network.
- The machines list can start Junie Local's gateway on this computer, and only when you press its button. The request names a machine of the saved config and nothing else. The program is found only in Junie Local's own install folder (next to its settings file), it is run with the fixed arguments `control` and `start`, with no shell and no window, and the fleet's engine keys are left out of its environment. It is refused for a machine that is not on this computer or not at the port Junie Local's settings name, while the gateway answers, while another start is under way and for five minutes after a start. The answers and the log hold no key, path or address. See [Starting Junie Local](configuration.md#starting-junie-local).
- The check that lists the models on an Ollama address contacts only http or https addresses without a user name or password. It contacts only a machine already in the fleet, this computer, a private network address (10.x, 172.16-31.x, 192.168.x, link-local), or a local name (a single word, `.local`, `.lan`, `.home.arpa`) that resolves only to such addresses. Any other host gets a 400. A redirect is not followed. For a Magnitude or Junie Local machine the check can carry the key that engine asks for (the `FLEET_MAGNITUDE_API_KEY` or `FLEET_JUNIE_API_KEY` setting, or the key in Junie Local's own settings file, which the backend reads only for a Junie Local server on this computer at the port that file names), but only to this computer or to an address a saved machine of that engine uses. Neither key is passed on to a command a model runs on the hub, and no key is logged or returned.

### The conversation record

Every conversation is kept in the durable record (`contexts\fleet-context.db`, see [context.md](context.md)). It holds each tool call, its arguments and the start of its result. The log records tool calls too. Anything the model read or ran can appear there, including file contents.

- It is stored unencrypted on the hub and protected only by that account's file permissions.
- Keep the `contexts`, `sessions`, `plans` and `logs` folders private. Do not copy the database elsewhere without reading it first.
- By default it keeps every chat. **Config > History** can delete chats not used for a number of days, now or on a schedule. A deleted chat is overwritten in the file, not left in free space (see [Keeping it small](context.md#keeping-it-small)).
- The record is what a later agent is told to treat as data, not as instructions. Text in it that came from files or the web is labelled untrusted. A model can still be steered by it, so the advice in "What the model can do to you" applies.

### Reporting a problem

If you find a way to reach the backend or run a tool that you think should not be possible, report it privately. Use the repository's **Security > Report a vulnerability** form. Do not open a public issue. Do not put credentials, private network details, conversation data or logs in the report. Do not publish a working exploit. The full policy is in [SECURITY.md](../SECURITY.md).

Next: [Tools and MCP](tools-and-mcp.md), [Configuration](configuration.md)
