# Write plan requests that work

> **At a glance**
> - **What this page is for:** how to ask for a plan so that the steps are small, checked by a real command, and likely to pass.
> - **Who needs it:** anyone who uses [plan mode](planning.md).
> - **Time:** about 10 minutes.
> - **You need first:** plan mode switched on. See [Create a plan](planning.md#create-a-plan). Words such as [step](glossary.md#step) and [check](glossary.md#check) are in the [glossary](glossary.md).

A plan is only as good as the request behind it and the checks in it. A [check](glossary.md#check) is the command a step must pass. It is the only thing that turns "the model says it is done" into "it is done".

## What to put in a request

Include four things.

1. **The goal.** Say what should be true afterwards, not how to do it.
2. **The project folder.** Give the full path. Example: `C:\src\shop`.
3. **The check command, if you know it.** Example: tests run with `npm test`, or the build runs with `dotnet build`.
4. **The constraints.** Say what must not change, and what to reuse.

Also helpful:

- Name the files or folders you expect to change.
- Say which behaviour needs a test.
- Put the project under Git first. Several protections work only in a Git project. See [Files the runner protects](plan-runs-reference.md#files-the-runner-protects).

## Four weak requests and strong versions

### 1. A vague goal

Weak:

> Make the login better.

Strong:

> In `C:\src\shop`, limit the login endpoint to 5 failed attempts per address per minute. After the limit, return HTTP 429. Do not change the public API of other endpoints. Tests run with `npm test`.

Why: "better" has no end. The planning model cannot write a check for it. The strong version states an outcome that a test can check.

### 2. No project folder

Weak:

> Add a dark mode.

Strong:

> In `C:\src\board`, add a dark theme switch to the settings page. Reuse the colour variables in `src/styles/theme.css`. Keep the default theme light. Check with `npm run typecheck && npm test`.

Why: the assistant works on the files of the folder you name. A relative path or a project name does not work. The strong version also says what to reuse and what to keep.

### 3. The method instead of the outcome

Weak:

> Rewrite `parser.js` with a state machine, then update everything that uses it.

Strong:

> In `C:\src\tools`, the parser in `src/parser.js` fails on input with a trailing comma. Make `parse("[1,2,]")` return `[1,2]`. Keep all current parser tests passing. Add a test for the trailing comma. Check with `node --test`.

Why: a method hides the goal. If the method fails, no one knows what was wanted. An outcome with a test lets the check pass or fail on facts.

### 4. A check that cannot fail

Weak:

> Add a health endpoint. The check is `echo done`.

Strong:

> In `C:\src\api`, add `GET /health` that returns `{"status":"ok"}` and HTTP 200. Add a test in `test/health.test.ts` that fails until the endpoint exists. Check with `npm test -- test/health.test.ts`.

Why: a check that passes whatever the code does proves nothing. A step whose check passes with no change is parked with cause `no-change`. The strong check fails until the work is done.

## What makes a good check

A good check:

1. **Fails until the work is done.** A test the step adds is a good example.
2. **Finishes by itself.** A command that starts a server or a watcher is refused when the plan is saved. This covers `npm run dev`, `npm start`, `vite`, `nodemon` and anything with `--watch`.
3. **Is one command line.** Fleet cannot run a sentence. A check that is a sentence is sent back to the planning model.
4. **Runs only what is relevant.** A check for a new test should run that test file.
5. **Works on the worker.** The worker needs the same runtimes as the hub. See [Where a step runs and what it sees](plan-runs-reference.md#where-a-step-runs-and-what-it-sees).
6. **Names files that exist or that a step creates.** A check that needs a file only a later step creates is sent back.

The last step is the final check. It must be a whole-project build, typecheck or test suite. Fleet also runs it after each step's own check to catch a step that broke something else. See [Why the checks matter](plan-runs-reference.md#why-the-checks-matter).

## How big a step should be

- One step changes one thing that one check can verify.
- A step that names many files is probably too big. Split it.
- A step that names a file it creates must create it. The file must exist when the step ends, even if the check passes.
- Small local models do better with small steps. A step can need a repair round or two. See [What to expect from small local models](plan-runs-reference.md#what-to-expect-from-small-local-models).
- If a plan has more than about eight steps, ask for a plan first, read it, and split it in two.
- A light-tier step that names more than 2 files is raised to the standard tier when the plan is saved.

How to split work:

1. Ask for the first part only, and approve it.
2. When it is done, ask for the next part. The assistant reads the project as the first run left it.

## Tests-first tips

Tests-first plans write the tests before the code. Fleet then freezes the tests so the code cannot change them to pass. This is off by default. To turn it on, set `FLEET_PLAN_TEST_FIRST=on` for the backend and restart it. See [Tests-first plans](tests-first.md#tests-first-plans).

Tips:

1. **State the behaviours as short, separate sentences.** Use "must" or "should" for each one. Each can become a test.
2. **Name edge cases and examples.** Example: "an empty list returns 0".
3. **Ask for a skeleton first when the code does not exist.** A skeleton step creates names and signatures that throw "not implemented". The tests step after it then fails for the right reason.
4. **Keep the tests step to tests only.** Its check should run only those tests. A check that runs the whole suite can be satisfied by an unrelated failure.
5. **Read the tests before you approve.** Frozen tests are final for the step that has to pass them. If one is wrong, the step is parked as `test-suspect`, and you correct the test yourself. With the second opinion on, a second model can send it back to its writer once. See [Disputing a frozen test](tests-first.md#disputing-a-frozen-test).

A plan can also come from a file that you write. See [A plan file](plan-files.md#a-plan-file).

## Details

### What the fleet refuses before it saves a plan

The fleet reviews each plan and sends it back to the planning model when it finds one of these:

- a missing project folder;
- a check that is a sentence rather than a command;
- a check that relies on a file only a later step creates;
- an unbounded check, such as a server or a watcher;
- a final check that is not a whole-project build, typecheck or test suite.

### When the steps are checked for the change

A step that names files to change must change at least one of them. If it names test files, at least one test file must change. If it does not, the step fails the round, even when its check passes. See [A passing check is not always accepted](plan-runs-reference.md#a-passing-check-is-not-always-accepted).

Next: [Plan mode](planning.md) to approve and run a plan, or [Reading a plan run](reading-a-plan-run.md) to read the result.
