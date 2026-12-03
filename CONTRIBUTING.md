# Contributing

Thanks for looking. This is a small project with one main author, so the process is light.

## Set up a development copy

```powershell
.\scripts\Setup-Hub.ps1
cd agent-fleet
npm run dev            # backend on :8000, web UI on :3000
```

For Linux and macOS, install the .NET 10 SDK, Node.js 20+ with npm, and Ollama first, then run
`bash scripts/setup-hub.sh` from the repository root and start it with `cd agent-fleet && npm run dev`.

`npm run dev:agent` and `npm run dev:ui` start them separately. In a development run the config is
`agent-fleet\fleet.config.json` and conversations and plans are in `agent-fleet\data\`.

## Tests

```powershell
dotnet test agent-fleet\agent.Tests
cd agent-fleet
npm ci
npm run typecheck
npx playwright install chromium   # once per Playwright version
npm run test:e2e
```

Keep them green. New backend behavior should come with a test; the existing ones show the style (small, one behavior each,
named for what should happen). Playwright tests open the web UI on loopback, use mocked fleet APIs, and do not need a
running backend or Ollama. Run `npm run test:e2e -- --ui` to use Playwright's interactive runner.

In `vscode-fleet`, `npm test` compiles the extension and runs the tests of the parts that do not need VS Code (`test/`);
the rest is checked by hand in VS Code.

## Running a second copy beside a real install

If you already run the installed fleet, test your changes on other ports so you do not disturb it:

```powershell
$env:ASPNETCORE_URLS = 'http://localhost:8010'
$env:FLEET_CONFIG_PATH = "$PWD\scratch-config.json"
dotnet run --project agent-fleet\agent

$env:AGENT_URL = 'http://localhost:8010'; $env:PORT = '3005'
node agent-fleet\scripts\serve.mjs dev
```

The dev wrapper uses `.next-dev` by default, separate from the production `.next` output. Playwright uses the same
separate directory. Next.js updates `agent-fleet/tsconfig.json` and `agent-fleet/next-env.d.ts` to point at generated types
there; inspect those changes and restore generated-only edits before committing. If you invoke `next dev` directly, set
`NEXT_DIST_DIR=.next-dev` yourself.

## Making a release

Push a version tag. The **Release** workflow (`.github/workflows/release.yml`) runs the backend tests, builds the
Windows and Linux downloads and the extension on their own platforms, and publishes them with checksums as a GitHub
Release:

```powershell
git tag v0.2.0
git push origin v0.2.0
```

Bump `version` in `vscode-fleet/package.json` first when the extension changed. To build the same files locally (into
`dist/`, which is ignored), with PowerShell 7:

```powershell
pwsh scripts/Build-Release.ps1 -Runtime win-x64 -Extension
```

`Build-Release.ps1` copies only files git tracks and refuses to package a `fleet.config.json`, `.env` file, database or
log, so nothing from your own setup can end up in a download. It builds the web UI into `.next-release`, so a running
web UI is not disturbed, and puts `tsconfig.json` and `next-env.d.ts` back afterwards.

## Guidelines

- **Nothing machine-specific in code or docs.** No addresses, host names, user names or paths from your own setup. Use
  `192.168.1.x`, `worker1` and `C:\path\to\project` in examples.
- **No secrets** anywhere: not in the config, the docs, a test or a commit message. MCP secrets go through `${env:NAME}`.
- **Your own notes stay yours.** A file that only makes sense in your copy (notes, a local `.vscode/` setup) goes in
  `.git/info/exclude`, which is never committed, not in `.gitignore`. A setting that differs per machine belongs in
  `fleet.config.json`, an environment variable or a VS Code setting, never in the code.
- **Small models are the audience.** A change that helps a 7B model (a clearer tool description, a stricter check, a
  smaller tool) is usually worth more than one that helps a 70B model.
- **Enforce in code what matters.** If a rule must hold (plan mode cannot write, a step is done only when its check passes),
  do not rely on the prompt alone.
- **Explain the why in comments** where it is not obvious, especially workarounds for Ollama or model behavior, and link the
  issue.
- Prose in the docs is plain: short sentences, no filler, no em dashes.

## Reporting problems

Include the output of `.\scripts\Test-Fleet.ps1` and the end of the backend log, with anything private removed. For a
security issue, describe it without a working exploit.
