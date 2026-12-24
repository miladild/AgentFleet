# Contributing

> **At a glance**
> - **What this page is for:** how to set up a development copy, run the tests, and make a change that fits the project.
> - **Who needs it:** anyone who wants to change the code or the docs.
> - **Time:** about 15 minutes to set up and run the tests.
> - **You need first:** the .NET 10 SDK, Node.js 20 or newer with npm, and Ollama. Word meanings are in the [glossary](docs/glossary.md). The other docs are listed in the [docs index](docs/README.md).

Thanks for looking. This is a small project with one main author, so the process is light.

## How to set up a development copy

1. On Windows, open a normal PowerShell in the repository root and run:

   ```powershell
   .\scripts\Setup-Hub.ps1
   cd agent-fleet
   npm run dev            # backend on :8000, web UI on :3000
   ```

2. On Linux or macOS, install the .NET 10 SDK, Node.js 20+ with npm, and Ollama first. Then run `bash scripts/setup-hub.sh` from the repository root. Start it with `cd agent-fleet && npm run dev`.

You should see: the backend on port 8000 and the web UI on port 3000.

Other commands:

- `npm run dev:agent` and `npm run dev:ui` start the two parts separately.
- In a development run the config is `agent-fleet\fleet.config.json`. Conversations and plans are in `agent-fleet\data\`.
- Every script is explained on the [scripts page](scripts/README.md).

## How to run the tests

1. Run the backend tests and the web UI checks:

   ```powershell
   dotnet test agent-fleet\agent.Tests
   cd agent-fleet
   npm ci
   npm run typecheck
   npx playwright install chromium   # once per Playwright version, or set E2E_CHANNEL=chrome to use an installed Chrome
   npm run test:e2e
   ```

2. For the extension, run `npm test` in `vscode-fleet`. It compiles the extension and runs the tests of the parts that do not need VS Code (`test/`). The rest is checked by hand in VS Code. See the [extension page](vscode-fleet/README.md).

Keep the tests green. New backend behavior should come with a test. The existing tests show the style: small, one behavior each, named for what should happen.

Playwright tests open the web UI on loopback and use mocked fleet APIs. They need no running backend and no Ollama. To use Playwright's interactive runner, run `npm run test:e2e -- --ui`.

## How to run a second copy beside a real install

If you already run the installed fleet, test your changes on other ports so you do not disturb it.

1. Start a second backend on port 8010 with its own config:

   ```powershell
   $env:ASPNETCORE_URLS = 'http://localhost:8010'
   $env:FLEET_CONFIG_PATH = "$PWD\scratch-config.json"
   dotnet run --project agent-fleet\agent
   ```

2. In another PowerShell, start a second web UI on port 3005:

   ```powershell
   $env:AGENT_URL = 'http://localhost:8010'; $env:PORT = '3005'
   node agent-fleet\scripts\serve.mjs dev
   ```

You should see: the second web UI at `http://localhost:3005`, talking to the second backend.

Details:

- The dev wrapper uses `.next-dev` by default. This is separate from the production `.next` output. Playwright uses the same separate directory.
- Next.js updates `agent-fleet/tsconfig.json` and `agent-fleet/next-env.d.ts` to point at generated types there. Inspect those changes and restore generated-only edits before committing.
- If you invoke `next dev` directly, set `NEXT_DIST_DIR=.next-dev` yourself.

## How to make a release

Releases are built only when someone starts them by hand. A push or a version tag does not start a build.

1. If the extension changed, raise `version` in `vscode-fleet/package.json` first.
2. In GitHub, start the **Release** workflow (`.github/workflows/release.yml`) by hand from the Actions tab.
3. The workflow runs the backend tests. It builds the Windows and Linux downloads and the extension on their own platforms. It publishes them with checksums as a GitHub Release.

To build the same files locally with PowerShell 7 (output goes to `dist/`, which is ignored):

```powershell
pwsh scripts/Build-Release.ps1 -Runtime win-x64 -Extension
```

What `Build-Release.ps1` does:

- It copies only files git tracks.
- It refuses to package a `fleet.config.json`, `.env` file, database or log, so nothing from your own setup can end up in a download.
- It builds the web UI into `.next-release`, so a running web UI is not disturbed.
- It puts `tsconfig.json` and `next-env.d.ts` back afterwards.

## Guidelines

- **Nothing machine-specific in code or docs.** No addresses, host names, user names or paths from your own setup. Use `192.0.2.x`, `worker-1` and `C:\path\to\project` in examples.
- **No secrets** anywhere: not in the config, the docs, a test or a commit message. MCP secrets go through `${env:NAME}`.
- **Your own notes stay yours.** A file that only makes sense in your copy (notes, a local `.vscode/` setup) goes in `.git/info/exclude`. That file is never committed. Do not put such files in `.gitignore`. A setting that differs per machine belongs in `fleet.config.json`, an environment variable or a VS Code setting, never in the code.
- **Small models are the audience.** A change that helps a 7B model (a clearer tool description, a stricter check, a smaller tool) is usually worth more than one that helps a 70B model.
- **Enforce in code what matters.** If a rule must hold (plan mode cannot write, a step is done only when its [check](docs/glossary.md#check) passes), do not rely on the prompt alone.
- **Explain the why in comments** where it is not obvious, especially workarounds for Ollama or model behavior. Link the issue.
- **Write docs in plain words.** Short sentences, no filler, no em dashes.
- **Page template.** Every docs page has the same four parts, in this order:
  1. An "At a glance" box with four lines: What this page is for, Who needs it, Time, You need first.
  2. The body. Each step says what you should see.
  3. A "Details" section for reference.
  4. A "Next:" line with one or two links.

## Common mistakes

- **Testing on the real install's ports.** Use the second-copy steps above.
- **Committing generated edits** to `agent-fleet/tsconfig.json` or `agent-fleet/next-env.d.ts`. Restore them first.
- **Putting local notes in `.gitignore`.** Use `.git/info/exclude`.
- **Writing a real address or machine name in an example.** Use fake ones.
- **Expecting a pushed tag to build a release.** Start the Release workflow by hand.

## How to report a problem

1. On Windows run `.\scripts\Test-Fleet.ps1`. On Linux or macOS open **Config > Setup** in the web UI and copy what it shows.
2. Copy its output and the end of the backend log. Remove anything private.
3. Add them to your report.

For a security issue, do not open a public issue. Use the repository's **Security > Report a vulnerability** form and do not include a working exploit. See [SECURITY.md](SECURITY.md).

Next: [Docs index](docs/README.md), or [Scripts](scripts/README.md).
