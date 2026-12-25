# Tests-first plans

> **At a glance**
>
> - **What this page is for:** how tests-first planning works. It covers the steps a plan gets and when a tests step is accepted. It also covers how accepted tests are frozen, how a frozen test is disputed and how requirements are covered.
> - **Who needs it:** anyone who turns on `FLEET_PLAN_TEST_FIRST=on`, or wants to know why a tests step was sent back.
> - **Time:** about 5 minutes for "Turn it on". The rest is reference: read the section you need.
> - **You need first:** read [Plan mode](planning.md). Terms such as [tests step](glossary.md), [skeleton step](glossary.md), [frozen tests](glossary.md) and [check](glossary.md) are in the [glossary](glossary.md).

Tests-first planning has the planning model write tests before the code that must pass them. The fleet then freezes those tests, so the implementation cannot change them to pass.

- It is off by default. Set `FLEET_PLAN_TEST_FIRST=on` to turn it on. The backend reads it once at startup.
- Ordinary steps keep their usual rules.

## Contents

| Topic | Section |
|---|---|
| How to turn it on | [Turn it on](#turn-it-on) |
| Which steps a plan has | [The shape of a tests-first plan](#the-shape-of-a-tests-first-plan) |
| When a tests step is accepted | [When a tests step is accepted](#when-a-tests-step-is-accepted) |
| How tests are frozen | [Freezing accepted tests](#freezing-accepted-tests) |
| When the implementation step is accepted | [The implementation rule](#the-implementation-rule) |
| A test that seems wrong | [Disputing a frozen test](#disputing-a-frozen-test) |
| Requirements and coverage | [Requirements and coverage](#requirements-and-coverage) |

## Turn it on

To turn it on:

1. Set the environment variable `FLEET_PLAN_TEST_FIRST=on` for the backend. The backend reads it once at startup.
2. Restart the backend.
3. Ask for a plan as usual.

You should see: the plan card labels the tests steps with a small **tests** tag.

For each new behaviour, the plan has these steps:

1. A **skeleton step**, if the code does not exist yet: names and signatures with bodies that throw "not implemented".
2. A **tests step**: only test files, and a check that runs only those tests. These tests must fail until the behaviour exists.
3. An **implementation step** whose check runs those tests.

The writer of the tests is set by `plan.testWriterNode` (Settings, Run limits tab). See [The shape of a tests-first plan](#the-shape-of-a-tests-first-plan) for the choices.

![The Settings page, test writer section: automatic, the step's own model, or a named machine](images/settings-test-writer.png)

*The test writer setting. Automatic is the default when it is unset.*

If a frozen test seems wrong, the model can say so with the `dispute_test` tool. Fleet never changes a frozen test on a model's word. See [Disputing a frozen test](#disputing-a-frozen-test).

## The shape of a tests-first plan

For each new behaviour, the plan uses these steps:

1. An ordinary **skeleton step**, if the code does not exist yet. It has names and signatures with bodies that throw "not implemented". A build or syntax check verifies it.
2. A step with `kind: "tests"`. It holds only test files. Its check runs only those tests. These tests must fail until the behaviour exists.
3. An ordinary **implementation step**. Its check runs those tests.

Other rules of the shape:

- The last step always runs the whole project's checks. It is never a tests step.
- These shape rules apply to plans the planning model proposes. Plans submitted through the API or a plan file keep their supplied shape.
- The API can carry `kind` on a step. The plan card labels tests steps with a small **tests** tag.

### The skeleton-bodies rule

A skeleton step is known by its shape. Its text says "skeleton" and "not implemented", and its check is a build or syntax check.

The rule applies when a skeleton step is followed by a tests step and its build passes.

1. The runner reads the skeleton's code files. These are the files it lists and the files it changed. Tests, type declarations and dependency folders are left out.
2. It looks for a body that throws "not implemented". The throws it knows are `NotImplementedException`, `NotImplementedError`, `Error("not implemented")`, and Rust's `todo!()` and `unimplemented!()`.
3. If at least one file holds such a body, the step is accepted as usual.
4. If none does, the skeleton already does the work. The tests step after it could not fail on the missing behaviour.
5. The worker then gets one more round in the same conversation to put the throws back. The run log shows a `skeleton-bodies` event. This round happens once per attempt and is not charged to the repair ladder.
6. If the bodies still do the work after that round, the step is accepted anyway. The run log shows a `skeleton-bodies-accepted` event, and the step-done line carries a note.

This rule never climbs the ladder and never parks the step.

The tests step itself is not refused for this. When most of its tests already pass after a skeleton, the `test-first` event only carries a warning. A tests step cannot change the skeleton.

### Who writes the tests

A tests step's writer is set by `plan.testWriterNode` (Settings, Run limits tab). The choices are:

- automatic (the default when it is unset);
- the step's own model;
- a named node.

Rules of the choice:

- Its files and checks stay in its worker workspace, whoever writes.
- Automatic uses the fallback node.
- If the recovery scope or Conservative mode excludes the hub, a non-hub heavy-tier node writes the tests instead.
- When the fleet has no such node, the step's own model writes them, as it would any other step.
- The attempt's run-log line says which writer was used, and whether that came from the setting or the default.
- A tests step has the same local project tools as an ordinary step. It is told to write only tests.

## When a tests step is accepted

The runner accepts a tests step only when all of these hold:

- its check exits unsuccessfully;
- readable output shows at least one executed test and one named failing test (a test file that fails to load is not a named test);
- every changed file since the step started is a test path.

A tests step is sent back for repair in these cases:

| Case | Why |
|---|---|
| The tests pass | They must fail until the behaviour exists |
| The step wrote no file, or no tests | Nothing to freeze |
| Import failures, build errors or syntax errors | The tests did not run |
| A JavaScript or TypeScript test uses a name its file neither imports nor declares (outcome `undeclared-name`) | It can never pass, and the implementation step cannot change it |
| A test imports names from a classic browser script (outcome `classic-script`) | The script has no exports, and an `export` would break the page that loads it or the tests that run its text |
| A JavaScript or TypeScript test reaches `assert.fail` on every path (outcome `placeholder`) | No code can make it pass, so the next step could never finish. One such test is enough |
| A JavaScript or TypeScript test only looks for words in the text of a script the plan names (outcome `source-text`) | It passes whatever the code does. A copy that the test makes of the script counts as the script. The step is sent back once only, because now and then the text is all that can be tested |
| A JavaScript or TypeScript test is named after key presses, clicks or announcements, but only looks for words in an HTML page the plan names (outcome `page-text`) | It passes when the markup is there and no code does it. Sent back once only |
| A comment in a test puts the behaviour off, such as "will be tested in integration tests" or "for now, just check" (outcome `postponed`) | The tests are frozen after the step, so what is left out is never checked. Sent back once only |
| A JavaScript or TypeScript test holds an assertion that cannot fail, such as `assert.ok(true)` or `expect(1).toBe(1)` (outcome `empty-assertion`) | It stands where a check should be, so the behaviour is never checked. Sent back once only |
| A Node test file leaves a timer, a socket or a server open after its last test (outcome `left-open`) | The fleet ends such a run itself, but the project's own test command waits for ever once the file is part of it. Sent back once only |
| Unreadable results | The runner cannot count tests |
| Implementation edits | A tests step must change only tests |
| Unknown changes, including files too large for the change snapshot | The runner cannot prove only tests changed |

When the [second opinion](plan-runs-reference.md#the-second-opinion) is on for the tests step, a model that did not write the tests also reads them before they are fixed. It compares the values that the tests demand with each other and with the step's text, because two tests that contradict each other fail like any other new test and no code can ever pass them. It also compares data that a test makes up, such as the reply of a route, with the code that really makes it. What it finds goes back to the writer, twice at most; after that the tests are accepted on their check, and at the first red check of the next step a second model is asked whether they or the code is wrong.

A failing assertion whose message quotes an error (a parse error from a corrupt file, for example) is a failing test, not a build error. Only errors outside the failing tests' own detail lines, and files that did not load, are read as build or syntax errors.

In JavaScript and TypeScript, a static import of a module that does not exist yet stops the whole test file, which counts as a build error or as no test run. The model is told to load such a module with `await import()` inside each test, so that each test runs and fails by itself.

The undeclared-name rule reads the output of Node's test runner. It refuses the step only when the error comes from a test file the step changed and that file only ever calls the name or reads a member of it. A name the file may declare, a global of a browser or another runtime, an error thrown inside another module, and a file that loads code which may define globals are all accepted as before.

One case is read from the test file itself: a call of `require` in an ES module that Node's test runner loads. The output does not show it, because the test stops earlier while the behaviour is missing.

The classic-script rule looks at the project as well as the test. A script counts as classic only when it has no `import` or `export`, and an HTML page loads it with a plain script tag or an existing test runs its text (`node:vm`, `new Function` or `eval`). The feedback names that test as the example to follow, or suggests a new module file for the pure helper. When the plan names such a script, the tests step is told this before it starts. These are accepted as before:

- scripts that a page or another script loads as a module, and scripts that do not exist yet;
- `.mjs` and `.cjs` files, CommonJS packages, and projects that use a bundler or a test runner other than Node's;
- a test that runs source text itself, or imports the script without reading a name from it;
- a script that only a page shows to be classic, when the plan also changes that page: the plan may turn it into a module.

The page-text rule judges each test by itself. It leaves a test alone when its name only speaks of markup (a label, a live region, what can take focus), when the name says what the page writes about ("the help page lists the keyboard shortcuts"), when the test starts a program, when one of its assertions looks at anything but the page's text, or when another test of the step causes or checks the same kind of event.

The empty-assertion rule finds `assert(true)`, `assert.ok(true)`, `expect(true).toBeTruthy()` and comparisons of two identical literals. It also finds one that only says a call did not throw: a call that throws fails the test without it. Text in strings, templates and comments is not read, and `assert.fail` is not part of this rule.

Interrupted tests steps wait for review, because the original change snapshot is no longer available.

A tests step is only as good as its check command. A check that runs more than the new tests, such as the whole suite, can be satisfied by an unrelated failing test even when the new tests pass. So the planning model is told to run only those tests.

What tests steps skip:

- check auditing;
- check healing;
- comparison against old code;
- the second opinion;
- the edit-loop guard and the check after each edit.

Groups containing tests steps run in order, so another step cannot contaminate their change baseline.

The run log records each acceptance decision as a `test-first` event with its outcome and counts. Accepted tests are frozen for the rest of the plan.

Which test output is read:

- The counts come from the standard summaries of `dotnet test` and Node's test runner.
- They also come from the final summaries of pytest, jest and vitest.
- An unsupported output format is refused. Go's `go test` is not read yet.

## Freezing accepted tests

When a tests step is accepted, the test files it changed are recorded with their SHA-256 hashes, together with that step's check command. In every later step, three things hold.

1. **Writes are refused.** The file tools refuse to write, edit, move or delete those files. The refusal says to change the code, not the test. This holds on the worker. It also holds on the hub when the step runs there, for example a plan run on the hub alone or a step the hub takes over after its worker failed.
2. **Files are put back.** Before each check, the runner compares the frozen files in the worker workspace with the accepted hashes. For a step that runs on the hub, it compares the files in the project folder. It puts back any file that a command changed or deleted. The model is told in its next round which files were put back. The run log records one `frozen-tests` event per round that froze or restored something.
3. **Sync never carries a frozen file.** The hub copy stays the accepted one. When a plan is staged again, a frozen file whose hub copy differs from the accepted hash is put back from the stored copy first, even when no sync record exists.

More about freezing:

- **Stored copies.** The accepted bytes are kept in a folder next to the plan file. Its name is the plan id with the suffix `.frozen`. It holds one file per accepted content, named by its SHA-256. A stored copy is trusted only while its bytes still hash to its name.
- **Older plans.** A plan frozen before stored copies existed has none. The worker restore then checks the hub copy against the hash as before. On the hub, a changed frozen file fails the round, because nothing is left to put back.
- **Hub commands.** Commands run on the hub (`run_command`, `run_git_command`) cannot be refused. A change they make to a frozen file is detected and put back before the check and before the implementation step's frozen run.
- **Folders.** A move or a delete of a folder that holds a frozen file is refused, on the worker and on the hub. A move whose destination is a folder that holds one is refused too, because the move would replace that file. Other moves and deletes are unaffected.
- **Windows names.** On a Windows worker or hub, a name that Windows reads as a frozen file is refused too. Examples are a trailing dot and a stream name such as `::$DATA`. A path in the short (8.3) form is refused while tests are frozen, because that form cannot be matched by name.

## The implementation rule

The first ordinary step after a tests step that names a non-test code file is that set's implementation step.

1. The step's own check passes.
2. The frozen command then runs in the worker workspace.
3. The step is accepted only when that command finds tests and exits successfully.
4. Otherwise the step is sent back with the output and the message that the fixed tests still fail, or did not run.

Other steps keep only their own checks.

- With the setting off, nothing is frozen and no frozen command runs.
- When several tests steps name the same implementation step, every one of their commands must pass. A command that appears more than once runs once.
- A step that runs without a worker workspace gets the same refusal, restore and frozen run in the project folder. This covers a plan run on the hub alone, and a step handed to the hub after its worker could not finish it.

## Disputing a frozen test

A frozen test can be wrong. An example is a test that builds the wrong value.

With `FLEET_PLAN_TEST_FIRST=on`, the model carrying out an ordinary step can say so with the `dispute_test` tool.

- It names the test, the specific assertion or value that is wrong, and what the task says instead.
- The tool is offered only on ordinary steps while frozen tests exist.
- A refused file write says to call `dispute_test` rather than to say so in the reply.
- When the fixed tests fail in the same way in two rounds, the next message asks the model to compare what they demand, and to call `dispute_test` when two of them contradict each other.

Fleet does not change a frozen test on one model's word.

1. The dispute is written to the run log as a `test-disputed` event with the tests it names and its reason.
2. The test stays as it is.
3. The repair ladder goes on as usual.

If the step still fails after a dispute, and every failing name is a test in a frozen file, it is parked. The cause is `test-suspect`. The note reads "The model says the fixed test <names> is wrong, and the fixed tests still fail: look at the test."

When a test is not suspect:

- A build or compiler error never makes a test suspect.
- A failure in a test the step added itself does not either.
- A failing line names a frozen test only when the test's name ends it. A parameter list or a duration after the name is allowed. A longer name that starts with a frozen name is not that test.

That cause is retried automatically, as `check-kept-failing` is.

### When a second model finds the test wrong

With the second opinion on (`review: auto` on the plan or the step), a second model is asked who is wrong: the test or the code. It is asked once in a pass of the step, when only frozen tests fail and one of these holds:

- they failed in the same way in two rounds in a row;
- the step's model disputed one;
- nobody has read their last version, because they were sent back twice before.

It is never the model that writes the code. It gets the fixed tests, the code as it is and the output of the check. Its answer is a `fixed-tests-review` event.

| Its answer | What happens |
|---|---|
| The tests are right | They stay as they are. The next round is told what the code still has to do. |
| A test is wrong | The step's work is taken back. The tests are opened, and their writer gets the finding. The corrected tests must fail again, are reviewed again and are frozen again. Then the step starts afresh. |
| No answer, or none that can be used | The step goes on. |

The tests of one step are opened once at most. They are not opened when another step is running or has been built on them, in a parallel group, or when the files cannot be put back. The finding is then written as a dispute, so the park names the test.

## Requirements and coverage

The planning model also lists the requirements the task states in `requirements`.

- Write one per must or should clause, named edge case or example.
- Write each so that a test can check it.
- The fleet numbers the list itself (R1, R2, ...). Any ids the model sends are ignored.
- A plan sent to the API may bring its own list. It then needs a tests step, and it is checked like any other list. A plan that brings none is not asked for one.
- Plans from a plan file carry no list.

The plan is refused without a list in these cases:

| Case | Limit |
|---|---|
| The goal is long | Two or more sentences, or over 160 characters |
| A requirement is blank or repeated | Repeats are compared without case, spacing or punctuation |
| The list is long | More than 40 requirements |
| A requirement is long | Over 200 characters |

How coverage works:

1. The tests step is told the list. It is asked to start each test's name with the ids it covers. Examples: `test("R3 R4: rejects leading zeros", ...)`, or a C# method named `R3_R4_rejects_leading_zeros`.
2. When the last tests step is accepted, every requirement must be covered by at least one test name. The names are searched across the test files of all the plan's tests steps.
3. The fleet reads those files from the hub checkout, where a worker's edits are synced before the check is decided.
4. A requirement with no covering name refuses the step. The feedback holds the requirement's text. The outcome in the `test-first` event is `uncovered`.
5. Earlier tests steps are not held to the full list.
6. The names that cover each requirement are stored on the plan and shown on the plan card. The exported plan file lists them.

Coverage shows that a test is named after a requirement. It does not show that the test really checks it. That judgement stays with the fail-first run and the implementation steps.

How test names are read:

| Language | What counts as a test name |
|---|---|
| JavaScript and TypeScript | `test`, `it` and `describe` strings |
| C# | Methods with a test attribute (Fact, Theory, Test, TestMethod, TestCase), and `DisplayName` strings. A helper method named after an id does not count. A file with no such attribute at all is read as before |
| Python | `def test_`. A docstring is not read as code |
| Go | `func Test`. The id follows `Test`, as in `TestR3_rejects_zero` |

Other rules:

- A comment never counts.
- Ids match as whole tokens. R3 is not R30.
- A skipped test is read but covers nothing. Skips are JavaScript `skip` or `todo`, a C# `Skip` or `Ignore` attribute, and a Python skip decorator.
- A file whose names cannot be read at all is searched as plain text, comments included. The record says so.
- A file whose only tests are skipped is not searched as text.

Next: [Plan mode](planning.md) for the steps you do, or [How a plan run works](plan-runs-reference.md) for the repair ladder and the run log events.
